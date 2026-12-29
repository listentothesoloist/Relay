using System.Diagnostics;
using VpnZapretSwitcher.Core.Models;

namespace VpnZapretSwitcher.Core.Services;

public sealed class GameWatcherService : IDisposable
{
    private readonly Func<IEnumerable<string>> _processNameProvider;
    private readonly Func<OperatingMode> _currentModeProvider;
    private readonly Func<OperatingMode, string, string?, Task> _switchModeAction;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _pollInterval;

    private readonly object _lock = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    private IReadOnlyList<string> _detectedGames = [];
    private OperatingMode? _preGameMode;
    private string? _activeWatcherPreset;
    private bool _switchedByWatcher;
    private bool _manualOverrideDuringGame;
    private DateTimeOffset? _allGamesExitedAt;

    public event Action<IReadOnlyList<string>>? DetectedGamesChanged;

    public IReadOnlyList<string> DetectedGames
    {
        get { lock (_lock) return _detectedGames; }
    }

    public GameWatcherService(
        Func<AppSettings> settingsProvider,
        Func<OperatingMode> currentModeProvider,
        Func<OperatingMode, string, Task> switchModeAction,
        Func<IEnumerable<string>>? processNameProvider = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? pollInterval = null)
        : this(
            settingsProvider,
            currentModeProvider,
            (mode, reason, _) => switchModeAction(mode, reason),
            processNameProvider,
            clock,
            pollInterval)
    {
    }

    public GameWatcherService(
        Func<AppSettings> settingsProvider,
        Func<OperatingMode> currentModeProvider,
        Func<OperatingMode, string, string?, Task> switchModeAction,
        Func<IEnumerable<string>>? processNameProvider = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? pollInterval = null)
    {
        _settingsProvider = settingsProvider;
        _currentModeProvider = currentModeProvider;
        _switchModeAction = switchModeAction;
        _processNameProvider = processNameProvider ?? GetRunningProcessNames;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(2);
    }

    public void Start()
    {
        if (_loopTask is not null) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    public void NotifyManualModeChange()
    {
        lock (_lock)
        {
            if (_detectedGames.Count > 0)
            {
                _manualOverrideDuringGame = true;
            }
            _allGamesExitedAt = null;
        }
    }

    /// <summary>
    /// Executes a single detection & state-transition tick. Exposed publicly for deterministic testing.
    /// </summary>
    public async Task EvaluateOnceAsync()
    {
        var settings = _settingsProvider();
        var ruleMap = BuildActiveRuleMap(settings);

        var matchedRules = _processNameProvider()
            .Select(NormalizeProcessName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(ruleMap.ContainsKey)
            .Select(norm => ruleMap[norm])
            .OrderBy(r => r.Executable, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var runningMatches = matchedRules
            .Select(r => NormalizeProcessName(r.Executable) + ".exe")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        bool gamesChanged;
        OperatingMode? desiredSwitch = null;
        string? desiredPreset = null;
        string switchReason = string.Empty;

        lock (_lock)
        {
            gamesChanged = !runningMatches.SequenceEqual(_detectedGames, StringComparer.OrdinalIgnoreCase);
            if (gamesChanged)
            {
                _detectedGames = runningMatches;
            }

            if (matchedRules.Count > 0)
            {
                _allGamesExitedAt = null;

                if (settings.AutoSwitchForGames && !_manualOverrideDuringGame)
                {
                    var winningRule = SelectWinningRule(matchedRules);
                    var targetMode = winningRule.Action switch
                    {
                        GameAction.Off => OperatingMode.Off,
                        GameAction.Vpn => OperatingMode.Vpn,
                        _ => OperatingMode.Zapret
                    };
                    string? targetPreset = targetMode == OperatingMode.Zapret && !string.IsNullOrWhiteSpace(winningRule.ZapretPresetName)
                        ? winningRule.ZapretPresetName.Trim()
                        : null;

                    var currentMode = _currentModeProvider();
                    bool shouldSwitch;

                    if (targetMode == OperatingMode.Off)
                    {
                        shouldSwitch = currentMode == OperatingMode.Vpn
                                       || (_switchedByWatcher && currentMode == OperatingMode.Zapret);
                    }
                    else if (targetMode == OperatingMode.Vpn)
                    {
                        shouldSwitch = currentMode == OperatingMode.Zapret
                                       || (currentMode == OperatingMode.Off && settings.SwitchToZapretFromOffOnGame)
                                       || (_switchedByWatcher && currentMode != OperatingMode.Vpn);
                    }
                    else
                    {
                        shouldSwitch = currentMode == OperatingMode.Vpn
                                       || (currentMode == OperatingMode.Off && settings.SwitchToZapretFromOffOnGame)
                                       || (_switchedByWatcher && (currentMode == OperatingMode.Off
                                           || !string.Equals(_activeWatcherPreset, targetPreset, StringComparison.OrdinalIgnoreCase)));
                    }

                    if (shouldSwitch)
                    {
                        if (!_switchedByWatcher)
                        {
                            _preGameMode = currentMode;
                        }

                        _switchedByWatcher = true;
                        _activeWatcherPreset = targetPreset;
                        desiredSwitch = targetMode;
                        desiredPreset = targetPreset;
                        string label = !string.IsNullOrWhiteSpace(winningRule.DisplayTitle)
                            ? winningRule.DisplayTitle
                            : string.Join(", ", runningMatches);
                        switchReason = $"обнаружена игра: {label}";
                    }
                }
            }
            else
            {
                if (_manualOverrideDuringGame)
                {
                    _manualOverrideDuringGame = false;
                }

                if (_switchedByWatcher && _preGameMode is not null)
                {
                    if (!settings.AutoSwitchForGames)
                    {
                        _switchedByWatcher = false;
                        _preGameMode = null;
                        _activeWatcherPreset = null;
                        _allGamesExitedAt = null;
                    }
                    else
                    {
                        var now = _clock();
                        _allGamesExitedAt ??= now;
                        var delay = TimeSpan.FromSeconds(Math.Max(0, settings.ReturnToVpnDelaySeconds));

                        if (now - _allGamesExitedAt.Value >= delay)
                        {
                            var restore = _preGameMode.Value;
                            _switchedByWatcher = false;
                            _preGameMode = null;
                            _activeWatcherPreset = null;
                            _allGamesExitedAt = null;

                            if (_currentModeProvider() != restore)
                            {
                                desiredSwitch = restore;
                                desiredPreset = null;
                                switchReason = "все игры закрыты";
                            }
                        }
                    }
                }
            }
        }

        if (gamesChanged)
        {
            DetectedGamesChanged?.Invoke(runningMatches);
        }

        if (desiredSwitch is not null)
        {
            await _switchModeAction(desiredSwitch.Value, switchReason, desiredPreset).ConfigureAwait(false);
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_pollInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await EvaluateOnceAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Never crash background watcher loop
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    private static Dictionary<string, GameRule> BuildActiveRuleMap(AppSettings settings)
    {
        var map = new Dictionary<string, GameRule>(StringComparer.OrdinalIgnoreCase);

        if (settings.GameRules is { Count: > 0 })
        {
            foreach (var rule in settings.GameRules)
            {
                if (rule.Action == GameAction.Ignore) continue;
                string norm = NormalizeProcessName(rule.Executable);
                if (norm.Length > 0 && !map.ContainsKey(norm))
                {
                    map[norm] = rule;
                }
            }
            return map;
        }

        foreach (var entry in settings.GameExecutables)
        {
            string norm = NormalizeProcessName(entry);
            if (norm.Length > 0 && !map.ContainsKey(norm))
            {
                map[norm] = new GameRule
                {
                    Executable = norm + ".exe",
                    Action = GameAction.Zapret
                };
            }
        }

        return map;
    }

    private static GameRule SelectWinningRule(List<GameRule> matchedRules)
    {
        // Priority: 1) Off (direct/clean channel for anti-cheat), 2) Vpn, 3) Zapret with explicit preset, 4) Zapret default, 5) alphabetical
        return matchedRules
            .OrderBy(r => r.Action switch
            {
                GameAction.Off => 0,
                GameAction.Vpn => 1,
                _ => 2
            })
            .ThenBy(r => !string.IsNullOrWhiteSpace(r.ZapretPresetName) ? 0 : 1)
            .ThenBy(r => r.Executable, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    public static string NormalizeProcessName(string exeOrName)
    {
        string trimmed = exeOrName.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];
        return trimmed;
    }

    private static IEnumerable<string> GetRunningProcessNames()
    {
        var names = new List<string>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                names.Add(proc.ProcessName);
            }
            catch
            {
                // Ignore inaccessible processes
            }
            finally
            {
                proc.Dispose();
            }
        }
        return names;
    }

    public void Dispose()
    {
        _cts?.Cancel();
        try { _loopTask?.Wait(1000); } catch { }
        _cts?.Dispose();
        _cts = null;
        _loopTask = null;
    }
}
