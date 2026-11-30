import AppKit

// Installation addresses only the exact selected app bundle, never a listener or a process-name match.
let target = URL(fileURLWithPath: CommandLine.arguments[1]).resolvingSymlinksInPath().standardizedFileURL
let matches = NSWorkspace.shared.runningApplications.filter { $0.bundleURL?.resolvingSymlinksInPath().standardizedFileURL == target }
for application in matches {
    guard application.terminate() else { fputs("Small Yuki refused graceful termination. Close it and retry.\n", stderr); exit(1) }
}
let deadline = Date().addingTimeInterval(8)
while matches.contains(where: { !$0.isTerminated }) && Date() < deadline { RunLoop.current.run(until: Date().addingTimeInterval(0.05)) }
if matches.contains(where: { !$0.isTerminated }) { fputs("Small Yuki did not finish shutdown; installation was not changed.\n", stderr); exit(1) }
