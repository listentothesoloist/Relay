import Foundation

public struct SteamGameInfo: Identifiable, Hashable {
    public var id: String { appId }
    public var appId: String
    public var name: String
    public var executable: String
    public var appPath: String

    public init(appId: String, name: String, executable: String, appPath: String) {
        self.appId = appId
        self.name = name
        self.executable = executable
        self.appPath = appPath
    }
}

public enum SteamScanner {
    public static func defaultSteamRoot() -> URL {
        URL(fileURLWithPath: NSHomeDirectory())
            .appendingPathComponent("Library/Application Support/Steam", isDirectory: true)
    }

    public static func parseLibraryFoldersVdf(_ content: String) -> [String] {
        var paths: [String] = []
        let pattern = #""path"\s+"([^"]+)""#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: []) else { return [] }
        let ns = content as NSString
        for match in regex.matches(in: content, range: NSRange(location: 0, length: ns.length)) {
            if match.numberOfRanges >= 2 {
                let raw = ns.substring(with: match.range(at: 1))
                let unescaped = raw.replacingOccurrences(of: "\\\\", with: "\\")
                if !paths.contains(unescaped) {
                    paths.append(unescaped)
                }
            }
        }
        return paths
    }

    public static func parseAppManifestAcf(_ content: String) -> (name: String?, installDir: String?) {
        func extract(_ key: String) -> String? {
            let pattern = "\"\(key)\"\\s+\"([^\"]+)\""
            guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { return nil }
            let ns = content as NSString
            guard let match = regex.firstMatch(in: content, range: NSRange(location: 0, length: ns.length)),
                  match.numberOfRanges >= 2 else { return nil }
            return ns.substring(with: match.range(at: 1))
        }
        return (extract("name"), extract("installdir"))
    }

    public static func scanInstalledGames(steamRoot: URL = defaultSteamRoot()) -> [SteamGameInfo] {
        let fm = FileManager.default
        let primaryApps = steamRoot.appendingPathComponent("steamapps", isDirectory: true)
        var libraries: [URL] = []

        let vdfURL = primaryApps.appendingPathComponent("libraryfolders.vdf")
        if let vdf = try? String(contentsOf: vdfURL, encoding: .utf8) {
            for lib in parseLibraryFoldersVdf(vdf) {
                libraries.append(URL(fileURLWithPath: lib).appendingPathComponent("steamapps", isDirectory: true))
            }
        }
        if !libraries.contains(primaryApps) {
            libraries.insert(primaryApps, at: 0)
        }

        var games: [SteamGameInfo] = []
        var seenAppIds: Set<String> = []

        for lib in libraries {
            guard let entries = try? fm.contentsOfDirectory(at: lib, includingPropertiesForKeys: nil) else { continue }
            for file in entries where file.lastPathComponent.hasPrefix("appmanifest_") && file.pathExtension == "acf" {
                let appId = file.deletingPathExtension().lastPathComponent.replacingOccurrences(of: "appmanifest_", with: "")
                guard !seenAppIds.contains(appId),
                      let acf = try? String(contentsOf: file, encoding: .utf8) else { continue }

                let parsed = parseAppManifestAcf(acf)
                guard let name = parsed.name,
                      let installDir = parsed.installDir,
                      !name.lowercased().contains("steamworks common redistributables") else { continue }

                let gameDir = lib.appendingPathComponent("common/\(installDir)", isDirectory: true)
                guard fm.fileExists(atPath: gameDir.path) else { continue }

                if let appBundle = findPrimaryAppBundle(in: gameDir) {
                    let bundleName = appBundle.deletingPathExtension().lastPathComponent
                    seenAppIds.insert(appId)
                    games.append(SteamGameInfo(
                        appId: appId,
                        name: name,
                        executable: bundleName,
                        appPath: appBundle.path
                    ))
                }
            }
        }

        return games.sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    private static func findPrimaryAppBundle(in directory: URL) -> URL? {
        let fm = FileManager.default
        guard let items = try? fm.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil, options: [.skipsHiddenFiles]) else {
            return nil
        }
        let apps = items.filter { $0.pathExtension.lowercased() == "app" }
        return apps.first { !$0.lastPathComponent.lowercased().contains("launcher") && !$0.lastPathComponent.lowercased().contains("crash") }
            ?? apps.first
    }
}
