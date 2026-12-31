import Foundation

public enum ProxyUriParser {
    public static func parseImportText(_ rawText: String, fallbackName: String? = nil) throws -> [VpnProfile] {
        let trimmed = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            throw RelayError("Входной текст пуст.")
        }

        // 1. WireGuard / AmneziaWG INI config
        if trimmed.lowercased().contains("[interface]") && trimmed.lowercased().contains("[peer]") {
            let validation = AmneziaUriDecoder.validateWireGuardConfig(trimmed)
            guard validation.isValid else {
                throw RelayError("Некорректный конфиг WireGuard/AmneziaWG: \(validation.error ?? "")")
            }
            let proto = AmneziaUriDecoder.detectWireGuardProtocol(validation.normalized)
            let name = nonEmpty(fallbackName) ?? (proto == .wireGuard ? "WireGuard" : "AmneziaWG")
            return [VpnProfile(name: name, protocolType: proto, configContent: validation.normalized)]
        }

        // 2. sing-box JSON config or single outbound
        if trimmed.hasPrefix("{") {
            guard let data = trimmed.data(using: .utf8),
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                throw RelayError("Некорректный JSON конфиг sing-box.")
            }

            let hasOutbounds = (obj["outbounds"] as? [[String: Any]]).map { !$0.isEmpty } ?? false
            let isSingle = obj["type"] is String && obj["server"] is String
            guard hasOutbounds || isSingle else {
                throw RelayError("В JSON не найден массив outbounds или одиночный outbound (type + server).")
            }

            let prettyData = try JSONSerialization.data(withJSONObject: obj, options: [.prettyPrinted, .sortedKeys])
            let pretty = String(data: prettyData, encoding: .utf8) ?? trimmed
            let name = nonEmpty(fallbackName) ?? extractJsonProfileName(obj) ?? "sing-box"
            return [VpnProfile(name: name, protocolType: .singBoxJson, configContent: pretty)]
        }

        // 3. One or more URIs
        let lines = trimmed
            .components(separatedBy: CharacterSet.newlines)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty && !$0.hasPrefix("#") && !$0.hasPrefix("//") }

        var profiles: [VpnProfile] = []
        var firstError: Error?

        for line in lines {
            do {
                let p = try parseSingleUri(line, fallbackName: lines.count == 1 ? fallbackName : nil)
                profiles.append(p)
            } catch {
                if firstError == nil { firstError = error }
            }
        }

        if profiles.isEmpty {
            throw firstError ?? RelayError("Не найдено ни одной поддерживаемой ссылки (vpn://, vless://, hy2://, trojan://, ss://) или конфига.")
        }
        return profiles
    }

    public static func parseSingleUri(_ uri: String, fallbackName: String? = nil) throws -> VpnProfile {
        let trimmed = uri.trimmingCharacters(in: .whitespacesAndNewlines)
        let lower = trimmed.lowercased()

        if lower.hasPrefix("vpn://") {
            let decoded = try AmneziaUriDecoder.decodeUniversalVpnUri(trimmed)
            return VpnProfile(
                name: nonEmpty(fallbackName) ?? decoded.name,
                protocolType: decoded.protocolType,
                configContent: decoded.configContent
            )
        }
        if lower.hasPrefix("vless://") {
            let parsed = try parseVlessUri(trimmed)
            return VpnProfile(
                name: nonEmpty(fallbackName) ?? parsed.name,
                protocolType: .vless,
                configContent: trimmed
            )
        }
        if lower.hasPrefix("hy2://") || lower.hasPrefix("hysteria2://") {
            let parsed = try parseHysteria2Uri(trimmed)
            return VpnProfile(
                name: nonEmpty(fallbackName) ?? parsed.name,
                protocolType: .hysteria2,
                configContent: trimmed
            )
        }
        if lower.hasPrefix("trojan://") {
            let parsed = try parseTrojanUri(trimmed)
            return VpnProfile(
                name: nonEmpty(fallbackName) ?? parsed.name,
                protocolType: .trojan,
                configContent: trimmed
            )
        }
        if lower.hasPrefix("ss://") {
            let parsed = try parseShadowsocksUri(trimmed)
            return VpnProfile(
                name: nonEmpty(fallbackName) ?? parsed.name,
                protocolType: .shadowsocks,
                configContent: trimmed
            )
        }

        throw RelayError("Неподдерживаемый формат ссылки. Поддерживаются: vpn://, vless://, hy2://, trojan://, ss://, .conf и sing-box JSON.")
    }

    public static func extractEndpointDisplay(_ profile: VpnProfile) -> (host: String, port: Int)? {
        do {
            switch profile.protocolType {
            case .amneziaWg, .wireGuard:
                let wg = try WireGuardConfigParser.parse(profile.configContent)
                return wg.endpointHost.isEmpty ? nil : (wg.endpointHost, wg.endpointPort)
            case .vless:
                let ob = try parseVlessUri(profile.configContent).outbound
                return endpointFromOutbound(ob)
            case .hysteria2:
                let ob = try parseHysteria2Uri(profile.configContent).outbound
                return endpointFromOutbound(ob)
            case .trojan:
                let ob = try parseTrojanUri(profile.configContent).outbound
                return endpointFromOutbound(ob)
            case .shadowsocks:
                let ob = try parseShadowsocksUri(profile.configContent).outbound
                return endpointFromOutbound(ob)
            case .singBoxJson:
                guard let data = profile.configContent.data(using: .utf8),
                      let root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                    return nil
                }
                if root["server"] != nil { return endpointFromOutbound(root) }
                if let outbounds = root["outbounds"] as? [[String: Any]],
                   let proxy = outbounds.first(where: { !isMetaOutboundType($0["type"] as? String) }) {
                    return endpointFromOutbound(proxy)
                }
                return nil
            }
        } catch {
            return nil
        }
    }

    public static func buildSingBoxConfig(
        profile: VpnProfile,
        clashApiPort: Int = 19090
    ) throws -> String {
        if profile.protocolType == .singBoxJson {
            return try buildFromRawSingBoxJson(profile.configContent, clashApiPort: clashApiPort)
        }

        let outbound: [String: Any]
        switch profile.protocolType {
        case .vless:
            outbound = try parseVlessUri(profile.configContent).outbound
        case .hysteria2:
            outbound = try parseHysteria2Uri(profile.configContent).outbound
        case .trojan:
            outbound = try parseTrojanUri(profile.configContent).outbound
        case .shadowsocks:
            outbound = try parseShadowsocksUri(profile.configContent).outbound
        default:
            throw RelayError("Протокол \(profile.protocolType.badge) не поддерживается движком sing-box.")
        }

        return try wrapOutboundInMacTunConfig(outbound, clashApiPort: clashApiPort, useRemoteDns: true)
    }

    /// Generates a sing-box macOS utun configuration that forwards traffic through local ByeDPI SOCKS5 proxy.
    public static func buildByeDpiTunSingBoxConfig(
        socksPort: Int = 1080,
        clashApiPort: Int = 19091
    ) throws -> String {
        let socksOutbound: [String: Any] = [
            "type": "socks",
            "tag": "proxy",
            "server": "127.0.0.1",
            "server_port": socksPort,
            "version": "5"
        ]
        return try wrapOutboundInMacTunConfig(socksOutbound, clashApiPort: clashApiPort, useRemoteDns: false)
    }

    private static func buildFromRawSingBoxJson(_ rawJson: String, clashApiPort: Int) throws -> String {
        guard let data = rawJson.data(using: .utf8),
              var root = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            throw RelayError("JSON конфиг sing-box должен быть объектом.")
        }

        let hasInbounds = (root["inbounds"] as? [[String: Any]]).map { !$0.isEmpty } ?? false
        let hasOutbounds = (root["outbounds"] as? [[String: Any]]).map { !$0.isEmpty } ?? false

        if hasInbounds && hasOutbounds {
            var experimental = root["experimental"] as? [String: Any] ?? [:]
            var clashApi = experimental["clash_api"] as? [String: Any] ?? [:]
            if clashApi["external_controller"] == nil {
                clashApi["external_controller"] = "127.0.0.1:\(clashApiPort)"
            }
            experimental["clash_api"] = clashApi
            root["experimental"] = experimental
            return try encodePrettyJson(root)
        }

        if !hasOutbounds, root["type"] is String, root["server"] is String {
            var single = root
            single["tag"] = "proxy"
            return try wrapOutboundInMacTunConfig(single, clashApiPort: clashApiPort, useRemoteDns: true)
        }

        if let outbounds = root["outbounds"] as? [[String: Any]],
           var proxy = outbounds.first(where: { !isMetaOutboundType($0["type"] as? String) }) {
            proxy["tag"] = "proxy"
            return try wrapOutboundInMacTunConfig(proxy, clashApiPort: clashApiPort, useRemoteDns: true)
        }

        throw RelayError("В sing-box JSON не найден прокси-outbound.")
    }

    private static func wrapOutboundInMacTunConfig(
        _ proxyOutbound: [String: Any],
        clashApiPort: Int,
        useRemoteDns: Bool
    ) throws -> String {
        var outbound = proxyOutbound
        outbound["tag"] = "proxy"

        // IMPORTANT on macOS: omit interface_name so Darwin auto-assigns a valid utunN interface.
        let tunInbound: [String: Any] = [
            "type": "tun",
            "tag": "tun-in",
            "address": ["172.19.0.1/30"],
            "mtu": 1500,
            "auto_route": true,
            "strict_route": true,
            "stack": "mixed"
        ]

        let dns: [String: Any]
        if useRemoteDns {
            dns = [
                "servers": [
                    [
                        "tag": "dns-remote",
                        "type": "https",
                        "server": "1.1.1.1",
                        "detour": "proxy"
                    ],
                    [
                        "tag": "dns-direct",
                        "type": "udp",
                        "server": "1.1.1.1"
                    ]
                ],
                "final": "dns-remote",
                "strategy": "ipv4_only"
            ]
        } else {
            dns = [
                "servers": [
                    [
                        "tag": "dns-direct",
                        "type": "udp",
                        "server": "1.1.1.1"
                    ]
                ],
                "final": "dns-direct",
                "strategy": "ipv4_only"
            ]
        }

        var routeRules: [[String: Any]] = [
            ["action": "sniff"],
            ["protocol": "dns", "action": "hijack-dns"],
            ["ip_is_private": true, "outbound": "direct"]
        ]
        if !useRemoteDns {
            // Avoid routing ByeDPI's own outbound traffic back into the TUN
            routeRules.insert(["process_name": ["ciadpi"], "outbound": "direct"], at: 2)
        }

        let root: [String: Any] = [
            "log": [
                "level": "warn",
                "timestamp": true
            ],
            "dns": dns,
            "inbounds": [tunInbound],
            "outbounds": [
                outbound,
                ["tag": "direct", "type": "direct"]
            ],
            "route": [
                "auto_detect_interface": true,
                "default_domain_resolver": "dns-direct",
                "rules": routeRules,
                "final": "proxy"
            ],
            "experimental": [
                "clash_api": [
                    "external_controller": "127.0.0.1:\(clashApiPort)"
                ]
            ]
        ]

        return try encodePrettyJson(root)
    }

    private static func parseVlessUri(_ uri: String) throws -> (name: String, outbound: [String: Any]) {
        let parts = try splitUri(uri, scheme: "vless")
        let uuid = (parts.userInfo ?? "").removingPercentEncoding?.trimmingCharacters(in: .whitespaces) ?? ""
        guard UUID(uuidString: uuid) != nil else {
            throw RelayError("Некорректный UUID в ссылке vless://.")
        }

        var outbound: [String: Any] = [
            "type": "vless",
            "tag": "proxy",
            "server": parts.host,
            "server_port": parts.port,
            "uuid": uuid
        ]

        if let flow = queryVal(parts.query, "flow"), !flow.isEmpty {
            outbound["flow"] = flow
        }
        if let pe = queryVal(parts.query, "packetEncoding") ?? queryVal(parts.query, "packet_encoding"), !pe.isEmpty {
            outbound["packet_encoding"] = pe
        }

        let security = (queryVal(parts.query, "security") ?? "none").lowercased()
        if security == "tls" || security == "reality" {
            outbound["tls"] = try buildTlsObject(parts.query, fallbackHost: parts.host, isReality: security == "reality")
        }
        if let transport = buildTransportObject(parts.query) {
            outbound["transport"] = transport
        }

        let name = nonEmpty(parts.fragment) ?? "VLESS \(parts.host):\(parts.port)"
        return (name, outbound)
    }

    private static func parseHysteria2Uri(_ uri: String) throws -> (name: String, outbound: [String: Any]) {
        let scheme = uri.lowercased().hasPrefix("hysteria2://") ? "hysteria2" : "hy2"
        let parts = try splitUri(uri, scheme: scheme)
        let password = parts.userInfo?.removingPercentEncoding ?? ""
        guard !password.isEmpty else {
            throw RelayError("В ссылке Hysteria2 отсутствует пароль.")
        }

        var outbound: [String: Any] = [
            "type": "hysteria2",
            "tag": "proxy",
            "server": parts.host,
            "server_port": parts.port,
            "password": password
        ]

        if let upStr = queryVal(parts.query, "upmbps") ?? queryVal(parts.query, "up"), let up = Int(upStr), up > 0 {
            outbound["up_mbps"] = up
        }
        if let downStr = queryVal(parts.query, "downmbps") ?? queryVal(parts.query, "down"), let down = Int(downStr), down > 0 {
            outbound["down_mbps"] = down
        }

        if let obfs = queryVal(parts.query, "obfs"), obfs.lowercased() == "salamander",
           let obfsPw = queryVal(parts.query, "obfs-password") ?? queryVal(parts.query, "obfs_password"), !obfsPw.isEmpty {
            outbound["obfs"] = [
                "type": "salamander",
                "password": obfsPw
            ]
        }

        var tls: [String: Any] = [
            "enabled": true,
            "server_name": queryVal(parts.query, "sni") ?? queryVal(parts.query, "peer") ?? parts.host
        ]
        if isTruthy(queryVal(parts.query, "insecure") ?? queryVal(parts.query, "allowInsecure")) {
            tls["insecure"] = true
        }
        let alpn = parseCsv(queryVal(parts.query, "alpn"))
        if !alpn.isEmpty { tls["alpn"] = alpn }
        outbound["tls"] = tls

        let name = nonEmpty(parts.fragment) ?? "HY2 \(parts.host):\(parts.port)"
        return (name, outbound)
    }

    private static func parseTrojanUri(_ uri: String) throws -> (name: String, outbound: [String: Any]) {
        let parts = try splitUri(uri, scheme: "trojan")
        let password = parts.userInfo?.removingPercentEncoding ?? ""
        guard !password.isEmpty else {
            throw RelayError("В ссылке trojan:// отсутствует пароль.")
        }

        var outbound: [String: Any] = [
            "type": "trojan",
            "tag": "proxy",
            "server": parts.host,
            "server_port": parts.port,
            "password": password
        ]

        let security = (queryVal(parts.query, "security") ?? "tls").lowercased()
        if security != "none" {
            outbound["tls"] = try buildTlsObject(parts.query, fallbackHost: parts.host, isReality: security == "reality")
        }
        if let transport = buildTransportObject(parts.query) {
            outbound["transport"] = transport
        }

        let name = nonEmpty(parts.fragment) ?? "Trojan \(parts.host):\(parts.port)"
        return (name, outbound)
    }

    private static func parseShadowsocksUri(_ uri: String) throws -> (name: String, outbound: [String: Any]) {
        var body = String(uri.dropFirst(5)).trimmingCharacters(in: .whitespacesAndNewlines)
        var fragment: String?
        if let hashIdx = body.firstIndex(of: "#") {
            fragment = String(body[body.index(after: hashIdx)...]).removingPercentEncoding?.trimmingCharacters(in: .whitespaces)
            body = String(body[..<hashIdx])
        }

        var query: [String: String] = [:]
        if let qIdx = body.firstIndex(of: "?") {
            query = parseQuery(String(body[body.index(after: qIdx)...]))
            body = String(body[..<qIdx])
        }

        let method: String
        let password: String
        let host: String
        let port: Int

        if let atIdx = body.lastIndex(of: "@") {
            let userPart = String(body[..<atIdx])
            let hostPort = String(body[body.index(after: atIdx)...])
            (host, port) = try parseHostPort(hostPort)

            let decodedUser: String
            if userPart.contains(":") {
                decodedUser = userPart.removingPercentEncoding ?? userPart
            } else {
                let raw = try decodeBase64Flexible(userPart.removingPercentEncoding ?? userPart)
                decodedUser = String(data: raw, encoding: .utf8) ?? ""
            }

            guard let colon = decodedUser.firstIndex(of: ":") else {
                throw RelayError("Некорректные данные method:password в ссылке ss://.")
            }
            method = String(decodedUser[..<colon])
            password = String(decodedUser[decodedUser.index(after: colon)...])
        } else {
            let raw = try decodeBase64Flexible(body)
            guard let decoded = String(data: raw, encoding: .utf8),
                  let legacyAt = decoded.lastIndex(of: "@") else {
                throw RelayError("Некорректная legacy ссылка ss://.")
            }
            let userPart = String(decoded[..<legacyAt])
            let hostPort = String(decoded[decoded.index(after: legacyAt)...])
            (host, port) = try parseHostPort(hostPort)

            guard let colon = userPart.firstIndex(of: ":") else {
                throw RelayError("Некорректные данные method:password в legacy ссылке ss://.")
            }
            method = String(userPart[..<colon])
            password = String(userPart[userPart.index(after: colon)...])
        }

        guard !method.isEmpty, !host.isEmpty, (1...65535).contains(port) else {
            throw RelayError("Некорректные параметры в ссылке ss://.")
        }

        var outbound: [String: Any] = [
            "type": "shadowsocks",
            "tag": "proxy",
            "server": host,
            "server_port": port,
            "method": method,
            "password": password
        ]

        if let pluginRaw = queryVal(query, "plugin"), !pluginRaw.isEmpty {
            if let semi = pluginRaw.firstIndex(of: ";") {
                outbound["plugin"] = String(pluginRaw[..<semi])
                outbound["plugin_opts"] = String(pluginRaw[pluginRaw.index(after: semi)...])
            } else {
                outbound["plugin"] = pluginRaw
            }
        }

        let name = nonEmpty(fragment) ?? "SS \(host):\(port)"
        return (name, outbound)
    }

    private static func buildTlsObject(_ query: [String: String], fallbackHost: String, isReality: Bool) throws -> [String: Any] {
        var tls: [String: Any] = [
            "enabled": true,
            "server_name": queryVal(query, "sni") ?? queryVal(query, "peer") ?? fallbackHost
        ]

        if isTruthy(queryVal(query, "insecure") ?? queryVal(query, "allowInsecure")) {
            tls["insecure"] = true
        }
        let alpn = parseCsv(queryVal(query, "alpn"))
        if !alpn.isEmpty { tls["alpn"] = alpn }

        let fp = queryVal(query, "fp")
        if isReality {
            tls["utls"] = [
                "enabled": true,
                "fingerprint": nonEmpty(fp) ?? "chrome"
            ]
            guard let pbk = queryVal(query, "pbk"), !pbk.isEmpty else {
                throw RelayError("Для Reality отсутствует параметр pbk (public_key).")
            }
            var reality: [String: Any] = [
                "enabled": true,
                "public_key": pbk
            ]
            if let sid = queryVal(query, "sid") {
                reality["short_id"] = sid
            }
            tls["reality"] = reality
        } else if let fp = nonEmpty(fp) {
            tls["utls"] = [
                "enabled": true,
                "fingerprint": fp
            ]
        }

        return tls
    }

    private static func buildTransportObject(_ query: [String: String]) -> [String: Any]? {
        let type = (queryVal(query, "type") ?? queryVal(query, "net") ?? "tcp").lowercased()
        switch type {
        case "ws":
            var ws: [String: Any] = ["type": "ws"]
            if let path = queryVal(query, "path"), !path.isEmpty { ws["path"] = path }
            if let host = queryVal(query, "host"), !host.isEmpty { ws["headers"] = ["Host": host] }
            return ws
        case "grpc":
            var grpc: [String: Any] = ["type": "grpc"]
            if let sn = queryVal(query, "serviceName") ?? queryVal(query, "path"), !sn.isEmpty {
                grpc["service_name"] = sn
            }
            return grpc
        case "httpupgrade":
            var hu: [String: Any] = ["type": "httpupgrade"]
            if let path = queryVal(query, "path"), !path.isEmpty { hu["path"] = path }
            if let host = queryVal(query, "host"), !host.isEmpty { hu["host"] = host }
            return hu
        case "http", "h2":
            var http: [String: Any] = ["type": "http"]
            if let path = queryVal(query, "path"), !path.isEmpty { http["path"] = path }
            let hosts = parseCsv(queryVal(query, "host"))
            if !hosts.isEmpty { http["host"] = hosts }
            return http
        default:
            return nil
        }
    }

    private struct UriParts {
        var userInfo: String?
        var host: String
        var port: Int
        var query: [String: String]
        var fragment: String?
    }

    private static func splitUri(_ uri: String, scheme: String) throws -> UriParts {
        let prefix = "\(scheme)://"
        guard uri.lowercased().hasPrefix(prefix) else {
            throw RelayError("Ожидалась ссылка \(prefix)...")
        }
        var body = String(uri.dropFirst(prefix.count))
        var fragment: String?
        if let hashIdx = body.firstIndex(of: "#") {
            fragment = String(body[body.index(after: hashIdx)...]).removingPercentEncoding?.trimmingCharacters(in: .whitespaces)
            body = String(body[..<hashIdx])
        }

        var query: [String: String] = [:]
        if let qIdx = body.firstIndex(of: "?") {
            query = parseQuery(String(body[body.index(after: qIdx)...]))
            body = String(body[..<qIdx])
        }

        if let slashIdx = body.firstIndex(of: "/") {
            body = String(body[..<slashIdx])
        }

        var userInfo: String?
        let hostPort: String
        if let atIdx = body.lastIndex(of: "@") {
            userInfo = String(body[..<atIdx])
            hostPort = String(body[body.index(after: atIdx)...])
        } else {
            hostPort = body
        }

        let (host, port) = try parseHostPort(hostPort)
        return UriParts(userInfo: userInfo, host: host, port: port, query: query, fragment: fragment)
    }

    private static func parseHostPort(_ raw: String) throws -> (String, Int) {
        let trimmed = raw.trimmingCharacters(in: .whitespaces)
        if trimmed.hasPrefix("[") {
            guard let close = trimmed.firstIndex(of: "]") else {
                throw RelayError("Некорректный IPv6 адрес: \(trimmed)")
            }
            let host = String(trimmed[trimmed.index(after: trimmed.startIndex)..<close])
            let rest = trimmed[trimmed.index(after: close)...]
            guard rest.hasPrefix(":"), let port = Int(rest.dropFirst()), (1...65535).contains(port) else {
                throw RelayError("Некорректный порт: \(trimmed)")
            }
            return (host, port)
        }
        guard let colon = trimmed.lastIndex(of: ":") else {
            throw RelayError("Отсутствует порт в адресе: \(trimmed)")
        }
        let host = String(trimmed[..<colon])
        guard !host.isEmpty, let port = Int(trimmed[trimmed.index(after: colon)...]), (1...65535).contains(port) else {
            throw RelayError("Некорректный адрес или порт: \(trimmed)")
        }
        return (host, port)
    }

    private static func parseQuery(_ raw: String) -> [String: String] {
        var result: [String: String] = [:]
        for pair in raw.components(separatedBy: "&") where !pair.isEmpty {
            let parts = pair.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
            let key = String(parts[0]).removingPercentEncoding ?? String(parts[0])
            let value = parts.count > 1 ? (String(parts[1]).replacingOccurrences(of: "+", with: " ").removingPercentEncoding ?? String(parts[1])) : ""
            result[key.lowercased()] = value
        }
        return result
    }

    private static func queryVal(_ dict: [String: String], _ key: String) -> String? {
        dict[key.lowercased()]
    }

    private static func parseCsv(_ raw: String?) -> [String] {
        guard let raw else { return [] }
        return raw.components(separatedBy: ",")
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
    }

    private static func isTruthy(_ value: String?) -> Bool {
        guard let v = value?.trimmingCharacters(in: .whitespaces).lowercased() else { return false }
        return v == "1" || v == "true" || v == "yes"
    }

    private static func nonEmpty(_ value: String?) -> String? {
        guard let v = value?.trimmingCharacters(in: .whitespacesAndNewlines), !v.isEmpty else { return nil }
        return v
    }

    private static func isMetaOutboundType(_ type: String?) -> Bool {
        guard let t = type?.lowercased() else { return true }
        return ["direct", "block", "dns", "selector", "urltest"].contains(t)
    }

    private static func endpointFromOutbound(_ ob: [String: Any]) -> (String, Int)? {
        guard let server = ob["server"] as? String, !server.isEmpty else { return nil }
        let port = (ob["server_port"] as? Int) ?? (ob["server_port"] as? NSNumber)?.intValue ?? 0
        guard (1...65535).contains(port) else { return nil }
        return (server, port)
    }

    private static func extractJsonProfileName(_ obj: [String: Any]) -> String? {
        if let tag = obj["tag"] as? String, !tag.isEmpty, tag != "proxy" {
            return tag
        }
        if let outbounds = obj["outbounds"] as? [[String: Any]],
           let proxy = outbounds.first(where: { !isMetaOutboundType($0["type"] as? String) }),
           let tag = proxy["tag"] as? String, !tag.isEmpty {
            return tag
        }
        return nil
    }

    private static func encodePrettyJson(_ dict: [String: Any]) throws -> String {
        let data = try JSONSerialization.data(withJSONObject: dict, options: [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes])
        return String(data: data, encoding: .utf8) ?? "{}"
    }

    private static func decodeBase64Flexible(_ input: String) throws -> Data {
        var s = input
            .replacingOccurrences(of: "-", with: "+")
            .replacingOccurrences(of: "_", with: "/")
        switch s.count % 4 {
        case 2: s += "=="
        case 3: s += "="
        case 1: throw RelayError("Некорректная Base64 строка.")
        default: break
        }
        guard let data = Data(base64Encoded: s) else {
            throw RelayError("Не удалось декодировать Base64 строку.")
        }
        return data
    }
}
