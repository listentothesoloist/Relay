import Foundation

public final class ModeOrchestrator {
    public let settingsStore: SettingsStore
    public private(set) var settings: AppSettings
    public private(set) var state: EngineState = .off
    public private(set) var activeMode: OperatingMode = .off
    public private(set) var lastError: String?
    public private(set) var modeStartedAt: Date?

    public var onStateChanged: ((EngineState, OperatingMode, String?) -> Void)?
    public var onLogAdded: ((LogEntry) -> Void)?

    private let singBoxEngine = SingBoxEngine()
    private let amneziaWgEngine = AmneziaWgEngine()
    private let byeDpiEngine = ByeDpiEngine()
    private var isBusy = false

    public init(settingsStore: SettingsStore = SettingsStore()) {
        self.settingsStore = settingsStore
        self.settings = settingsStore.load()
    }

    public func updateSettings(_ block: (inout AppSettings) -> Void) {
        block(&settings)
        settingsStore.save(settings)
    }

    public func selectedProfile() -> VpnProfile? {
        if let id = settings.selectedProfileId,
           let match = settings.profiles.first(where: { $0.id == id }) {
            return match
        }
        return settings.profiles.first
    }

    public func log(_ level: LogLevel, _ message: String) {
        onLogAdded?(LogEntry(level: level, message: message))
    }

    private func setState(_ newState: EngineState, mode: OperatingMode, error: String? = nil) {
        self.state = newState
        self.activeMode = mode
        self.lastError = error
        if newState == .vpn || newState == .byeDpi {
            if modeStartedAt == nil { modeStartedAt = Date() }
        } else {
            modeStartedAt = nil
        }
        onStateChanged?(newState, mode, error)
    }

    public func switchTo(_ target: OperatingMode, source: String, byeDpiPresetOverride: String? = nil) async {
        guard !isBusy else { return }
        isBusy = true
        defer { isBusy = false }

        let lang = settings.language
        let previous = activeMode
        log(.info, AppStrings.format("log_switching", lang: lang, previous.label(lang: lang), target.label(lang: lang), source))
        setState(.switching, mode: target)

        do {
            await stopAllEngines()

            switch target {
            case .off:
                if settings.flushDnsOnSwitch { MacNetworkHelper.flushDnsCache() }
                setState(.off, mode: .off)
                log(.info, AppStrings.format("log_switched", lang: lang, target.label(lang: lang)))

            case .vpn:
                guard let profile = selectedProfile() else {
                    throw RelayError(lang == .en ? "No VPN profile selected. Import one in Configs." : "Не выбран профиль VPN. Импортируйте его на вкладке «Конфиги».")
                }
                if profile.protocolType.usesSingBox {
                    try await singBoxEngine.start(binaryPath: settings.singBoxPath, profile: profile) { [weak self] msg in
                        self?.log(.process, msg)
                    }
                } else {
                    try await amneziaWgEngine.start(binaryPath: settings.amneziaWgGoPath, profile: profile) { [weak self] msg in
                        self?.log(.process, msg)
                    }
                }
                if settings.flushDnsOnSwitch { MacNetworkHelper.flushDnsCache() }
                modeStartedAt = Date()
                setState(.vpn, mode: .vpn)
                log(.info, AppStrings.format("log_switched", lang: lang, target.label(lang: lang)))

            case .byeDpi:
                let presetName = byeDpiPresetOverride ?? settings.selectedByeDpiPresetName
                let args = ByeDpiPresets.resolveArguments(presetName: presetName, customArguments: settings.customByeDpiArguments)
                try await byeDpiEngine.start(
                    binaryPath: settings.byeDpiPath,
                    arguments: args,
                    routingMode: settings.byeDpiRoutingMode,
                    singBoxPath: settings.singBoxPath
                ) { [weak self] msg in
                    self?.log(.process, msg)
                }
                if settings.flushDnsOnSwitch { MacNetworkHelper.flushDnsCache() }
                modeStartedAt = Date()
                setState(.byeDpi, mode: .byeDpi)
                log(.info, AppStrings.format("log_switched", lang: lang, target.label(lang: lang)))
            }
        } catch {
            await stopAllEngines()
            let msg = error.localizedDescription
            log(.error, AppStrings.format("log_switch_error", lang: lang, msg))
            setState(.error, mode: .off, error: msg)
        }
    }

    public func emergencyReset() async {
        guard !isBusy else { return }
        isBusy = true
        defer { isBusy = false }

        let lang = settings.language
        log(.warn, AppStrings.text("log_reset_start", lang: lang))
        setState(.switching, mode: .off)

        await stopAllEngines()
        MacNetworkHelper.setSocksProxy(enabled: false)
        MacNetworkHelper.flushDnsCache()
        _ = try? MacNetworkHelper.runShell("/usr/bin/killall -TERM ciadpi 2>/dev/null || true")

        setState(.off, mode: .off)
        log(.info, AppStrings.text("log_reset_done", lang: lang))
    }

    public func queryStats() async -> TunnelStats {
        switch state {
        case .vpn:
            if let profile = selectedProfile(), profile.protocolType.usesSingBox {
                return await singBoxEngine.queryStats()
            }
            return amneziaWgEngine.queryStats()
        case .byeDpi:
            return await byeDpiEngine.queryStats()
        default:
            return TunnelStats(isUp: false)
        }
    }

    private func stopAllEngines() async {
        await byeDpiEngine.stop()
        await singBoxEngine.stop()
        await amneziaWgEngine.stop()
    }
}
