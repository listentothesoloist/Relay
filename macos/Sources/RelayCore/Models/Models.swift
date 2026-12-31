import Foundation

public enum OperatingMode: String, Codable, CaseIterable, Identifiable {
    case off
    case vpn
    case byeDpi

    public var id: String { rawValue }

    public func label(lang: AppLanguage) -> String {
        switch self {
        case .off: return AppStrings.text("common_off", lang: lang)
        case .vpn: return "VPN"
        case .byeDpi: return "ByeDPI"
        }
    }
}

public enum EngineState: String, Equatable {
    case off
    case vpn
    case byeDpi
    case switching
    case error
}

public enum VpnProtocol: String, Codable, CaseIterable {
    case amneziaWg
    case wireGuard
    case vless
    case hysteria2
    case shadowsocks
    case trojan
    case singBoxJson

    public var usesSingBox: Bool {
        switch self {
        case .vless, .hysteria2, .shadowsocks, .trojan, .singBoxJson:
            return true
        case .amneziaWg, .wireGuard:
            return false
        }
    }

    public var badge: String {
        switch self {
        case .amneziaWg: return "AWG"
        case .wireGuard: return "WG"
        case .vless: return "VLESS"
        case .hysteria2: return "HY2"
        case .shadowsocks: return "SS"
        case .trojan: return "Trojan"
        case .singBoxJson: return "sing-box"
        }
    }

    public var displayName: String {
        switch self {
        case .amneziaWg: return "Amnezia"
        case .wireGuard: return "WireGuard"
        case .vless: return "VLESS"
        case .hysteria2: return "Hysteria2"
        case .shadowsocks: return "Shadowsocks"
        case .trojan: return "Trojan"
        case .singBoxJson: return "sing-box"
        }
    }
}

public enum ByeDpiRoutingMode: String, Codable, CaseIterable, Identifiable {
    case systemProxy
    case tunViaSingBox

    public var id: String { rawValue }

    public func label(lang: AppLanguage) -> String {
        switch self {
        case .systemProxy: return AppStrings.text("configs_byedpi_mode_proxy", lang: lang)
        case .tunViaSingBox: return AppStrings.text("configs_byedpi_mode_tun", lang: lang)
        }
    }
}

public struct VpnProfile: Codable, Identifiable, Hashable {
    public var id: String
    public var name: String
    public var protocolType: VpnProtocol
    public var configContent: String
    public var subscriptionId: String?
    public var createdAt: Date
    public var lastLatencyMs: Int?

    public init(
        id: String = UUID().uuidString.replacingOccurrences(of: "-", with: ""),
        name: String,
        protocolType: VpnProtocol,
        configContent: String,
        subscriptionId: String? = nil,
        createdAt: Date = Date(),
        lastLatencyMs: Int? = nil
    ) {
        self.id = id
        self.name = name
        self.protocolType = protocolType
        self.configContent = configContent
        self.subscriptionId = subscriptionId
        self.createdAt = createdAt
        self.lastLatencyMs = lastLatencyMs
    }

    enum CodingKeys: String, CodingKey {
        case id, name, protocolType, configContent, subscriptionId, createdAt
    }

    public func displayName(lang: AppLanguage) -> String {
        if let ms = lastLatencyMs {
            if ms > 0 {
                return "\(name)  [\(protocolType.badge)]  \(AppStrings.format("diag_ms", lang: lang, ms))"
            } else {
                return "\(name)  [\(protocolType.badge)]  \(AppStrings.text("diag_timeout", lang: lang))"
            }
        }
        return "\(name)  [\(protocolType.badge)]"
    }
}

public struct VpnSubscription: Codable, Identifiable, Hashable {
    public var id: String
    public var name: String
    public var url: String
    public var lastUpdated: Date

    public init(
        id: String = UUID().uuidString.replacingOccurrences(of: "-", with: ""),
        name: String,
        url: String,
        lastUpdated: Date = Date()
    ) {
        self.id = id
        self.name = name
        self.url = url
        self.lastUpdated = lastUpdated
    }
}

public struct ByeDpiPreset: Codable, Identifiable, Hashable {
    public var id: String { name }
    public var name: String
    public var arguments: String
    public var isCustom: Bool

    public init(name: String, arguments: String, isCustom: Bool = false) {
        self.name = name
        self.arguments = arguments
        self.isCustom = isCustom
    }
}

public enum GameAction: String, Codable, CaseIterable, Identifiable {
    case byeDpi
    case vpn
    case off
    case ignore

    public var id: String { rawValue }

    public func label(lang: AppLanguage) -> String {
        switch self {
        case .byeDpi: return "ByeDPI"
        case .vpn: return "VPN"
        case .off: return AppStrings.text("games_action_direct", lang: lang)
        case .ignore: return AppStrings.text("games_action_ignore", lang: lang)
        }
    }
}

public struct GameRule: Codable, Identifiable, Hashable {
    public var id: String { executable.lowercased() }
    public var executable: String
    public var displayTitle: String?
    public var action: GameAction
    public var presetName: String?

    public init(
        executable: String,
        displayTitle: String? = nil,
        action: GameAction = .byeDpi,
        presetName: String? = nil
    ) {
        self.executable = executable
        self.displayTitle = displayTitle
        self.action = action
        self.presetName = presetName
    }

    public var displayName: String {
        if let title = displayTitle, !title.trimmingCharacters(in: .whitespaces).isEmpty {
            return "\(title) (\(executable))"
        }
        return executable
    }

    public func actionSummary(lang: AppLanguage) -> String {
        switch action {
        case .off:
            return AppStrings.text("games_action_direct", lang: lang)
        case .vpn:
            return "VPN"
        case .ignore:
            return AppStrings.text("games_action_ignore", lang: lang)
        case .byeDpi:
            if let preset = presetName, !preset.trimmingCharacters(in: .whitespaces).isEmpty {
                return "ByeDPI: \(preset)"
            }
            return AppStrings.text("games_action_default_byedpi", lang: lang)
        }
    }
}

public struct TunnelStats: Equatable {
    public var isUp: Bool
    public var rxBytes: Int64
    public var txBytes: Int64
    public var latestHandshake: Date?
    public var endpoint: String?

    public init(
        isUp: Bool = false,
        rxBytes: Int64 = 0,
        txBytes: Int64 = 0,
        latestHandshake: Date? = nil,
        endpoint: String? = nil
    ) {
        self.isUp = isUp
        self.rxBytes = rxBytes
        self.txBytes = txBytes
        self.latestHandshake = latestHandshake
        self.endpoint = endpoint
    }

    public static func formatBytes(_ bytes: Int64) -> String {
        let value = Double(max(0, bytes))
        let units = ["B", "KB", "MB", "GB", "TB"]
        var scaled = value
        var idx = 0
        while scaled >= 1024 && idx < units.count - 1 {
            scaled /= 1024
            idx += 1
        }
        if idx == 0 {
            return "\(Int(scaled)) B"
        }
        return String(format: "%.1f %@", scaled, units[idx])
    }
}

public enum LogLevel: String, Codable {
    case info = "INFO"
    case warn = "WARN"
    case error = "ERR "
    case process = "PROC"
}

public struct LogEntry: Identifiable, Equatable {
    public let id = UUID()
    public let timestamp: Date
    public let level: LogLevel
    public let message: String

    public init(timestamp: Date = Date(), level: LogLevel, message: String) {
        self.timestamp = timestamp
        self.level = level
        self.message = message
    }

    public var formatted: String {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss"
        return "[\(f.string(from: timestamp))] [\(level.rawValue)] \(message)"
    }
}

public struct AppSettings: Codable, Equatable {
    public var singBoxPath: String
    public var amneziaWgGoPath: String
    public var byeDpiPath: String
    public var byeDpiRoutingMode: ByeDpiRoutingMode
    public var selectedProfileId: String?
    public var profiles: [VpnProfile]
    public var subscriptions: [VpnSubscription]
    public var selectedByeDpiPresetName: String
    public var customByeDpiArguments: String
    public var autoSwitchForGames: Bool
    public var switchFromOffOnGame: Bool
    public var returnToVpnDelaySeconds: Int
    public var gameRules: [GameRule]
    public var startupMode: OperatingMode
    public var startMinimized: Bool
    public var flushDnsOnSwitch: Bool
    public var showStatsOnHome: Bool
    public var autoCheckUpdates: Bool
    public var language: AppLanguage

    public init(
        singBoxPath: String = "",
        amneziaWgGoPath: String = "",
        byeDpiPath: String = "",
        byeDpiRoutingMode: ByeDpiRoutingMode = .systemProxy,
        selectedProfileId: String? = nil,
        profiles: [VpnProfile] = [],
        subscriptions: [VpnSubscription] = [],
        selectedByeDpiPresetName: String = ByeDpiPresets.defaultPresetName,
        customByeDpiArguments: String = "",
        autoSwitchForGames: Bool = true,
        switchFromOffOnGame: Bool = false,
        returnToVpnDelaySeconds: Int = 8,
        gameRules: [GameRule] = [
            GameRule(executable: "cs2_osx64", displayTitle: "Counter-Strike 2", action: .byeDpi),
            GameRule(executable: "dota2", displayTitle: "Dota 2", action: .byeDpi)
        ],
        startupMode: OperatingMode = .off,
        startMinimized: Bool = false,
        flushDnsOnSwitch: Bool = true,
        showStatsOnHome: Bool = true,
        autoCheckUpdates: Bool = true,
        language: AppLanguage = .ru
    ) {
        self.singBoxPath = singBoxPath
        self.amneziaWgGoPath = amneziaWgGoPath
        self.byeDpiPath = byeDpiPath
        self.byeDpiRoutingMode = byeDpiRoutingMode
        self.selectedProfileId = selectedProfileId
        self.profiles = profiles
        self.subscriptions = subscriptions
        self.selectedByeDpiPresetName = selectedByeDpiPresetName
        self.customByeDpiArguments = customByeDpiArguments
        self.autoSwitchForGames = autoSwitchForGames
        self.switchFromOffOnGame = switchFromOffOnGame
        self.returnToVpnDelaySeconds = returnToVpnDelaySeconds
        self.gameRules = gameRules
        self.startupMode = startupMode
        self.startMinimized = startMinimized
        self.flushDnsOnSwitch = flushDnsOnSwitch
        self.showStatsOnHome = showStatsOnHome
        self.autoCheckUpdates = autoCheckUpdates
        self.language = language
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let d = AppSettings()
        self.singBoxPath = try c.decodeIfPresent(String.self, forKey: .singBoxPath) ?? d.singBoxPath
        self.amneziaWgGoPath = try c.decodeIfPresent(String.self, forKey: .amneziaWgGoPath) ?? d.amneziaWgGoPath
        self.byeDpiPath = try c.decodeIfPresent(String.self, forKey: .byeDpiPath) ?? d.byeDpiPath
        self.byeDpiRoutingMode = try c.decodeIfPresent(ByeDpiRoutingMode.self, forKey: .byeDpiRoutingMode) ?? d.byeDpiRoutingMode
        self.selectedProfileId = try c.decodeIfPresent(String.self, forKey: .selectedProfileId)
        self.profiles = try c.decodeIfPresent([VpnProfile].self, forKey: .profiles) ?? []
        self.subscriptions = try c.decodeIfPresent([VpnSubscription].self, forKey: .subscriptions) ?? []
        self.selectedByeDpiPresetName = try c.decodeIfPresent(String.self, forKey: .selectedByeDpiPresetName) ?? d.selectedByeDpiPresetName
        self.customByeDpiArguments = try c.decodeIfPresent(String.self, forKey: .customByeDpiArguments) ?? d.customByeDpiArguments
        self.autoSwitchForGames = try c.decodeIfPresent(Bool.self, forKey: .autoSwitchForGames) ?? d.autoSwitchForGames
        self.switchFromOffOnGame = try c.decodeIfPresent(Bool.self, forKey: .switchFromOffOnGame) ?? d.switchFromOffOnGame
        self.returnToVpnDelaySeconds = max(0, try c.decodeIfPresent(Int.self, forKey: .returnToVpnDelaySeconds) ?? d.returnToVpnDelaySeconds)
        self.gameRules = try c.decodeIfPresent([GameRule].self, forKey: .gameRules) ?? d.gameRules
        self.startupMode = try c.decodeIfPresent(OperatingMode.self, forKey: .startupMode) ?? d.startupMode
        self.startMinimized = try c.decodeIfPresent(Bool.self, forKey: .startMinimized) ?? d.startMinimized
        self.flushDnsOnSwitch = try c.decodeIfPresent(Bool.self, forKey: .flushDnsOnSwitch) ?? d.flushDnsOnSwitch
        self.showStatsOnHome = try c.decodeIfPresent(Bool.self, forKey: .showStatsOnHome) ?? d.showStatsOnHome
        self.autoCheckUpdates = try c.decodeIfPresent(Bool.self, forKey: .autoCheckUpdates) ?? d.autoCheckUpdates
        self.language = try c.decodeIfPresent(AppLanguage.self, forKey: .language) ?? d.language
    }
}
