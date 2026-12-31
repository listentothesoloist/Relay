import Foundation

public final class SettingsStore {
    public let settingsURL: URL

    public static var appSupportDirectory: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent("Library/Application Support")
        return base.appendingPathComponent("Relay", isDirectory: true)
    }

    public static var binDirectory: URL {
        appSupportDirectory.appendingPathComponent("bin", isDirectory: true)
    }

    public static var runtimeDirectory: URL {
        appSupportDirectory.appendingPathComponent("runtime", isDirectory: true)
    }

    public init(customSettingsURL: URL? = nil) {
        self.settingsURL = customSettingsURL
            ?? SettingsStore.appSupportDirectory.appendingPathComponent("settings.json")
    }

    public func load() -> AppSettings {
        var settings: AppSettings
        if let data = try? Data(contentsOf: settingsURL),
           let decoded = try? makeDecoder().decode(AppSettings.self, from: data) {
            settings = decoded
        } else {
            settings = AppSettings()
        }

        if settings.singBoxPath.trimmingCharacters(in: .whitespaces).isEmpty,
           let found = Self.findBinary(names: ["sing-box"]) {
            settings.singBoxPath = found
        }
        if settings.byeDpiPath.trimmingCharacters(in: .whitespaces).isEmpty,
           let found = Self.findBinary(names: ["ciadpi", "byedpi"]) {
            settings.byeDpiPath = found
        }
        if settings.amneziaWgGoPath.trimmingCharacters(in: .whitespaces).isEmpty,
           let found = Self.findBinary(names: ["amneziawg-go", "wireguard-go"]) {
            settings.amneziaWgGoPath = found
        }

        settings.returnToVpnDelaySeconds = max(0, settings.returnToVpnDelaySeconds)
        return settings
    }

    public func save(_ settings: AppSettings) {
        let dir = settingsURL.deletingLastPathComponent()
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)

        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        encoder.dateEncodingStrategy = .iso8601

        guard let data = try? encoder.encode(settings) else { return }
        let tempURL = settingsURL.appendingPathExtension("tmp")
        do {
            try data.write(to: tempURL, options: .atomic)
            if FileManager.default.fileExists(atPath: settingsURL.path) {
                _ = try FileManager.default.replaceItemAt(settingsURL, withItemAt: tempURL)
            } else {
                try FileManager.default.moveItem(at: tempURL, to: settingsURL)
            }
        } catch {
            try? FileManager.default.removeItem(at: tempURL)
        }
    }

    public static func findBinary(names: [String]) -> String? {
        let searchDirs = [
            binDirectory.path,
            "/opt/homebrew/bin",
            "/usr/local/bin",
            "/Applications/AmneziaVPN.app/Contents/MacOS",
            "/Applications/AmneziaWG.app/Contents/MacOS"
        ]
        let fm = FileManager.default
        for name in names {
            for dir in searchDirs {
                let candidate = "\(dir)/\(name)"
                if fm.isExecutableFile(atPath: candidate) {
                    return candidate
                }
            }
        }
        return nil
    }

    private func makeDecoder() -> JSONDecoder {
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        return decoder
    }
}
