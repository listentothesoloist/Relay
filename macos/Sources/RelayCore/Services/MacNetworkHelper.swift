import Foundation

public enum MacNetworkHelper {
    public static func shellQuote(_ value: String) -> String {
        "'" + value.replacingOccurrences(of: "'", with: "'\"'\"'") + "'"
    }

    public static func runShell(_ command: String) throws -> String {
        let outPipe = Pipe()
        let errPipe = Pipe()
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/bin/sh")
        proc.arguments = ["-c", command]
        proc.standardOutput = outPipe
        proc.standardError = errPipe
        try proc.run()
        let outData = outPipe.fileHandleForReading.readDataToEndOfFile()
        let errData = errPipe.fileHandleForReading.readDataToEndOfFile()
        proc.waitUntilExit()

        let outText = String(data: outData, encoding: .utf8) ?? ""
        if proc.terminationStatus != 0 {
            let errText = String(data: errData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            throw RelayError(errText.isEmpty ? "Команда завершилась с кодом \(proc.terminationStatus)." : errText)
        }
        return outText
    }

    /// Runs a shell script with macOS native Touch ID / administrator password prompt.
    @discardableResult
    public static func runPrivilegedShell(_ script: String) throws -> String {
        let tempScript = FileManager.default.temporaryDirectory
            .appendingPathComponent("relay-priv-\(UUID().uuidString).sh")
        try ("#!/bin/sh\nset -e\n" + script + "\n").write(to: tempScript, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: tempScript.path)
        defer { try? FileManager.default.removeItem(at: tempScript) }

        let appleScript = "do shell script \"/bin/sh \" & quoted form of \"\(escapeAppleScriptString(tempScript.path))\" with administrator privileges"
        let outPipe = Pipe()
        let errPipe = Pipe()
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
        proc.arguments = ["-e", appleScript]
        proc.standardOutput = outPipe
        proc.standardError = errPipe
        try proc.run()
        let outData = outPipe.fileHandleForReading.readDataToEndOfFile()
        let errData = errPipe.fileHandleForReading.readDataToEndOfFile()
        proc.waitUntilExit()

        if proc.terminationStatus != 0 {
            let errText = String(data: errData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            if errText.contains("-128") || errText.lowercased().contains("user canceled") {
                throw RelayError("Запрос прав администратора отменён.")
            }
            throw RelayError(errText.isEmpty ? "Ошибка выполнения команды с правами администратора." : errText)
        }
        return String(data: outData, encoding: .utf8) ?? ""
    }

    public static func listNetworkServices() -> [String] {
        guard let output = try? runShell("/usr/sbin/networksetup -listallnetworkservices") else {
            return ["Wi-Fi", "Ethernet"]
        }
        return output
            .components(separatedBy: CharacterSet.newlines)
            .dropFirst()
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty && !$0.hasPrefix("*") }
    }

    public static func defaultGatewayAndInterface() -> (gateway: String, interface: String)? {
        guard let output = try? runShell("/sbin/route -n get default") else { return nil }
        var gateway: String?
        var iface: String?
        for line in output.components(separatedBy: CharacterSet.newlines) {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("gateway:") {
                gateway = trimmed.replacingOccurrences(of: "gateway:", with: "").trimmingCharacters(in: .whitespaces)
            } else if trimmed.hasPrefix("interface:") {
                iface = trimmed.replacingOccurrences(of: "interface:", with: "").trimmingCharacters(in: .whitespaces)
            }
        }
        if let g = gateway, let i = iface, !g.isEmpty, !i.isEmpty {
            return (g, i)
        }
        return nil
    }

    public static func primaryNetworkServiceName() -> String {
        let services = listNetworkServices()
        if let defaultIf = defaultGatewayAndInterface()?.interface,
           let mapOutput = try? runShell("/usr/sbin/networksetup -listnetworkserviceorder") {
            let blocks = mapOutput.components(separatedBy: "\n\n")
            for block in blocks where block.contains("Device: \(defaultIf)") {
                for line in block.components(separatedBy: CharacterSet.newlines) {
                    let trimmed = line.trimmingCharacters(in: .whitespaces)
                    if trimmed.hasPrefix("("), let close = trimmed.firstIndex(of: ")") {
                        let name = trimmed[trimmed.index(after: close)...].trimmingCharacters(in: .whitespaces)
                        if services.contains(name) {
                            return name
                        }
                    }
                }
            }
        }
        return services.first(where: { $0.lowercased().contains("wi-fi") })
            ?? services.first
            ?? "Wi-Fi"
    }

    public static func setSocksProxy(enabled: Bool, host: String = "127.0.0.1", port: Int = 1080, services: [String]? = nil) {
        let targets = services ?? listNetworkServices()
        for service in targets {
            let qService = shellQuote(service)
            if enabled {
                _ = try? runShell("/usr/sbin/networksetup -setsocksfirewallproxy \(qService) \(shellQuote(host)) \(port)")
                _ = try? runShell("/usr/sbin/networksetup -setsocksfirewallproxystate \(qService) on")
            } else {
                _ = try? runShell("/usr/sbin/networksetup -setsocksfirewallproxystate \(qService) off")
            }
        }
    }

    public static func flushDnsCache() {
        _ = try? runShell("/usr/bin/dscacheutil -flushcache")
    }

    public static func resolveIPv4(host: String) -> String? {
        if isIPv4Literal(host) { return host }
        var hints = addrinfo()
        hints.ai_family = AF_INET
        hints.ai_socktype = SOCK_DGRAM
        var res: UnsafeMutablePointer<addrinfo>?
        let status = getaddrinfo(host, nil, &hints, &res)
        guard status == 0, let first = res else { return nil }
        defer { freeaddrinfo(res) }

        var buffer = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
        return first.pointee.ai_addr.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { sin in
            var addr = sin.pointee.sin_addr
            guard inet_ntop(AF_INET, &addr, &buffer, socklen_t(INET_ADDRSTRLEN)) != nil else {
                return nil
            }
            return String(cString: buffer)
        }
    }

    public static func isProcessAlive(pid: Int32) -> Bool {
        guard pid > 0 else { return false }
        return kill(pid, 0) == 0 || errno == EPERM
    }

    private static func isIPv4Literal(_ value: String) -> Bool {
        var addr = in_addr()
        return value.withCString { inet_pton(AF_INET, $0, &addr) == 1 }
    }

    private static func escapeAppleScriptString(_ s: String) -> String {
        s.replacingOccurrences(of: "\\", with: "\\\\")
            .replacingOccurrences(of: "\"", with: "\\\"")
    }
}
