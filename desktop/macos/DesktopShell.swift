import AppKit
import WebKit

/// AppKit presentation and a deliberately small, own-origin WebKit bridge.
final class DesktopShell: NSObject, NSApplicationDelegate, NSWindowDelegate, NSToolbarDelegate, WKNavigationDelegate, WKScriptMessageHandler, NSMenuItemValidation {
    let runtime = DesktopRuntime()
    let geometry: WindowGeometry
    init(geometry: WindowGeometry = WindowGeometry()) { self.geometry = geometry; super.init() }
    var window: NSWindow!
    var web: WKWebView!
    var mode: WindowMode = .full
    var origin: URL?
    private var container: NSView!
    private var toolbar: NSToolbar!
    private var dot: ChatDot!
    private var statusItem: NSStatusItem!
    private var terminating = false
    private var changingMode = false
    private var bridgePending = false
    private var signals: [DispatchSourceSignal] = []
    private var backButton: NSButton!
    private var forwardButton: NSButton!
    private var navigationView: NSStackView!
    private var leadingChrome: NSStackView!
    private var navigationWidth: NSLayoutConstraint!
    private var sidebarCollapsed = false
    private var sidebarWidth: CGFloat = 320
    private var webReady = false
    private var navigationSeparator: NSBox?
    private var pendingMode: WindowMode?

    /// Creates the native shell immediately; model/service initialization remains asynchronous.
    func applicationDidFinishLaunching(_ notification: Notification) {
        installMenus()
        let configuration = WKWebViewConfiguration()
        configuration.userContentController.add(self, name: "yukiState")
        web = WKWebView(frame: .zero, configuration: configuration)
        web.navigationDelegate = self
        web.allowsBackForwardNavigationGestures = false
        container = NSView(frame: NSRect(x: 0, y: 0, width: 1000, height: 700))
        web.frame = container.bounds; web.autoresizingMask = [.width, .height]; container.addSubview(web)
        window = DesktopWindow(contentRect: container.bounds, styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.title = "Small Yuki"; window.titleVisibility = .hidden
        window.isReleasedWhenClosed = false; window.delegate = self; window.tabbingMode = .disallowed
        window.toolbarStyle = .unifiedCompact
        window.contentView = container
        toolbar = NSToolbar(identifier: "SmallYukiToolbar")
        toolbar.delegate = self; toolbar.displayMode = .iconOnly; toolbar.allowsUserCustomization = false
        window.toolbar = toolbar
        installLeadingChrome()
        dot = ChatDot(frame: NSRect(x: 0, y: 0, width: 56, height: 56))
        dot.restore = { [weak self] in self?.setMode(.compact) }
        let dotMenu = NSMenu()
        addItem(dotMenu, "Открыть мини-чат", #selector(showCompact)); addItem(dotMenu, "Открыть полное окно", #selector(showFull))
        dotMenu.addItem(.separator()); addItem(dotMenu, "Завершить Small Yuki", #selector(quit))
        dot.menu = dotMenu
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        statusItem.button?.image = NSImage(systemSymbolName: "bubble.left.and.bubble.right", accessibilityDescription: "Small Yuki")
        let menu = NSMenu()
        addItem(menu, "Открыть Small Yuki", #selector(showFull)); addItem(menu, "Мини-чат", #selector(showCompact)); addItem(menu, "Свернуть в точку", #selector(showDot))
        menu.addItem(.separator()); addItem(menu, "Завершить", #selector(quit), key: "q")
        statusItem.menu = menu
        let stored = geometry.defaults.string(forKey: "windowMode") ?? "full"
        setMode(WindowMode(rawValue: stored) ?? .full, savePrevious: false)
        showLoading("Запускаю локальный сервис…")
        runtime.ready = { [weak self] url in self?.origin = url; self?.web.load(URLRequest(url: url)) }
        runtime.failed = { [weak self] message in self?.showLoading(message) }
        do { try runtime.start(resources: Bundle.main.resourceURL!) }
        catch { showLoading(error.localizedDescription) }
        installSignals()
        NotificationCenter.default.addObserver(self, selector: #selector(screenChanged), name: NSApplication.didChangeScreenParametersNotification, object: nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    /// Displays local startup errors without blocking Quit behind a modal dialog.
    private func showLoading(_ text: String) {
        if origin != nil && webReady {
            web.evaluateJavaScript("window.SmallYukiNative?.runtimeStopped()")
            return
        }
        let escaped = text.replacingOccurrences(of: "&", with: "&amp;").replacingOccurrences(of: "<", with: "&lt;")
        web.loadHTMLString("<meta charset='utf-8'><style>body{font:15px -apple-system;color:#334155;padding:32px;line-height:1.6}</style><h2>Small Yuki</h2><p>\(escaped)</p><p>Режимы окна доступны в меню «Вид». ⌘Q — завершить.</p>", baseURL: nil)
    }

    /// Reuses one WebView across all modes, preserving project, transcript and unsent drafts.
    func setMode(_ next: WindowMode, savePrevious: Bool = true) {
        guard window != nil else { return }
        if window.styleMask.contains(.fullScreen) {
            pendingMode = next
            window.toggleFullScreen(nil)
            return
        }
        changingMode = true
        if savePrevious { geometry.save(window.frame, for: mode) }
        mode = next
        if next == .dot {
            window.toolbar = nil; window.styleMask = [.borderless]
            window.isOpaque = false; window.backgroundColor = .clear; window.hasShadow = true
            window.contentView = dot
        } else {
            window.styleMask = [.titled, .closable, .miniaturizable, .resizable]
            window.isOpaque = true; window.backgroundColor = .windowBackgroundColor
            window.contentView = container; window.toolbar = toolbar; window.toolbarStyle = .unifiedCompact
        }
        window.level = next == .full ? .normal : .floating
        window.hidesOnDeactivate = false
        window.collectionBehavior = next == .full ? [.fullScreenPrimary] : [.canJoinAllSpaces, .fullScreenAuxiliary]
        window.minSize = next == .dot ? NSSize(width: 56, height: 56) : (next == .full ? NSSize(width: 800, height: 600) : NSSize(width: 340, height: 380))
        window.setFrame(geometry.frame(for: next, screens: NSScreen.screens.map { $0.visibleFrame }), display: true)
        geometry.defaults.set(next.rawValue, forKey: "windowMode")
        changingMode = false
        navigationView.isHidden = next != .full
        leadingChrome.setFrameSize(leadingChrome.fittingSize)
        updatePresentation()
        if next == .dot { window.makeKeyAndOrderFront(nil); window.makeFirstResponder(dot) }
        else { window.makeKeyAndOrderFront(nil); window.makeFirstResponder(web) }
    }

    /// Only fixed commands are evaluated; page-provided code and selectors are never executed.
    private func updatePresentation() {
        guard webReady else { return }
        web.evaluateJavaScript("window.SmallYukiNative?.setMode('\(mode.rawValue)')")
        updateToolbarBoundary()
    }
    private func command(_ value: String) {
        let allowed = ["back", "forward", "sidebar", "chat", "projects", "settings"]
        guard webReady, allowed.contains(value) else { return }
        if mode != .full && value != "chat" { setMode(.full) }
        web.evaluateJavaScript("window.SmallYukiNative?.command('\(value)')")
    }
    @objc func showFull() { setMode(.full); NSApp.activate(ignoringOtherApps: true) }
    @objc func showCompact() { setMode(.compact); NSApp.activate(ignoringOtherApps: true) }
    @objc func showDot() { setMode(.dot) }
    @objc private func goBack() { command("back") }
    @objc private func goForward() { command("forward") }
    @objc private func toggleSidebar() { command("sidebar") }
    @objc private func openProjects() { command("projects") }
    @objc private func openSettings() { command("settings") }
    @objc private func openChat() { command("chat") }
    @objc private func quit() { NSApp.terminate(nil) }
    @objc private func openBrowser() { if let origin { NSWorkspace.shared.open(origin) } }
    @objc private func showAbout() { NSApp.orderFrontStandardAboutPanel(nil) }
    @objc private func screenChanged() {
        let frame = WindowGeometry.clamp(window.frame, screens: NSScreen.screens.map { $0.visibleFrame }, fallback: NSScreen.main?.visibleFrame ?? window.frame, mode: mode)
        window.setFrame(frame, display: true)
    }
    func windowDidMove(_ notification: Notification) { if !changingMode { geometry.save(window.frame, for: mode) } }
    func windowDidResize(_ notification: Notification) { if !changingMode { geometry.save(window.frame, for: mode); updateToolbarBoundary() } }
    func windowDidExitFullScreen(_ notification: Notification) {
        if let next = pendingMode { pendingMode = nil; setMode(next) }
    }
    func windowShouldClose(_ sender: NSWindow) -> Bool { NSApp.terminate(nil); return false }
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool { if mode == .dot { showCompact() } else { window.makeKeyAndOrderFront(nil); window.makeFirstResponder(web) }; return true }

    /// Accepts the notification only from our owned document and reads bounded state itself.
    func userContentController(_ userContentController: WKUserContentController, didReceive message: WKScriptMessage) {
        guard message.name == "yukiState", message.body is NSNull, message.frameInfo.isMainFrame,
              Self.isOwned(message.frameInfo.request.url, origin: origin) else { return }
        refreshPresentationState()
    }

    /// Document completion also reads state, so an early notification lost during navigation cannot strand the fallback UI.
    func webView(_ webView: WKWebView, didFinish navigation: WKNavigation!) {
        guard Self.isOwned(webView.url, origin: origin) else { return }
        refreshPresentationState()
    }

    /// Coalesces fixed own-document reads; the callback rechecks origin before accepting asynchronous state.
    private func refreshPresentationState() {
        guard !bridgePending, Self.isOwned(web.url, origin: origin) else { return }
        bridgePending = true
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.web.evaluateJavaScript("window.SmallYukiNative?.state()") { [weak self] result, _ in
                guard let self else { return }; self.bridgePending = false
                guard Self.isOwned(self.web.url, origin: self.origin),
                      let state = result as? [String: Any], state.count <= 8, state["version"] as? Int == 1,
                      let back = state["back"] as? Bool, let forward = state["forward"] as? Bool,
                      let collapsed = state["sidebarCollapsed"] as? Bool, let width = state["sidebarWidth"] as? Double,
                      width.isFinite, width >= 48, width <= 400 else { return }
                self.backButton.isEnabled = back; self.forwardButton.isEnabled = forward
                self.sidebarCollapsed = collapsed; self.sidebarWidth = width
                self.webReady = true; self.updatePresentation()
            }
        }
    }

    /// Main-frame navigation stays on the app entrypoint; explicit external links use the browser.
    static func isOwned(_ url: URL?, origin: URL?) -> Bool {
        guard let url, let origin else { return false }
        return url.scheme == "http" && url.host == "127.0.0.1" && url.port == origin.port && url.user == nil && url.password == nil && (url.path == "/" || url.path == "/index.html")
    }
    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction, decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        let url = navigationAction.request.url
        if origin == nil && url?.scheme == "about" { decisionHandler(.allow); return }
        if Self.isOwned(url, origin: origin) { decisionHandler(.allow); return }
        if navigationAction.targetFrame?.isMainFrame == false { decisionHandler(.cancel); return }
        if navigationAction.navigationType == .linkActivated, let url, ["https", "http"].contains(url.scheme ?? "") { NSWorkspace.shared.open(url) }
        decisionHandler(.cancel)
    }

    /// Builds standard responder-chain editing menus, app commands and native window controls.
    private func installMenus() {
        let main = NSMenu(); NSApp.mainMenu = main
        func submenu(_ title: String) -> NSMenu { let item = NSMenuItem(); let menu = NSMenu(title: title); item.submenu = menu; main.addItem(item); return menu }
        let app = submenu("Small Yuki")
        addItem(app, "О Small Yuki", #selector(showAbout)); app.addItem(.separator())
        addItem(app, "Настройки…", #selector(openSettings), key: ",")
        app.addItem(.separator())
        let services = NSMenu(); let serviceItem = NSMenuItem(title: "Службы", action: nil, keyEquivalent: ""); serviceItem.submenu = services; app.addItem(serviceItem); NSApp.servicesMenu = services
        addItem(app, "Скрыть Small Yuki", #selector(NSApplication.hide(_:)), key: "h", target: NSApp)
        addItem(app, "Показать все", #selector(NSApplication.unhideAllApplications(_:)), target: NSApp)
        app.addItem(.separator()); addItem(app, "Завершить Small Yuki", #selector(quit), key: "q")
        let file = submenu("Файл")
        addItem(file, "Чат", #selector(openChat), key: "1"); addItem(file, "Проекты", #selector(openProjects), key: "2")
        addItem(file, "Открыть в браузере", #selector(openBrowser)); file.addItem(.separator()); addItem(file, "Закрыть окно", #selector(quit), key: "w")
        let edit = submenu("Правка")
        for (title, selector, key) in [("Отменить", "undo:", "z"), ("Повторить", "redo:", "Z"), ("Вырезать", "cut:", "x"), ("Копировать", "copy:", "c"), ("Вставить", "paste:", "v"), ("Выбрать всё", "selectAll:", "a")] {
            addItem(edit, title, Selector(selector), key: key, target: nil)
        }
        let view = submenu("Вид")
        addItem(view, "Полное окно", #selector(showFull), key: "0")
        addItem(view, "Мини-чат поверх окон", #selector(showCompact), key: "m", modifiers: [.command, .shift])
        addItem(view, "Свернуть в точку", #selector(showDot), key: "d", modifiers: [.command, .shift])
        view.addItem(.separator()); addItem(view, "Боковая панель", #selector(toggleSidebar), key: "s", modifiers: [.command, .shift])
        addItem(view, "Назад", #selector(goBack), key: "["); addItem(view, "Вперёд", #selector(goForward), key: "]")
        let windows = submenu("Окно"); NSApp.windowsMenu = windows
        addItem(windows, "Свернуть", #selector(NSWindow.performMiniaturize(_:)), key: "m", target: nil)
        addItem(windows, "Масштаб", #selector(NSWindow.performZoom(_:)), target: nil)
        let help = submenu("Справка"); NSApp.helpMenu = help; addItem(help, "О Small Yuki", #selector(showAbout))
    }
    private func addItem(_ menu: NSMenu, _ title: String, _ action: Selector, key: String = "", modifiers: NSEvent.ModifierFlags = [.command], target: AnyObject? = nil) {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
        // nil is intentional for standard editing/window actions, which follow the responder chain.
        item.target = action.description.hasSuffix(":") && target == nil ? nil : (target ?? self)
        item.keyEquivalentModifierMask = modifiers; menu.addItem(item)
    }

    /// Menu availability and selected mode mirror the same state as the native toolbar.
    func validateMenuItem(_ menuItem: NSMenuItem) -> Bool {
        if menuItem.action == #selector(goBack) { return backButton?.isEnabled == true }
        if menuItem.action == #selector(goForward) { return forwardButton?.isEnabled == true }
        let modes: [Selector: WindowMode] = [#selector(showFull): .full, #selector(showCompact): .compact, #selector(showDot): .dot]
        if let value = menuItem.action.flatMap({ modes[$0] }) { menuItem.state = mode == value ? .on : .off }
        return true
    }

    /// Uses public view geometry to align the toolbar separator with the actual web sidebar.
    private func updateToolbarBoundary() {
        guard let view = navigationView, let navigationWidth, window != nil else { return }
        view.layoutSubtreeIfNeeded()
        let leading = view.convert(view.bounds, to: nil).minX
        navigationSeparator?.isHidden = sidebarCollapsed
        navigationWidth.constant = mode == .full && !sidebarCollapsed ? max(110, sidebarWidth - leading) : 110
        leadingChrome.setFrameSize(leadingChrome.fittingSize)
    }
    /// A public titlebar accessory keeps identity and navigation flat, outside macOS automatic glass groups.
    private func installLeadingChrome() {
        backButton = button("chevron.left", "Назад", #selector(goBack)); backButton.isEnabled = false
        forwardButton = button("chevron.right", "Вперёд", #selector(goForward)); forwardButton.isEnabled = false
        let sidebar = button("sidebar.left", "Боковая панель", #selector(toggleSidebar))
        let spacer = NSView(); spacer.setContentHuggingPriority(.defaultLow, for: .horizontal)
        let separator = NSBox(); separator.boxType = .separator; navigationSeparator = separator
        navigationView = NSStackView(views: [backButton, forwardButton, sidebar, spacer, separator])
        navigationView.spacing = 4; navigationView.orientation = .horizontal
        separator.widthAnchor.constraint(equalToConstant: 1).isActive = true
        separator.heightAnchor.constraint(equalToConstant: 20).isActive = true
        navigationWidth = navigationView.widthAnchor.constraint(equalToConstant: 155); navigationWidth.isActive = true
        let image = NSImageView(image: NSImage(named: NSImage.applicationIconName) ?? NSImage())
        image.imageScaling = .scaleProportionallyUpOrDown
        image.widthAnchor.constraint(equalToConstant: 20).isActive = true; image.heightAnchor.constraint(equalToConstant: 20).isActive = true
        let label = NSTextField(labelWithString: "Small Yuki"); label.font = .systemFont(ofSize: 13, weight: .medium)
        let brand = NSStackView(views: [image, label]); brand.spacing = 6
        leadingChrome = NSStackView(views: [navigationView, brand]); leadingChrome.spacing = 12
        leadingChrome.heightAnchor.constraint(equalToConstant: 28).isActive = true
        leadingChrome.setFrameSize(leadingChrome.fittingSize)
        let accessory = NSTitlebarAccessoryViewController(); accessory.layoutAttribute = .left; accessory.view = leadingChrome
        window.addTitlebarAccessoryViewController(accessory)
    }
    func toolbarAllowedItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] { toolbarDefaultItemIdentifiers(toolbar) }
    func toolbarDefaultItemIdentifiers(_ toolbar: NSToolbar) -> [NSToolbarItem.Identifier] { [.flexibleSpace, .init("compact"), .space, .init("dot"), .space, .init("full")] }
    func toolbar(_ toolbar: NSToolbar, itemForItemIdentifier identifier: NSToolbarItem.Identifier, willBeInsertedIntoToolbar flag: Bool) -> NSToolbarItem? {
        let values: [String: (String, String, Selector)] = ["compact": ("pip", "Мини-чат поверх окон · ⇧⌘M", #selector(showCompact)), "dot": ("smallcircle.filled.circle", "Свернуть в точку · ⇧⌘D", #selector(showDot)), "full": ("arrow.up.left.and.arrow.down.right", "Полное окно · ⌘0", #selector(showFull))]
        guard let (symbol, label, action) = values[identifier.rawValue] else { return nil }
        let item = NSToolbarItem(itemIdentifier: identifier)
        item.view = button(symbol, label, action); item.label = label; item.isBordered = false
        // Custom-view overflow retains the same real command and accessible label.
        let overflow = NSMenuItem(title: label, action: action, keyEquivalent: ""); overflow.target = self; item.menuFormRepresentation = overflow
        return item
    }
    private func button(_ symbol: String, _ label: String, _ action: Selector) -> NSButton {
        let button = NSButton(image: NSImage(systemSymbolName: symbol, accessibilityDescription: label) ?? NSImage(), target: self, action: action)
        button.bezelStyle = .texturedRounded; button.isBordered = false; button.toolTip = label; button.setAccessibilityLabel(label)
        return button
    }

    /// Returns immediately, drains off-thread and replies even when AppKit is in a modal run loop.
    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        if terminating { return .terminateLater }
        terminating = true
        DispatchQueue.global().asyncAfter(deadline: .now() + 7) { _exit(0) }
        DispatchQueue.global().async { [self] in
            runtime.stop()
            RunLoop.main.perform(inModes: [.common, .modalPanel]) { sender.reply(toApplicationShouldTerminate: true) }
        }
        return .terminateLater
    }
    private func installSignals() {
        for number in [SIGTERM, SIGINT] {
            signal(number, SIG_IGN)
            let source = DispatchSource.makeSignalSource(signal: number, queue: .global())
            source.setEventHandler { [weak self] in
                // The watchdog and owned child drain do not depend on an unblocked UI queue.
                DispatchQueue.global().asyncAfter(deadline: .now() + 7) { _exit(0) }
                self?.runtime.stop()
                RunLoop.main.perform(inModes: [.common, .modalPanel]) { NSApp.terminate(nil) }
            }
            source.resume(); signals.append(source)
        }
    }
}
