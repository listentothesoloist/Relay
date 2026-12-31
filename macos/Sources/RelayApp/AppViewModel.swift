import AppKit
import Foundation
import RelayCore
import ServiceManagement
import SwiftUI

enum SidebarTab: String, CaseIterable, Identifiable {
    case home, games, configs, settings, logs
    var id: String { rawValue }

    var icon: String {
        switch self {
        case .home: return "house.fill"
        case .games: return "gamecontroller.fill"
        case .configs: return "slider.horizontal.3"
        case .settings: return "gearshape.fill"
        case .logs: return "terminal.fill"
        }
    }

    var titleKey: String {
        switch self {
        case .home: return "nav_home"
        case .games: return "nav_games"
        case .configs: return "nav_configs"
        case .settings: return "nav_settings"
        case .logs: return "nav_logs"
        }
    }
}

@MainActor
final class AppViewModel: ObservableObject {
    let orchestrator = ModeOrchestrator()
    private var gameWatcher: GameWatcher?
    private var statsTask: Task<Void, Never>?

    @Published var selectedTab: SidebarTab = .home
    @Published var settings: AppSettings
    @Published var engineState: EngineState = .off
    @Published var activeMode: OperatingMode = .off
    @Published var lastError: String?
    @Published var modeStartedAt: Date?
    @Published var stats: TunnelStats = TunnelStats()
    @Published var detectedGames: [String] = []
    @Published var logs: [LogEntry] = []

    @Published var isPinging = false
    @Published var isUpdatingSubs = false
    @Published var isDownloadingSingBox = false
    @Published var singBoxDownloadStatus: String?
    @Published var isDownloadingByeDpi = false
    @Published var byeDpiDownloadStatus: String?
    @Published var isDownloadingAwg = false
    @Published var awgDownloadStatus: String?

    @Published var availableUpdate: AppReleaseInfo?
    @Published var showUpdateBanner = false
    @Published var isCheckingUpdates = false
    @Published var isDownloadingUpdate = false
    @Published var updateProgressText: String?
    @Published var updateStatusKey: String?
    @Published var updateStatusArg: String?
    @Published var updateStatusIsError = false
    @Published var updateStatusIsOk = false

    @Published var launchAtLogin = false
    @Published var alertTitle: String?
    @Published var alertMessage: String?

    @Published var showImportSheet = false
    @Published var showSteamSheet = false
    @Published var showRunningAppsSheet = false

    private var updateTask: Task<Void, Never>?

    var lang: AppLanguage { settings.language }

    func t(_ key: String) -> String { AppStrings.text(key, lang: lang) }
    func tf(_ key: String, _ args: CVarArg...) -> String {
        String(format: t(key), locale: Locale(identifier: lang == .en ? "en_US" : "ru_RU"), arguments: args)
    }

    init() {
        self.settings = orchestrator.settings
        self.launchAtLogin = Self.isLaunchAtLoginEnabled()

        orchestrator.onStateChanged = { [weak self] state, mode, error in
            Task { @MainActor in
                self?.engineState = state
                self?.activeMode = mode
                self?.lastError = error
                self?.modeStartedAt = self?.orchestrator.modeStartedAt
                if state == .off || state == .error {
                    self?.stats = TunnelStats(isUp: false)
                }
            }
        }

        orchestrator.onLogAdded = { [weak self] entry in
            Task { @MainActor in
                guard let self else { return }
                self.logs.append(entry)
                if self.logs.count > 500 {
                    self.logs.removeFirst(self.logs.count - 500)
                }
            }
        }

        let watcher = GameWatcher(
            settingsProvider: { [weak self] in self?.orchestrator.settings ?? AppSettings() },
            currentModeProvider: { [weak self] in self?.orchestrator.activeMode ?? .off },
            switchAction: { [weak self] target, reason, preset in
                guard let self else { return }
                await self.orchestrator.switchTo(target, source: reason, byeDpiPresetOverride: preset)
            }
        )
        watcher.onDetectedGamesChanged = { [weak self] games in
            Task { @MainActor in
                self?.detectedGames = games
            }
        }
        self.gameWatcher = watcher
        watcher.start()

        startStatsLoop()
        orchestrator.log(.info, t("log_ready"))

        if settings.startupMode != .off {
            Task { await orchestrator.switchTo(settings.startupMode, source: t("source_startup")) }
        }

        if settings.autoCheckUpdates {
            Task {
                try? await Task.sleep(nanoseconds: 3_000_000_000)
                await checkForUpdates(userInitiated: false)
            }
        }
    }

    func saveSettings(_ update: (inout AppSettings) -> Void) {
        orchestrator.updateSettings(update)
        settings = orchestrator.settings
    }

    func selectedProfile() -> VpnProfile? {
        if let id = settings.selectedProfileId,
           let p = settings.profiles.first(where: { $0.id == id }) {
            return p
        }
        return settings.profiles.first
    }

    func switchModeFromUser(_ mode: OperatingMode, sourceKey: String) {
        gameWatcher?.notifyManualModeChange()
        Task {
            await orchestrator.switchTo(mode, source: t(sourceKey))
        }
    }

    func emergencyReset() {
        gameWatcher?.notifyManualModeChange()
        Task {
            await orchestrator.emergencyReset()
        }
    }

    func shutdownForQuit() async {
        gameWatcher?.stop()
        statsTask?.cancel()
        await orchestrator.switchTo(.off, source: t("source_exit"))
    }

    private func startStatsLoop() {
        statsTask = Task { [weak self] in
            while let self, !Task.isCancelled {
                try? await Task.sleep(nanoseconds: 1_000_000_000)
                if Task.isCancelled { break }
                if self.settings.showStatsOnHome && (self.engineState == .vpn || self.engineState == .byeDpi) {
                    let s = await self.orchestrator.queryStats()
                    self.stats = s
                }
            }
        }
    }

    // MARK: - Profile Import, Subscriptions, Ping

    func importFromFile() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = []
        panel.title = t("configs_import_file")

        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let content = try String(contentsOf: url, encoding: .utf8)
            let fallbackName = url.deletingPathExtension().lastPathComponent
            let imported = try ProxyUriParser.parseImportText(content, fallbackName: fallbackName)
            addProfiles(imported)
        } catch {
            showAlert(title: t("configs_import_error"), message: error.localizedDescription)
        }
    }

    func importTextOrSubscription(_ rawText: String) async -> String? {
        let trimmed = rawText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return t("configs_import_error") }

        if SubscriptionService.isSubscriptionUrl(trimmed) {
            do {
                let subId = UUID().uuidString.replacingOccurrences(of: "-", with: "")
                let res = try await SubscriptionService.fetchSubscription(urlString: trimmed, subscriptionId: subId)
                saveSettings { s in
                    s.subscriptions.append(VpnSubscription(id: subId, name: res.suggestedName, url: trimmed))
                    s.profiles.append(contentsOf: res.profiles)
                    if s.selectedProfileId == nil {
                        s.selectedProfileId = res.profiles.first?.id
                    }
                }
                orchestrator.log(.info, tf("log_sub_imported", res.suggestedName, res.profiles.count))
                return nil
            } catch {
                return error.localizedDescription
            }
        }

        do {
            let imported = try ProxyUriParser.parseImportText(trimmed)
            addProfiles(imported)
            return nil
        } catch {
            return error.localizedDescription
        }
    }

    private func addProfiles(_ imported: [VpnProfile]) {
        saveSettings { s in
            s.profiles.append(contentsOf: imported)
            if s.selectedProfileId == nil || !s.profiles.contains(where: { $0.id == s.selectedProfileId }) {
                s.selectedProfileId = imported.first?.id
            }
        }
        for p in imported {
            orchestrator.log(.info, tf("log_profile_imported", p.name, p.protocolType.badge))
        }
    }

    func deleteProfile(id: String) {
        saveSettings { s in
            s.profiles.removeAll { $0.id == id }
            if s.selectedProfileId == id {
                s.selectedProfileId = s.profiles.first?.id
            }
        }
    }

    func pingAllProfiles() {
        guard !isPinging, !settings.profiles.isEmpty else { return }
        isPinging = true
        let list = settings.profiles

        Task {
            var results: [String: Int] = [:]
            await withTaskGroup(of: (String, Int).self) { group in
                for profile in list {
                    group.addTask {
                        let ms = await NetworkDiagnostics.pingProfile(profile)
                        return (profile.id, ms)
                    }
                }
                for await (id, ms) in group {
                    results[id] = ms
                }
            }

            var updated = settings.profiles
            var reachable = 0
            for i in updated.indices {
                if let ms = results[updated[i].id] {
                    updated[i].lastLatencyMs = ms
                    if ms > 0 { reachable += 1 }
                }
            }
            settings.profiles = updated
            orchestrator.log(.info, tf("log_ping_done", reachable, updated.count))
            isPinging = false
        }
    }

    func refreshSubscriptions() {
        guard !isUpdatingSubs, !settings.subscriptions.isEmpty else { return }
        isUpdatingSubs = true
        let subs = settings.subscriptions
        let prevName = selectedProfile()?.name

        Task {
            var total = 0
            for sub in subs {
                do {
                    let res = try await SubscriptionService.fetchSubscription(urlString: sub.url, subscriptionId: sub.id)
                    saveSettings { s in
                        if let idx = s.subscriptions.firstIndex(where: { $0.id == sub.id }) {
                            s.subscriptions[idx].lastUpdated = Date()
                            if s.subscriptions[idx].name.isEmpty { s.subscriptions[idx].name = res.suggestedName }
                        }
                        s.profiles.removeAll { $0.subscriptionId == sub.id }
                        s.profiles.append(contentsOf: res.profiles)
                    }
                    total += res.profiles.count
                    orchestrator.log(.info, tf("log_sub_updated", sub.name, res.profiles.count))
                } catch {
                    orchestrator.log(.error, tf("log_sub_error", sub.name, error.localizedDescription))
                }
            }

            if let prevName, let match = settings.profiles.first(where: { $0.name.caseInsensitiveCompare(prevName) == .orderedSame }) {
                saveSettings { $0.selectedProfileId = match.id }
            } else if selectedProfile() == nil {
                saveSettings { $0.selectedProfileId = $0.profiles.first?.id }
            }

            if total == 0 {
                showAlert(title: t("configs_subscriptions"), message: t("configs_subs_failed"))
            }
            isUpdatingSubs = false
        }
    }

    // MARK: - Binary Downloads

    func downloadSingBox() {
        guard !isDownloadingSingBox else { return }
        if activeMode == .vpn && selectedProfile()?.protocolType.usesSingBox == true {
            showAlert(title: "sing-box", message: t("configs_busy_vpn"))
            return
        }
        isDownloadingSingBox = true
        singBoxDownloadStatus = "● GitHub..."

        Task {
            do {
                let res = try await SingBoxDownloader.downloadLatest(targetPath: settings.singBoxPath) { p in
                    Task { @MainActor in
                        self.singBoxDownloadStatus = self.formatProgress(p)
                    }
                }
                saveSettings { $0.singBoxPath = res.binaryPath }
                singBoxDownloadStatus = nil
                orchestrator.log(.info, tf("log_downloaded", "sing-box", res.tagName, res.binaryPath))
            } catch {
                singBoxDownloadStatus = nil
                orchestrator.log(.error, tf("log_download_error", "sing-box", error.localizedDescription))
                showAlert(title: t("configs_download_error"), message: error.localizedDescription)
            }
            isDownloadingSingBox = false
        }
    }

    func downloadByeDpi() {
        guard !isDownloadingByeDpi else { return }
        if activeMode == .byeDpi {
            showAlert(title: "ByeDPI", message: t("configs_busy_byedpi"))
            return
        }
        isDownloadingByeDpi = true
        byeDpiDownloadStatus = "● GitHub..."

        Task {
            do {
                let res = try await ByeDpiDownloader.downloadLatest(targetPath: settings.byeDpiPath) { p in
                    Task { @MainActor in
                        self.byeDpiDownloadStatus = self.formatProgress(p)
                    }
                }
                saveSettings { $0.byeDpiPath = res.binaryPath }
                byeDpiDownloadStatus = nil
                orchestrator.log(.info, tf("log_downloaded", "ByeDPI", res.tagName, res.binaryPath))
            } catch {
                byeDpiDownloadStatus = nil
                orchestrator.log(.error, tf("log_download_error", "ByeDPI", error.localizedDescription))
                showAlert(title: t("configs_download_error"), message: error.localizedDescription)
            }
            isDownloadingByeDpi = false
        }
    }

    func downloadAmneziaWg() {
        guard !isDownloadingAwg else { return }
        if activeMode == .vpn && selectedProfile()?.protocolType.usesSingBox == false {
            showAlert(title: "AmneziaWG", message: t("configs_busy_vpn"))
            return
        }
        isDownloadingAwg = true
        awgDownloadStatus = "● GitHub..."

        Task {
            do {
                let res = try await AmneziaWgDownloader.downloadLatest(targetPath: settings.amneziaWgGoPath) { p in
                    Task { @MainActor in
                        self.awgDownloadStatus = self.formatProgress(p)
                    }
                }
                saveSettings { $0.amneziaWgGoPath = res.binaryPath }
                awgDownloadStatus = nil
                orchestrator.log(.info, tf("log_downloaded", "amneziawg-go", res.tagName, res.binaryPath))
            } catch {
                awgDownloadStatus = nil
                orchestrator.log(.warn, tf("log_download_error", "amneziawg-go", error.localizedDescription))
                showAlert(title: "AmneziaWG", message: t("configs_awg_hint_install"))
            }
            isDownloadingAwg = false
        }
    }

    func browseBinary(title: String, onPicked: (String) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.showsHiddenFiles = true
        panel.title = title
        if panel.runModal() == .OK, let url = panel.url {
            onPicked(url.path)
        }
    }

    private func formatProgress(_ p: DownloadProgress) -> String {
        if let total = p.totalBytes, total > 0 {
            let pct = min(100.0, max(0.0, Double(p.bytesDownloaded) / Double(total) * 100.0))
            let curMb = Double(p.bytesDownloaded) / (1024.0 * 1024.0)
            let totMb = Double(total) / (1024.0 * 1024.0)
            return tf("configs_download_progress", p.stage, pct, curMb, totMb)
        }
        return "● \(p.stage)"
    }

    // MARK: - Games

    func addGameFromFile() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = true
        panel.allowsMultipleSelection = false
        panel.title = t("games_add_app_title")
        if panel.runModal() == .OK, let url = panel.url {
            let name = url.deletingPathExtension().lastPathComponent
            addGameRule(executable: name, title: name)
        }
    }

    func addGameRule(executable: String, title: String?) {
        let trimmed = executable.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        let norm = GameWatcher.normalizeName(trimmed)
        saveSettings { s in
            if !s.gameRules.contains(where: { GameWatcher.normalizeName($0.executable) == norm }) {
                s.gameRules.append(GameRule(executable: trimmed, displayTitle: title, action: .byeDpi))
            }
        }
    }

    // MARK: - Launch at Login

    func toggleLaunchAtLogin(_ enabled: Bool) {
        if #available(macOS 13.0, *) {
            do {
                if enabled {
                    try SMAppService.mainApp.register()
                } else {
                    try SMAppService.mainApp.unregister()
                }
                launchAtLogin = Self.isLaunchAtLoginEnabled()
            } catch {
                launchAtLogin = Self.isLaunchAtLoginEnabled()
                showAlert(title: t("settings_autostart_error"), message: error.localizedDescription)
            }
        }
    }

    private static func isLaunchAtLoginEnabled() -> Bool {
        if #available(macOS 13.0, *) {
            return SMAppService.mainApp.status == .enabled
        }
        return false
    }

    // MARK: - Auto-Updater

    func checkForUpdates(userInitiated: Bool) async {
        guard !isCheckingUpdates, !isDownloadingUpdate else { return }
        isCheckingUpdates = true
        if userInitiated {
            updateStatusKey = "settings_checking_updates"
            updateStatusArg = nil
            updateStatusIsError = false
            updateStatusIsOk = false
        }

        do {
            let current = AppUpdater.currentAppVersion()
            let res = try await AppUpdater.checkForUpdate(currentVersion: current)
            if res.isUpdateAvailable, let rel = res.latestRelease {
                availableUpdate = rel
                showUpdateBanner = true
                updateStatusKey = "settings_update_available"
                updateStatusArg = rel.tagName
                updateStatusIsError = false
                updateStatusIsOk = true
                orchestrator.log(.info, tf("log_update_available", rel.tagName, "v\(current)"))
            } else if res.latestRelease == nil {
                availableUpdate = nil
                showUpdateBanner = false
                updateStatusKey = "settings_no_releases"
                updateStatusArg = nil
                updateStatusIsError = false
                updateStatusIsOk = false
            } else {
                availableUpdate = nil
                showUpdateBanner = false
                updateStatusKey = "settings_up_to_date"
                updateStatusArg = nil
                updateStatusIsError = false
                updateStatusIsOk = true
                if userInitiated {
                    orchestrator.log(.info, tf("log_update_up_to_date", "v\(current)"))
                }
            }
        } catch {
            orchestrator.log(userInitiated ? .warn : .info, tf("log_update_check_failed", error.localizedDescription))
            if userInitiated {
                updateStatusKey = "settings_update_error"
                updateStatusArg = nil
                updateStatusIsError = true
                updateStatusIsOk = false
            }
        }
        isCheckingUpdates = false
    }

    func installUpdate() {
        if isDownloadingUpdate {
            updateTask?.cancel()
            return
        }
        guard let release = availableUpdate else { return }

        let bundleURL = Bundle.main.bundleURL
        guard bundleURL.pathExtension.lowercased() == "app" else {
            showAlert(title: t("settings_updates_title"), message: t("update_not_bundle"))
            openUrl(release.htmlUrl)
            return
        }

        isDownloadingUpdate = true
        showUpdateBanner = true

        updateTask = Task {
            do {
                let res = try await AppUpdater.downloadAndStageUpdate(release: release) { p in
                    Task { @MainActor in
                        switch p.stageKey {
                        case "verifying":
                            self.updateProgressText = "● \(self.t("update_verifying"))"
                        case "extracting":
                            self.updateProgressText = "● \(self.t("update_extracting"))"
                        default:
                            if let total = p.totalBytes, total > 0 {
                                let pct = min(100.0, max(0.0, Double(p.bytesDownloaded) / Double(total) * 100.0))
                                let curMb = Double(p.bytesDownloaded) / (1024.0 * 1024.0)
                                let totMb = Double(total) / (1024.0 * 1024.0)
                                self.updateProgressText = self.tf("configs_download_progress", self.tf("update_downloading", release.tagName), pct, curMb, totMb)
                            } else {
                                self.updateProgressText = "● \(self.tf("update_downloading", release.tagName))"
                            }
                        }
                    }
                }

                orchestrator.log(.info, tf("log_update_applying", release.tagName, res.checksumVerified ? "OK" : "—"))
                updateProgressText = t("update_restarting")

                gameWatcher?.stop()
                statsTask?.cancel()
                await orchestrator.switchTo(.off, source: t("source_update"))

                try AppUpdater.launchSwapScript(
                    oldPid: ProcessInfo.processInfo.processIdentifier,
                    stagedAppURL: res.extractedAppURL,
                    targetAppURL: bundleURL,
                    stagingDir: res.stagingDirectory
                )

                NSApp.terminate(nil)
            } catch is CancellationError {
                updateProgressText = nil
                isDownloadingUpdate = false
            } catch {
                updateProgressText = nil
                isDownloadingUpdate = false
                orchestrator.log(.error, tf("log_update_failed", error.localizedDescription))
                showAlert(title: t("update_error_title"), message: tf("update_error_msg", error.localizedDescription))
            }
        }
    }

    func openUrl(_ urlString: String) {
        if let url = URL(string: urlString) {
            NSWorkspace.shared.open(url)
        }
    }

    func showAlert(title: String, message: String) {
        alertTitle = title
        alertMessage = message
    }
}
