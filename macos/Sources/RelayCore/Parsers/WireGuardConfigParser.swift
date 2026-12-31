import Foundation

public struct ParsedWireGuardConfig: Equatable {
    public var privateKey: String = ""
    public var addresses: [String] = []
    public var dnsServers: [String] = []
    public var mtu: Int?
    public var awgParams: [String: String] = [:]

    public var publicKey: String = ""
    public var presharedKey: String?
    public var endpointHost: String = ""
    public var endpointPort: Int = 51820
    public var allowedIPs: [String] = ["0.0.0.0/0"]
    public var persistentKeepalive: Int?

    public var endpointDisplay: String {
        guard !endpointHost.isEmpty else { return "" }
        let host = endpointHost.contains(":") && !endpointHost.hasPrefix("[")
            ? "[\(endpointHost)]"
            : endpointHost
        return "\(host):\(endpointPort)"
    }

    public init() {}
}

public enum WireGuardConfigParser {
    private static let uapiAwgKeys: Set<String> = [
        "jc", "jmin", "jmax", "s1", "s2", "s3", "s4",
        "h1", "h2", "h3", "h4",
        "i1", "i2", "i3", "i4", "i5",
        "header_protection_key", "random_trailers", "disable_cookies"
    ]

    public static func parse(_ rawConfig: String) throws -> ParsedWireGuardConfig {
        let validation = AmneziaUriDecoder.validateWireGuardConfig(rawConfig)
        guard validation.isValid else {
            throw RelayError(validation.error ?? "Некорректный конфиг WireGuard/AmneziaWG.")
        }

        var cfg = ParsedWireGuardConfig()
        var section = ""

        for rawLine in validation.normalized.components(separatedBy: "\n") {
            let line = rawLine.trimmingCharacters(in: .whitespaces)
            if line.isEmpty || line.hasPrefix("#") || line.hasPrefix(";") {
                continue
            }
            if line.hasPrefix("[") && line.hasSuffix("]") {
                section = String(line.dropFirst().dropLast()).lowercased()
                continue
            }
            guard let eq = line.firstIndex(of: "=") else { continue }
            let key = line[..<eq].trimmingCharacters(in: .whitespaces).lowercased()
            let val = line[line.index(after: eq)...].trimmingCharacters(in: .whitespaces)

            if section == "interface" {
                switch key {
                case "privatekey":
                    cfg.privateKey = val
                case "address":
                    cfg.addresses = splitCsv(val)
                case "dns":
                    cfg.dnsServers = splitCsv(val)
                case "mtu":
                    cfg.mtu = Int(val)
                case "headerprotectionkey":
                    cfg.awgParams["header_protection_key"] = val
                case "randomtrailers":
                    cfg.awgParams["random_trailers"] = val.lowercased()
                case "disablecookies":
                    cfg.awgParams["disable_cookies"] = val.lowercased()
                default:
                    if uapiAwgKeys.contains(key) {
                        cfg.awgParams[key] = val
                    }
                }
            } else if section == "peer" {
                switch key {
                case "publickey":
                    cfg.publicKey = val
                case "presharedkey":
                    cfg.presharedKey = val
                case "endpoint":
                    let (host, port) = try splitEndpoint(val)
                    cfg.endpointHost = host
                    cfg.endpointPort = port
                case "allowedips":
                    let ips = splitCsv(val)
                    if !ips.isEmpty { cfg.allowedIPs = ips }
                case "persistentkeepalive":
                    cfg.persistentKeepalive = Int(val)
                default:
                    break
                }
            }
        }

        guard !cfg.privateKey.isEmpty, !cfg.publicKey.isEmpty, !cfg.endpointHost.isEmpty else {
            throw RelayError("В конфиге WireGuard/AmneziaWG отсутствуют обязательные ключи или Endpoint.")
        }

        return cfg
    }

    public static func buildUapiConfig(_ cfg: ParsedWireGuardConfig, resolvedEndpointIp: String? = nil) throws -> String {
        guard let privateHex = base64KeyToHex(cfg.privateKey) else {
            throw RelayError("Некорректный PrivateKey (ожидается Base64 32 байта).")
        }
        guard let publicHex = base64KeyToHex(cfg.publicKey) else {
            throw RelayError("Некорректный PublicKey (ожидается Base64 32 байта).")
        }

        var lines: [String] = [
            "set=1",
            "private_key=\(privateHex)"
        ]

        for key in cfg.awgParams.keys.sorted() {
            if let value = cfg.awgParams[key], !value.isEmpty {
                lines.append("\(key)=\(value)")
            }
        }

        lines.append("replace_peers=true")
        lines.append("public_key=\(publicHex)")

        if let psk = cfg.presharedKey, !psk.isEmpty, let pskHex = base64KeyToHex(psk) {
            lines.append("preshared_key=\(pskHex)")
        }

        let host = resolvedEndpointIp ?? cfg.endpointHost
        let formattedHost = host.contains(":") && !host.hasPrefix("[") ? "[\(host)]" : host
        lines.append("endpoint=\(formattedHost):\(cfg.endpointPort)")

        if let ka = cfg.persistentKeepalive, ka > 0 {
            lines.append("persistent_keepalive_interval=\(ka)")
        }

        lines.append("replace_allowed_ips=true")
        for ip in cfg.allowedIPs {
            lines.append("allowed_ip=\(ip)")
        }

        return lines.joined(separator: "\n") + "\n\n"
    }

    public static func base64KeyToHex(_ base64: String) -> String? {
        guard let data = Data(base64Encoded: base64.trimmingCharacters(in: .whitespaces)),
              data.count == 32 else {
            return nil
        }
        return data.map { String(format: "%02x", $0) }.joined()
    }

    private static func splitCsv(_ value: String) -> [String] {
        value.components(separatedBy: ",")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }

    private static func splitEndpoint(_ value: String) throws -> (String, Int) {
        let trimmed = value.trimmingCharacters(in: .whitespaces)
        if trimmed.hasPrefix("[") {
            guard let close = trimmed.firstIndex(of: "]") else {
                throw RelayError("Некорректный IPv6 Endpoint: \(trimmed)")
            }
            let host = String(trimmed[trimmed.index(after: trimmed.startIndex)..<close])
            let rest = trimmed[trimmed.index(after: close)...]
            guard rest.hasPrefix(":"), let port = Int(rest.dropFirst()), (1...65535).contains(port) else {
                throw RelayError("Некорректный порт в Endpoint: \(trimmed)")
            }
            return (host, port)
        }

        guard let colon = trimmed.lastIndex(of: ":") else {
            throw RelayError("В Endpoint отсутствует порт: \(trimmed)")
        }
        let host = String(trimmed[..<colon])
        guard let port = Int(trimmed[trimmed.index(after: colon)...]), (1...65535).contains(port) else {
            throw RelayError("Некорректный порт в Endpoint: \(trimmed)")
        }
        return (host, port)
    }
}
