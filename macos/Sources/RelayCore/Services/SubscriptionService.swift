import Foundation

public enum SubscriptionService {
    private static let knownSchemes = ["vless://", "hy2://", "hysteria2://", "trojan://", "ss://", "vpn://"]

    public static func isSubscriptionUrl(_ text: String) -> Bool {
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              !trimmed.contains("\n"),
              !trimmed.contains("\r"),
              let url = URL(string: trimmed),
              let scheme = url.scheme?.lowercased(),
              scheme == "https" || scheme == "http",
              url.host != nil else {
            return false
        }
        return true
    }

    public static func parseSubscriptionPayload(_ payload: String, subscriptionId: String? = nil) throws -> [VpnProfile] {
        let trimmed = payload.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            throw RelayError("Подписка вернула пустой ответ.")
        }

        let lower = trimmed.lowercased()
        let alreadyHasUri = knownSchemes.contains { lower.contains($0) }
        var decodedText = trimmed

        if !alreadyHasUri {
            let compact = String(trimmed.filter { !$0.isWhitespace })
            if let data = tryDecodeBase64(compact),
               let candidate = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
               !candidate.isEmpty {
                decodedText = candidate
            }
        }

        var profiles = try ProxyUriParser.parseImportText(decodedText)
        if let subscriptionId, !subscriptionId.isEmpty {
            for i in profiles.indices {
                profiles[i].subscriptionId = subscriptionId
            }
        }
        return profiles
    }

    public static func fetchSubscription(urlString: String, subscriptionId: String? = nil) async throws -> (suggestedName: String, profiles: [VpnProfile]) {
        guard isSubscriptionUrl(urlString), let url = URL(string: urlString.trimmingCharacters(in: .whitespacesAndNewlines)) else {
            throw RelayError("Некорректный URL подписки (ожидается http:// или https://).")
        }

        var req = URLRequest(url: url, timeoutInterval: 15)
        req.setValue("Relay/1.0 (macOS)", forHTTPHeaderField: "User-Agent")

        let (data, resp) = try await URLSession.shared.data(for: req)
        if let http = resp as? HTTPURLResponse, !(200...299).contains(http.statusCode) {
            throw RelayError("HTTP \(http.statusCode) при загрузке подписки.")
        }

        guard let body = String(data: data, encoding: .utf8) else {
            throw RelayError("Не удалось прочитать текст подписки.")
        }

        let profiles = try parseSubscriptionPayload(body, subscriptionId: subscriptionId)
        var suggestedName = url.host ?? "Subscription"

        if let http = resp as? HTTPURLResponse,
           let rawTitle = http.value(forHTTPHeaderField: "profile-title")?.trimmingCharacters(in: .whitespacesAndNewlines),
           !rawTitle.isEmpty {
            if rawTitle.lowercased().hasPrefix("base64:") {
                let b64 = String(rawTitle.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines)
                if let titleData = tryDecodeBase64(b64),
                   let decoded = String(data: titleData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
                   !decoded.isEmpty {
                    suggestedName = decoded
                }
            } else {
                suggestedName = rawTitle
            }
        }

        return (suggestedName, profiles)
    }

    private static func tryDecodeBase64(_ input: String) -> Data? {
        guard !input.isEmpty else { return nil }
        var s = input
            .replacingOccurrences(of: "-", with: "+")
            .replacingOccurrences(of: "_", with: "/")
        switch s.count % 4 {
        case 2: s += "=="
        case 3: s += "="
        case 1: return nil
        default: break
        }
        return Data(base64Encoded: s)
    }
}
