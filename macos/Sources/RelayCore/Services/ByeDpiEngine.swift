import Foundation

public final class ByeDpiEngine {
    public let socksPort: Int
    private var process: Process?
    private let tunSingBoxEngine = SingBoxEngine(clashApiPort: 19091, name: "byedpi-tun")
    private var activeRoutingMode: ByeDpiRoutingMode = .systemProxy
    private var modifiedServices: [String] = []

    public init(socksPort: Int = 1080) {
        self.socksPort = socksPort
    }

    public var isRunning: Bool {
        if let proc = process, proc.isRunning {
            return true
        }
        return false
    }

    public func start(
        binaryPath: String,
        arguments: String,
        routingMode: ByeDpiRoutingMode,
        singBoxPath: String,
        onLog: @escaping (String) -> Void
    ) async throws {
        guard !binaryPath.isEmpty, FileManager.default.isExecutableFile(atPath: binaryPath) else {
            throw RelayError("Не найден исполняемый файл ByeDPI (ciadpi). Скачайте его на вкладке «Конфиги».")
        }

        await stop()

        var args = ["--ip", "127.0.0.1", "--port", "\(socksPort)"]
        args.append(contentsOf: ByeDpiPresets.splitArguments(arguments))

        let errPipe = Pipe()
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: binaryPath)
        proc.arguments = args
        proc.standardOutput = FileHandle.nullDevice
        proc.standardError = errPipe
        proc.terminationHandler = { p in
            let data = errPipe.fileHandleForReading.readDataToEndOfFile()
            if let text = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines), !text.isEmpty {
                onLog("ciadpi (\(p.terminationStatus)): \(text)")
            }
        }

        onLog("Запуск ciadpi: \(args.joined(separator: " "))")
        try proc.run()
        process = proc
        activeRoutingMode = routingMode

        try? await Task.sleep(nanoseconds: 350_000_000)
        guard proc.isRunning else {
            process = nil
            throw RelayError("ciadpi завершился сразу после запуска. Проверьте аргументы стратегии.")
        }

        if routingMode == .tunViaSingBox {
            do {
                let tunConfig = try ProxyUriParser.buildByeDpiTunSingBoxConfig(socksPort: socksPort, clashApiPort: 19091)
                try await tunSingBoxEngine.startWithConfigJson(binaryPath: singBoxPath, configJson: tunConfig, onLog: onLog)
            } catch {
                await stop()
                throw error
            }
        } else {
            let services = MacNetworkHelper.listNetworkServices()
            modifiedServices = services
            MacNetworkHelper.setSocksProxy(enabled: true, host: "127.0.0.1", port: socksPort, services: services)
            onLog("Системный SOCKS5 прокси 127.0.0.1:\(socksPort) включён.")
        }
    }

    public func stop() async {
        if activeRoutingMode == .tunViaSingBox || tunSingBoxEngine.isRunning {
            await tunSingBoxEngine.stop()
        }
        if !modifiedServices.isEmpty {
            MacNetworkHelper.setSocksProxy(enabled: false, services: modifiedServices)
            modifiedServices = []
        } else if activeRoutingMode == .systemProxy {
            MacNetworkHelper.setSocksProxy(enabled: false)
        }

        if let proc = process {
            if proc.isRunning {
                proc.terminate()
                for _ in 0..<10 {
                    if !proc.isRunning { break }
                    try? await Task.sleep(nanoseconds: 100_000_000)
                }
                if proc.isRunning {
                    kill(proc.processIdentifier, SIGKILL)
                }
            }
            process = nil
        }
    }

    public func queryStats() async -> TunnelStats {
        if activeRoutingMode == .tunViaSingBox {
            return await tunSingBoxEngine.queryStats()
        }
        return TunnelStats(isUp: isRunning)
    }
}
