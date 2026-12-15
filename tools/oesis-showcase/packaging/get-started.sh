#!/bin/sh
# OESIS Explorer - download the OESIS SDK and the offline catalog (Linux).
#
#   1. Checks the three evaluation files are in eval-license/
#   2. Checks Python 3 and its "requests" package are available
#   3. Runs the SDK downloader (sdk-downloader/script/src/main.py), which fills OPSWAT-SDK/
#
# The Windows equivalent is get-started.bat.
set -u
ROOT="$(cd "$(dirname "$0")" && pwd)"
LICDIR="$ROOT/eval-license"

echo "[1/3] Checking the evaluation files in $LICDIR"
missing=0
for name in license.cfg pass_key.txt download_token.txt; do
    if [ -f "$LICDIR/$name" ]; then echo "  found: $name"; else echo "  MISSING: eval-license/$name"; missing=1; fi
done
if [ "$missing" -ne 0 ]; then
    echo
    echo "Put license.cfg, pass_key.txt and download_token.txt in $LICDIR and run this again."
    echo "Need an evaluation licence? Contact oem@opswat.com"
    exit 1
fi

echo "[2/3] Checking for Python 3"
if ! command -v python3 >/dev/null 2>&1; then
    echo "Python 3 was not found. Install it (Ubuntu/Debian: sudo apt install python3 python3-requests) and run this again."
    exit 1
fi
if ! python3 -c "import requests" >/dev/null 2>&1; then
    echo "The Python package 'requests' was not found."
    echo "Install it (Ubuntu/Debian: sudo apt install python3-requests; others: python3 -m pip install requests) and run this again."
    exit 1
fi

echo "[3/3] Downloading the SDK and the offline catalog (about 1.7 GB)"
cd "$ROOT/sdk-downloader/script/src" || exit 1
python3 main.py
rc=$?
if [ "$rc" -ne 0 ]; then
    echo "The download failed with exit code $rc."
    exit "$rc"
fi

chmod +x "$ROOT/OesisShowcase" 2>/dev/null
echo
echo "Setup complete. Start the app with: $ROOT/OesisShowcase"
