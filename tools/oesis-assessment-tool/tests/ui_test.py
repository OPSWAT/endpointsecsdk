#!/usr/bin/env python3
"""The checks of ui_test.ps1 for Linux and macOS: clicks through the tool's window with the
system's accessibility interface and checks each press on the screen and in the request log.

    python3 tests/ui_test.py <program> [folder for screenshots]

Run it in the signed-in desktop session, as that user. Linux needs python3-gi with AT-SPI (part
of a GNOME desktop). macOS needs the command line tools, and Accessibility allowed for the
program this is run from (System Settings > Privacy & Security). It only sends read-only
requests, and does not press Update SDK, Logs or Documentation. The exit code is the number of
failed checks."""
import glob, json, os, re, subprocess, sys, tempfile, time

EXE = os.path.abspath(sys.argv[1])
SHOTS = sys.argv[2] if len(sys.argv) > 2 else None
MAC = sys.platform == "darwin"
began = time.time()
passed = failed = 0


def check(name, ok, detail=""):
    global passed, failed
    passed, failed = passed + bool(ok), failed + (not ok)
    print(f"{int(time.time() - began):4}s {'PASS' if ok else 'FAIL'} {name}" + (f" [{str(detail)[:230]}]" if detail else ""), flush=True)


def skip(name, why):
    print(f"      SKIP {name} ({why})", flush=True)


def wait(what, seconds=10):
    end = time.time() + seconds
    while time.time() < end:
        found = what()
        if found:
            return found
        time.sleep(0.3)
    return None


class Control:
    def __init__(self, handle, kind, name, on, rect):
        self.handle, self.kind, self.name, self.on = handle, kind, name, on
        self.x, self.y, self.w, self.h = rect


class Linux:
    """AT-SPI. The tool only fills it in while an assistive program is announced."""

    KINDS = {"push button": "button", "button": "button", "toggle button": "button", "combo box": "combo", "entry": "edit", "text": "edit", "label": "text"}

    def __init__(self):
        import gi

        gi.require_version("Atspi", "2.0")
        gi.require_version("Gdk", "3.0")
        gi.require_version("Gtk", "3.0")
        from gi.repository import Atspi, Gdk, Gtk

        self.atspi, self.clip = Atspi, Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        self.app = None
        self.was = self.announced("get-property").split()[-1]
        self.announced("set-property", "b", "true")

    def announced(self, verb, *value):
        return subprocess.run(["busctl", "--user", verb, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Status", "IsEnabled", *value], capture_output=True, text=True).stdout or "b false"

    def attach(self, pid):
        def find():
            desktop = self.atspi.get_desktop(0)
            for i in range(desktop.get_child_count()):
                app = desktop.get_child_at_index(i)
                if app and app.get_process_id() == pid and app.get_child_count():
                    return app

        self.app = wait(find, 30)
        return bool(self.app)

    def controls(self):
        found = []

        def walk(node):
            for i in range(node.get_child_count()):
                child = node.get_child_at_index(i)
                if not child:
                    continue
                try:
                    r = child.get_extents(self.atspi.CoordType.SCREEN)
                    on = child.get_state_set().contains(self.atspi.StateType.ENABLED)
                    found.append(Control(child, self.KINDS.get(child.get_role_name(), "other"), child.get_name() or "", on, (r.x, r.y, r.width, r.height)))
                    walk(child)
                except Exception:  # The control went away while being read.
                    pass

        walk(self.app)
        return found

    def press(self, control):
        self.atspi.Action.do_action(control.handle, 0)

    def text(self, control):
        return self.atspi.Text.get_text(control.handle, 0, self.atspi.Text.get_character_count(control.handle))

    def type(self, control, text):
        self.atspi.Component.grab_focus(control.handle)
        time.sleep(0.4)
        for letter in text:
            self.atspi.generate_keyboard_event(ord(letter), None, self.atspi.KeySynthType.SYM)
            time.sleep(0.06)

    def clipboard(self):
        """Its text, "" when empty, or None when it holds something else."""
        text = self.clip.wait_for_text()
        return text if text is not None else (None if self.clip.wait_for_targets()[0] else "")

    def set_clipboard(self, text):
        self.clip.set_text(text, -1) if text else self.clip.clear()
        self.clip.store()

    def screen(self):
        import struct
        from PIL import Image

        d = subprocess.run(["xwd", "-root", "-silent"], capture_output=True, check=True).stdout
        h = struct.unpack(">25I", d[:100])
        start = h[0] + h[19] * 12
        return Image.frombuffer("RGB", (h[4], h[5]), d[start : start + h[12] * h[5]], "raw", "BGRX" if h[11] == 32 else "BGR", h[12], 1)

    def is_on(self, control):
        """accesskit 0.13 reports every button as enabled on Linux, though the tool marks it as
        off, so the colour of the button is used: Run and Rescan are solid blue when on."""
        red, _, blue = self.screen().getpixel((control.x + 8, control.y + control.h // 2))
        return blue - red > 200

    def shot(self, path):
        self.screen().save(path)

    def close(self):
        self.announced("set-property", "b", self.was)


class Mac:
    """The Accessibility interface, through the small Swift program ui_test_mac.swift."""

    KINDS = {"AXButton": "button", "AXCheckBox": "button", "AXPopUpButton": "combo", "AXComboBox": "combo", "AXTextField": "edit", "AXTextArea": "edit", "AXStaticText": "text"}

    def __init__(self):
        source = os.path.join(os.path.dirname(os.path.abspath(__file__)), "ui_test_mac.swift")
        self.helper_path = os.path.join(tempfile.mkdtemp(), "ui_test_mac")
        subprocess.run(["swiftc", "-O", source, "-o", self.helper_path], check=True)

    def ask(self, *words):
        self.helper.stdin.write(json.dumps(words) + "\n")
        self.helper.stdin.flush()
        return json.loads(self.helper.stdout.readline())

    def attach(self, pid):
        self.helper = subprocess.Popen([self.helper_path, str(pid)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True)
        if not self.ask("trusted"):
            sys.exit("macOS does not allow this program to press buttons. Allow it in System Settings > Privacy & Security > Accessibility.")
        return bool(wait(self.controls, 30))

    def controls(self):
        return [Control(c["id"], self.KINDS.get(c["role"], "other"), c["name"], c["on"], c["rect"]) for c in self.ask("list")]

    def press(self, control):
        self.ask("press", str(control.handle))

    def is_on(self, control):
        return control.on

    def text(self, control):
        return self.ask("text", str(control.handle))

    def type(self, control, text):
        self.ask("focus", str(control.handle))
        time.sleep(0.4)
        self.ask("type", text)

    def clipboard(self):
        text = subprocess.run(["pbpaste"], capture_output=True, text=True).stdout
        info = subprocess.run(["osascript", "-e", "clipboard info"], capture_output=True, text=True).stdout.strip()
        return text if text or not info else None

    def set_clipboard(self, text):
        subprocess.run(["pbcopy"], input=text, text=True)

    def shot(self, path):
        subprocess.run(["screencapture", "-x", path], capture_output=True)

    def close(self):
        if getattr(self, "helper", None):
            self.helper.kill()


ui = Mac() if MAC else Linux()
logs = os.path.expanduser("~/Library/Caches" if MAC else os.environ.get("XDG_CACHE_HOME", "~/.cache")) + "/OPSWAT/oesis-assessment-tool/logs/requests-*.log"


def calls():
    """The tool's request log: one "=== date time  method  code N" line for each call."""
    files = sorted((f for f in glob.glob(logs) if os.path.getmtime(f) >= began - 1), key=os.path.getmtime)
    if not files:
        return []
    with open(files[-1], encoding="utf-8", errors="replace") as log:
        return [re.sub(r"^=== \S+ \S+\s+", "", line).strip() for line in log if line.startswith("=== ")]


def every(kind=None, name=None):
    return [c for c in ui.controls() if (kind is None or c.kind == kind) and (name is None or re.search(name, c.name))]


def one(kind=None, name=None):
    return next(iter(every(kind, name)), None)


def press(control, what="the control"):
    if control is None:
        raise RuntimeError(f"cannot find {what}")
    ui.press(control)
    time.sleep(0.5)


def edit(index):
    """0 is the search box, 1 JSON-In, 2 JSON-Out."""
    return ui.text(sorted(every("edit"), key=lambda c: (c.y, c.x))[index]) or ""


def flat(text):
    return re.sub(r"\s+", " ", text)


def rows():
    """The module and method rows on the left."""
    return [c for c in every("button") if abs(c.w - 250) < 3]


def combos():
    return sorted(every("combo"), key=lambda c: c.x)


def shot(name):
    if SHOTS:
        os.makedirs(SHOTS, exist_ok=True)
        ui.shot(os.path.join(SHOTS, name + ".png"))


def run_button():
    return one("button", r"Run request")


def rescan():
    return one("button", r"Rescan")


def open_method(module, method):
    press(next((r for r in rows() if r.name.startswith(module)), None), f"the group {module}")
    row = wait(lambda: next((r for r in rows() if r.name == method), None))
    if not row:
        raise RuntimeError(f"no {method} under {module}; shown: {', '.join(r.name for r in rows())}")
    press(row)
    time.sleep(0.5)


def run_method(module, method):
    open_method(module, method)
    sent = len(calls())
    press(run_button(), "Run request")
    return wait(lambda: next(([*new] for new in [calls()[sent:]] if any(c.startswith(method + " ") for c in new)), None), 60) or []


def product_rows():
    left = combos()[0].x - 5
    return [c for c in every("button", r"\(\d+\)   ") if c.x >= left]


def checks():
    if not wait(run_button, 20):
        raise RuntimeError("the console did not appear")
    if not calls() or not any(c.startswith("DetectProducts") for c in calls()):
        check("Rescan is off during a scan", wait(lambda: rescan() and not ui.is_on(rescan()), 8))
    else:
        skip("Rescan is off during a scan", "the first scan was already over; checked again at the end")
    methods = [r for r in rows() if r.h < 32]
    check("method list has names for accessibility", len(methods) >= 15 and all(r.name for r in methods), f"{len(methods)} methods")
    before = edit(1)
    press(next(r for r in methods if r.name == "GetVersion"))
    check("pressing a method changes the console", one("text", "^GetVersion$") and edit(1) != before, flat(edit(1)))
    press(one("button", "Example inputs"), "Example inputs")
    check("Example inputs lists the methods", len(every("button", r"^GetOSInfo   ")) == 1)
    shot("examples")
    press(one("button", "Example inputs"))

    more = next((c for c in every("button") if c.w < 50 and c.h > 28 and not re.search(r"\w", c.name)), None)
    press(more, "the ... menu")
    menu = every("button", r"Device|License|Call log|modules|Files needed")
    check("the ... menu opens", len(menu) >= 4, ", ".join(c.name for c in menu))
    press(next((c for c in menu if "Call log" in c.name), None), "Call log")
    home = one(None, "Home")
    check("Call log opens", home)
    press(home, "Home")
    check("Home returns to the console", run_button())

    check("Run is on for a chosen product", ui.is_on(run_button()))
    check("scan completes", wait(lambda: one("text", "^Scan complete$"), 75))
    check("Rescan is on after the scan", ui.is_on(rescan()))
    press(combos()[0])
    products = wait(lambda: len(product_rows()) > 3 and product_rows()) or []
    shot("products")
    check("product list opens", len(products) >= 4, f"{len(products)} products")
    chosen = next((p for p in products if "Firefox" in p.name), products[3])
    signature = re.search(r"\((\d+)\)", chosen.name)[1]
    press(chosen)
    check("choosing a product updates JSON-In", re.search(rf"\b{signature}\b", edit(1)), chosen.name)

    sent = len(calls())
    press(run_button())
    reply = wait(lambda: edit(2).strip() if len(edit(2).strip()) > 5 else None, 15)
    check("Run request gives a reply", reply, flat(reply or "")[:90])
    new = calls()[sent:]
    check("log: Run sent exactly one GetVersion", len(new) == 1 and new[0].startswith("GetVersion"), " | ".join(new))
    kept = ui.clipboard()
    if kept is None:
        skip("Copy", "clipboard holds something other than text")
    else:
        press(sorted(every("button", "^Copy$"), key=lambda c: c.x)[1])
        shown = one(None, "Copied")
        got = ui.clipboard() or ""
        check("Copy puts JSON-Out on the clipboard", re.sub(r"\s", "", got) == re.sub(r"\s", "", edit(2)))
        check("Copy shows it worked", shown)
        ui.set_clipboard(kept)
    press(one("button", "^Clear$"))
    check("Clear empties JSON-Out", edit(2).strip() == "")

    names = [r.name for r in rows()]
    check("Patch management and Vulnerability are separate, WADriver is gone", all(any(n.startswith(g) for n in names) for g in ("Patch management", "Vulnerability")) and not any("WADriver" in n for n in names))
    # The Linux and Mac SDKs have no network scan library, and driver patches are for Windows.
    for module, method in (("Network scan", "NetscanGetInterfaceConfiguration"), ("Patch management", "DetectDriverFirmwarePatches")):
        answer = run_method(module, method)
        check(f"{method} is sent and answered", answer, " | ".join(answer))

    # Nothing below is run until GetLatestInstaller: these methods change settings.
    open_method("Compliance", "SetFirewallState")
    check("a product of the wrong category is warned about", wait(lambda: one(None, "SetFirewallState will not work: it needs a supported product in the Firewall category"), 5))
    if len(product_rows()) > 3:  # The product list stays open after an automated choice.
        press(combos()[0])
    shot("category")
    open_method("Vulnerability", "GetProductVulnerabilities")
    check("a deprecated method is not listed", not any(r.name == "GetSystemVulnerabilities" for r in rows()))
    check("there is no warning about modules", not one(None, r"modules? not available|partly set up"))
    link = one(None, r"^Files needed: ")
    check("the console totals the files needed", link and re.search(r"^Files needed: \d+ files, [\d.]+ MB", link.name), link and link.name)
    press(link, "Files needed")
    group = wait(lambda: one(None, r"^Patch management: .* files, "))
    check("Files needed lists every group", group, group and group.name)
    shot("files")
    press(group, "the Patch management files")
    data = "patch_mac.dat" if MAC else "patch_linux.dat"
    check("a group lists its functions", wait(lambda: one(None, f"^{re.escape(data)}$"), 5), data)
    shot("files-open")
    press(one("button", "^Close"), "Close")
    check("Files needed closes", wait(lambda: not one(None, r"^Patch management: .* files, "), 5))

    open_method("Device info", "CollectDeviceInventory")
    check("CollectDeviceInventory is under Device info", re.search(r'"method":\s*50901', edit(1)))
    skip("a missing data file is named", "driv.dat is for Windows only")
    open_method("Device info", "SetLocationServiceState")
    check("the location example holds an allowed value", re.search(r'"operation":\s*"enable"', edit(1)), flat(edit(1)))
    open_method("Device info", "SetPowerOptions")
    check("the power example has something to set", re.search(r'"sleep_timeout":\s*\d+', edit(1)), flat(edit(1)))

    # A method that names its own inputs must still be sent for the chosen product.
    open_method("Patch management", "GetLatestInstaller")
    check("GetLatestInstaller is sent for the product", re.search(rf'"signature": {signature}\b', edit(1)), flat(edit(1)))
    sent = len(calls())
    press(run_button())
    call = wait(lambda: next((c for c in calls()[sent:] if c.startswith("GetLatestInstaller")), None), 30)
    check("log: GetLatestInstaller runs without asking and is not refused", call and "code -20 " not in call, call)

    category = combos()[1]
    press(category)

    def options():
        found = [c for c in every("button") if c.x >= category.x - 5 and c.x + c.w <= category.x + category.w + 30 and c.y > category.y + category.h]
        return found if len(found) >= 4 else None

    listed = wait(options, 5) or []
    shot("categories")
    check("category list opens", listed, ", ".join(c.name for c in listed[:6]))
    press(next((c for c in listed if "Browser" in c.name), None), "the Browser category")
    press(combos()[0])
    some = wait(product_rows, 5) or []
    check("category narrows the product list", 0 < len(some) < len(products), f"{len(some)} of {len(products)}")
    shot("browsers")
    press(some[0])
    ui.type(sorted(every("edit"), key=lambda c: (c.y, c.x))[0], "zzzz")
    wait(lambda: edit(0) == "zzzz", 4)
    check("typing in search works", edit(0) == "zzzz", edit(0))
    check("Run is off when nothing matches", not ui.is_on(run_button()))
    shot("search")
    sent = len(calls())
    press(run_button())
    time.sleep(1)
    check("log: pressing Run while off sends nothing", len(calls()) == sent)
    press(rescan())
    # A quick scan can be over before the button is looked at; then the log shows it.
    check("Rescan starts a scan", wait(lambda: not ui.is_on(rescan()) or any(c.startswith("DetectProducts") for c in calls()[sent:]), 5))
    found = wait(lambda: [c for c in calls()[sent:] if c.startswith("DetectProducts")], 40) or []
    check("log: Rescan sent one DetectProducts", len(found) == 1, len(found))
    check("tool still running at the end", tool.poll() is None)


tool = subprocess.Popen([EXE, "--no-elevate", "gui", "--log", "on"], cwd=os.path.dirname(EXE))
try:
    check("window opens", ui.attach(tool.pid))
    checks()
except Exception as problem:
    import traceback

    line = traceback.extract_tb(problem.__traceback__)[0].lineno
    failed += 1
    print(f"ERROR after line {line}: {type(problem).__name__}: {problem}")
    shot("error")
finally:
    print("Calls in the request log:")
    for c in calls():
        print("  ", c)
    tool.kill()
    ui.close()
    print(f"{passed} passed, {failed} failed, {time.time() - began:.0f} s")
sys.exit(failed)
