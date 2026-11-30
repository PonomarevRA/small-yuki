import AppKit

let application = NSApplication.shared
application.setActivationPolicy(.regular)
let delegate = DesktopShell()
application.delegate = delegate
application.run()
