// Reads and presses the controls of one program for ui_test.py, through macOS Accessibility.
// It is given the process number, then takes one JSON list a line and answers with one JSON line:
// ["trusted"], ["list"], ["press", id], ["text", id], ["focus", id], ["type", text].
import AppKit
import ApplicationServices

let pid = pid_t(CommandLine.arguments[1])!
let app = AXUIElementCreateApplication(pid)
var found: [AXUIElement] = []

func value(_ element: AXUIElement, _ name: String) -> AnyObject? {
    var result: AnyObject?
    return AXUIElementCopyAttributeValue(element, name as CFString, &result) == .success ? result : nil
}

func string(_ element: AXUIElement, _ name: String) -> String { value(element, name) as? String ?? "" }

func rect(_ element: AXUIElement) -> [Int] {
    var point = CGPoint.zero, size = CGSize.zero
    if let p = value(element, kAXPositionAttribute) { AXValueGetValue(p as! AXValue, .cgPoint, &point) }
    if let s = value(element, kAXSizeAttribute) { AXValueGetValue(s as! AXValue, .cgSize, &size) }
    // An element that is not laid out can report an endless size, which has no whole number.
    return [point.x, point.y, size.width, size.height].map { Int(exactly: $0.rounded()) ?? 0 }
}

let windowButtons = [kAXCloseButtonSubrole, kAXMinimizeButtonSubrole, kAXZoomButtonSubrole, kAXFullScreenButtonSubrole]

func list() -> [[String: Any]] {
    found = []
    var out: [[String: Any]] = []
    func walk(_ element: AXUIElement) {
        for child in value(element, kAXChildrenAttribute) as? [AXUIElement] ?? [] {
            let role = string(child, kAXRoleAttribute)
            // The window's own close, minimise and zoom buttons are not the tool's.
            if role == kAXMenuBarRole || windowButtons.contains(string(child, kAXSubroleAttribute)) { continue }
            let names = [string(child, kAXTitleAttribute), string(child, kAXDescriptionAttribute), role == kAXStaticTextRole ? string(child, kAXValueAttribute) : ""]
            out.append(["id": found.count, "role": role, "name": names.first { !$0.isEmpty } ?? "", "on": value(child, kAXEnabledAttribute) as? Bool ?? true, "rect": rect(child)])
            found.append(child)
            walk(child)
        }
    }
    walk(app)
    return out
}

func type(_ text: String) {
    for character in text {
        for down in [true, false] {
            let event = CGEvent(keyboardEventSource: nil, virtualKey: 6, keyDown: down)
            var units = Array(String(character).utf16)
            event?.keyboardSetUnicodeString(stringLength: units.count, unicodeString: &units)
            event?.postToPid(pid)
            usleep(40_000)
        }
    }
}

while let line = readLine() {
    let words = (try? JSONSerialization.jsonObject(with: Data(line.utf8))) as? [String] ?? []
    let element = words.count > 1 ? Int(words[1]).flatMap { $0 < found.count ? found[$0] : nil } : nil
    var answer: Any = true
    switch words.first {
    case "trusted": answer = AXIsProcessTrusted()
    case "list": answer = list()
    case "press": answer = element.map { AXUIElementPerformAction($0, kAXPressAction as CFString) == .success } ?? false
    case "text": answer = element.map { string($0, kAXValueAttribute) } ?? ""
    case "focus":
        NSRunningApplication(processIdentifier: pid)?.activate(options: [.activateIgnoringOtherApps])
        answer = element.map { AXUIElementSetAttributeValue($0, kAXFocusedAttribute as CFString, kCFBooleanTrue) == .success } ?? false
    case "type": type(words[1])
    default: answer = false
    }
    let data = try! JSONSerialization.data(withJSONObject: answer, options: [.fragmentsAllowed])
    print(String(data: data, encoding: .utf8)!)
    fflush(stdout)
}
