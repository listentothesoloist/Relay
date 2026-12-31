import Foundation

public struct DownloadProgress: Equatable {
    public let stage: String
    public let bytesDownloaded: Int64
    public let totalBytes: Int64?

    public init(stage: String, bytesDownloaded: Int64, totalBytes: Int64?) {
        self.stage = stage
        self.bytesDownloaded = bytesDownloaded
        self.totalBytes = totalBytes
    }
}

public struct DownloadResult: Equatable {
    public let tagName: String
    public let binaryPath: String

    public init(tagName: String, binaryPath: String) {
        self.tagName = tagName
        self.binaryPath = binaryPath
    }
}

public struct ReleaseAsset: Equatable {
    public let tagName: String
    public let assetName: String
    public let downloadUrl: String
    public let sizeBytes: Int64
}

public enum BinaryDownloadHelper {
    public static func downloadFile(
        url: URL,
        to destinationURL: URL,
        expectedSize: Int64? = nil,
        progress: @escaping (Int64, Int64?) -> Void
    ) async throws {
        let delegate = FileDownloadDelegate(expectedSize: expectedSize, onProgress: progress)
        let session = URLSession(configuration: .default, delegate: delegate, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }

        let tempFileURL = try await delegate.download(using: session, url: url)
        let fm = FileManager.default
        if fm.fileExists(atPath: destinationURL.path) {
            try? fm.removeItem(at: destinationURL)
        }
        try fm.moveItem(at: tempFileURL, to: destinationURL)
    }

    public static func runProcess(_ launchPath: String, _ arguments: [String]) throws {
        let errPipe = Pipe()
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: launchPath)
        proc.arguments = arguments
        proc.standardOutput = FileHandle.nullDevice
        proc.standardError = errPipe
        try proc.run()
        proc.waitUntilExit()
        if proc.terminationStatus != 0 {
            let errData = errPipe.fileHandleForReading.readDataToEndOfFile()
            let errText = String(data: errData, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            throw RelayError("Команда \(launchPath) завершилась с кодом \(proc.terminationStatus): \(errText)")
        }
    }

    public static func makeExecutableAndUnquarantine(_ fileURL: URL) {
        try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: fileURL.path)
        try? runProcess("/usr/bin/xattr", ["-d", "com.apple.quarantine", fileURL.path])
    }

    public static func findItem(named name: String, in directory: URL) -> URL? {
        let fm = FileManager.default
        guard let enumerator = fm.enumerator(
            at: directory,
            includingPropertiesForKeys: nil,
            options: [.skipsHiddenFiles]
        ) else {
            return nil
        }
        for case let url as URL in enumerator {
            if url.lastPathComponent.caseInsensitiveCompare(name) == .orderedSame {
                return url
            }
        }
        return nil
    }

    public static func fetchGitHubLatestRelease(apiUrl: String) async throws -> Data {
        guard let url = URL(string: apiUrl) else {
            throw RelayError("Некорректный URL GitHub API.")
        }
        var req = URLRequest(url: url, timeoutInterval: 20)
        req.setValue("Relay-macOS/1.0", forHTTPHeaderField: "User-Agent")
        req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")

        let (data, resp) = try await URLSession.shared.data(for: req)
        if let http = resp as? HTTPURLResponse, !(200...299).contains(http.statusCode) {
            throw RelayError("GitHub API вернул HTTP \(http.statusCode).")
        }
        return data
    }

    public static var currentArch: String {
        #if arch(arm64)
        return "arm64"
        #else
        return "amd64"
        #endif
    }
}

private final class FileDownloadDelegate: NSObject, URLSessionDownloadDelegate {
    private let expectedSize: Int64?
    private let onProgress: (Int64, Int64?) -> Void
    private var continuation: CheckedContinuation<URL, Error>?
    private var lastReportTime: TimeInterval = 0
    private var activeTask: URLSessionDownloadTask?
    private var savedTempURL: URL?

    init(expectedSize: Int64?, onProgress: @escaping (Int64, Int64?) -> Void) {
        self.expectedSize = expectedSize
        self.onProgress = onProgress
    }

    func download(using session: URLSession, url: URL) async throws -> URL {
        var req = URLRequest(url: url, timeoutInterval: 600)
        req.setValue("Relay-macOS/1.0", forHTTPHeaderField: "User-Agent")
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { cont in
                self.continuation = cont
                let task = session.downloadTask(with: req)
                self.activeTask = task
                task.resume()
            }
        } onCancel: {
            self.activeTask?.cancel()
        }
    }

    func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didWriteData bytesWritten: Int64,
        totalBytesWritten: Int64,
        totalBytesExpectedToWrite: Int64
    ) {
        let now = Date().timeIntervalSinceReferenceDate
        if now - lastReportTime >= 0.1 {
            lastReportTime = now
            let total = totalBytesExpectedToWrite > 0 ? totalBytesExpectedToWrite : expectedSize
            onProgress(totalBytesWritten, total)
        }
    }

    func urlSession(
        _ session: URLSession,
        downloadTask: URLSessionDownloadTask,
        didFinishDownloadingTo location: URL
    ) {
        let fm = FileManager.default
        let copyURL = fm.temporaryDirectory.appendingPathComponent("relay-dl-\(UUID().uuidString)")
        do {
            try fm.copyItem(at: location, to: copyURL)
            savedTempURL = copyURL
        } catch {
            continuation?.resume(throwing: error)
            continuation = nil
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        if let error {
            if let savedTempURL { try? FileManager.default.removeItem(at: savedTempURL) }
            continuation?.resume(throwing: error)
            continuation = nil
            return
        }
        if let http = task.response as? HTTPURLResponse, !(200...299).contains(http.statusCode) {
            if let savedTempURL { try? FileManager.default.removeItem(at: savedTempURL) }
            continuation?.resume(throwing: RelayError("Ошибка скачивания (HTTP \(http.statusCode))."))
            continuation = nil
            return
        }
        if let savedTempURL {
            continuation?.resume(returning: savedTempURL)
            continuation = nil
        } else {
            continuation?.resume(throwing: RelayError("Не удалось сохранить скачанный файл."))
            continuation = nil
        }
    }
}

public enum SingBoxDownloader {
    public static let latestReleaseApiUrl = "https://api.github.com/repos/SagerNet/sing-box/releases/latest"

    public static var defaultInstallPath: String {
        SettingsStore.binDirectory.appendingPathComponent("sing-box").path
    }

    public static func selectAsset(from releaseJson: Data, arch: String = BinaryDownloadHelper.currentArch) throws -> ReleaseAsset {
        guard let root = try JSONSerialization.jsonObject(with: releaseJson) as? [String: Any] else {
            throw RelayError("Пустой ответ от GitHub API.")
        }
        let tagName = (root["tag_name"] as? String) ?? "latest"
        guard let assets = root["assets"] as? [[String: Any]] else {
            throw RelayError("В релизе sing-box \(tagName) отсутствует список файлов.")
        }

        let targetArch = arch.lowercased() == "arm64" ? "arm64" : "amd64"
        let suffix = "-darwin-\(targetArch).tar.gz"

        for asset in assets {
            guard let name = asset["name"] as? String,
                  name.lowercased().hasPrefix("sing-box-"),
                  name.lowercased().hasSuffix(suffix),
                  !name.lowercased().contains("legacy"),
                  let url = asset["browser_download_url"] as? String,
                  url.lowercased().hasPrefix("https://") else {
                continue
            }
            let size = (asset["size"] as? NSNumber)?.int64Value ?? 0
            return ReleaseAsset(tagName: tagName, assetName: name, downloadUrl: url, sizeBytes: size)
        }

        throw RelayError("В релизе sing-box \(tagName) не найден архив для macOS (\(targetArch)).")
    }

    public static func downloadLatest(
        targetPath: String? = nil,
        progress: @escaping (DownloadProgress) -> Void
    ) async throws -> DownloadResult {
        let destURL = URL(fileURLWithPath: (targetPath?.isEmpty == false ? targetPath! : defaultInstallPath))
        let binDir = destURL.deletingLastPathComponent()
        let fm = FileManager.default
        try fm.createDirectory(at: binDir, withIntermediateDirectories: true)

        progress(DownloadProgress(stage: "GitHub...", bytesDownloaded: 0, totalBytes: nil))
        let json = try await BinaryDownloadHelper.fetchGitHubLatestRelease(apiUrl: latestReleaseApiUrl)
        let asset = try selectAsset(from: json)

        let tempDir = fm.temporaryDirectory.appendingPathComponent("relay-sb-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: tempDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tempDir) }

        let archiveURL = tempDir.appendingPathComponent(asset.assetName)
        guard let dlURL = URL(string: asset.downloadUrl) else {
            throw RelayError("Некорректный URL загрузки sing-box.")
        }

        let stage = "sing-box \(asset.tagName)"
        try await BinaryDownloadHelper.downloadFile(url: dlURL, to: archiveURL, expectedSize: asset.sizeBytes > 0 ? asset.sizeBytes : nil) { done, total in
            progress(DownloadProgress(stage: stage, bytesDownloaded: done, totalBytes: total))
        }

        progress(DownloadProgress(stage: "Распаковка...", bytesDownloaded: 0, totalBytes: nil))
        let extractDir = tempDir.appendingPathComponent("extract", isDirectory: true)
        try fm.createDirectory(at: extractDir, withIntermediateDirectories: true)
        try BinaryDownloadHelper.runProcess("/usr/bin/tar", ["-xzf", archiveURL.path, "-C", extractDir.path])

        guard let extractedBin = BinaryDownloadHelper.findItem(named: "sing-box", in: extractDir) else {
            throw RelayError("В архиве sing-box не найден бинарный файл sing-box.")
        }

        if fm.fileExists(atPath: destURL.path) {
            try? fm.removeItem(at: destURL)
        }
        try fm.copyItem(at: extractedBin, to: destURL)
        BinaryDownloadHelper.makeExecutableAndUnquarantine(destURL)

        return DownloadResult(tagName: asset.tagName, binaryPath: destURL.path)
    }
}

public enum ByeDpiDownloader {
    public static let latestReleaseApiUrl = "https://api.github.com/repos/\(AppUpdater.defaultRepository)/releases/latest"

    public static var defaultInstallPath: String {
        SettingsStore.binDirectory.appendingPathComponent("ciadpi").path
    }

    public static func selectAsset(from releaseJson: Data, arch: String = BinaryDownloadHelper.currentArch) throws -> ReleaseAsset {
        guard let root = try JSONSerialization.jsonObject(with: releaseJson) as? [String: Any] else {
            throw RelayError("Пустой ответ от GitHub API.")
        }
        let tagName = (root["tag_name"] as? String) ?? "latest"
        guard let assets = root["assets"] as? [[String: Any]] else {
            throw RelayError("В релизе \(tagName) отсутствует список файлов.")
        }

        let targetArch = arch.lowercased() == "arm64" ? "arm64" : "amd64"
        let exactName = "ciadpi-darwin-\(targetArch).tar.gz"
        let archKeywords = targetArch == "arm64"
            ? ["arm64", "aarch64", "apple-silicon"]
            : ["x86_64", "amd64", "x64"]

        var fallbackMacAsset: ReleaseAsset?

        for asset in assets {
            guard let name = asset["name"] as? String,
                  let url = asset["browser_download_url"] as? String,
                  url.lowercased().hasPrefix("https://") else {
                continue
            }
            let lower = name.lowercased()
            let size = (asset["size"] as? NSNumber)?.int64Value ?? 0
            let candidate = ReleaseAsset(tagName: tagName, assetName: name, downloadUrl: url, sizeBytes: size)

            if lower == exactName {
                return candidate
            }

            let isByeDpi = lower.contains("ciadpi") || lower.contains("byedpi")
            let isMac = lower.contains("darwin") || lower.contains("macos") || lower.contains("osx")
            let isArchive = lower.hasSuffix(".tar.gz") || lower.hasSuffix(".tgz") || lower.hasSuffix(".zip")
            guard isByeDpi && isMac && isArchive else { continue }

            if archKeywords.contains(where: { lower.contains($0) }) {
                return candidate
            }
            if lower.contains("universal") || fallbackMacAsset == nil {
                fallbackMacAsset = candidate
            }
        }

        if let fallbackMacAsset {
            return fallbackMacAsset
        }

        throw RelayError("В релизе \(tagName) не найден бинарник ByeDPI (ciadpi) для macOS (\(targetArch)).")
    }

    public static func downloadLatest(
        targetPath: String? = nil,
        progress: @escaping (DownloadProgress) -> Void
    ) async throws -> DownloadResult {
        let destURL = URL(fileURLWithPath: (targetPath?.isEmpty == false ? targetPath! : defaultInstallPath))
        let binDir = destURL.deletingLastPathComponent()
        let fm = FileManager.default
        try fm.createDirectory(at: binDir, withIntermediateDirectories: true)

        progress(DownloadProgress(stage: "GitHub...", bytesDownloaded: 0, totalBytes: nil))
        let json = try await BinaryDownloadHelper.fetchGitHubLatestRelease(apiUrl: latestReleaseApiUrl)
        let asset = try selectAsset(from: json)

        let tempDir = fm.temporaryDirectory.appendingPathComponent("relay-byedpi-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: tempDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tempDir) }

        let archiveURL = tempDir.appendingPathComponent(asset.assetName)
        guard let dlURL = URL(string: asset.downloadUrl) else {
            throw RelayError("Некорректный URL загрузки ByeDPI.")
        }

        let stage = "ByeDPI \(asset.tagName)"
        try await BinaryDownloadHelper.downloadFile(url: dlURL, to: archiveURL, expectedSize: asset.sizeBytes > 0 ? asset.sizeBytes : nil) { done, total in
            progress(DownloadProgress(stage: stage, bytesDownloaded: done, totalBytes: total))
        }

        progress(DownloadProgress(stage: "Распаковка...", bytesDownloaded: 0, totalBytes: nil))
        let extractDir = tempDir.appendingPathComponent("extract", isDirectory: true)
        try fm.createDirectory(at: extractDir, withIntermediateDirectories: true)

        if asset.assetName.lowercased().hasSuffix(".zip") {
            try BinaryDownloadHelper.runProcess("/usr/bin/ditto", ["-xk", archiveURL.path, extractDir.path])
        } else {
            try BinaryDownloadHelper.runProcess("/usr/bin/tar", ["-xzf", archiveURL.path, "-C", extractDir.path])
        }

        guard let extractedBin = BinaryDownloadHelper.findItem(named: "ciadpi", in: extractDir)
                ?? findFirstExecutableCandidate(in: extractDir) else {
            throw RelayError("В архиве ByeDPI не найден бинарный файл ciadpi.")
        }

        if fm.fileExists(atPath: destURL.path) {
            try? fm.removeItem(at: destURL)
        }
        try fm.copyItem(at: extractedBin, to: destURL)
        BinaryDownloadHelper.makeExecutableAndUnquarantine(destURL)

        return DownloadResult(tagName: asset.tagName, binaryPath: destURL.path)
    }

    private static func findFirstExecutableCandidate(in dir: URL) -> URL? {
        let fm = FileManager.default
        guard let enumerator = fm.enumerator(at: dir, includingPropertiesForKeys: [.isRegularFileKey], options: [.skipsHiddenFiles]) else {
            return nil
        }
        for case let url as URL in enumerator {
            let name = url.lastPathComponent.lowercased()
            if name.contains("ciadpi") || name == "byedpi" {
                return url
            }
        }
        return nil
    }
}

public enum AmneziaWgDownloader {
    public static let latestReleaseApiUrl = "https://api.github.com/repos/\(AppUpdater.defaultRepository)/releases/latest"

    public static var defaultInstallPath: String {
        SettingsStore.binDirectory.appendingPathComponent("amneziawg-go").path
    }

    public static func selectAsset(from releaseJson: Data, arch: String = BinaryDownloadHelper.currentArch) throws -> ReleaseAsset {
        guard let root = try JSONSerialization.jsonObject(with: releaseJson) as? [String: Any],
              let assets = root["assets"] as? [[String: Any]] else {
            throw RelayError("Некорректный ответ от GitHub API.")
        }

        let tagName = (root["tag_name"] as? String) ?? "latest"
        let targetArch = arch.lowercased() == "arm64" ? "arm64" : "amd64"
        let exactName = "amneziawg-go-darwin-\(targetArch).tar.gz"
        let archKeywords = targetArch == "arm64" ? ["arm64", "aarch64"] : ["amd64", "x86_64", "x64"]

        for asset in assets {
            guard let name = asset["name"] as? String,
                  let url = asset["browser_download_url"] as? String,
                  url.lowercased().hasPrefix("https://") else { continue }
            let lower = name.lowercased()
            let size = (asset["size"] as? NSNumber)?.int64Value ?? 0

            if lower == exactName {
                return ReleaseAsset(tagName: tagName, assetName: name, downloadUrl: url, sizeBytes: size)
            }

            let isAwg = lower.contains("amneziawg-go")
            let isMac = lower.contains("darwin") || lower.contains("macos")
            let isArchive = lower.hasSuffix(".tar.gz") || lower.hasSuffix(".zip")
            if isAwg && isMac && isArchive && archKeywords.contains(where: { lower.contains($0) }) {
                return ReleaseAsset(tagName: tagName, assetName: name, downloadUrl: url, sizeBytes: size)
            }
        }

        throw RelayError("В релизе \(tagName) не найден бинарник amneziawg-go для macOS (\(targetArch)).")
    }

    public static func downloadLatest(
        targetPath: String? = nil,
        progress: @escaping (DownloadProgress) -> Void
    ) async throws -> DownloadResult {
        let destURL = URL(fileURLWithPath: (targetPath?.isEmpty == false ? targetPath! : defaultInstallPath))
        let binDir = destURL.deletingLastPathComponent()
        let fm = FileManager.default
        try fm.createDirectory(at: binDir, withIntermediateDirectories: true)

        progress(DownloadProgress(stage: "GitHub...", bytesDownloaded: 0, totalBytes: nil))
        let json = try await BinaryDownloadHelper.fetchGitHubLatestRelease(apiUrl: latestReleaseApiUrl)
        let asset = try selectAsset(from: json)
        guard let dlURL = URL(string: asset.downloadUrl) else {
            throw RelayError("Некорректный URL загрузки amneziawg-go.")
        }

        let tempDir = fm.temporaryDirectory.appendingPathComponent("relay-awg-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: tempDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tempDir) }

        let archiveURL = tempDir.appendingPathComponent(asset.assetName)
        let stage = "amneziawg-go \(asset.tagName)"
        try await BinaryDownloadHelper.downloadFile(url: dlURL, to: archiveURL, expectedSize: asset.sizeBytes > 0 ? asset.sizeBytes : nil) { done, total in
            progress(DownloadProgress(stage: stage, bytesDownloaded: done, totalBytes: total))
        }

        let extractDir = tempDir.appendingPathComponent("extract", isDirectory: true)
        try fm.createDirectory(at: extractDir, withIntermediateDirectories: true)
        if asset.assetName.lowercased().hasSuffix(".zip") {
            try BinaryDownloadHelper.runProcess("/usr/bin/ditto", ["-xk", archiveURL.path, extractDir.path])
        } else {
            try BinaryDownloadHelper.runProcess("/usr/bin/tar", ["-xzf", archiveURL.path, "-C", extractDir.path])
        }

        guard let bin = BinaryDownloadHelper.findItem(named: "amneziawg-go", in: extractDir) else {
            throw RelayError("В архиве не найден бинарник amneziawg-go.")
        }

        if fm.fileExists(atPath: destURL.path) { try? fm.removeItem(at: destURL) }
        try fm.copyItem(at: bin, to: destURL)
        BinaryDownloadHelper.makeExecutableAndUnquarantine(destURL)
        return DownloadResult(tagName: asset.tagName, binaryPath: destURL.path)
    }
}
