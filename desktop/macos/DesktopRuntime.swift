import Foundation
import Darwin

/// Owns one bundled Control host. Never adopts or stops a process found by port/name.
final class DesktopRuntime {
    private var process: Process?
    private var lockFile: Int32 = -1
    private let outputQueue = DispatchQueue(label: "local.small-yuki.output")
    private var pending = Data()
    private var announced = false
    private var portFile: URL?
    private var log: FileHandle?
    private let stateLock = NSLock()
    private var stopping = false
    private let stopGroup = DispatchGroup()
    var ready: ((URL) -> Void)?
    var failed: ((String) -> Void)?

    /// Applies desktop defaults without replacing operator model, MCP or capability settings.
    static func environment(resources: URL) -> [String: String] {
        var env = ProcessInfo.processInfo.environment
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        let data = env["SMALL_YUKI_HOME"] ?? home + "/Library/Application Support/small-yuki"
        let defaults = [
            "SMALL_YUKI_HOME": data, "SMALL_YUKI_DATA_PATH": data + "/lancedb",
            "SMALL_YUKI_MCP_CONFIG_PATH": data + "/mcp-servers.json",
            "SMALL_YUKI_MINI_READ_CAPABILITIES_PATH": data + "/mini-read-capabilities.json",
            "SMALL_YUKI_WORKSPACE_ROOT": home + "/Documents",
            "SMALL_YUKI_CONTEXT_SIZE": "8192", "SMALL_YUKI_PARALLEL_REQUESTS": "1",
            "SMALL_YUKI_MAX_RESPONSE_TOKENS": "2048", "SMALL_YUKI_MAX_RESPONSE_CONTINUATIONS": "32",
            "SMALL_YUKI_LLAMA_BASE_URL": "http://127.0.0.1:8081/v1/",
            "SMALL_YUKI_AUTO_DOWNLOAD_MODEL": "1"
        ]
        for (key, value) in defaults where env[key] == nil { env[key] = value }
        if env["SMALL_YUKI_MODEL_PATH"] != nil { env["SMALL_YUKI_MODEL_PATH_EXPLICIT"] = "1" }
        if env["SMALL_YUKI_LLAMA_SERVER_BIN"] == nil {
            let bundled = resources.appendingPathComponent("bin/llama-server").path
            let persistent = data + "/runtime/llama-server"
            if FileManager.default.isExecutableFile(atPath: persistent) { env["SMALL_YUKI_LLAMA_SERVER_BIN"] = persistent }
            else if FileManager.default.isExecutableFile(atPath: bundled) { env["SMALL_YUKI_LLAMA_SERVER_BIN"] = bundled }
        }
        // First launch asks the OS for a loopback port; start() may reuse the saved bind preference.
        if env["SMALL_YUKI_CONTROL_PORT"] == nil { env["SMALL_YUKI_CONTROL_PORT"] = "0" }
        env["Logging__Console__FormatterOptions__ColorBehavior"] = "Disabled"
        env["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information"
        return env
    }

    /// Acquires a per-data-root lock, starts the host and discovers its exact owned origin from stdout.
    func start(resources: URL) throws {
        var env = Self.environment(resources: resources)
        let root = URL(fileURLWithPath: env["SMALL_YUKI_HOME"]!, isDirectory: true)
        for directory in ["", "logs", "models", "runtime"] {
            try FileManager.default.createDirectory(at: root.appendingPathComponent(directory), withIntermediateDirectories: true)
        }
        lockFile = open(root.appendingPathComponent("desktop.lock").path, O_CREAT | O_RDWR, S_IRUSR | S_IWUSR)
        guard lockFile >= 0, flock(lockFile, LOCK_EX | LOCK_NB) == 0 else {
            throw NSError(domain: "SmallYuki", code: 1, userInfo: [NSLocalizedDescriptionKey: "Другой Small Yuki уже использует эту папку данных."])
        }
        // A stable origin preserves WebKit project/sidebar preferences between launches.
        // This is only a preferred bind port; an existing listener is never adopted or stopped.
        portFile = root.appendingPathComponent("desktop-control.port")
        if ProcessInfo.processInfo.environment["SMALL_YUKI_CONTROL_PORT"] == nil,
           let text = try? String(contentsOf: portFile!, encoding: .utf8),
           let port = UInt16(text), port > 0, text == String(port) {
            env["SMALL_YUKI_CONTROL_PORT"] = text
        }
        let logURL = root.appendingPathComponent("logs/desktop-control.log")
        if let size = try? logURL.resourceValues(forKeys: [.fileSizeKey]).fileSize, size > 4_000_000 {
            let previous = root.appendingPathComponent("logs/desktop-control.previous.log")
            try? FileManager.default.removeItem(at: previous)
            try? FileManager.default.moveItem(at: logURL, to: previous)
        }
        if !FileManager.default.fileExists(atPath: logURL.path) { FileManager.default.createFile(atPath: logURL.path, contents: nil) }
        log = try FileHandle(forWritingTo: logURL)
        try log?.seekToEnd()
        let host = Process()
        let executable = resources.appendingPathComponent("control/SmallYuki.Control")
        if FileManager.default.isExecutableFile(atPath: executable.path) {
            host.executableURL = executable
        } else {
            host.executableURL = URL(fileURLWithPath: env["DOTNET_BIN"] ?? "/usr/local/share/dotnet/dotnet")
            host.arguments = [resources.appendingPathComponent("control/SmallYuki.Control.dll").path]
        }
        host.environment = env
        host.currentDirectoryURL = resources.appendingPathComponent("control")
        let pipe = Pipe()
        host.standardOutput = pipe; host.standardError = pipe
        pipe.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let data = handle.availableData
            if data.isEmpty { handle.readabilityHandler = nil; return }
            self?.outputQueue.async { [weak self] in self?.consume(data) }
        }
        host.terminationHandler = { [weak self] _ in
            guard let self else { return }
            self.stateLock.lock(); let wasStopping = self.stopping; self.stateLock.unlock()
            if !wasStopping { DispatchQueue.main.async { self.failed?("Локальный сервис завершился. Перезапустите Small Yuki. Журнал: \(logURL.path)") } }
        }
        process = host
        try host.run()
        DispatchQueue.main.asyncAfter(deadline: .now() + 30) { [weak self] in
            guard let self, !self.announced else { return }
            self.failed?("Сервис запускается дольше обычного. Журнал: \(logURL.path)")
        }
    }

    /// Keeps line parsing bounded even if the child writes a very long diagnostic line.
    private func consume(_ data: Data) {
        try? log?.write(contentsOf: data)
        pending.append(data)
        while let newline = pending.firstIndex(of: 10) {
            let line = String(decoding: pending[..<newline], as: UTF8.self)
            pending.removeSubrange(...newline)
            if let range = line.range(of: "Now listening on: http://127.0.0.1:") {
                let portText = line[range.upperBound...].trimmingCharacters(in: .whitespacesAndNewlines)
                if let port = UInt16(portText), port > 0, let url = URL(string: "http://127.0.0.1:\(port)/") {
                    DispatchQueue.main.async { [weak self] in
                        guard let self, !self.announced else { return }
                        if let file = self.portFile { try? String(port).write(to: file, atomically: true, encoding: .utf8) }
                        self.announced = true; self.ready?(url)
                    }
                }
            }
        }
        if pending.count > 16_384 { pending = Data(pending.suffix(16_384)) }
    }

    /// Drains off the UI thread for at most six seconds, then stops only the owned child.
    func stop() {
        stateLock.lock()
        if stopping {
            stateLock.unlock()
            _ = stopGroup.wait(timeout: .now() + 6.5)
            return
        }
        stopping = true
        stopGroup.enter()
        stateLock.unlock()
        defer { stopGroup.leave() }
        if let host = process, host.isRunning {
            host.terminate()
            let deadline = Date().addingTimeInterval(6)
            while host.isRunning && Date() < deadline { Thread.sleep(forTimeInterval: 0.025) }
            if host.isRunning {
                kill(host.processIdentifier, SIGKILL)
                let reapDeadline = Date().addingTimeInterval(0.3)
                while host.isRunning && Date() < reapDeadline { Thread.sleep(forTimeInterval: 0.01) }
            }
        }
        outputQueue.sync { try? log?.close(); log = nil }
        if lockFile >= 0 && process?.isRunning != true { flock(lockFile, LOCK_UN); close(lockFile); lockFile = -1 }
    }
}
