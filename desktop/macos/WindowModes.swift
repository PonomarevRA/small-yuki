import AppKit

/// Persisted frames are clamped to a current display; removed monitors cannot strand the chat.
enum WindowMode: String, CaseIterable { case full, compact, dot }
final class WindowGeometry {
    let defaults: UserDefaults
    init(defaults: UserDefaults = .standard) { self.defaults = defaults }
    func save(_ frame: NSRect, for mode: WindowMode) { defaults.set(NSStringFromRect(frame), forKey: "frame." + mode.rawValue) }

    /// Restores size and position, with a lower-right default for mini chat and dot.
    func frame(for mode: WindowMode, screens: [NSRect]) -> NSRect {
        let screen = screens.first ?? NSRect(x: 0, y: 0, width: 1280, height: 800)
        let sizes: [WindowMode: NSSize] = [.full: NSSize(width: 1100, height: 780), .compact: NSSize(width: 390, height: 560), .dot: NSSize(width: 56, height: 56)]
        let size = sizes[mode]!
        let fallback = NSRect(x: screen.maxX - size.width - 20, y: screen.minY + 20, width: size.width, height: size.height)
        let saved = defaults.string(forKey: "frame." + mode.rawValue).map(NSRectFromString) ?? fallback
        return Self.clamp(saved, screens: screens, fallback: screen, mode: mode)
    }

    /// Requires a usable minimum while respecting smaller screens and corrupted preferences.
    static func clamp(_ frame: NSRect, screens: [NSRect], fallback: NSRect, mode: WindowMode) -> NSRect {
        var screen = fallback
        for candidate in screens where candidate.intersects(frame) { screen = candidate; break }
        let minimum = mode == .full ? NSSize(width: 800, height: 600) : NSSize(width: 340, height: 380)
        var size = frame.size
        if !size.width.isFinite || !size.height.isFinite { size = minimum }
        if mode == .dot { size = NSSize(width: 56, height: 56) }
        else { size.width = min(screen.width, max(minimum.width, size.width)); size.height = min(screen.height, max(minimum.height, size.height)) }
        let x = frame.origin.x.isFinite ? frame.origin.x : screen.maxX - size.width - 20
        let y = frame.origin.y.isFinite ? frame.origin.y : screen.minY + 20
        return NSRect(x: max(screen.minX, min(x, screen.maxX - size.width)), y: max(screen.minY, min(y, screen.maxY - size.height)), width: size.width, height: size.height)
    }
}

/// Borderless dot windows still accept keyboard focus for Return/Space restoration.
final class DesktopWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

/// A real native accessible dot. Dragging moves the window; a click restores its chat.
final class ChatDot: NSView {
    var restore: (() -> Void)?
    override var acceptsFirstResponder: Bool { true }
    override init(frame frameRect: NSRect) {
        super.init(frame: frameRect)
        setAccessibilityElement(true); setAccessibilityRole(.button)
        setAccessibilityLabel("Открыть мини-чат Small Yuki")
        toolTip = "Нажмите, чтобы открыть чат. Перетащите, чтобы переместить."
    }
    required init?(coder: NSCoder) { fatalError("init(coder:) is unsupported") }
    override func draw(_ dirtyRect: NSRect) {
        NSColor.controlAccentColor.setFill()
        NSBezierPath(ovalIn: bounds.insetBy(dx: 3, dy: 3)).fill()
        NSImage(named: NSImage.applicationIconName)?.draw(in: bounds.insetBy(dx: 9, dy: 9))
    }
    override func mouseDown(with event: NSEvent) {
        guard let window else { return }
        let before = window.frame.origin
        window.performDrag(with: event)
        let after = window.frame.origin
        if hypot(after.x - before.x, after.y - before.y) < 3 { restore?() }
    }
    override func accessibilityPerformPress() -> Bool { restore?(); return true }
    override func keyDown(with event: NSEvent) {
        if event.keyCode == 36 || event.keyCode == 49 { restore?() }
        else { super.keyDown(with: event) }
    }
}
