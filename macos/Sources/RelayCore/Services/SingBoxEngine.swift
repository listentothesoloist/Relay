import Foundation

public final class SingBoxEngine {
    public let clashApiPort: Int
    private let pidURL: URL
    private let configURL: URL
    private let logURL: URL
    private var activePid: Int32?

    public init(clashApiPort: Int = 19090, name: String = "singbox") {
        self.clashApiPort = clashApiPort
        let dir = SettingsStore.runtimeDirectory
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        self.pidURL = dir.appendingPathComponent("\(name).pid")
        self.configURL = dir.appendingPathComponent("\(name).json")
        self.logURL = dir.appendingPathComponent("\(name).log")
    }

    public var isRunning: Bool {
        if let pid = readPid(), MacNetworkHelper.isProcessAlive(pid: pid) {
            return true
        }
        return false
    }

    public func start(binaryPath: String, profile: VpnProfile, onLog: (String) -> Void) async throws {
        let json = try ProxyUriParser.buildSingBoxConfig(profile: profile, clashApiPort: clashApiPort)
        try await startWithConfigJson(binaryPath: binaryPath, configJson: json, onLog: onLog)
    }

    public func startWithConfigJson(binaryPath: String, configJson: String, onLog: (String) -> Void) async throws {
        guard !binaryPath.isEmpty, FileManager.default.isExecutableFile(atPath: binaryPath) else {
            throw RelayError("Не найден исполняемый файл sing-box. Скачайте его на вкладке «Конфиги».")
        }

        await stop()

        try configJson.write(to: configURL, atomically: true, encoding: .utf8)
        let qBin = MacNetworkHelper.shellQuote(binaryPath)
        let qCfg = MacNetworkHelper.shellQuote(configURL.path)
        let qLog = MacNetworkHelper.shellQuote(logURL.path)
        let qPid = MacNetworkHelper.shellQuote(pidURL.path)

        let script = """
        rm -f \(qPid) \(qLog)
        nohup \(qBin) run -c \(qCfg) > \(qLog) 2>&1 < /dev/null &
        echo $! > \(qPid)
        sleep 0.6
        if ! kill -0 $(cat \(qPid)) 2>/dev/null; then
          cat \(qLog) >&2 || true
          exit 1
        fi
        """

        onLog("Запуск sing-box...")
        try MacNetworkHelper.runPrivilegedShell(script)
        activePid = readPid()

        if !isRunning {
            let tail = (try? String(contentsOf: logURL, encoding: .utf8)) ?? ""
            throw RelayError("sing-box остановился сразу после запуска. \(tail.prefix(240))")
        }
    }

    public func stop() async {
        guard let pid = readPid() ?? activePid else {
            try? FileManager.default.removeItem(at: pidURL)
            return
        }
        activePid = nil
        if MacNetworkHelper.isProcessAlive(pid: pid) {
            let qPid = MacNetworkHelper.shellQuote(pidURL.path)
            _ = try? MacNetworkHelper.runPrivilegedShell("""
            kill -TERM \(pid) 2>/dev/null || true
            for i in 1 2 3 4 5 6 7 8 9 10; do
              kill -0 \(pid) 2>/dev/null || break
              sleep 0.2
            done
            kill -KILL \(pid) 2>/dev/null || true
            rm -f \(qPid)
            """)
        } else {
            try? FileManager.default.removeItem(at: pidURL)
        }
    }

    public func queryStats() async -> TunnelStats {
        guard isRunning,
              let url = URL(string: "http://127.0.0.1:\(clashApiPort)/connections") else {
            return TunnelStats(isUp: false)
        }

        let req = URLRequest(url: url, timeoutInterval: 1.5)
        do {
            let (data, resp) = try await URLSession.shared.data(for: req)
            guard let http = resp as? HTTPURLResponse, http.statusCode == 200,
                  let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                return TunnelStats(isUp: true)
            }
            let rx = (root["downloadTotal"] as? NSNumber)?.int64Value ?? 0
            let tx = (root["uploadTotal"] as? NSNumber)?.int64Value ?? 0
            return TunnelStats(isUp: true, rxBytes: rx, txBytes: tx)
        } catch {
            return TunnelStats(isUp: isRunning)
        }
    }

    private func readPid() -> Int32? {
        guard let raw = try? String(contentsOf: pidURL, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines),
              let pid = Int32(raw), pid > 0 else {
            return nil
        }
        return pid
    }
}
