import CryptoKit
import Foundation

public struct AppVersion: Comparable, Equatable, CustomStringConvertible {
    public let major: Int
    public let minor: Int
    public let patch: Int

    public init(_ major: Int, _ minor: Int, _ patch: Int) {
        self.major = max(0, major)
        self.minor = max(0, minor)
        self.patch = max(0, patch)
    }

    public var description: String { "\(major).\(minor).\(patch)" }

    public static func < (lhs: AppVersion, rhs: AppVersion) -> Bool {
        if lhs.major != rhs.major { return lhs.major < rhs.major }
        if lhs.minor != rhs.minor { return lhs.minor < rhs.minor }
        return lhs.patch < rhs.patch
    }

    public static func parse(_ raw: String) -> AppVersion? {
        var s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty else { return nil }
        if s.hasPrefix("v") || s.hasPrefix("V") { s = String(s.dropFirst()) }
        if let plus = s.firstIndex(of: "+") { s = String(s[..<plus]) }
        if let dash = s.firstIndex(of: "-") { s = String(s[..<dash]) }
        let parts = s.split(separator: ".").compactMap { Int($0) }
        guard !parts.isEmpty else { return nil }
        return AppVersion(
            parts[0],
            parts.count > 1 ? parts[1] : 0,
            parts.count > 2 ? parts[2] : 0
        )
    }
}

public struct AppReleaseInfo: Equatable {
    public let tagName: String
    public let version: AppVersion
    public let releaseNotes: String
    public let htmlUrl: String
    public let assetName: String
    public let downloadUrl: String
    public let sizeBytes: Int64
    public let checksumsUrl: String?
}

public struct AppUpdateCheckResult: Equatable {
    public let currentVersion: AppVersion
    public let latestRelease: AppReleaseInfo?
    public let isUpdateAvailable: Bool
}

public struct AppUpdateProgress: Equatable {
    public let stageKey: String
    public let bytesDownloaded: Int64
    public let totalBytes: Int64?
}

public struct AppUpdateDownloadResult: Equatable {
    public let release: AppReleaseInfo
    public let extractedAppURL: URL
    public let stagingDirectory: URL
    public let checksumVerified: Bool
}

public enum AppUpdater {
    public static let defaultRepository = "listentothesoloist/Relay"
    public static let latestReleaseApiUrl = "https://api.github.com/repos/\(defaultRepository)/releases/latest"
    public static let releasesPageUrl = "https://github.com/\(defaultRepository)/releases/latest"

    public static var currentArchTag: String {
        #if arch(arm64)
        return "arm64"
        #else
        return "x64"
        #endif
    }

    public static func currentAppVersion(bundle: Bundle = .main) -> AppVersion {
        if let shortVer = bundle.infoDictionary?["CFBundleShortVersionString"] as? String,
           let parsed = AppVersion.parse(shortVer) {
            return parsed
        }
        return AppVersion(1, 0, 0)
    }

    public static func parseReleaseJson(_ jsonData: Data, arch: String = currentArchTag) throws -> AppReleaseInfo {
        guard let root = try JSONSerialization.jsonObject(with: jsonData) as? [String: Any] else {
            throw RelayError("Некорректный JSON от GitHub API.")
        }
        guard let tagName = (root["tag_name"] as? String)?.trimmingCharacters(in: .whitespaces), !tagName.isEmpty,
              let version = AppVersion.parse(tagName) else {
            throw RelayError("В ответе GitHub API отсутствует tag_name.")
        }

        let notes = (root["body"] as? String) ?? ""
        var htmlUrl = (root["html_url"] as? String)?.trimmingCharacters(in: .whitespaces) ?? releasesPageUrl
        if !htmlUrl.lowercased().hasPrefix("https://github.com/") {
            htmlUrl = releasesPageUrl
        }

        guard let assets = root["assets"] as? [[String: Any]] else {
            throw RelayError("В релизе \(tagName) отсутствует список файлов.")
        }

        var selectedAsset: (name: String, url: String, size: Int64)?
        var fallbackAsset: (name: String, url: String, size: Int64)?
        var checksumsUrl: String?

        let targetEnding = "-macos-\(arch.lowercased()).zip"

        for asset in assets {
            guard let name = (asset["name"] as? String)?.trimmingCharacters(in: .whitespaces), !name.isEmpty,
                  let url = (asset["browser_download_url"] as? String)?.trimmingCharacters(in: .whitespaces) else {
                continue
            }
            let size = (asset["size"] as? NSNumber)?.int64Value ?? 0

            let lowerName = name.lowercased()
            if checksumsUrl == nil && (lowerName == "checksums.txt" || lowerName == "sha256.txt" || lowerName == "sha256sums.txt") {
                if url.lowercased().hasPrefix("https://") { checksumsUrl = url }
                continue
            }

            if lowerName.hasPrefix("relay-") && lowerName.hasSuffix(targetEnding) {
                guard url.lowercased().hasPrefix("https://") else {
                    throw RelayError("Небезопасный URL загрузки для \(name).")
                }
                selectedAsset = (name, url, size)
            } else if fallbackAsset == nil && lowerName.contains("relay") && lowerName.contains("macos") && lowerName.hasSuffix(".zip") && url.lowercased().hasPrefix("https://") {
                fallbackAsset = (name, url, size)
            }
        }

        guard let chosen = selectedAsset ?? fallbackAsset else {
            throw RelayError("В релизе \(tagName) не найден архив Relay для macOS (\(arch)).")
        }

        return AppReleaseInfo(
            tagName: tagName,
            version: version,
            releaseNotes: notes,
            htmlUrl: htmlUrl,
            assetName: chosen.name,
            downloadUrl: chosen.url,
            sizeBytes: chosen.size,
            checksumsUrl: checksumsUrl
        )
    }

    public static func parseExpectedSha256(checksumsContent: String, assetName: String) -> String? {
        let lines = checksumsContent
            .components(separatedBy: CharacterSet.newlines)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty }
        let targetFile = URL(fileURLWithPath: assetName).lastPathComponent.lowercased()

        for line in lines where !line.hasPrefix("#") {
            let parts = line.split(whereSeparator: { $0 == " " || $0 == "\t" })
            if parts.count == 1 && lines.count == 1 {
                let h = String(parts[0]).lowercased()
                if isValidSha256Hex(h) { return h }
                continue
            }
            guard parts.count >= 2 else { continue }
            let hash = String(parts[0]).lowercased()
            var file = String(parts[1])
            if file.hasPrefix("*") { file = String(file.dropFirst()) }
            guard isValidSha256Hex(hash) else { continue }
            if URL(fileURLWithPath: file).lastPathComponent.lowercased() == targetFile {
                return hash
            }
        }
        return nil
    }

    public static func computeSha256Hex(fileURL: URL) throws -> String {
        let data = try Data(contentsOf: fileURL)
        let digest = SHA256.hash(data: data)
        return digest.map { String(format: "%02x", $0) }.joined()
    }

    public static func firstReleaseNoteLine(_ notes: String, maxLength: Int = 120) -> String {
        for raw in notes.components(separatedBy: CharacterSet.newlines) {
            var line = raw.trimmingCharacters(in: .whitespaces)
            guard !line.isEmpty else { continue }
            while line.hasPrefix("#") { line = line.dropFirst().trimmingCharacters(in: .whitespaces) }
            if line.hasPrefix("- ") || line.hasPrefix("* ") {
                line = String(line.dropFirst(2)).trimmingCharacters(in: .whitespaces)
            }
            guard !line.isEmpty else { continue }
            if line.count > maxLength {
                return String(line.prefix(maxLength - 1)).trimmingCharacters(in: .whitespaces) + "…"
            }
            return line
        }
        return ""
    }

    public static func checkForUpdate(currentVersion: AppVersion, apiUrl: String = latestReleaseApiUrl) async throws -> AppUpdateCheckResult {
        guard let url = URL(string: apiUrl) else {
            throw RelayError("Некорректный URL GitHub API.")
        }
        var req = URLRequest(url: url, timeoutInterval: 20)
        req.setValue("Relay-macOS/\(currentVersion)", forHTTPHeaderField: "User-Agent")
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")

        let (data, resp) = try await URLSession.shared.data(for: req)
        if let http = resp as? HTTPURLResponse {
            if http.statusCode == 404 {
                return AppUpdateCheckResult(currentVersion: currentVersion, latestRelease: nil, isUpdateAvailable: false)
            }
            if !(200...299).contains(http.statusCode) {
                throw RelayError("GitHub API вернул HTTP \(http.statusCode).")
            }
        }

        let release = try parseReleaseJson(data)
        return AppUpdateCheckResult(
            currentVersion: currentVersion,
            latestRelease: release,
            isUpdateAvailable: release.version > currentVersion
        )
    }

    public static func downloadAndStageUpdate(
        release: AppReleaseInfo,
        progress: @escaping (AppUpdateProgress) -> Void
    ) async throws -> AppUpdateDownloadResult {
        guard let url = URL(string: release.downloadUrl) else {
            throw RelayError("Некорректный URL архива обновления.")
        }
        let fm = FileManager.default
        let stagingDir = fm.temporaryDirectory.appendingPathComponent("RelayUpdate-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: stagingDir, withIntermediateDirectories: true)

        let zipURL = stagingDir.appendingPathComponent(release.assetName)
        do {
            try await BinaryDownloadHelper.downloadFile(url: url, to: zipURL, expectedSize: release.sizeBytes > 0 ? release.sizeBytes : nil) { done, total in
                progress(AppUpdateProgress(stageKey: "downloading", bytesDownloaded: done, totalBytes: total))
            }

            var verified = false
            if let checksumsUrlStr = release.checksumsUrl, let sumURL = URL(string: checksumsUrlStr) {
                progress(AppUpdateProgress(stageKey: "verifying", bytesDownloaded: 0, totalBytes: nil))
                var req = URLRequest(url: sumURL, timeoutInterval: 20)
                req.setValue("Relay-macOS/1.0", forHTTPHeaderField: "User-Agent")
                let (sumData, _) = try await URLSession.shared.data(for: req)
                if let sumText = String(data: sumData, encoding: .utf8),
                   let expected = parseExpectedSha256(checksumsContent: sumText, assetName: release.assetName) {
                    let actual = try computeSha256Hex(fileURL: zipURL)
                    if actual != expected {
                        throw RelayError("Контрольная сумма SHA-256 не совпадает (ожидалось \(expected.prefix(12))…, получено \(actual.prefix(12))…).")
                    }
                    verified = true
                }
            }

            progress(AppUpdateProgress(stageKey: "extracting", bytesDownloaded: 0, totalBytes: nil))
            let extractDir = stagingDir.appendingPathComponent("extracted", isDirectory: true)
            try fm.createDirectory(at: extractDir, withIntermediateDirectories: true)
            try BinaryDownloadHelper.runProcess("/usr/bin/ditto", ["-xk", zipURL.path, extractDir.path])

            guard let appURL = BinaryDownloadHelper.findItem(named: "Relay.app", in: extractDir) else {
                throw RelayError("В архиве обновления не найден Relay.app.")
            }

            try? fm.removeItem(at: zipURL)
            return AppUpdateDownloadResult(
                release: release,
                extractedAppURL: appURL,
                stagingDirectory: stagingDir,
                checksumVerified: verified
            )
        } catch {
            try? fm.removeItem(at: stagingDir)
            throw error
        }
    }

    public static func launchSwapScript(oldPid: Int32, stagedAppURL: URL, targetAppURL: URL, stagingDir: URL) throws {
        let script = """
        OLD_PID="$1"
        STAGED="$2"
        TARGET="$3"
        STAGING="$4"
        while kill -0 "$OLD_PID" 2>/dev/null; do
          sleep 0.3
        done
        rm -rf "$TARGET.bak"
        mv "$TARGET" "$TARGET.bak" 2>/dev/null || true
        if ditto "$STAGED" "$TARGET"; then
          xattr -dr com.apple.quarantine "$TARGET" 2>/dev/null || true
          rm -rf "$TARGET.bak"
        else
          mv "$TARGET.bak" "$TARGET" 2>/dev/null || true
        fi
        rm -rf "$STAGING"
        open -n "$TARGET"
        """
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/bin/sh")
        proc.arguments = ["-c", script, "relay-update", "\(oldPid)", stagedAppURL.path, targetAppURL.path, stagingDir.path]
        proc.standardInput = FileHandle.nullDevice
        proc.standardOutput = FileHandle.nullDevice
        proc.standardError = FileHandle.nullDevice
        try proc.run()
    }

    private static func isValidSha256Hex(_ value: String) -> Bool {
        guard value.count == 64 else { return false }
        return value.unicodeScalars.allSatisfy {
            ("0"..."9").contains($0) || ("a"..."f").contains($0)
        }
    }
}
