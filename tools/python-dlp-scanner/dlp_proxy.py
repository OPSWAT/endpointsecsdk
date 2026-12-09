#!/usr/bin/env python3
###############################################################################
#  Sample Code for OESIS Endpoint-DLP  -  Claude API interception proxy
#  A local gateway for the Anthropic (Claude) Messages API that scans every
#  outbound request - the chat text AND any attached files - with the OESIS DLP
#  engine BEFORE it reaches Claude. If sensitive data (SSNs, credit cards,
#  IBANs, ...) is found, the request is BLOCKED with a human-readable message and
#  never sent; otherwise it is forwarded to api.anthropic.com unchanged.
#
#  This is the opt-in, no-MITM approach: you point your client's base URL at this
#  proxy, so there is no TLS interception and no root certificate to install. It
#  runs the same on Windows, macOS and Linux using only the Python standard
#  library, and reuses the DLP engine wrapper from dlp_scan.py.
#
#  Created by Chris Seiler
#  OPSWAT OEM Solutions Architect
###############################################################################
"""Local DLP gateway for the Anthropic (Claude) Messages API.

By default it runs in CHECK-ONLY mode: it scans requests and returns a verdict
without ever contacting Claude, so NO API KEY is required. Point a client at it,
or just curl it:

    python dlp_proxy.py                         # listens on 127.0.0.1:8787

    # No API key needed - nothing is sent to Claude:
    curl http://127.0.0.1:8787/v1/messages \\
         -H "content-type: application/json" \\
         -d '{"model":"claude-sonnet-4-5","max_tokens":64,
              "messages":[{"role":"user","content":"my SSN is 412-34-5678"}]}'

What it does with each POST to /v1/messages:
  1. Pulls the text out of `system` and every message's content, and decodes any
     attached images / documents (base64 blocks).
  2. Scans the text and each file with the OESIS DLP engine.
  3. If anything fired, replies 403 with a human-readable explanation (in the
     Anthropic error shape, so SDKs surface it).
  4. If clean: in check-only mode replies 200 with a "clean" verdict; with
     --forward it relays the request to api.anthropic.com and returns the reply.

Add --forward to actually proxy clean traffic to Claude (that path relays the
caller's own x-api-key). Point a client at it with:

    set    ANTHROPIC_BASE_URL=http://127.0.0.1:8787      (Windows)
    export ANTHROPIC_BASE_URL=http://127.0.0.1:8787      (macOS/Linux)

Engine is loaded from sdk/ - run `python prepare.py` first. Cross-platform;
standard library only.
"""

import argparse
import base64
import json
import mimetypes
import os
import sys
import tempfile
import threading
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from dlp_scan import CONFIDENCE_FLOOR, DlpEngine

DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 8787
DEFAULT_UPSTREAM = "https://api.anthropic.com"

# Request headers we must not copy upstream (hop-by-hop or recomputed).
_SKIP_REQUEST_HEADERS = {
    "host", "content-length", "connection", "proxy-connection",
    "keep-alive", "transfer-encoding", "upgrade",
}

# The DLP engine keeps a single global state, so serialize scans across the
# proxy's worker threads.
_engine = None
_engine_lock = threading.Lock()


# ---------------------------------------------------------------------------
#  Extracting scannable content from an Anthropic Messages request
# ---------------------------------------------------------------------------

def _ext_for(media_type, fallback=".bin"):
    return mimetypes.guess_extension(media_type or "") or fallback


def extract_content(body):
    """Return (texts, files) from a parsed /v1/messages request body.

    texts: list of (label, text). files: list of (label, suggested_name, bytes).
    """
    texts, files = [], []

    system = body.get("system")
    if isinstance(system, str):
        texts.append(("system prompt", system))
    elif isinstance(system, list):
        for blk in system:
            if isinstance(blk, dict) and blk.get("type") == "text":
                texts.append(("system prompt", blk.get("text", "")))

    for i, msg in enumerate(body.get("messages", []) or []):
        role = msg.get("role", "?")
        where = "message %d (%s)" % (i + 1, role)
        content = msg.get("content")
        if isinstance(content, str):
            texts.append((where, content))
        elif isinstance(content, list):
            for j, blk in enumerate(content):
                if not isinstance(blk, dict):
                    continue
                btype = blk.get("type")
                if btype == "text":
                    texts.append((where, blk.get("text", "")))
                elif btype in ("image", "document"):
                    src = blk.get("source", {}) or {}
                    if src.get("type") == "base64" and src.get("data"):
                        try:
                            data = base64.b64decode(src["data"])
                        except (ValueError, TypeError):
                            continue
                        name = "attachment_%d_%d%s" % (
                            i + 1, j + 1, _ext_for(src.get("media_type")))
                        files.append(("%s %s" % (where, btype), name, data))
    return texts, files


# ---------------------------------------------------------------------------
#  Scanning
# ---------------------------------------------------------------------------

def _detectors(resp):
    """List of (detector, confidence) from a scan response's first item."""
    items = resp.get("result", {}).get("items", [])
    out = []
    for v in (items[0].get("violations", []) if items else []):
        out.append((v.get("detector"), v.get("confidence")))
    return out


def _scan_bytes(data, suffix):
    """Write bytes to a temp file, scan it, return the detector list."""
    fd, path = tempfile.mkstemp(suffix=suffix, prefix="dlpgw_")
    try:
        with os.fdopen(fd, "wb") as f:
            f.write(data)
        with _engine_lock:
            resp = _engine.scan_file(path)
        return _detectors(resp)
    finally:
        try:
            os.remove(path)
        except OSError:
            pass


def scan_request(texts, files):
    """Scan all extracted content. Returns a list of (source_label, findings),
    one entry per source that had at least one detection."""
    hits = []

    # All chat text is scanned as one blob so a detector split across blocks is
    # still caught; label it clearly.
    combined = "\n\n".join(t for _label, t in texts if t)
    if combined.strip():
        found = _scan_bytes(combined.encode("utf-8"), ".txt")
        if found:
            hits.append(("chat text", found))

    for label, name, data in files:
        found = _scan_bytes(data, os.path.splitext(name)[1] or ".bin")
        if found:
            hits.append(("%s (%s)" % (label, name), found))

    return hits


def block_message(hits):
    """Build the human-readable text shown when a request is blocked."""
    lines = ["OESIS DLP blocked this request before it reached Claude.", ""]
    for source, found in hits:
        names = ", ".join(sorted({d for d, _c in found if d}))
        lines.append("  - %s: %s" % (source, names))
    lines += ["",
              "Remove the sensitive data and try again. "
              "(Detections at or above confidence %d are blocked.)" % CONFIDENCE_FLOOR]
    return "\n".join(lines)


# ---------------------------------------------------------------------------
#  HTTP proxy
# ---------------------------------------------------------------------------

class Handler(BaseHTTPRequestHandler):
    upstream = DEFAULT_UPSTREAM
    forward = False   # check-only by default; --forward relays clean requests
    server_version = "OESIS-DLP-Gateway/1.0"

    def log_message(self, fmt, *args):
        # Quieter, single-line logging via _log() instead of the default.
        pass

    def _log(self, msg):
        sys.stdout.write(msg + "\n")
        sys.stdout.flush()

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(length) if length else b""

        # Only the Messages endpoint is inspected.
        if self.path.split("?", 1)[0].rstrip("/") == "/v1/messages":
            hits, n_texts, n_files = self._scan(body)
            if hits:
                self._send_blocked(hits)
                return
            # Clean.
            if self.forward:
                self._log("ALLOWED  /v1/messages  -> forwarding (%d text, %d file)"
                          % (n_texts, n_files))
                self._forward(body)
            else:
                self._log("CLEAN    /v1/messages  (%d text block(s), %d file(s)) "
                          "- not forwarded (check-only)" % (n_texts, n_files))
                self._send_clean(n_texts, n_files)
            return

        # Any other path.
        if self.forward:
            self._forward(body)
        else:
            self._send_not_inspected()

    def do_GET(self):
        if self.forward:
            self._forward(b"")
        else:
            self._send_not_inspected()

    def _scan(self, body):
        """Scan a request body. Returns (hits, n_text_blocks, n_files); hits is
        empty on clean input, unparseable JSON, or a scan error (fail-open)."""
        try:
            parsed = json.loads(body.decode("utf-8"))
        except (ValueError, UnicodeDecodeError):
            return [], 0, 0
        try:
            texts, files = extract_content(parsed)
            return scan_request(texts, files), len(texts), len(files)
        except Exception as ex:  # never break the caller on a scan error
            self._log("DLP scan error (treating as clean): %s" % ex)
            return [], 0, 0

    def _send_json(self, status, obj):
        payload = json.dumps(obj).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(payload)))
        self.end_headers()
        self.wfile.write(payload)

    def _send_blocked(self, hits):
        human = block_message(hits)
        self._log("BLOCKED  /v1/messages\n" + human)
        # Anthropic error shape, so SDKs surface the reason.
        self._send_json(403, {"type": "error",
                              "error": {"type": "dlp_blocked", "message": human}})

    def _send_clean(self, n_texts, n_files):
        msg = ("OESIS DLP: no sensitive data found in %d text block(s) and %d "
               "file(s). The request was NOT sent to Claude (check-only mode; "
               "run with --forward to relay clean requests)." % (n_texts, n_files))
        self._send_json(200, {"type": "dlp_result", "status": "clean", "message": msg})

    def _send_not_inspected(self):
        self._send_json(404, {"type": "dlp_result", "status": "not_inspected",
                              "message": "Check-only mode inspects POST /v1/messages "
                                         "only. Use --forward to proxy other requests."})

    def _forward(self, body):
        """Relay the request to the upstream Anthropic API and return its reply."""
        url = self.upstream.rstrip("/") + self.path
        headers = {k: v for k, v in self.headers.items()
                   if k.lower() not in _SKIP_REQUEST_HEADERS}
        req = urllib.request.Request(url, data=body or None, headers=headers,
                                     method=self.command)
        try:
            with urllib.request.urlopen(req) as up:
                status, data, ctype = up.status, up.read(), up.headers.get("Content-Type")
                cenc = up.headers.get("Content-Encoding")
        except urllib.error.HTTPError as e:      # relay the API's own error
            data = e.read()
            status, ctype, cenc = e.code, e.headers.get("Content-Type"), e.headers.get("Content-Encoding")
        except urllib.error.URLError as e:
            msg = json.dumps({"type": "error", "error": {
                "type": "upstream_unreachable",
                "message": "DLP proxy could not reach %s: %s" % (self.upstream, e.reason)}}).encode()
            self.send_response(502)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(msg)))
            self.end_headers()
            self.wfile.write(msg)
            return

        self.send_response(status)
        if ctype:
            self.send_header("Content-Type", ctype)
        if cenc:
            self.send_header("Content-Encoding", cenc)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)


def main(argv=None):
    parser = argparse.ArgumentParser(
        description="Local DLP gateway that scans Claude API requests and blocks "
                    "ones containing sensitive data.")
    parser.add_argument("--host", default=DEFAULT_HOST)
    parser.add_argument("--port", type=int, default=DEFAULT_PORT)
    parser.add_argument("--forward", action="store_true",
                        help="Relay clean requests to the real Claude API. Off by "
                             "default (check-only): no API key needed, nothing is sent "
                             "to Claude - blocked requests get a 403, clean ones a "
                             "'clean' verdict.")
    parser.add_argument("--upstream", default=DEFAULT_UPSTREAM,
                        help="Real API base URL to forward to when --forward is set.")
    args = parser.parse_args(argv)

    global _engine
    _engine = DlpEngine()
    try:
        _engine.load()
        _engine.setup()
        _engine.configure()
    except (FileNotFoundError, OSError, RuntimeError) as ex:
        print("Failed to start the DLP engine: %s" % ex, file=sys.stderr)
        print("Run 'python prepare.py' first to stage the engine into sdk/.", file=sys.stderr)
        return 1

    Handler.upstream = args.upstream
    Handler.forward = args.forward
    httpd = ThreadingHTTPServer((args.host, args.port), Handler)
    mode = ("forwarding clean requests to %s" % args.upstream) if args.forward \
        else "check-only (no API key needed; nothing sent to Claude)"
    print("OESIS DLP gateway ready (confidence floor %d)" % CONFIDENCE_FLOOR)
    print("Mode: %s" % mode)
    print("Listening on http://%s:%d   (POST /v1/messages, Ctrl-C to stop)\n"
          % (args.host, args.port))
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        print("\nShutting down.")
    finally:
        httpd.server_close()
        _engine.teardown()
    return 0


if __name__ == "__main__":
    sys.exit(main())
