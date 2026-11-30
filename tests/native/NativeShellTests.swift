import AppKit
import WebKit

/// Own-window runtime qualification; no Accessibility automation or capture of other applications.
@main struct NativeShellTests {
    static var testDelegate: TestDelegate!
    static func main() {
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        testDelegate = TestDelegate()
        app.delegate = testDelegate
        app.run()
    }
}
final class TestDelegate: NSObject, NSApplicationDelegate {
    let suite = "local.small-yuki.tests." + UUID().uuidString
    var shell: DesktopShell!
    var checks: [String] = []
    let output = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
    func applicationDidFinishLaunching(_ notification: Notification) {
        shell = DesktopShell(geometry: WindowGeometry(defaults: UserDefaults(suiteName: suite)!))
        shell.applicationDidFinishLaunching(notification)
        Task { @MainActor in
            do { try await run(); finish(nil) }
            catch { try? await snapshot("failure.png"); finish(error.localizedDescription) }
        }
    }
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply { shell.applicationShouldTerminate(sender) }
    private func check(_ condition: Bool, _ message: String) throws {
        if !condition { throw NSError(domain: "NativeTests", code: 1, userInfo: [NSLocalizedDescriptionKey: message]) }
        checks.append(message)
    }
    @MainActor private func js(_ source: String) async throws -> Any { try await shell.web.evaluateJavaScript(source) ?? NSNull() }
    @MainActor private func pause(_ seconds: Double = 0.2) async { try? await Task.sleep(nanoseconds: UInt64(seconds * 1_000_000_000)) }

    /// Exercises public AppKit properties and actual loaded frontend state across mode transitions.
    @MainActor private func run() async throws {
        try FileManager.default.createDirectory(at: output, withIntermediateDirectories: true)
        for _ in 0..<150 {
            if (try? await js("document.body.classList.contains('native-ready')")) as? Bool == true { break }
            await pause()
        }
        try check((try await js("document.body.classList.contains('native-ready')")) as? Bool == true, "own-origin native handshake")
        _ = try await shell.web.callAsyncJavaScript("for(const title of ['Описание API портфеля','Как считается MWR','План простого сайта'])await fetch('/api/chats',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({title})});document.getElementById('refresh-chat').click();return true;", arguments: [:], in: nil, contentWorld: .page)
        await pause(0.5)
        let portFile = URL(fileURLWithPath: ProcessInfo.processInfo.environment["SMALL_YUKI_HOME"]!).appendingPathComponent("desktop-control.port")
        try check((try String(contentsOf: portFile, encoding: .utf8)) == String(shell.origin!.port!), "stable owned origin preserves project preferences")
        let original = shell.web!
        shell.setMode(.full); await pause()
        try check(shell.window.styleMask.contains(.titled) && shell.window.toolbarStyle == .unifiedCompact, "real titled NSWindow and unified compact NSToolbar")
        for button in [NSWindow.ButtonType.closeButton, .miniaturizeButton, .zoomButton] { try check(shell.window.standardWindowButton(button)?.isHidden == false, "system window button \(button.rawValue)") }
        try check(NSApp.mainMenu?.items.count == 6, "native application, file, edit, view, window and help menus")
        _ = try await js("document.getElementById('chat-input').value='Черновик native → мини-чат → точка'; document.getElementById('chat-empty').hidden=true; document.getElementById('chat-messages').innerHTML='<li class=\"message is-assistant\"><div class=\"message-body is-markdown\"><p>Проверка длинного ответа и переноса строк.</p><pre>'+ 'long_code_without_breaks_'.repeat(150) +'</pre><table><tr><td>'+ 'wide_cell_'.repeat(50) +'</td><td>Таблица</td></tr></table></div></li>'; true")
        await pause()
        let overflow = try await js("JSON.stringify({root:[document.documentElement.scrollWidth,innerWidth],panel:[document.getElementById('chat-scroll-region').scrollWidth,document.getElementById('chat-scroll-region').clientWidth],pre:[document.querySelector('#chat-messages pre').scrollWidth,document.querySelector('#chat-messages pre').clientWidth],whiteSpace:getComputedStyle(document.querySelector('#chat-messages pre')).whiteSpace,wordBreak:getComputedStyle(document.querySelector('#chat-messages pre')).wordBreak,excess:[...document.getElementById('chat-scroll-region').querySelectorAll('*')].map(e=>({tag:e.tagName,class:e.className,x:e.getBoundingClientRect().x,right:e.getBoundingClientRect().right,width:e.getBoundingClientRect().width})).filter(r=>r.right>document.getElementById('chat-scroll-region').getBoundingClientRect().left+document.getElementById('chat-scroll-region').clientWidth)})")
        try (overflow as! String).write(to: output.appendingPathComponent("overflow.json"), atomically: true, encoding: .utf8)
        try check((try await js("document.getElementById('chat-scroll-region').scrollWidth <= document.getElementById('chat-scroll-region').clientWidth + 1 && document.documentElement.scrollWidth <= innerWidth + 1 && document.querySelector('#chat-messages pre').scrollWidth <= document.querySelector('#chat-messages pre').clientWidth + 1")) as? Bool == true, "full transcript wraps long code and table without horizontal scroll")
        let chrome = shell.window.titlebarAccessoryViewControllers.first!.view as! NSStackView
        let navigation = chrome.arrangedSubviews.first as! NSStackView
        let separator = navigation.arrangedSubviews.last!
        let boundary = separator.convert(separator.bounds, to: nil).minX
        try check(abs(boundary - 320) < 4, "native separator aligns with measured web sidebar")
        _ = try await js("window.SmallYukiNative.command('sidebar'); true"); await pause()
        try check(separator.isHidden, "collapsed sidebar hides impossible titlebar separator")
        _ = try await js("window.SmallYukiNative.command('sidebar'); true"); await pause()
        let layout = try await js("JSON.stringify({main:document.getElementById('main').getBoundingClientRect().toJSON(),panel:document.getElementById('chat-scroll-region').getBoundingClientRect().toJSON(),header:document.querySelector('[data-view=chat] .view-heading').getBoundingClientRect().toJSON(),banner:document.getElementById('model-setup-banner').getBoundingClientRect().toJSON(),composer:document.getElementById('chat-form').getBoundingClientRect().toJSON(),rail:document.querySelector('.navigation').getBoundingClientRect().toJSON(),tree:document.getElementById('chat-sessions').getBoundingClientRect().toJSON(),search:document.getElementById('chat-session-search').getBoundingClientRect().toJSON(),height:innerHeight})")
        try (layout as! String).write(to: output.appendingPathComponent("layout.json"), atomically: true, encoding: .utf8)
        try check((try await js("document.getElementById('chat-scroll-region').getBoundingClientRect().top >= document.getElementById('model-setup-banner').getBoundingClientRect().bottom - 1 && document.getElementById('chat-form').getBoundingClientRect().bottom <= innerHeight + 1")) as? Bool == true, "long transcript does not overlap header/banner/composer")
        try await snapshot("full.png")
        // Public NSView drawing captures only this window's frame, never the desktop or other apps.
        if let frameView = shell.window.contentView?.superview, let bitmap = frameView.bitmapImageRepForCachingDisplay(in: frameView.bounds) {
            frameView.cacheDisplay(in: frameView.bounds, to: bitmap)
            try bitmap.representation(using: .png, properties: [:])!.write(to: output.appendingPathComponent("native-window.png"))
        }
        shell.setMode(.compact); await pause()
        try check(shell.web === original && shell.window.level == .floating && !shell.window.hidesOnDeactivate, "compact floats and retains exact WebView")
        try check((try await js("document.body.dataset.nativeMode")) as? String == "compact", "compact presentation acknowledged")
        try check((try await js("document.getElementById('chat-input').getBoundingClientRect().bottom <= innerHeight && document.documentElement.scrollWidth <= innerWidth && document.querySelector('#chat-messages pre').scrollWidth <= document.querySelector('#chat-messages pre').clientWidth")) as? Bool == true, "mini composer visible without horizontal overflow")
        try check((try await js("document.getElementById('chat-scroll-region').scrollWidth <= document.getElementById('chat-scroll-region').clientWidth")) as? Bool == true, "mini transcript wraps long code and table without horizontal scroll")
        try await snapshot("compact.png")
        let compactFrame = shell.window.frame
        shell.window.setFrame(NSRect(origin: compactFrame.origin, size: NSSize(width: 340, height: 380)), display: true); await pause()
        try check((try await js("document.documentElement.scrollWidth <= innerWidth + 1 && document.getElementById('chat-input').getBoundingClientRect().bottom <= innerHeight && document.getElementById('chat-scroll-region').clientHeight > 24")) as? Bool == true, "minimum mini size keeps input and transcript usable")
        shell.window.setFrame(compactFrame, display: true); await pause()
        let moved = NSPoint(x: shell.window.frame.minX - 50, y: shell.window.frame.minY + 55)
        shell.window.setFrameOrigin(moved); shell.windowDidMove(Notification(name: NSWindow.didMoveNotification)); await pause()
        shell.setMode(.dot); await pause()
        try check(shell.window.styleMask == .borderless && shell.window.frame.size == NSSize(width: 56, height: 56), "56 point borderless dot")
        try check(shell.window.level == .floating && shell.web === original, "dot floats without recreating the chat")
        try check((try await js("document.body.dataset.nativeMode")) as? String == "dot", "dot pauses frontend presentation")
        let dot = shell.window.contentView as! ChatDot
        try check(dot.accessibilityRole() == .button, "dot exposes native accessible button")
        if let image = dot.bitmapImageRepForCachingDisplay(in: dot.bounds) { dot.cacheDisplay(in: dot.bounds, to: image); try image.representation(using: .png, properties: [:])!.write(to: output.appendingPathComponent("dot.png")) }
        try check(dot.accessibilityPerformPress(), "accessible dot press restores chat")
        await pause()
        try check(shell.mode == .compact && abs(shell.window.frame.minX - moved.x) < 1, "mini chat restores remembered position")
        try check((try await js("document.getElementById('chat-input').value")) as? String == "Черновик native → мини-чат → точка", "draft survives full/mini/dot transitions")
        shell.setMode(.full); await pause()
        _ = try await js("window.SmallYukiNative.command('settings'); true"); await pause()
        _ = try await js("window.SmallYukiNative.command('back'); true"); await pause()
        try check((try await js("document.querySelector('[data-view=chat]').hidden")) as? Bool == false, "native back follows SPA history")
        _ = try await js("window.SmallYukiNative.command('forward'); true"); await pause()
        try check((try await js("document.querySelector('[data-view=settings]').hidden")) as? Bool == false, "native forward follows SPA history")
        let origin = shell.origin!
        for value in ["http://evil.invalid:\(origin.port!)/", "http://127.0.0.1:1/", "http://127.0.0.1:\(origin.port!)/api/health", "file:///tmp/index.html", "http://x@127.0.0.1:\(origin.port!)/"] {
            try check(!DesktopShell.isOwned(URL(string: value), origin: origin), "reject foreign bridge document: \(value)")
        }
        let screen = NSRect(x: 0, y: 30, width: 1280, height: 770)
        let clamped = WindowGeometry.clamp(NSRect(x: 9000, y: -1000, width: 1600, height: 900), screens: [screen], fallback: screen, mode: .compact)
        try check(screen.contains(clamped), "removed-monitor geometry stays inside visible screen")
        try check(shell.window.contentView === original.superview, "full mode retains original content hierarchy")
    }
    @MainActor private func snapshot(_ name: String) async throws {
        let image = try await shell.web.takeSnapshot(configuration: nil)
        let bitmap = NSBitmapImageRep(data: image.tiffRepresentation!)!
        try bitmap.representation(using: .png, properties: [:])!.write(to: output.appendingPathComponent(name))
    }
    private func finish(_ error: String?) {
        let result: [String: Any] = ["passed": error == nil, "checks": checks, "error": error ?? "", "origin": shell.origin?.absoluteString ?? ""]
        try? JSONSerialization.data(withJSONObject: result, options: [.prettyPrinted, .sortedKeys]).write(to: output.appendingPathComponent("native.json"))
        UserDefaults.standard.removePersistentDomain(forName: suite)
        NSApp.terminate(nil)
    }
}
