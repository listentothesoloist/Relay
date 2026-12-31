import Compression
import Foundation

public struct RelayError: LocalizedError, Equatable {
    public let message: String

    public init(_ message: String) {
        self.message = message
    }

    public var errorDescription: String? { message }
}

public enum AmneziaUriDecoder {
    private static let extendedAwgKeys: Set<String> = [
        "headerprotectionkey",
        "randomtrailers",
        "disablecookies",
        "rekeyaftertime",
        "rejectaftertime",
        "keepalivetimeout",
        "h1", "h2", "h3", "h4",
        "i1", "i2", "i3", "i4", "i5",
        "jc", "jmin", "jmax", "s1", "s2", "s3", "s4"
    ]

    public static func detectWireGuardProtocol(_ configContent: String) -> VpnProtocol {
        let lines = configContent
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
            .components(separatedBy: "\n")

        for raw in lines {
            let line = raw.trimmingCharacters(in: .whitespaces)
            if line.isEmpty || line.hasPrefix("#") || line.hasPrefix(";") || line.hasPrefix("[") {
                continue
            }
            guard let eq = line.firstIndex(of: "=") else { continue }
            let key = line[..<eq].trimmingCharacters(in: .whitespaces).lowercased()
            if extendedAwgKeys.contains(key) {
                return .amneziaWg
            }
        }
        return .wireGuard
    }

    public static func decodeUniversalVpnUri(_ uri: String) throws -> (name: String, protocolType: VpnProtocol, configContent: String) {
        let jsonText = try decompressVpnUriToJson(uri)
        guard let data = jsonText.data(using: .utf8),
              let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw RelayError("Некорректный JSON внутри ключа vpn://.")
        }

        if let awg = try? extractAwgConfig(from: root) {
            let proto = detectWireGuardProtocol(awg.config)
            return (awg.name, proto, awg.config)
        }

        let xray = try extractXrayVlessUri(from: root)
        return (xray.name, .vless, xray.vlessUri)
    }

    public static func decodeVpnUri(_ uri: String) throws -> (name: String, configContent: String) {
        let jsonText = try decompressVpnUriToJson(uri)
        guard let data = jsonText.data(using: .utf8),
              let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw RelayError("Некорректный JSON внутри ключа vpn://.")
        }
        let res = try extractAwgConfig(from: root)
        return (res.name, res.config)
    }

    public static func validateWireGuardConfig(_ configContent: String) -> (isValid: Bool, error: String?, normalized: String) {
        let trimmed = configContent.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty {
            return (false, "Конфигурация пуста.", "")
        }

        let normalized = trimmed
            .replacingOccurrences(of: "\r\n", with: "\n")
            .replacingOccurrences(of: "\r", with: "\n")
        let lines = normalized
            .components(separatedBy: "\n")
            .map { $0.trimmingCharacters(in: .whitespaces) }

        let hasInterface = lines.contains { $0.caseInsensitiveCompare("[Interface]") == .orderedSame }
        let hasPeer = lines.contains { $0.caseInsensitiveCompare("[Peer]") == .orderedSame }
        let hasPrivateKey = lines.contains { $0.lowercased().hasPrefix("privatekey") && $0.contains("=") }
        let hasPublicKey = lines.contains { $0.lowercased().hasPrefix("publickey") && $0.contains("=") }
        let hasEndpoint = lines.contains { $0.lowercased().hasPrefix("endpoint") && $0.contains("=") }

        if !hasInterface { return (false, "В конфиге отсутствует секция [Interface].", normalized) }
        if !hasPrivateKey { return (false, "В конфиге отсутствует PrivateKey.", normalized) }
        if !hasPeer { return (false, "В конфиге отсутствует секция [Peer].", normalized) }
        if !hasPublicKey { return (false, "В конфиге отсутствует PublicKey.", normalized) }
        if !hasEndpoint { return (false, "В конфиге отсутствует Endpoint.", normalized) }

        let replaced = replaceDnsPlaceholders(normalized, primary: "1.1.1.1", secondary: "1.0.0.1")
        return (true, nil, replaced + "\n")
    }

    private static func replaceDnsPlaceholders(_ config: String, primary: String, secondary: String) -> String {
        config
            .replacingOccurrences(of: "$PRIMARY_DNS", with: primary, options: .caseInsensitive)
            .replacingOccurrences(of: "$SECONDARY_DNS", with: secondary, options: .caseInsensitive)
    }

    private static func decompressVpnUriToJson(_ uri: String) throws -> String {
        let trimmed = uri.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            throw RelayError("Пустой ключ vpn://.")
        }
        guard trimmed.lowercased().hasPrefix("vpn://") else {
            throw RelayError("Ключ должен начинаться с vpn://.")
        }

        let start = trimmed.index(trimmed.startIndex, offsetBy: 6)
        let payload = String(trimmed[start...]).trimmingCharacters(in: .whitespacesAndNewlines)
        let compressed = try decodeBase64Url(payload)

        guard compressed.count >= 6 else {
            throw RelayError("Повреждённые данные в ключе vpn:// (слишком короткий пакет).")
        }

        // Qt qCompress prefixes zlib stream with 4-byte big-endian uncompressed length
        let expectedLen = (UInt32(compressed[0]) << 24)
            | (UInt32(compressed[1]) << 16)
            | (UInt32(compressed[2]) << 8)
            | UInt32(compressed[3])

        let zlibPayload = Array(compressed[4...])
        let decompressed = try decompressZlib(zlibPayload, expectedSize: Int(min(expectedLen, 10_000_000)))

        guard let text = String(data: decompressed, encoding: .utf8) else {
            throw RelayError("Не удалось декодировать UTF-8 внутри ключа vpn://.")
        }
        return text
    }

    private static func decompressZlib(_ zlibBytes: [UInt8], expectedSize: Int) throws -> Data {
        // Apple COMPRESSION_ZLIB expects raw DEFLATE without 2-byte zlib header or 4-byte Adler-32 trailer.
        var deflateBytes = zlibBytes
        if zlibBytes.count > 6 && zlibBytes[0] == 0x78 {
            deflateBytes = Array(zlibBytes[2..<(zlibBytes.count - 4)])
        } else if zlibBytes.count > 2 && zlibBytes[0] == 0x78 {
            deflateBytes = Array(zlibBytes[2...])
        }

        var capacity = max(expectedSize + 64, max(deflateBytes.count * 4, 4096))
        for _ in 0..<8 {
            var dst = [UInt8](repeating: 0, count: capacity)
            let decodedCount = deflateBytes.withUnsafeBufferPointer { srcPtr -> Int in
                guard let srcBase = srcPtr.baseAddress else { return 0 }
                return dst.withUnsafeMutableBufferPointer { dstPtr -> Int in
                    guard let dstBase = dstPtr.baseAddress else { return 0 }
                    return compression_decode_buffer(
                        dstBase,
                        capacity,
                        srcBase,
                        deflateBytes.count,
                        nil,
                        COMPRESSION_ZLIB
                    )
                }
            }

            if decodedCount > 0 && decodedCount < capacity {
                return Data(dst.prefix(decodedCount))
            }
            capacity *= 2
        }

        throw RelayError("Не удалось распаковать zlib данные в ключе vpn://.")
    }

    private static func extractAwgConfig(from root: [String: Any]) throws -> (name: String, config: String) {
        let description = stringField(root, "description")
            ?? stringField(root, "name")
            ?? stringField(root, "hostName")
        let dns1 = stringField(root, "dns1") ?? "1.1.1.1"
        let dns2 = stringField(root, "dns2") ?? "1.0.0.1"

        var configText: String?

        if let containers = root["containers"] as? [[String: Any]] {
            for container in containers {
                if let awgObj = container["awg"] as? [String: Any] {
                    configText = extractConfigString(from: awgObj)
                    if configText != nil { break }
                }
                if let cname = stringField(container, "container"),
                   cname.lowercased().contains("awg"),
                   container["last_config"] != nil {
                    configText = extractConfigString(from: container)
                    if configText != nil { break }
                }
            }
        }

        if configText == nil, let topAwg = root["awg"] as? [String: Any] {
            configText = extractConfigString(from: topAwg)
        }
        if configText == nil {
            configText = extractConfigString(from: root)
        }

        guard var rawCfg = configText, !rawCfg.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else {
            throw RelayError("В ключе vpn:// не найдена конфигурация AmneziaWG (awg).")
        }

        rawCfg = replaceDnsPlaceholders(rawCfg, primary: dns1, secondary: dns2)
        let validation = validateWireGuardConfig(rawCfg)
        guard validation.isValid else {
            throw RelayError("Извлечённый конфиг AmneziaWG некорректен: \(validation.error ?? "")")
        }

        let name = (description?.trimmingCharacters(in: .whitespacesAndNewlines)).flatMap { $0.isEmpty ? nil : $0 }
            ?? "AmneziaWG"
        return (name, validation.normalized)
    }

    private static func extractConfigString(from obj: [String: Any]) -> String? {
        if let lastConfigStr = obj["last_config"] as? String {
            let t = lastConfigStr.trimmingCharacters(in: .whitespacesAndNewlines)
            if t.hasPrefix("{"),
               let innerData = t.data(using: .utf8),
               let innerJson = try? JSONSerialization.jsonObject(with: innerData) as? [String: Any],
               let cfg = stringField(innerJson, "config"),
               !cfg.isEmpty {
                return cfg
            }
            if t.lowercased().contains("[interface]") {
                return t
            }
        } else if let lastConfigObj = obj["last_config"] as? [String: Any],
                  let cfg = stringField(lastConfigObj, "config"),
                  !cfg.isEmpty {
            return cfg
        }

        if let direct = stringField(obj, "config"),
           direct.lowercased().contains("[interface]") {
            return direct
        }
        return nil
    }

    private static func extractXrayVlessUri(from root: [String: Any]) throws -> (name: String, vlessUri: String) {
        let description = stringField(root, "description")
            ?? stringField(root, "name")
            ?? stringField(root, "hostName")

        var xrayRaw: String?
        if let containers = root["containers"] as? [[String: Any]] {
            for container in containers {
                if let xrayObj = container["xray"] as? [String: Any] {
                    xrayRaw = rawLastConfigString(from: xrayObj)
                    if xrayRaw != nil { break }
                }
                if let cname = stringField(container, "container"),
                   cname.lowercased().contains("xray") {
                    xrayRaw = rawLastConfigString(from: container)
                    if xrayRaw != nil { break }
                }
            }
        }
        if xrayRaw == nil, let topXray = root["xray"] as? [String: Any] {
            xrayRaw = rawLastConfigString(from: topXray)
        }

        guard let xrayJson = xrayRaw,
              let xrayData = xrayJson.data(using: .utf8),
              let xrayRoot = try JSONSerialization.jsonObject(with: xrayData) as? [String: Any],
              let outbounds = xrayRoot["outbounds"] as? [[String: Any]] else {
            throw RelayError("В ключе vpn:// не найдена конфигурация AmneziaWG (awg) или XRay (vless).")
        }

        guard let vlessOutbound = outbounds.first(where: { stringField($0, "protocol")?.lowercased() == "vless" }),
              let settings = vlessOutbound["settings"] as? [String: Any],
              let vnext = settings["vnext"] as? [[String: Any]],
              let server = vnext.first,
              let address = stringField(server, "address"), !address.isEmpty,
              let port = intField(server, "port"), (1...65535).contains(port),
              let users = server["users"] as? [[String: Any]],
              let user = users.first,
              let uuid = stringField(user, "id"), !uuid.isEmpty else {
            throw RelayError("Некорректный XRay VLESS outbound внутри vpn://.")
        }

        var queryItems: [String] = ["encryption=none"]
        if let flow = stringField(user, "flow"), !flow.isEmpty {
            queryItems.append("flow=\(urlEncode(flow))")
        }

        if let stream = vlessOutbound["streamSettings"] as? [String: Any] {
            if let network = stringField(stream, "network"), !network.isEmpty {
                queryItems.append("type=\(urlEncode(network))")
            }
            let security = stringField(stream, "security") ?? ""
            if !security.isEmpty {
                queryItems.append("security=\(urlEncode(security))")
            }

            if security.lowercased() == "reality",
               let reality = stream["realitySettings"] as? [String: Any] {
                if let sni = stringField(reality, "serverName"), !sni.isEmpty { queryItems.append("sni=\(urlEncode(sni))") }
                if let pbk = stringField(reality, "publicKey"), !pbk.isEmpty { queryItems.append("pbk=\(urlEncode(pbk))") }
                if let sid = stringField(reality, "shortId"), !sid.isEmpty { queryItems.append("sid=\(urlEncode(sid))") }
                let fp = stringField(reality, "fingerprint") ?? "chrome"
                queryItems.append("fp=\(urlEncode(fp))")
                if let spx = stringField(reality, "spiderX"), !spx.isEmpty { queryItems.append("spx=\(urlEncode(spx))") }
            } else if security.lowercased() == "tls",
                      let tls = stream["tlsSettings"] as? [String: Any] {
                if let sni = stringField(tls, "serverName"), !sni.isEmpty { queryItems.append("sni=\(urlEncode(sni))") }
                if let fp = stringField(tls, "fingerprint"), !fp.isEmpty { queryItems.append("fp=\(urlEncode(fp))") }
                if let insecure = tls["allowInsecure"] as? Bool, insecure {
                    queryItems.append("insecure=1")
                }
                if let alpn = tls["alpn"] as? [String], !alpn.isEmpty {
                    queryItems.append("alpn=\(urlEncode(alpn.joined(separator: ",")))")
                }
            }

            if let ws = stream["wsSettings"] as? [String: Any] {
                if let path = stringField(ws, "path"), !path.isEmpty { queryItems.append("path=\(urlEncode(path))") }
                if let hdrs = ws["headers"] as? [String: Any],
                   let host = stringField(hdrs, "Host") ?? stringField(hdrs, "host"), !host.isEmpty {
                    queryItems.append("host=\(urlEncode(host))")
                }
            } else if let grpc = stream["grpcSettings"] as? [String: Any],
                      let sn = stringField(grpc, "serviceName"), !sn.isEmpty {
                queryItems.append("serviceName=\(urlEncode(sn))")
            } else if let hu = stream["httpupgradeSettings"] as? [String: Any] {
                if let path = stringField(hu, "path"), !path.isEmpty { queryItems.append("path=\(urlEncode(path))") }
                if let host = stringField(hu, "host"), !host.isEmpty { queryItems.append("host=\(urlEncode(host))") }
            }
        }

        let name = (description?.trimmingCharacters(in: .whitespacesAndNewlines)).flatMap { $0.isEmpty ? nil : $0 }
            ?? "VLESS \(address):\(port)"
        let formattedHost = address.contains(":") && !address.hasPrefix("[") ? "[\(address)]" : address
        let uri = "vless://\(urlEncode(uuid))@\(formattedHost):\(port)?\(queryItems.joined(separator: "&"))#\(urlEncode(name))"
        return (name, uri)
    }

    private static func rawLastConfigString(from obj: [String: Any]) -> String? {
        if let s = obj["last_config"] as? String {
            let trimmed = s.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed.hasPrefix("{") { return trimmed }
        } else if let dict = obj["last_config"] as? [String: Any],
                  let data = try? JSONSerialization.data(withJSONObject: dict),
                  let text = String(data: data, encoding: .utf8) {
            return text
        }
        return nil
    }

    private static func stringField(_ dict: [String: Any], _ key: String) -> String? {
        dict[key] as? String
    }

    private static func intField(_ dict: [String: Any], _ key: String) -> Int? {
        if let i = dict[key] as? Int { return i }
        if let n = dict[key] as? NSNumber { return n.intValue }
        if let s = dict[key] as? String { return Int(s) }
        return nil
    }

    private static func urlEncode(_ value: String) -> String {
        var allowed = CharacterSet.urlQueryAllowed
        allowed.remove(charactersIn: "&+=?#/")
        return value.addingPercentEncoding(withAllowedCharacters: allowed) ?? value
    }

    static func decodeBase64Url(_ input: String) throws -> [UInt8] {
        var s = input
            .replacingOccurrences(of: "-", with: "+")
            .replacingOccurrences(of: "_", with: "/")
        switch s.count % 4 {
        case 2: s += "=="
        case 3: s += "="
        case 1: throw RelayError("Некорректная длина Base64Url строки в vpn://.")
        default: break
        }
        guard let data = Data(base64Encoded: s) else {
            throw RelayError("Некорректная Base64Url строка в vpn://.")
        }
        return Array(data)
    }
}
