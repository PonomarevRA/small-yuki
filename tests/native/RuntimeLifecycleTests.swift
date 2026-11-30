import Foundation
import Darwin

/// Isolated owned-child shutdown test: a SIGTERM-ignoring host must not block or stop another process.
@main struct RuntimeLifecycleTests {
    static func main() throws {
        if ProcessInfo.processInfo.environment["YUKI_NATIVE_HANG_FIXTURE"] == "1" {
            signal(SIGTERM, SIG_IGN)
            FileManager.default.createFile(atPath: ProcessInfo.processInfo.environment["YUKI_NATIVE_HANG_MARKER"]!, contents: Data())
            while true { pause() }
        }
        let root = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
        try FileManager.default.createDirectory(at: root.appendingPathComponent("resources/control"), withIntermediateDirectories: true)
        setenv("SMALL_YUKI_HOME", root.appendingPathComponent("data").path, 1)
        let executable = root.appendingPathComponent("resources/control/SmallYuki.Control")
        try? FileManager.default.removeItem(at: executable)
        try FileManager.default.copyItem(at: URL(fileURLWithPath: CommandLine.arguments[0]), to: executable)
        let marker = root.appendingPathComponent("host-ready")
        setenv("YUKI_NATIVE_HANG_FIXTURE", "1", 1)
        setenv("YUKI_NATIVE_HANG_MARKER", marker.path, 1)
        let independent = Process(); independent.executableURL = URL(fileURLWithPath: "/bin/sleep"); independent.arguments = ["60"]
        try independent.run()
        defer { if independent.isRunning { independent.terminate() }; independent.waitUntilExit() }
        let env = DesktopRuntime.environment(resources: root.appendingPathComponent("resources"))
        guard env["SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS"] == (ProcessInfo.processInfo.environment["SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS"] ?? "32"), env["SMALL_YUKI_CONTROL_PORT"] == "0" else { throw NSError(domain: "NativeTests", code: 4) }
        let runtime = DesktopRuntime(); try runtime.start(resources: root.appendingPathComponent("resources"))
        for _ in 0..<100 {
            if FileManager.default.fileExists(atPath: marker.path) { break }
            Thread.sleep(forTimeInterval: 0.05)
        }
        guard FileManager.default.fileExists(atPath: marker.path) else { throw NSError(domain: "NativeTests", code: 1) }
        let start = Date(); runtime.stop(); let seconds = Date().timeIntervalSince(start)
        let observation: [String: Any] = ["seconds": seconds, "independentRunning": independent.isRunning]
        try JSONSerialization.data(withJSONObject: observation).write(to: root.appendingPathComponent("observation.json"))
        guard seconds >= 5.9 && seconds < 6.7 && independent.isRunning else { throw NSError(domain: "NativeTests", code: 2, userInfo: [NSLocalizedDescriptionKey: "Owned drain exceeded its budget or affected independent process"]) }
        // Repeated disposal must return promptly and release the data lock for the next instance.
        let repeatStart = Date(); runtime.stop()
        guard Date().timeIntervalSince(repeatStart) < 0.1 else { throw NSError(domain: "NativeTests", code: 3) }
        let next = DesktopRuntime(); try next.start(resources: root.appendingPathComponent("resources")); next.stop()
        let result: [String: Any] = ["passed": true, "forcedDrainSeconds": seconds, "independentProcessSurvived": independent.isRunning, "lockReusable": true]
        try JSONSerialization.data(withJSONObject: result, options: [.prettyPrinted, .sortedKeys]).write(to: root.appendingPathComponent("lifecycle.json"))
    }
}
