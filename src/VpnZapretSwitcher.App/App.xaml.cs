using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Threading;
using VpnZapretSwitcher.App.Localization;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.App;

public partial class App : System.Windows.Application
{
    private const string MutexName = @"Global\VpnZapretSwitcher_SingleInstance";
    private const string ShowEventName = @"Global\VpnZapretSwitcher_ShowWindow";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcCts;

    private ModeOrchestrator? _orchestrator;
    private GameWatcherService? _gameWatcher;
    private TrayIconManager? _trayIcon;
    private GlobalHotkeyManager? _hotkeyManager;
    private MainWindow? _mainWindow;
    private bool _isShuttingDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        _singleInstanceMutex = new Mutex(true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ShowEventName);
                evt.Set();
            }
            catch
            {
                // Ignore if event isn't ready yet
            }
            Shutdown();
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        StartShowWindowListener();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        var settingsStore = new SettingsStore();
        _orchestrator = new ModeOrchestrator(settingsStore);
        Loc.Apply(_orchestrator.Settings.Language);

        _trayIcon = new TrayIconManager();
        _trayIcon.ModeSelected += mode => _ = SwitchModeFromUserAsync(mode, Loc.Get("Source_Tray"));
        _trayIcon.AutoSwitchToggled += enabled =>
        {
            _orchestrator.Settings.AutoSwitchForGames = enabled;
            _orchestrator.SaveSettings();
            _mainWindow?.RefreshSettingsUi();
            _trayIcon.UpdateState(_orchestrator.State, _orchestrator.ActiveMode, enabled);
        };
        _trayIcon.EmergencyResetRequested += () => _ = _orchestrator.EmergencyResetAsync();
        _trayIcon.OpenWindowRequested += ShowMainWindow;
        _trayIcon.ExitRequested += () => _ = ExitApplicationAsync();

        _mainWindow = new MainWindow(_orchestrator, this);
        MainWindow = _mainWindow;

        _hotkeyManager = new GlobalHotkeyManager(_mainWindow);
        _hotkeyManager.HotkeyPressed += OnGlobalHotkeyPressed;
        _hotkeyManager.SetEnabled(_orchestrator.Settings.GlobalHotkeyEnabled);

        _orchestrator.StateChanged += OnOrchestratorStateChanged;

        _gameWatcher = new GameWatcherService(
            settingsProvider: () => _orchestrator.Settings,
            currentModeProvider: () => _orchestrator.ActiveMode,
            switchModeAction: async (target, reason, presetOverride) =>
            {
                await _orchestrator.SwitchToAsync(target, reason, presetOverride);
                Dispatcher.Invoke(() =>
                {
                    var (title, msg) = target switch
                    {
                        OperatingMode.Zapret => (Loc.Get("Notify_GameMode"),
                            !string.IsNullOrWhiteSpace(presetOverride)
                                ? Loc.Format("Notify_ZapretPreset", presetOverride, reason)
                                : Loc.Format("Notify_ZapretOn", reason)),
                        OperatingMode.Off => (Loc.Get("Notify_GameMode"),
                            Loc.Format("Notify_DirectOn", reason)),
                        _ => (Loc.Get("Notify_ReturnVpn"),
                            Loc.Format("Notify_VpnOn", reason))
                    };
                    _trayIcon?.ShowNotification(title, msg);
                });
            });

        _mainWindow.AttachGameWatcher(_gameWatcher);

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase))
                              || _orchestrator.Settings.StartMinimized;

        if (!startMinimized)
        {
            _mainWindow.Show();
        }
        else
        {
            // Ensure HWND is created for global hotkey registration even when minimized to tray
            _ = new System.Windows.Interop.WindowInteropHelper(_mainWindow).EnsureHandle();
            _hotkeyManager.SetEnabled(_orchestrator.Settings.GlobalHotkeyEnabled);
        }

        await _orchestrator.InitializeAndSelfHealAsync();
        _trayIcon.UpdateState(_orchestrator.State, _orchestrator.ActiveMode, _orchestrator.Settings.AutoSwitchForGames);
        _mainWindow.RefreshConflictBanner();

        _gameWatcher.Start();

        if (_orchestrator.Settings.StartupMode != OperatingMode.Off)
        {
            await _orchestrator.SwitchToAsync(_orchestrator.Settings.StartupMode, Loc.Get("Source_Startup"));
        }

        if (_orchestrator.Settings.AutoCheckUpdates)
        {
            _mainWindow.ScheduleStartupUpdateCheck();
        }
    }

    public void ApplyLanguage()
    {
        if (_orchestrator is null) return;
        _trayIcon?.UpdateLanguage();
        _trayIcon?.UpdateState(_orchestrator.State, _orchestrator.ActiveMode, _orchestrator.Settings.AutoSwitchForGames);
    }

    public async Task SwitchModeFromUserAsync(OperatingMode mode, string source)
    {
        if (_orchestrator is null) return;
        _gameWatcher?.NotifyManualModeChange();
        await _orchestrator.SwitchToAsync(mode, source);
    }

    public void ApplyGlobalHotkeySetting(bool enabled)
    {
        _hotkeyManager?.SetEnabled(enabled);
    }

    public void ShowMainWindow()
    {
        Dispatcher.Invoke(() =>
        {
            if (_mainWindow is null) return;
            if (!_mainWindow.IsVisible) _mainWindow.Show();
            if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
            _mainWindow.Topmost = true;
            _mainWindow.Topmost = false;
            _mainWindow.Focus();
        });
    }

    public async Task ExitApplicationAsync()
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        try
        {
            _gameWatcher?.Dispose();
            _ipcCts?.Cancel();

            if (_orchestrator is not null)
            {
                await _orchestrator.SwitchToAsync(OperatingMode.Off, Loc.Get("Source_Exit"));
                _orchestrator.Dispose();
                _orchestrator = null;
            }
        }
        catch
        {
            // Ensure process exits even if cleanup hits an error
        }
        finally
        {
            _hotkeyManager?.Dispose();
            _trayIcon?.Dispose();
            _showWindowEvent?.Dispose();
            _singleInstanceMutex?.Dispose();
            Shutdown();
        }
    }

    public async Task ExitAndApplyUpdateAsync(string stagedExePath, string stagingDir)
    {
        if (_isShuttingDown) return;
        _isShuttingDown = true;

        string? targetExePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(targetExePath)
            || Path.GetFileName(targetExePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            _isShuttingDown = false;
            throw new InvalidOperationException("Self-replacement is unavailable when running via dotnet.");
        }

        bool helperStarted = false;
        try
        {
            _gameWatcher?.Dispose();
            _ipcCts?.Cancel();

            if (_orchestrator is not null)
            {
                await _orchestrator.SwitchToAsync(OperatingMode.Off, Loc.Get("Source_Update"));
                _orchestrator.Dispose();
                _orchestrator = null;
            }
        }
        catch
        {
            // Continue with update launch even if tunnel shutdown hits a non-fatal error
        }
        finally
        {
            _hotkeyManager?.Dispose();
            _trayIcon?.Dispose();
            _showWindowEvent?.Dispose();
            _singleInstanceMutex?.Dispose();
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = stagedExePath,
                UseShellExecute = false,
                WorkingDirectory = stagingDir
            };
            psi.ArgumentList.Add("--apply-update");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add(targetExePath);
            psi.ArgumentList.Add(stagingDir);
            Process.Start(psi);
            helperStarted = true;
        }
        finally
        {
            Shutdown();
            if (helperStarted)
            {
                Environment.Exit(0);
            }
        }
    }

    private void OnGlobalHotkeyPressed()
    {
        if (_orchestrator is null) return;
        var next = _orchestrator.ActiveMode switch
        {
            OperatingMode.Vpn => OperatingMode.Zapret,
            OperatingMode.Zapret => OperatingMode.Vpn,
            _ => OperatingMode.Vpn
        };
        _ = SwitchModeFromUserAsync(next, "Ctrl+Alt+V");
    }

    private void OnOrchestratorStateChanged(EngineState state, OperatingMode activeMode, string? error)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _trayIcon?.UpdateState(state, activeMode, _orchestrator?.Settings.AutoSwitchForGames ?? false);
            if (state == EngineState.Error && !string.IsNullOrWhiteSpace(error))
            {
                _trayIcon?.ShowNotification(Loc.Get("Notify_SwitchError"), error, ToolTipIcon.Error);
            }
        });
    }

    private void StartShowWindowListener()
    {
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;
        Task.Run(() =>
        {
            while (!token.IsCancellationRequested && _showWindowEvent is not null)
            {
                try
                {
                    if (_showWindowEvent.WaitOne(500))
                    {
                        ShowMainWindow();
                    }
                }
                catch
                {
                    break;
                }
            }
        }, token);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _orchestrator?.Log(LogLevel.Error, Loc.Format("Log_UnhandledUi", e.Exception.Message));
        e.Handled = true;
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        _gameWatcher?.Dispose();
        _orchestrator?.Dispose();
        _trayIcon?.Dispose();
    }
}
