using System.Diagnostics;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Native;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public sealed class ModeOrchestrator : IDisposable
{
    public const string OfficialAmneziaVpnServiceName = "AmneziaVPN-service";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AwgEngine _awgEngine = new();
    private readonly SingBoxEngine _singBoxEngine = new();
    private readonly IVpnEngine[] _vpnEngines;
    private readonly ZapretEngine _zapretEngine = new();
    private readonly SettingsStore _settingsStore;

    private IVpnEngine? _activeVpnEngine;
    private EngineState _state = EngineState.Off;
    private OperatingMode _activeMode = OperatingMode.Off;
    private string? _lastError;
    private bool _hasConflictingAmneziaVpnService;
    private string? _conflictDescription;
    private DateTimeOffset? _modeStartedAt;
    private string? _activeZapretPresetOverride;

    public event Action<EngineState, OperatingMode, string?>? StateChanged;
    public event Action<LogEntry>? LogAdded;
    public event Action<bool>? ConflictDetected;

    public AppSettings Settings { get; private set; }
    public List<ZapretPreset> ZapretPresets { get; private set; } = [];

    public EngineState State => _state;
    public OperatingMode ActiveMode => _activeMode;
    public string? LastError => _lastError;
    public bool HasConflictingAmneziaVpnService => _hasConflictingAmneziaVpnService;
    public string? ConflictDescription => _conflictDescription;
    public DateTimeOffset? ModeStartedAt => _modeStartedAt;
    public string? ActiveZapretPresetOverride => _activeZapretPresetOverride;

    public ModeOrchestrator(SettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        Settings = _settingsStore.Load();
        RefreshZapretPresets();

        _vpnEngines = [_awgEngine, _singBoxEngine];
        _singBoxEngine.UnexpectedExit += OnVpnUnexpectedExit;
        _zapretEngine.UnexpectedExit += OnZapretUnexpectedExit;
    }

    public void SaveSettings()
    {
        _settingsStore.Save(Settings);
    }

    public void RefreshZapretPresets()
    {
        ZapretPresets = ZapretBatParser.ScanDirectory(Settings.ZapretDirectory, Settings.ZapretGameFilterEnabled);
    }

    public AwgProfile? GetSelectedAwgProfile()
    {
        if (Settings.AwgProfiles.Count == 0) return null;
        return Settings.AwgProfiles.FirstOrDefault(p => p.Id == Settings.SelectedAwgProfileId)
               ?? Settings.AwgProfiles[0];
    }

    public string ResolveActiveZapretArguments(string? presetOverride = null)
    {
        string? targetName = !string.IsNullOrWhiteSpace(presetOverride)
            ? presetOverride.Trim()
            : Settings.SelectedZapretPresetName;

        if (string.Equals(targetName, "Custom", StringComparison.OrdinalIgnoreCase))
            return Settings.CustomZapretArguments;

        var preset = ZapretPresets.FirstOrDefault(p =>
            string.Equals(p.Name, targetName, StringComparison.OrdinalIgnoreCase));

        if (preset is not null)
            return preset.Arguments;

        // Fall back to default selected preset if override was removed/renamed
        if (!string.IsNullOrWhiteSpace(presetOverride)
            && !string.Equals(Settings.SelectedZapretPresetName, targetName, StringComparison.OrdinalIgnoreCase))
        {
            return ResolveActiveZapretArguments(null);
        }

        if (!string.IsNullOrWhiteSpace(Settings.CustomZapretArguments))
            return Settings.CustomZapretArguments;

        return ZapretPresets.FirstOrDefault()?.Arguments ?? string.Empty;
    }

    public async Task InitializeAndSelfHealAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Log(LogLevel.Info, "Запуск самопроверки...");

            bool cleanedSomething = false;

            // Only clean up our OWN leftover tunnel services.
            // Never kill external winws/winws2/sing-box or send STOP to WinDivert while a foreign Zapret is running!
            if (WindowsServiceNative.ServiceExists(AwgEngine.ServiceName)
                || WindowsServiceNative.ServiceExists(AwgEngine.WireGuardServiceName))
            {
                Log(LogLevel.Warn, $"Найден оставшийся туннель {AwgEngine.TunnelName} — останавливаю...");
                await _awgEngine.StopAsync(Settings, ct).ConfigureAwait(false);
                cleanedSomething = true;
            }

            if (cleanedSomething && Settings.FlushDnsOnSwitch)
            {
                DnsNative.FlushResolverCache();
            }

            CheckConflicts();

            SetState(EngineState.Off, OperatingMode.Off, null);
            Log(LogLevel.Info, cleanedSomething ? "Хвост нашего туннеля очищен." : "Готово к работе.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void CheckConflicts()
    {
        var items = new List<string>();

        var official = WindowsServiceNative.GetServiceStatus(OfficialAmneziaVpnServiceName);
        if (official.Exists && official.State == WinServiceState.Running)
        {
            items.Add(OfficialAmneziaVpnServiceName);
        }

        var foreignTunnels = WindowsServiceNative.FindServicesByPrefix(AwgEngine.TunnelServicePrefix)
            .Where(s => !s.Name.Equals(AwgEngine.ServiceName, StringComparison.OrdinalIgnoreCase)
                        && s.State == WinServiceState.Running)
            .ToList();
        foreach (var ft in foreignTunnels)
        {
            items.Add(ft.Name);
        }

        var foreignWgTunnels = WindowsServiceNative.FindServicesByPrefix(AwgEngine.WireGuardTunnelServicePrefix)
            .Where(s => !s.Name.Equals(AwgEngine.WireGuardServiceName, StringComparison.OrdinalIgnoreCase)
                        && s.State == WinServiceState.Running)
            .ToList();
        foreach (var ft in foreignWgTunnels)
        {
            items.Add(ft.Name);
        }

        if (!_singBoxEngine.IsRunning && SingBoxEngine.HasAnySingBoxProcessRunning())
        {
            items.Add("sing-box.exe");
        }

        if (!_zapretEngine.IsRunning)
        {
            var externalZapret = ZapretEngine.GetRunningZapretProcessNames();
            foreach (var procName in externalZapret)
            {
                items.Add(procName);
            }
        }

        foreach (var drv in ZapretEngine.WinDivertServices)
        {
            var drvStatus = WindowsServiceNative.GetServiceStatus(drv);
            if (drvStatus.Exists && drvStatus.State == WinServiceState.StopPending)
            {
                items.Add($"{drv} (завис в STOP_PENDING)");
            }
        }

        bool hasConflict = items.Count > 0;
        string? description = hasConflict
            ? $"Обнаружены конфликтующие процессы/службы: {string.Join(", ", items)}. Нажмите кнопку справа для безопасной остановки."
            : null;

        bool changed = hasConflict != _hasConflictingAmneziaVpnService
                       || !string.Equals(description, _conflictDescription, StringComparison.Ordinal);

        _hasConflictingAmneziaVpnService = hasConflict;
        _conflictDescription = description;

        if (changed)
        {
            ConflictDetected?.Invoke(hasConflict);
            if (hasConflict)
            {
                Log(LogLevel.Warn, description!);
            }
        }
    }

    public Task<bool> SwitchToAsync(OperatingMode target, string reason, CancellationToken ct = default) =>
        SwitchToAsync(target, reason, null, ct);

    public async Task<bool> SwitchToAsync(OperatingMode target, string reason, string? zapretPresetOverride, CancellationToken ct = default)
    {
        string? normalizedOverride = target == OperatingMode.Zapret && !string.IsNullOrWhiteSpace(zapretPresetOverride)
            ? zapretPresetOverride.Trim()
            : null;

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            bool sameMode = _activeMode == target && _state is not EngineState.Error and not EngineState.Switching;
            bool samePreset = target != OperatingMode.Zapret
                              || string.Equals(_activeZapretPresetOverride, normalizedOverride, StringComparison.OrdinalIgnoreCase);

            if (sameMode && samePreset)
            {
                return true;
            }

            Log(LogLevel.Info, normalizedOverride is not null
                ? $"Переключение {_activeMode} -> {target} [{normalizedOverride}] ({reason})"
                : $"Переключение {_activeMode} -> {target} ({reason})");
            SetState(EngineState.Switching, _activeMode, null);

            // 1. Cleanly stop all engines first so zero overlap can occur
            await _zapretEngine.StopAsync(ct).ConfigureAwait(false);
            await ZapretEngine.KillOrphanWinwsProcessesAsync(ct).ConfigureAwait(false);
            await ZapretEngine.StopWinDivertDriversAsync(ct).ConfigureAwait(false);
            await StopAllVpnEnginesAsync(ct).ConfigureAwait(false);
            _activeZapretPresetOverride = null;

            // 2. Flush DNS cache to drop stale socket lookups
            if (Settings.FlushDnsOnSwitch)
            {
                DnsNative.FlushResolverCache();
            }

            // 3. Start target mode
            if (target == OperatingMode.Vpn)
            {
                var profile = GetSelectedAwgProfile()
                    ?? throw new InvalidOperationException("Не добавлен ни один VPN-профиль. Перейдите во вкладку «Конфиги».");

                var engine = _vpnEngines.FirstOrDefault(e => e.Supports(profile.Protocol))
                    ?? throw new NotSupportedException($"Не найден движок для протокола {profile.ProtocolDisplayName}.");

                await engine.StartAsync(
                    Settings,
                    profile,
                    msg => Log(LogLevel.Info, msg),
                    ct).ConfigureAwait(false);

                _activeVpnEngine = engine;
                _modeStartedAt = DateTimeOffset.UtcNow;
                SetState(EngineState.Vpn, OperatingMode.Vpn, null);
                Log(LogLevel.Info, $"VPN подключён ({profile.Name} [{profile.ProtocolBadge}]).");
            }
            else if (target == OperatingMode.Zapret)
            {
                string args = ResolveActiveZapretArguments(normalizedOverride);
                if (string.IsNullOrWhiteSpace(args))
                    throw new InvalidOperationException("Не выбрана стратегия Zapret. Перейдите во вкладку «Конфиги».");

                await _zapretEngine.StartAsync(
                    Settings.ZapretDirectory,
                    args,
                    line => Log(LogLevel.Process, $"[winws] {line}"),
                    ct).ConfigureAwait(false);

                _activeZapretPresetOverride = normalizedOverride;
                _modeStartedAt = DateTimeOffset.UtcNow;
                SetState(EngineState.Zapret, OperatingMode.Zapret, null);
                string presetLabel = normalizedOverride ?? Settings.SelectedZapretPresetName ?? "по умолчанию";
                Log(LogLevel.Info, $"Zapret запущен ({presetLabel}).");
            }
            else
            {
                _modeStartedAt = null;
                SetState(EngineState.Off, OperatingMode.Off, null);
                Log(LogLevel.Info, "Все движки остановлены (Выкл).");
            }

            CheckConflicts();
            return true;
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"Ошибка переключения на {target}: {ex.Message}");

            // Roll back cleanly to Off so nothing stays half-running
            try
            {
                await _zapretEngine.StopAsync(CancellationToken.None).ConfigureAwait(false);
                await ZapretEngine.KillOrphanWinwsProcessesAsync(CancellationToken.None).ConfigureAwait(false);
                await ZapretEngine.StopWinDivertDriversAsync(CancellationToken.None).ConfigureAwait(false);
                await StopAllVpnEnginesAsync(CancellationToken.None).ConfigureAwait(false);
                if (Settings.FlushDnsOnSwitch) DnsNative.FlushResolverCache();
            }
            catch
            {
                // Best effort rollback
            }

            _activeZapretPresetOverride = null;
            _modeStartedAt = null;
            SetState(EngineState.Error, OperatingMode.Off, ex.Message);
            CheckConflicts();
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task EmergencyResetAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Log(LogLevel.Warn, "Аварийный сброс сети и всех процессов...");
            SetState(EngineState.Switching, _activeMode, null);

            await _zapretEngine.StopAsync(ct).ConfigureAwait(false);
            await ZapretEngine.KillOrphanWinwsProcessesAsync(ct).ConfigureAwait(false);
            bool driverStopped = await ZapretEngine.StopWinDivertDriversAsync(ct).ConfigureAwait(false);
            await StopAllVpnEnginesAsync(ct).ConfigureAwait(false);
            await SingBoxEngine.KillOrphanSingBoxProcessesAsync(ct).ConfigureAwait(false);

            bool dnsOk = DnsNative.FlushResolverCache();
            _activeZapretPresetOverride = null;
            _modeStartedAt = null;
            SetState(EngineState.Off, OperatingMode.Off, null);
            CheckConflicts();

            string drvMsg = driverStopped ? "WinDivert остановлен" : "WinDivert пропущен (процесс winws ещё жив)";
            Log(LogLevel.Info, dnsOk
                ? $"Аварийный сброс завершён: туннель, sing-box и winws/winws2 остановлены, {drvMsg}, DNS сброшен."
                : $"Аварийный сброс завершён: туннель, sing-box и winws/winws2 остановлены, {drvMsg}.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopOfficialAmneziaVpnAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Log(LogLevel.Info, "Безопасная остановка конфликтующих процессов и служб...");

            // 1. Kill external winws / winws2 FIRST and wait for exit
            if (!_zapretEngine.IsRunning)
            {
                await ZapretEngine.KillOrphanWinwsProcessesAsync(ct).ConfigureAwait(false);
            }

            // 2. Only stop WinDivert / WinDivert14 after zero winws/winws2 remain
            bool driverStopped = await ZapretEngine.StopWinDivertDriversAsync(ct).ConfigureAwait(false);
            if (!driverStopped)
            {
                Log(LogLevel.Warn, "WinDivert не останавливался, так как процесс winws/winws2 всё ещё активен.");
            }

            // 3. Stop foreign AmneziaWGTunnel$* and WireGuardTunnel$* services
            var foreignTunnels = WindowsServiceNative.FindServicesByPrefix(AwgEngine.TunnelServicePrefix)
                .Where(s => !s.Name.Equals(AwgEngine.ServiceName, StringComparison.OrdinalIgnoreCase))
                .Concat(WindowsServiceNative.FindServicesByPrefix(AwgEngine.WireGuardTunnelServicePrefix)
                    .Where(s => !s.Name.Equals(AwgEngine.WireGuardServiceName, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            foreach (var ft in foreignTunnels)
            {
                if (ft.State != WinServiceState.Stopped)
                {
                    await WindowsServiceNative.StopServiceAsync(ft.Name, TimeSpan.FromSeconds(5), forceKillPidOnTimeout: true, ct).ConfigureAwait(false);
                    Log(LogLevel.Info, $"Остановлен туннель {ft.Name}.");
                }
            }

            if (!_singBoxEngine.IsRunning)
            {
                await SingBoxEngine.KillOrphanSingBoxProcessesAsync(ct).ConfigureAwait(false);
            }

            // 4. Close official AmneziaVPN GUI if running and stop AmneziaVPN-service
            foreach (var proc in Process.GetProcessesByName("AmneziaVPN"))
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(2000);
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }

            await WindowsServiceNative.StopServiceAsync(
                OfficialAmneziaVpnServiceName,
                TimeSpan.FromSeconds(6),
                forceKillPidOnTimeout: true,
                ct).ConfigureAwait(false);

            // 5. Flush DNS and re-check
            DnsNative.FlushResolverCache();
            CheckConflicts();

            Log(LogLevel.Info, _hasConflictingAmneziaVpnService
                ? "Часть конфликтующих служб ещё активна (если WinDivert остался в STOP_PENDING — перезагрузите ПК)."
                : "Все конфликтующие процессы и службы успешно остановлены.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<TunnelStats> QueryVpnStatsAsync(CancellationToken ct = default)
    {
        if (_activeMode != OperatingMode.Vpn || _activeVpnEngine is null)
            return Task.FromResult(new TunnelStats { IsUp = false });

        return _activeVpnEngine.QueryStatsAsync(Settings, ct);
    }

    private async Task StopAllVpnEnginesAsync(CancellationToken ct)
    {
        _activeVpnEngine = null;
        foreach (var engine in _vpnEngines)
        {
            await engine.StopAsync(Settings, ct).ConfigureAwait(false);
        }
    }

    private void OnVpnUnexpectedExit(int exitCode, string diag)
    {
        Log(LogLevel.Error, $"VPN-движок неожиданно завершился (код {exitCode}). {diag}".Trim());
        _activeVpnEngine = null;
        _modeStartedAt = null;
        SetState(EngineState.Error, OperatingMode.Off, $"VPN-движок неожиданно завершился (код {exitCode}).");
        CheckConflicts();
    }

    private void OnZapretUnexpectedExit(int exitCode, string diag)
    {
        Log(LogLevel.Error, $"Процесс Zapret неожиданно завершился (код {exitCode}). {diag}".Trim());
        _modeStartedAt = null;
        SetState(EngineState.Error, OperatingMode.Off, $"Процесс Zapret неожиданно завершился (код {exitCode}).");
        CheckConflicts();
    }

    private void SetState(EngineState state, OperatingMode activeMode, string? error)
    {
        _state = state;
        _activeMode = activeMode;
        _lastError = error;
        StateChanged?.Invoke(state, activeMode, error);
    }

    public void Log(LogLevel level, string message)
    {
        LogAdded?.Invoke(new LogEntry(DateTimeOffset.UtcNow, level, message));
    }

    public void Dispose()
    {
        _singBoxEngine.UnexpectedExit -= OnVpnUnexpectedExit;
        _zapretEngine.UnexpectedExit -= OnZapretUnexpectedExit;
        _zapretEngine.Dispose();
        _singBoxEngine.Dispose();
        _awgEngine.Dispose();
        _gate.Dispose();
    }
}
