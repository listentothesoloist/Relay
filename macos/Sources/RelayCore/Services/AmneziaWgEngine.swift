import Foundation

public final class AmneziaWgEngine {
    private struct SavedState: Codable {
        var pid: Int32
        var interfaceName: String
        var endpointIp: String?
        var originalGateway: String?
        var networkService: String
        var originalDns: [String]
    }

    private let stateURL: URL
    private let uapiURL: URL
    private let logURL: URL
    private let ifaceName = "utun42"

    public init() {
        let dir = SettingsStore.runtimeDirectory
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        self.stateURL = dir.appendingPathComponent("awg-state.json")
        self.uapiURL = dir.appendingPathComponent("awg-uapi.conf")
        self.logURL = dir.appendingPathComponent("awg.log")
    }

    public var isRunning: Bool {
        if let state = readState(), MacNetworkHelper.isProcessAlive(pid: state.pid) {
            return true
        }
        return false
    }

    public func start(binaryPath: String, profile: VpnProfile, onLog: (String) -> Void) async throws {
        guard !binaryPath.isEmpty, FileManager.default.isExecutableFile(atPath: binaryPath) else {
            throw RelayError("Не найден amneziawg-go / wireguard-go. Установите через Homebrew (brew install amneziawg-tools) или укажите путь на вкладке «Конфиги».")
        }

        await stop()

        let parsed = try WireGuardConfigParser.parse(profile.configContent)
        guard let endpointIp = MacNetworkHelper.resolveIPv4(host: parsed.endpointHost) else {
            throw RelayError("Не удалось разрешить адрес сервера \(parsed.endpointHost).")
        }

        let uapi = try WireGuardConfigParser.buildUapiConfig(parsed, resolvedEndpointIp: endpointIp)
        try uapi.write(to: uapiURL, atomically: true, encoding: .utf8)

        let gwInfo = MacNetworkHelper.defaultGatewayAndInterface()
        let serviceName = MacNetworkHelper.primaryNetworkServiceName()
        let originalDns = readCurrentDnsServers(service: serviceName)

        let tunnelIp = parsed.addresses
            .first(where: { !$0.contains(":") })?
            .components(separatedBy: "/").first?
            .trimmingCharacters(in: .whitespaces) ?? "10.8.1.2"
        let mtu = parsed.mtu ?? 1380

        let qBin = MacNetworkHelper.shellQuote(binaryPath)
        let qIface = MacNetworkHelper.shellQuote(ifaceName)
        let qLog = MacNetworkHelper.shellQuote(logURL.path)
        let qUapi = MacNetworkHelper.shellQuote(uapiURL.path)
        let qService = MacNetworkHelper.shellQuote(serviceName)
        let pidFile = SettingsStore.runtimeDirectory.appendingPathComponent("awg.pid").path
        let qPid = MacNetworkHelper.shellQuote(pidFile)

        let dnsArgs = (parsed.dnsServers.isEmpty ? ["1.1.1.1", "1.0.0.1"] : parsed.dnsServers.filter { !$0.contains(":") })
            .map { MacNetworkHelper.shellQuote($0) }
            .joined(separator: " ")

        let hostRouteCmd: String
        if let gw = gwInfo?.gateway {
            hostRouteCmd = "/sbin/route -n add -host \(MacNetworkHelper.shellQuote(endpointIp)) \(MacNetworkHelper.shellQuote(gw)) >/dev/null 2>&1 || /sbin/route -n change -host \(MacNetworkHelper.shellQuote(endpointIp)) \(MacNetworkHelper.shellQuote(gw)) >/dev/null 2>&1 || true"
        } else {
            hostRouteCmd = "true"
        }

        let script = """
        rm -f \(qPid) \(qLog)
        WG_I_PREFER_BUGGY_USERSPACE_TO_POLISHED_KMOD=1 nohup \(qBin) -f \(qIface) > \(qLog) 2>&1 < /dev/null &
        PID=$!
        echo $PID > \(qPid)

        SOCK=""
        for i in $(seq 1 25); do
          if [ -S "/var/run/amneziawg/\(ifaceName).sock" ]; then SOCK="/var/run/amneziawg/\(ifaceName).sock"; break; fi
          if [ -S "/var/run/wireguard/\(ifaceName).sock" ]; then SOCK="/var/run/wireguard/\(ifaceName).sock"; break; fi
          sleep 0.2
        done
        if [ -z "$SOCK" ]; then
          kill -TERM $PID 2>/dev/null || true
          echo "UAPI socket not created" >&2
          exit 1
        fi

        /usr/bin/python3 -c '
        import socket, sys
        s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        s.connect(sys.argv[1])
        data = open(sys.argv[2], "rb").read()
        s.sendall(data)
        resp = s.recv(4096).decode("utf-8", errors="ignore")
        s.close()
        if "errno=0" not in resp:
            sys.stderr.write(resp)
            sys.exit(1)
        ' "$SOCK" \(qUapi)

        /sbin/ifconfig \(qIface) inet \(MacNetworkHelper.shellQuote(tunnelIp)) \(MacNetworkHelper.shellQuote(tunnelIp)) mtu \(mtu) up
        \(hostRouteCmd)
        /sbin/route -n add -net 0.0.0.0/1 -interface \(qIface) >/dev/null 2>&1 || /sbin/route -n change -net 0.0.0.0/1 -interface \(qIface) >/dev/null 2>&1 || true
        /sbin/route -n add -net 128.0.0.0/1 -interface \(qIface) >/dev/null 2>&1 || /sbin/route -n change -net 128.0.0.0/1 -interface \(qIface) >/dev/null 2>&1 || true
        /usr/sbin/networksetup -setdnsservers \(qService) \(dnsArgs)
        """

        onLog("Запуск \(profile.protocolType.displayName) (\(ifaceName))...")
        try MacNetworkHelper.runPrivilegedShell(script)

        let pidRaw = (try? String(contentsOfFile: pidFile, encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "0"
        let pid = Int32(pidRaw) ?? 0
        let saved = SavedState(
            pid: pid,
            interfaceName: ifaceName,
            endpointIp: endpointIp,
            originalGateway: gwInfo?.gateway,
            networkService: serviceName,
            originalDns: originalDns
        )
        writeState(saved)
    }

    public func stop() async {
        guard let state = readState() else {
            return
        }

        let qIface = MacNetworkHelper.shellQuote(state.interfaceName)
        let qService = MacNetworkHelper.shellQuote(state.networkService)
        let restoreDns = state.originalDns.isEmpty
            ? "Empty"
            : state.originalDns.map { MacNetworkHelper.shellQuote($0) }.joined(separator: " ")

        let delEndpointRoute = state.endpointIp.map {
            "/sbin/route -n delete -host \(MacNetworkHelper.shellQuote($0)) >/dev/null 2>&1 || true"
        } ?? "true"

        let script = """
        /sbin/route -n delete -net 0.0.0.0/1 -interface \(qIface) >/dev/null 2>&1 || true
        /sbin/route -n delete -net 128.0.0.0/1 -interface \(qIface) >/dev/null 2>&1 || true
        \(delEndpointRoute)
        /usr/sbin/networksetup -setdnsservers \(qService) \(restoreDns) >/dev/null 2>&1 || true
        if [ \(state.pid) -gt 0 ]; then
          kill -TERM \(state.pid) 2>/dev/null || true
          sleep 0.3
          kill -KILL \(state.pid) 2>/dev/null || true
        fi
        rm -f "/var/run/amneziawg/\(state.interfaceName).sock" "/var/run/wireguard/\(state.interfaceName).sock"
        """

        _ = try? MacNetworkHelper.runPrivilegedShell(script)
        try? FileManager.default.removeItem(at: stateURL)
        try? FileManager.default.removeItem(at: uapiURL)
    }

    public func queryStats() -> TunnelStats {
        guard let state = readState(), MacNetworkHelper.isProcessAlive(pid: state.pid) else {
            return TunnelStats(isUp: false)
        }
        return TunnelStats(isUp: true, endpoint: state.endpointIp)
    }

    private func readCurrentDnsServers(service: String) -> [String] {
        guard let out = try? MacNetworkHelper.runShell("/usr/sbin/networksetup -getdnsservers \(MacNetworkHelper.shellQuote(service))") else {
            return []
        }
        let lines = out.components(separatedBy: CharacterSet.newlines)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        if lines.first?.lowercased().contains("there aren't any dns") == true {
            return []
        }
        return lines
    }

    private func readState() -> SavedState? {
        guard let data = try? Data(contentsOf: stateURL) else { return nil }
        return try? JSONDecoder().decode(SavedState.self, from: data)
    }

    private func writeState(_ state: SavedState) {
        if let data = try? JSONEncoder().encode(state) {
            try? data.write(to: stateURL, options: .atomic)
        }
    }
}
