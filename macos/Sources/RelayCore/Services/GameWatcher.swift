import Foundation

public final class GameWatcher {
    private let settingsProvider: () -> AppSettings
    private let currentModeProvider: () -> OperatingMode
    private let switchAction: (OperatingMode, String, String?) async -> Void
    private let processNamesProvider: () -> [String]
    private let clock: () -> Date
    private let pollInterval: TimeInterval

    private let lock = NSLock()
    private var timerTask: Task<Void, Never>?
    private var detectedGames: [String] = []
    private var preGameMode: OperatingMode?
    private var activePreset: String?
    private var switchedByWatcher = false
    private var manualOverrideDuringGame = false
    private var allGamesExitedAt: Date?

    public var onDetectedGamesChanged: (([String]) -> Void)?

    public init(
        settingsProvider: @escaping () -> AppSettings,
        currentModeProvider: @escaping () -> OperatingMode,
        switchAction: @escaping (OperatingMode, String, String?) async -> Void,
        processNamesProvider: @escaping () -> [String] = { MacProcessLister.runningProcessNames() },
        clock: @escaping () -> Date = { Date() },
        pollInterval: TimeInterval = 2.0
    ) {
        self.settingsProvider = settingsProvider
        self.currentModeProvider = currentModeProvider
        self.switchAction = switchAction
        self.processNamesProvider = processNamesProvider
        self.clock = clock
        self.pollInterval = pollInterval
    }

    public func start() {
        guard timerTask == nil else { return }
        timerTask = Task { [weak self] in
            while let self = self, !Task.isCancelled {
                try? await Task.sleep(nanoseconds: UInt64(self.pollInterval * 1_000_000_000))
                if Task.isCancelled { break }
                await self.evaluateOnce()
            }
        }
    }

    public func stop() {
        timerTask?.cancel()
        timerTask = nil
    }

    public func notifyManualModeChange() {
        lock.lock()
        if !detectedGames.isEmpty {
            manualOverrideDuringGame = true
        }
        allGamesExitedAt = nil
        lock.unlock()
    }

    public func evaluateOnce() async {
        let settings = settingsProvider()
        var ruleMap: [String: GameRule] = [:]
        for rule in settings.gameRules where rule.action != .ignore {
            let norm = Self.normalizeName(rule.executable)
            if !norm.isEmpty && ruleMap[norm] == nil {
                ruleMap[norm] = rule
            }
        }

        let runningSet = Set(processNamesProvider().map { Self.normalizeName($0) })
        let matchedRules = runningSet
            .compactMap { ruleMap[$0] }
            .sorted { $0.executable.localizedCaseInsensitiveCompare($1.executable) == .orderedAscending }
        let matchedNames = Array(Set(matchedRules.map { $0.displayTitle?.isEmpty == false ? $0.displayTitle! : $0.executable }))
            .sorted { $0.localizedCaseInsensitiveCompare($1) == .orderedAscending }

        var gamesChanged = false
        var desiredMode: OperatingMode?
        var desiredPreset: String?
        var reason = ""

        lock.lock()
        if matchedNames != detectedGames {
            detectedGames = matchedNames
            gamesChanged = true
        }

        if !matchedRules.isEmpty {
            allGamesExitedAt = nil

            if settings.autoSwitchForGames && !manualOverrideDuringGame {
                let winning = Self.selectWinningRule(matchedRules)
                let targetMode: OperatingMode
                switch winning.action {
                case .off: targetMode = .off
                case .vpn: targetMode = .vpn
                default: targetMode = .byeDpi
                }
                let targetPreset: String? = (targetMode == .byeDpi)
                    ? winning.presetName?.trimmingCharacters(in: .whitespaces).nilIfEmpty
                    : nil

                let current = currentModeProvider()
                let shouldSwitch: Bool
                switch targetMode {
                case .off:
                    shouldSwitch = current == .vpn || (switchedByWatcher && current == .byeDpi)
                case .vpn:
                    shouldSwitch = current == .byeDpi
                        || (current == .off && settings.switchFromOffOnGame)
                        || (switchedByWatcher && current != .vpn)
                case .byeDpi:
                    shouldSwitch = current == .vpn
                        || (current == .off && settings.switchFromOffOnGame)
                        || (switchedByWatcher && (current == .off || activePreset?.lowercased() != targetPreset?.lowercased()))
                }

                if shouldSwitch {
                    if !switchedByWatcher {
                        preGameMode = current
                    }
                    switchedByWatcher = true
                    activePreset = targetPreset
                    desiredMode = targetMode
                    desiredPreset = targetPreset
                    reason = winning.displayTitle?.nilIfEmpty ?? matchedNames.joined(separator: ", ")
                }
            }
        } else {
            if manualOverrideDuringGame {
                manualOverrideDuringGame = false
            }

            if switchedByWatcher, let restore = preGameMode {
                if !settings.autoSwitchForGames {
                    switchedByWatcher = false
                    preGameMode = nil
                    activePreset = nil
                    allGamesExitedAt = nil
                } else {
                    let now = clock()
                    if allGamesExitedAt == nil {
                        allGamesExitedAt = now
                    }
                    let elapsed = now.timeIntervalSince(allGamesExitedAt!)
                    let delay = TimeInterval(max(0, settings.returnToVpnDelaySeconds))
                    if elapsed >= delay {
                        switchedByWatcher = false
                        preGameMode = nil
                        activePreset = nil
                        allGamesExitedAt = nil
                        if currentModeProvider() != restore {
                            desiredMode = restore
                            desiredPreset = nil
                            reason = "game closed"
                        }
                    }
                }
            }
        }
        lock.unlock()

        if gamesChanged {
            onDetectedGamesChanged?(matchedNames)
        }
        if let mode = desiredMode {
            await switchAction(mode, reason, desiredPreset)
        }
    }

    public static func normalizeName(_ name: String) -> String {
        var value = name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if value.hasSuffix(".app") {
            value = String(value.dropLast(4))
        }
        if value.hasSuffix(".exe") {
            value = String(value.dropLast(4))
        }
        return value
    }

    private static func selectWinningRule(_ rules: [GameRule]) -> GameRule {
        rules.sorted { a, b in
            let pa = priority(a.action)
            let pb = priority(b.action)
            if pa != pb { return pa < pb }
            let ha = (a.presetName?.trimmingCharacters(in: .whitespaces).isEmpty == false) ? 0 : 1
            let hb = (b.presetName?.trimmingCharacters(in: .whitespaces).isEmpty == false) ? 0 : 1
            if ha != hb { return ha < hb }
            return a.executable.localizedCaseInsensitiveCompare(b.executable) == .orderedAscending
        }.first!
    }

    private static func priority(_ action: GameAction) -> Int {
        switch action {
        case .off: return 0
        case .vpn: return 1
        default: return 2
        }
    }
}

public enum MacProcessLister {
    public static func runningProcessNames() -> [String] {
        let pipe = Pipe()
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/bin/ps")
        proc.arguments = ["-axco", "comm"]
        proc.standardOutput = pipe
        proc.standardError = FileHandle.nullDevice
        do {
            try proc.run()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            proc.waitUntilExit()
            guard let text = String(data: data, encoding: .utf8) else { return [] }
            return text.components(separatedBy: CharacterSet.newlines)
                .map { $0.trimmingCharacters(in: .whitespaces) }
                .filter { !$0.isEmpty && $0.lowercased() != "comm" }
        } catch {
            return []
        }
    }
}

private extension String {
    var nilIfEmpty: String? {
        let t = trimmingCharacters(in: .whitespacesAndNewlines)
        return t.isEmpty ? nil : t
    }
}
