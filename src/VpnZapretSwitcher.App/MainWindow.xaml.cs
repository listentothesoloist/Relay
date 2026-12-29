using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using VpnZapretSwitcher.App.Dialogs;
using VpnZapretSwitcher.App.Localization;
using VpnZapretSwitcher.Core.Localization;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Parsers;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.App;

public partial class MainWindow : Window
{
    private const string CustomPresetName = "Custom";
    private static string DefaultGamePresetLabel => Loc.Get("Common_Default");
    private const int MaxLogLines = 500;

    private readonly ModeOrchestrator _orchestrator;
    private readonly App _app;
    private readonly DispatcherTimer _statsTimer;
    private readonly object _logLock = new();
    private readonly Queue<string> _logLines = new();
    private bool _logUpdatePending;
    private bool _autostartRefreshInFlight;

    private GameWatcherService? _gameWatcher;
    private CancellationTokenSource? _singBoxDownloadCts;
    private CancellationTokenSource? _zapretDownloadCts;
    private CancellationTokenSource? _updateDownloadCts;
    private AppReleaseInfo? _availableUpdate;
    private bool _isCheckingUpdates;
    private string? _updateStatusKey;
    private string? _updateStatusArg;
    private IReadOnlyList<string> _lastDetectedGames = [];
    private bool _suppressUiEvents;
    private bool _allowClose;

    public MainWindow(ModeOrchestrator orchestrator, App app)
    {
        _orchestrator = orchestrator;
        _app = app;

        InitializeComponent();
        WindowThemeHelper.EnableDarkTitleBar(this);

        _orchestrator.StateChanged += OnStateChanged;
        _orchestrator.LogAdded += OnLogAdded;
        _orchestrator.ConflictDetected += _ => Dispatcher.InvokeAsync(RefreshConflictBanner);

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statsTimer.Tick += async (_, _) => await UpdateStatsTickAsync();
        _statsTimer.Start();

        PopulateLanguageCombo();
        PopulateStartupModeCombo();
        PopulateGameRuleActionCombo();
        RefreshSettingsUi();
        RefreshUpdateUi();
        UpdateModeVisuals(_orchestrator.State, _orchestrator.ActiveMode, _orchestrator.LastError);
        RefreshConflictBanner();

        Loaded += (_, _) => AnimatePageEnter(PageHome);
    }

    public void AttachGameWatcher(GameWatcherService watcher)
    {
        _gameWatcher = watcher;
        _gameWatcher.DetectedGamesChanged += games =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                _lastDetectedGames = games.ToList();
                UpdateGameBadge(animate: true);
            });
        };
    }

    private void UpdateGameBadge(bool animate)
    {
        if (_lastDetectedGames.Count > 0)
        {
            bool wasVisible = GameBadge.Visibility == Visibility.Visible;
            GameBadgeText.Text = Loc.Format("Status_GameBadge", string.Join(", ", _lastDetectedGames));
            GameBadge.Visibility = Visibility.Visible;
            if (animate && !wasVisible)
            {
                AnimateFadeSlide(GameBadge, fromY: -4, durationMs: 180);
            }
        }
        else
        {
            GameBadge.Visibility = Visibility.Collapsed;
        }
    }

    public void RefreshConflictBanner()
    {
        Dispatcher.InvokeAsync(() =>
        {
            bool show = _orchestrator.HasConflictingAmneziaVpnService;
            bool wasVisible = ConflictBanner.Visibility == Visibility.Visible;
            ConflictBanner.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!string.IsNullOrWhiteSpace(_orchestrator.ConflictDescription))
            {
                ConflictText.Text = _orchestrator.ConflictDescription;
            }
            if (show && !wasVisible)
            {
                AnimateFadeSlide(ConflictBanner, fromY: -8, durationMs: 200);
            }
        });
    }

    public void RefreshSettingsUi()
    {
        Dispatcher.Invoke(() =>
        {
            _suppressUiEvents = true;
            try
            {
                var s = _orchestrator.Settings;

                QuickAutoSwitchCheck.IsChecked = s.AutoSwitchForGames;
                GameAutoSwitchCheck.IsChecked = s.AutoSwitchForGames;
                SwitchFromOffCheck.IsChecked = s.SwitchToZapretFromOffOnGame;
                GameFilterCheck.IsChecked = s.ZapretGameFilterEnabled;
                ReturnDelayBox.Text = s.ReturnToVpnDelaySeconds.ToString();

                string? prevGameExe = (GamesList.SelectedItem as GameRule)?.Executable;
                GamesList.ItemsSource = null;
                GamesList.ItemsSource = s.GameRules.ToList();
                if (!string.IsNullOrWhiteSpace(prevGameExe))
                {
                    GamesList.SelectedItem = s.GameRules.FirstOrDefault(r => r.Executable.Equals(prevGameExe, StringComparison.OrdinalIgnoreCase));
                }
                UpdateGameRuleEditor(GamesList.SelectedItem as GameRule);

                AwgExePathBox.Text = s.AmneziaWgExePath;
                UpdateAwgExeStatus();

                SingBoxExePathBox.Text = s.SingBoxExePath;
                UpdateSingBoxExeStatus();

                AwgProfilesList.ItemsSource = null;
                AwgProfilesList.ItemsSource = s.AwgProfiles.ToList();

                QuickAwgCombo.ItemsSource = null;
                QuickAwgCombo.ItemsSource = s.AwgProfiles.ToList();

                var selectedAwg = _orchestrator.GetSelectedAwgProfile();
                if (selectedAwg is not null)
                {
                    QuickAwgCombo.SelectedItem = s.AwgProfiles.FirstOrDefault(p => p.Id == selectedAwg.Id);
                    AwgProfilesList.SelectedItem = s.AwgProfiles.FirstOrDefault(p => p.Id == selectedAwg.Id);
                }

                ZapretDirBox.Text = s.ZapretDirectory;
                UpdateWinwsStatus();
                PopulateZapretPresets();

                RefreshSubsBtn.Visibility = s.Subscriptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

                StartMinimizedCheck.IsChecked = s.StartMinimized;
                HotkeyCheck.IsChecked = s.GlobalHotkeyEnabled;
                FlushDnsCheck.IsChecked = s.FlushDnsOnSwitch;
                ShowStatsCheck.IsChecked = s.ShowStatsOnHome;
                AutoCheckUpdatesCheck.IsChecked = s.AutoCheckUpdates;

                StartupModeCombo.SelectedValue = s.StartupMode;
                LanguageCombo.SelectedValue = AppLanguage.Normalize(s.Language);
            }
            finally
            {
                _suppressUiEvents = false;
            }

            RefreshAutostartStateAsync();
        });
    }

    private void RefreshAutostartStateAsync()
    {
        if (_autostartRefreshInFlight) return;
        _autostartRefreshInFlight = true;
        Task.Run(() =>
        {
            bool enabled = AutostartManager.IsEnabled();
            Dispatcher.InvokeAsync(() =>
            {
                _autostartRefreshInFlight = false;
                _suppressUiEvents = true;
                AutostartCheck.IsChecked = enabled;
                _suppressUiEvents = false;
            });
        });
    }

    private sealed record ComboOption<T>(T Key, string Label)
    {
        public override string ToString() => Label;
    }

    private void PopulateLanguageCombo()
    {
        var items = new List<ComboOption<string>>
        {
            new(AppLanguage.Russian, "Русский"),
            new(AppLanguage.English, "English")
        };
        LanguageCombo.DisplayMemberPath = "Label";
        LanguageCombo.SelectedValuePath = "Key";
        LanguageCombo.ItemsSource = items;
    }

    private void PopulateStartupModeCombo()
    {
        var items = new List<ComboOption<OperatingMode>>
        {
            new(OperatingMode.Off, Loc.Get("Common_Off")),
            new(OperatingMode.Vpn, "VPN"),
            new(OperatingMode.Zapret, "Zapret")
        };
        StartupModeCombo.DisplayMemberPath = "Label";
        StartupModeCombo.SelectedValuePath = "Key";
        StartupModeCombo.ItemsSource = items;
    }

    private void PopulateGameRuleActionCombo()
    {
        var items = new List<ComboOption<GameAction>>
        {
            new(GameAction.Zapret, "Zapret"),
            new(GameAction.Vpn, "VPN"),
            new(GameAction.Off, Loc.Get("Games_Action_Direct")),
            new(GameAction.Ignore, Loc.Get("Games_Action_Ignore"))
        };
        GameRuleActionCombo.DisplayMemberPath = "Label";
        GameRuleActionCombo.SelectedValuePath = "Key";
        GameRuleActionCombo.ItemsSource = items;
    }

    private void PopulateZapretPresets()
    {
        var names = _orchestrator.ZapretPresets.Select(p => p.Name).ToList();
        names.Add(CustomPresetName);

        QuickZapretCombo.ItemsSource = names;
        ConfigZapretPresetCombo.ItemsSource = names;

        var gamePresetOptions = new List<string> { DefaultGamePresetLabel };
        gamePresetOptions.AddRange(names);
        string? currentRulePreset = (GamesList.SelectedItem as GameRule)?.ZapretPresetName;
        GameRulePresetCombo.ItemsSource = gamePresetOptions;
        GameRulePresetCombo.SelectedItem = !string.IsNullOrWhiteSpace(currentRulePreset)
            ? gamePresetOptions.FirstOrDefault(n => n.Equals(currentRulePreset, StringComparison.OrdinalIgnoreCase)) ?? DefaultGamePresetLabel
            : DefaultGamePresetLabel;

        string target = _orchestrator.Settings.SelectedZapretPresetName ?? string.Empty;
        if (!names.Contains(target, StringComparer.OrdinalIgnoreCase))
        {
            target = names.FirstOrDefault() ?? CustomPresetName;
            _orchestrator.Settings.SelectedZapretPresetName = target;
        }

        QuickZapretCombo.SelectedItem = names.First(n => n.Equals(target, StringComparison.OrdinalIgnoreCase));
        ConfigZapretPresetCombo.SelectedItem = names.First(n => n.Equals(target, StringComparison.OrdinalIgnoreCase));

        bool isCustom = target.Equals(CustomPresetName, StringComparison.OrdinalIgnoreCase);
        ZapretArgsBox.IsReadOnly = !isCustom;
        ZapretArgsBox.Text = isCustom
            ? _orchestrator.Settings.CustomZapretArguments
            : _orchestrator.ZapretPresets.FirstOrDefault(p => p.Name.Equals(target, StringComparison.OrdinalIgnoreCase))?.Arguments ?? string.Empty;
    }

    private void UpdateAwgExeStatus()
    {
        string path = _orchestrator.Settings.AmneziaWgExePath;
        bool ok = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        AwgExeStatusText.Text = ok ? Loc.Format("Configs_FileFound", Path.GetFileName(path)) : Loc.Get("Configs_NotFound");
        AwgExeStatusText.SetResourceReference(ForegroundProperty, ok ? "XboxStatusOkBrush" : "XboxStatusErrBrush");
    }

    private void UpdateSingBoxExeStatus()
    {
        if (_singBoxDownloadCts is not null) return;

        string path = _orchestrator.Settings.SingBoxExePath;
        bool ok = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        SingBoxExeStatusText.Text = ok ? Loc.Format("Configs_FileFound", Path.GetFileName(path)) : Loc.Get("Configs_NotSpecified");
        SingBoxExeStatusText.SetResourceReference(ForegroundProperty, ok ? "XboxStatusOkBrush" : "XboxTextMutedBrush");
        DownloadSingBoxBtn.Content = Loc.Get(ok ? "Common_Refresh" : "Common_Download");
    }

    private void UpdateWinwsStatus()
    {
        if (_zapretDownloadCts is not null) return;

        string? winws = ZapretBatParser.ResolveWinwsPath(_orchestrator.Settings.ZapretDirectory);
        bool ok = winws is not null;
        WinwsStatusText.Text = ok ? Loc.Format("Configs_FileFound", Path.GetFileName(winws!)) : Loc.Get("Configs_NotFound");
        WinwsStatusText.SetResourceReference(ForegroundProperty, ok ? "XboxStatusOkBrush" : "XboxStatusErrBrush");
        DownloadZapretBtn.Content = Loc.Get(ok ? "Common_Refresh" : "Common_Download");
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageHome is null || PageGames is null || PageConfigs is null || PageSettings is null || PageLogs is null)
            return;

        UIElement? target = null;
        if (NavHome.IsChecked == true) target = PageHome;
        else if (NavGames.IsChecked == true) target = PageGames;
        else if (NavConfigs.IsChecked == true) target = PageConfigs;
        else if (NavSettings.IsChecked == true) target = PageSettings;
        else if (NavLogs.IsChecked == true) target = PageLogs;

        PageHome.Visibility = target == PageHome ? Visibility.Visible : Visibility.Collapsed;
        PageGames.Visibility = target == PageGames ? Visibility.Visible : Visibility.Collapsed;
        PageConfigs.Visibility = target == PageConfigs ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = target == PageSettings ? Visibility.Visible : Visibility.Collapsed;
        PageLogs.Visibility = target == PageLogs ? Visibility.Visible : Visibility.Collapsed;

        if (target is not null)
        {
            AnimatePageEnter(target);
        }
    }

    private static void AnimatePageEnter(UIElement element)
    {
        var opacityAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        element.BeginAnimation(OpacityProperty, opacityAnim);
    }

    private static void AnimateFadeSlide(UIElement element, double fromY, int durationMs)
    {
        if (element.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            element.RenderTransform = tt;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var opacityAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(Math.Max(140, durationMs - 40)))
        {
            EasingFunction = ease
        };
        var slideAnim = new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = ease
        };

        element.BeginAnimation(OpacityProperty, opacityAnim);
        tt.BeginAnimation(TranslateTransform.YProperty, slideAnim);
    }

    private void SetSwitchingAnimations(bool active)
    {
        if (active)
        {
            var pulse = new DoubleAnimation(0.035, 0.13, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            HeroWatermarkGlyph.BeginAnimation(OpacityProperty, pulse);

            SidebarStatusIcon.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            var rot = new RotateTransform(0);
            SidebarStatusIcon.RenderTransform = rot;
            var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1100))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            rot.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
        else
        {
            HeroWatermarkGlyph.BeginAnimation(OpacityProperty, null);
            HeroWatermarkGlyph.Opacity = 0.045;

            if (SidebarStatusIcon.RenderTransform is RotateTransform rot)
            {
                rot.BeginAnimation(RotateTransform.AngleProperty, null);
                rot.Angle = 0;
            }
        }
    }

    private void OnStateChanged(EngineState state, OperatingMode activeMode, string? error)
    {
        Dispatcher.InvokeAsync(() => UpdateModeVisuals(state, activeMode, error));
    }

    private static readonly SolidColorBrush SegmentActiveTextBrush = new(System.Windows.Media.Color.FromRgb(0x14, 0x16, 0x1A));
    private static readonly SolidColorBrush SegmentInactiveTextBrush = new(System.Windows.Media.Color.FromRgb(0xDF, 0xE3, 0xE8));

    private void ModeSegmentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateSegmentIndicator(GetSegmentIndex(_orchestrator.State, _orchestrator.ActiveMode), animate: false);
    }

    private static int GetSegmentIndex(EngineState state, OperatingMode activeMode)
    {
        if (state == EngineState.Vpn) return 0;
        if (state == EngineState.Zapret) return 1;
        if (state == EngineState.Switching)
        {
            return activeMode switch
            {
                OperatingMode.Vpn => 0,
                OperatingMode.Zapret => 1,
                _ => 2
            };
        }
        return 2;
    }

    private void UpdateSegmentIndicator(int index, bool animate)
    {
        double segWidth = ModeSegmentGrid.ActualWidth / 3.0;
        if (segWidth <= 0) segWidth = 118.67;

        double targetX = index * segWidth;

        if (animate)
        {
            var anim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            ModeSegmentTranslate.BeginAnimation(TranslateTransform.XProperty, anim);
        }
        else
        {
            ModeSegmentTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            ModeSegmentTranslate.X = targetX;
        }

        BtnModeVpn.Foreground = index == 0 ? SegmentActiveTextBrush : SegmentInactiveTextBrush;
        BtnModeZapret.Foreground = index == 1 ? SegmentActiveTextBrush : SegmentInactiveTextBrush;
        BtnModeOff.Foreground = index == 2 ? SegmentActiveTextBrush : SegmentInactiveTextBrush;
    }

    private void UpdateModeVisuals(EngineState state, OperatingMode activeMode, string? error)
    {
        bool isSwitching = state == EngineState.Switching;
        BtnModeVpn.IsEnabled = !isSwitching;
        BtnModeZapret.IsEnabled = !isSwitching;
        BtnModeOff.IsEnabled = !isSwitching;
        EmergencyResetBtn.IsEnabled = !isSwitching;

        UpdateSegmentIndicator(GetSegmentIndex(state, activeMode), animate: IsLoaded);

        SetSwitchingAnimations(isSwitching);

        switch (state)
        {
            case EngineState.Vpn:
                var activeProfile = _orchestrator.GetSelectedAwgProfile();
                HeroWatermarkGlyph.Text = "\uE72E";
                SidebarStatusIcon.Text = "\uE72E";
                SidebarStatusIcon.SetResourceReference(ForegroundProperty, "XboxPrimaryAccentBrush");
                SidebarPresenceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "XboxStatusOkBrush");
                SidebarStatusText.Text = activeProfile?.ProtocolDisplayName ?? "VPN";
                StatusTitle.Text = activeProfile?.ProtocolDisplayName ?? "VPN";
                StatusSubtitle.Text = activeProfile?.Name ?? string.Empty;
                break;

            case EngineState.Zapret:
                HeroWatermarkGlyph.Text = "\uE7FC";
                SidebarStatusIcon.Text = "\uE7FC";
                SidebarStatusIcon.SetResourceReference(ForegroundProperty, "XboxStatusOkBrush");
                SidebarPresenceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "XboxStatusOkBrush");
                SidebarStatusText.Text = "Zapret";
                StatusTitle.Text = "Zapret";
                StatusSubtitle.Text = _orchestrator.ActiveZapretPresetOverride
                                      ?? _orchestrator.Settings.SelectedZapretPresetName
                                      ?? string.Empty;
                ClearStats();
                break;

            case EngineState.Switching:
                HeroWatermarkGlyph.Text = "\uE895";
                SidebarStatusIcon.Text = "\uE895";
                SidebarStatusIcon.SetResourceReference(ForegroundProperty, "XboxStatusWarnBrush");
                SidebarPresenceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "XboxStatusWarnBrush");
                SidebarStatusText.Text = "...";
                StatusTitle.Text = Loc.Get("Status_Switching");
                StatusSubtitle.Text = string.Empty;
                ClearStats();
                break;

            case EngineState.Error:
                HeroWatermarkGlyph.Text = "\uE7BA";
                SidebarStatusIcon.Text = "\uE7BA";
                SidebarStatusIcon.SetResourceReference(ForegroundProperty, "XboxStatusErrBrush");
                SidebarPresenceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "XboxStatusErrBrush");
                SidebarStatusText.Text = Loc.Get("Status_Error");
                StatusTitle.Text = Loc.Get("Status_Error");
                StatusSubtitle.Text = error ?? string.Empty;
                ClearStats();
                break;

            default:
                HeroWatermarkGlyph.Text = "\uE839";
                SidebarStatusIcon.Text = "\uE839";
                SidebarStatusIcon.SetResourceReference(ForegroundProperty, "XboxTextSecondaryBrush");
                SidebarPresenceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "XboxStatusIdleBrush");
                SidebarStatusText.Text = Loc.Get("Common_Off");
                StatusTitle.Text = Loc.Get("Status_Disconnected");
                StatusSubtitle.Text = string.Empty;
                ClearStats();
                break;
        }
    }

    private void ClearStats()
    {
        StatsPanel.Visibility = Visibility.Hidden;
        StatUptimeText.Text = string.Empty;
        StatRxText.Text = string.Empty;
        StatRxText.Visibility = Visibility.Collapsed;
        StatTxText.Text = string.Empty;
        StatTxText.Visibility = Visibility.Collapsed;
        StatHsText.Text = string.Empty;
        StatHsText.Visibility = Visibility.Collapsed;
    }

    private async Task UpdateStatsTickAsync()
    {
        if (!_orchestrator.Settings.ShowStatsOnHome)
        {
            StatsPanel.Visibility = Visibility.Hidden;
            return;
        }

        if (_orchestrator.State == EngineState.Vpn && IsVisible)
        {
            var stats = await _orchestrator.QueryVpnStatsAsync();
            if (_orchestrator.State == EngineState.Vpn)
            {
                string uptime = _orchestrator.ModeStartedAt is { } started
                    ? FormatUptime(DateTimeOffset.UtcNow - started)
                    : "00:00";

                StatsPanel.Visibility = Visibility.Visible;
                StatUptimeText.Text = uptime;

                bool hasTraffic = stats.RxBytes > 0 || stats.TxBytes > 0;
                StatRxText.Visibility = hasTraffic ? Visibility.Visible : Visibility.Collapsed;
                StatTxText.Visibility = hasTraffic ? Visibility.Visible : Visibility.Collapsed;
                if (hasTraffic)
                {
                    StatRxText.Text = $"↓ {TunnelStats.FormatBytes(stats.RxBytes)}";
                    StatTxText.Text = $"↑ {TunnelStats.FormatBytes(stats.TxBytes)}";
                }

                if (stats.LatestHandshake is { } hs)
                {
                    var ago = (int)Math.Max(0, (DateTimeOffset.UtcNow - hs).TotalSeconds);
                    StatHsText.Text = Loc.Format("Stats_Hs", ago);
                    StatHsText.Visibility = Visibility.Visible;
                }
                else
                {
                    StatHsText.Visibility = Visibility.Collapsed;
                }
            }
        }
        else if (_orchestrator.State == EngineState.Zapret && IsVisible && _orchestrator.ModeStartedAt is { } started)
        {
            StatsPanel.Visibility = Visibility.Visible;
            StatUptimeText.Text = FormatUptime(DateTimeOffset.UtcNow - started);
            StatRxText.Visibility = Visibility.Collapsed;
            StatTxText.Visibility = Visibility.Collapsed;
            StatHsText.Visibility = Visibility.Collapsed;
        }
    }

    private static string FormatUptime(TimeSpan span)
    {
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}"
            : $"{span.Minutes:D2}:{span.Seconds:D2}";
    }

    private void OnLogAdded(LogEntry entry)
    {
        bool schedule;
        lock (_logLock)
        {
            _logLines.Enqueue(entry.ToString());
            while (_logLines.Count > MaxLogLines)
                _logLines.Dequeue();

            schedule = !_logUpdatePending;
            _logUpdatePending = true;
        }

        if (schedule)
        {
            Dispatcher.InvokeAsync(() =>
            {
                string snapshot;
                lock (_logLock)
                {
                    _logUpdatePending = false;
                    snapshot = string.Join(Environment.NewLine, _logLines);
                }

                LogTextBox.Text = snapshot;
                LogTextBox.ScrollToEnd();
            }, DispatcherPriority.Background);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        _singBoxDownloadCts?.Cancel();
        _zapretDownloadCts?.Cancel();
        _statsTimer.Stop();
        base.OnClosing(e);
    }

    // --- Event Handlers: Main Tab ---

    private async void ModeVpn_Click(object sender, RoutedEventArgs e) =>
        await _app.SwitchModeFromUserAsync(OperatingMode.Vpn, Loc.Get("Source_BtnVpn"));

    private async void ModeZapret_Click(object sender, RoutedEventArgs e) =>
        await _app.SwitchModeFromUserAsync(OperatingMode.Zapret, Loc.Get("Source_BtnZapret"));

    private async void ModeOff_Click(object sender, RoutedEventArgs e) =>
        await _app.SwitchModeFromUserAsync(OperatingMode.Off, Loc.Get("Source_BtnOff"));

    private void QuickAwgCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || QuickAwgCombo.SelectedItem is not AwgProfile profile) return;
        _orchestrator.Settings.SelectedAwgProfileId = profile.Id;
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        AwgProfilesList.SelectedItem = profile;
        _suppressUiEvents = false;
    }

    private void QuickZapretCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || QuickZapretCombo.SelectedItem is not string presetName) return;
        _orchestrator.Settings.SelectedZapretPresetName = presetName;
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        PopulateZapretPresets();
        _suppressUiEvents = false;
    }

    private void QuickAutoSwitchCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool val = QuickAutoSwitchCheck.IsChecked == true;
        _orchestrator.Settings.AutoSwitchForGames = val;
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        GameAutoSwitchCheck.IsChecked = val;
        _suppressUiEvents = false;
    }

    private async void EmergencyReset_Click(object sender, RoutedEventArgs e)
    {
        await _orchestrator.EmergencyResetAsync();
    }

    private async void StopOfficialAmnezia_Click(object sender, RoutedEventArgs e)
    {
        StopOfficialAmneziaBtn.IsEnabled = false;
        try
        {
            await _orchestrator.StopOfficialAmneziaVpnAsync();
            RefreshConflictBanner();
        }
        finally
        {
            StopOfficialAmneziaBtn.IsEnabled = true;
        }
    }

    // --- Event Handlers: Games Tab ---

    private void GameSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _orchestrator.Settings.AutoSwitchForGames = GameAutoSwitchCheck.IsChecked == true;
        _orchestrator.Settings.SwitchToZapretFromOffOnGame = SwitchFromOffCheck.IsChecked == true;
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        QuickAutoSwitchCheck.IsChecked = _orchestrator.Settings.AutoSwitchForGames;
        _suppressUiEvents = false;
    }

    private void GameFilterCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _orchestrator.Settings.ZapretGameFilterEnabled = GameFilterCheck.IsChecked == true;
        _orchestrator.RefreshZapretPresets();
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        PopulateZapretPresets();
        _suppressUiEvents = false;
    }

    private void ReturnDelayBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (int.TryParse(ReturnDelayBox.Text.Trim(), out int seconds) && seconds >= 0 && seconds <= 300)
        {
            _orchestrator.Settings.ReturnToVpnDelaySeconds = seconds;
            _orchestrator.SaveSettings();
        }
    }

    private void AddGameExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Get("Games_OpenDialogTitle"),
            Filter = Loc.Get("Games_OpenDialogFilter")
        };

        if (dialog.ShowDialog(this) == true)
        {
            AddGameName(Path.GetFileName(dialog.FileName));
        }
    }

    private void AddGameFromSteam_Click(object sender, RoutedEventArgs e)
    {
        var picker = new SteamGamePickerWindow { Owner = this };
        if (picker.ShowDialog() == true && picker.SelectedGames.Count > 0)
        {
            foreach (var game in picker.SelectedGames)
            {
                AddGameName(game.ExecutableName, game.GameName);
            }
        }
    }

    private void AddGameFromProcess_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ProcessPickerWindow { Owner = this };
        if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedExecutable))
        {
            AddGameName(picker.SelectedExecutable);
        }
    }

    private void AddGameName(string exeName, string? displayTitle = null)
    {
        string normalized = GameWatcherService.NormalizeProcessName(exeName) + ".exe";
        var existing = _orchestrator.Settings.GameRules
            .FirstOrDefault(r => r.Executable.Equals(normalized, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            existing = new GameRule
            {
                Executable = normalized,
                DisplayTitle = string.IsNullOrWhiteSpace(displayTitle) ? null : displayTitle.Trim(),
                Action = GameAction.Zapret
            };
            _orchestrator.Settings.GameRules.Add(existing);
            _orchestrator.Settings.GameRules = _orchestrator.Settings.GameRules
                .OrderBy(r => r.DisplayTitle ?? r.Executable, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        else if (string.IsNullOrWhiteSpace(existing.DisplayTitle) && !string.IsNullOrWhiteSpace(displayTitle))
        {
            existing.DisplayTitle = displayTitle.Trim();
        }

        SyncGameExecutablesFromRules();
        _orchestrator.SaveSettings();
        RefreshGamesListPreservingSelection(existing.Executable);
    }

    private void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (GamesList.SelectedItem is not GameRule selected) return;
        _orchestrator.Settings.GameRules.RemoveAll(r => r.Executable.Equals(selected.Executable, StringComparison.OrdinalIgnoreCase));
        SyncGameExecutablesFromRules();
        _orchestrator.SaveSettings();
        RefreshGamesListPreservingSelection(null);
    }

    private void GamesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        UpdateGameRuleEditor(GamesList.SelectedItem as GameRule);
    }

    private void UpdateGameRuleEditor(GameRule? rule)
    {
        _suppressUiEvents = true;
        try
        {
            GameRuleEditorPanel.IsEnabled = rule is not null;
            if (rule is null)
            {
                GameRuleActionCombo.SelectedIndex = -1;
                GameRulePresetCombo.SelectedIndex = -1;
                GameRulePresetCombo.IsEnabled = false;
                return;
            }

            GameRuleActionCombo.SelectedValue = rule.Action;
            GameRulePresetCombo.IsEnabled = rule.Action == GameAction.Zapret;

            var options = GameRulePresetCombo.ItemsSource as IEnumerable<string>;
            if (options is not null)
            {
                GameRulePresetCombo.SelectedItem = !string.IsNullOrWhiteSpace(rule.ZapretPresetName)
                    ? options.FirstOrDefault(n => n.Equals(rule.ZapretPresetName, StringComparison.OrdinalIgnoreCase)) ?? DefaultGamePresetLabel
                    : DefaultGamePresetLabel;
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void GameRuleActionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || GamesList.SelectedItem is not GameRule rule) return;
        if (GameRuleActionCombo.SelectedValue is not GameAction action) return;

        rule.Action = action;
        if (action != GameAction.Zapret)
        {
            rule.ZapretPresetName = null;
        }

        _orchestrator.SaveSettings();
        RefreshGamesListPreservingSelection(rule.Executable);
    }

    private void GameRulePresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || GamesList.SelectedItem is not GameRule rule) return;
        if (GameRulePresetCombo.SelectedItem is not string presetLabel) return;

        rule.ZapretPresetName = presetLabel.Equals(DefaultGamePresetLabel, StringComparison.OrdinalIgnoreCase)
            ? null
            : presetLabel;

        _orchestrator.SaveSettings();
        RefreshGamesListPreservingSelection(rule.Executable);
    }

    private void RefreshGamesListPreservingSelection(string? selectExe)
    {
        _suppressUiEvents = true;
        try
        {
            var list = _orchestrator.Settings.GameRules.ToList();
            GamesList.ItemsSource = null;
            GamesList.ItemsSource = list;
            if (!string.IsNullOrWhiteSpace(selectExe))
            {
                GamesList.SelectedItem = list.FirstOrDefault(r => r.Executable.Equals(selectExe, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }

        UpdateGameRuleEditor(GamesList.SelectedItem as GameRule);
    }

    private void SyncGameExecutablesFromRules()
    {
        _orchestrator.Settings.GameExecutables = _orchestrator.Settings.GameRules
            .Select(r => r.Executable)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // --- Event Handlers: Configs Tab ---

    private void AwgExePathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _orchestrator.Settings.AmneziaWgExePath = AwgExePathBox.Text.Trim();
        _orchestrator.SaveSettings();
        UpdateAwgExeStatus();
    }

    private void BrowseAwgExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Get("Configs_BrowseWgTitle"),
            Filter = Loc.Get("Configs_BrowseWgFilter")
        };
        if (dialog.ShowDialog(this) == true)
        {
            AwgExePathBox.Text = dialog.FileName;
        }
    }

    private void SingBoxExePathBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _orchestrator.Settings.SingBoxExePath = SingBoxExePathBox.Text.Trim();
        _orchestrator.SaveSettings();
        UpdateSingBoxExeStatus();
    }

    private void BrowseSingBoxExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Get("Configs_BrowseSingBoxTitle"),
            Filter = Loc.Get("Configs_BrowseSingBoxFilter")
        };
        if (dialog.ShowDialog(this) == true)
        {
            SingBoxExePathBox.Text = dialog.FileName;
        }
    }

    private async void DownloadSingBox_Click(object sender, RoutedEventArgs e)
    {
        if (_singBoxDownloadCts is not null)
        {
            _singBoxDownloadCts.Cancel();
            return;
        }

        if (_orchestrator.ActiveMode == OperatingMode.Vpn && _orchestrator.GetSelectedAwgProfile()?.UsesSingBox == true)
        {
            System.Windows.MessageBox.Show(
                this,
                Loc.Get("Configs_SingBoxBusyMsg"),
                Loc.Get("Configs_SingBoxBusyTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string currentPath = SingBoxExePathBox.Text.Trim();
        string targetPath = !string.IsNullOrWhiteSpace(currentPath) && currentPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? currentPath
            : SingBoxDownloader.DefaultInstallPath;

        var cts = new CancellationTokenSource();
        _singBoxDownloadCts = cts;
        DownloadSingBoxBtn.Content = Loc.Get("Common_Cancel");
        SingBoxExePathBox.IsEnabled = false;

        string? downloadedTag = null;
        var progress = new Progress<SingBoxDownloadProgress>(p =>
        {
            if (_singBoxDownloadCts != cts) return;

            string text;
            if (p.TotalBytes is > 0 && p.Stage.StartsWith("Скачивание", StringComparison.Ordinal))
            {
                double pct = Math.Clamp((double)p.BytesDownloaded / p.TotalBytes.Value * 100.0, 0, 100);
                double curMb = p.BytesDownloaded / (1024.0 * 1024.0);
                double totMb = p.TotalBytes.Value / (1024.0 * 1024.0);
                text = Loc.Format("Configs_DownloadProgress", p.Stage, pct, curMb, totMb);
            }
            else
            {
                text = $"● {p.Stage}";
            }

            SingBoxExeStatusText.Text = text;
            SingBoxExeStatusText.SetResourceReference(ForegroundProperty, "XboxStatusWarnBrush");
        });

        try
        {
            var result = await SingBoxDownloader.DownloadLatestAsync(targetPath, progress, cts.Token);
            downloadedTag = result.TagName;

            _orchestrator.Settings.SingBoxExePath = result.ExePath;
            _orchestrator.SaveSettings();

            _suppressUiEvents = true;
            SingBoxExePathBox.Text = result.ExePath;
            _suppressUiEvents = false;

            _orchestrator.Log(LogLevel.Info, Loc.Format("Log_SingBoxDownloaded", result.TagName, result.ExePath));
        }
        catch (OperationCanceledException)
        {
            _orchestrator.Log(LogLevel.Info, Loc.Get("Log_SingBoxCancelled"));
        }
        catch (Exception ex)
        {
            _orchestrator.Log(LogLevel.Error, Loc.Format("Log_SingBoxError", ex.Message));
            System.Windows.MessageBox.Show(
                this,
                Loc.Format("Configs_SingBoxDownloadError", ex.Message),
                Loc.Get("Configs_DownloadErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (_singBoxDownloadCts == cts)
            {
                _singBoxDownloadCts = null;
            }
            cts.Dispose();

            SingBoxExePathBox.IsEnabled = true;

            if (downloadedTag is not null)
            {
                SingBoxExeStatusText.Text = Loc.Format("Configs_FileFoundTag", Path.GetFileName(targetPath), downloadedTag);
                SingBoxExeStatusText.SetResourceReference(ForegroundProperty, "XboxStatusOkBrush");
                DownloadSingBoxBtn.Content = Loc.Get("Common_Refresh");
            }
            else
            {
                UpdateSingBoxExeStatus();
            }
        }
    }

    private void AwgProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || AwgProfilesList.SelectedItem is not AwgProfile profile) return;
        _orchestrator.Settings.SelectedAwgProfileId = profile.Id;
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        QuickAwgCombo.SelectedItem = profile;
        _suppressUiEvents = false;
    }

    private void ImportConf_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.Get("Configs_ImportConfTitle"),
            Filter = Loc.Get("Configs_ImportConfFilter")
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            string raw = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            var profiles = ProxyUriParser.ParseImportText(raw, Path.GetFileNameWithoutExtension(dialog.FileName));

            foreach (var profile in profiles)
            {
                _orchestrator.Settings.AwgProfiles.Add(profile);
                _orchestrator.Settings.SelectedAwgProfileId = profile.Id;
                _orchestrator.Log(LogLevel.Info, Loc.Format("Log_ProfileImported", profile.Name, profile.ProtocolBadge));
            }

            _orchestrator.SaveSettings();
            RefreshSettingsUi();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, ex.Message, Loc.Get("Configs_ImportErrorTitle"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportVpnUri_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ImportUriWindow { Owner = this };
        if (dialog.ShowDialog() == true && dialog.ImportedProfiles.Count > 0)
        {
            if (dialog.ImportedSubscription is { } sub)
            {
                var existing = _orchestrator.Settings.Subscriptions
                    .FirstOrDefault(s => s.Url.Equals(sub.Url, StringComparison.OrdinalIgnoreCase));

                string subId = existing?.Id ?? sub.Id;
                if (existing is not null)
                {
                    existing.Name = sub.Name;
                    existing.LastUpdated = sub.LastUpdated;
                    _orchestrator.Settings.AwgProfiles.RemoveAll(p => p.SubscriptionId == subId);
                }
                else
                {
                    _orchestrator.Settings.Subscriptions.Add(sub);
                }

                foreach (var profile in dialog.ImportedProfiles)
                {
                    profile.SubscriptionId = subId;
                    _orchestrator.Settings.AwgProfiles.Add(profile);
                    _orchestrator.Settings.SelectedAwgProfileId = profile.Id;
                }

                _orchestrator.Log(LogLevel.Info, Loc.Format("Log_SubImported", sub.Name, dialog.ImportedProfiles.Count));
            }
            else
            {
                foreach (var profile in dialog.ImportedProfiles)
                {
                    _orchestrator.Settings.AwgProfiles.Add(profile);
                    _orchestrator.Settings.SelectedAwgProfileId = profile.Id;
                    _orchestrator.Log(LogLevel.Info, Loc.Format("Log_ProfileImported", profile.Name, profile.ProtocolBadge));
                }
            }

            _orchestrator.SaveSettings();
            RefreshSettingsUi();
        }
    }

    private async void PingProfiles_Click(object sender, RoutedEventArgs e)
    {
        var profiles = _orchestrator.Settings.AwgProfiles;
        if (profiles.Count == 0) return;

        PingProfilesBtn.IsEnabled = false;
        PingProfilesBtn.Content = Loc.Get("Configs_PingRunning");
        try
        {
            await NetworkDiagnosticsService.MeasureAllProfilesAsync(profiles);
            int reachable = profiles.Count(p => p.LastLatencyMs is > 0);
            _orchestrator.Log(LogLevel.Info, Loc.Format("Log_PingDone", reachable, profiles.Count));
            RefreshSettingsUi();
        }
        finally
        {
            PingProfilesBtn.Content = Loc.Get("Configs_Ping");
            PingProfilesBtn.IsEnabled = true;
        }
    }

    private async void RefreshSubscriptions_Click(object sender, RoutedEventArgs e)
    {
        var subs = _orchestrator.Settings.Subscriptions.ToList();
        if (subs.Count == 0) return;

        RefreshSubsBtn.IsEnabled = false;
        RefreshSubsBtn.Content = Loc.Get("Configs_Updating");
        string? prevSelectedName = _orchestrator.GetSelectedAwgProfile()?.Name;
        int totalUpdated = 0;

        try
        {
            foreach (var sub in subs)
            {
                try
                {
                    var (suggestedName, profiles) = await SubscriptionService.FetchSubscriptionAsync(sub.Url, sub.Id);
                    sub.Name = string.IsNullOrWhiteSpace(sub.Name) ? suggestedName : sub.Name;
                    sub.LastUpdated = DateTimeOffset.UtcNow;

                    _orchestrator.Settings.AwgProfiles.RemoveAll(p => p.SubscriptionId == sub.Id);
                    _orchestrator.Settings.AwgProfiles.AddRange(profiles);
                    totalUpdated += profiles.Count;

                    _orchestrator.Log(LogLevel.Info, Loc.Format("Log_SubUpdated", sub.Name, profiles.Count));
                }
                catch (Exception ex)
                {
                    _orchestrator.Log(LogLevel.Error, Loc.Format("Log_SubUpdateError", sub.Name, ex.Message));
                }
            }

            if (!string.IsNullOrWhiteSpace(prevSelectedName))
            {
                var match = _orchestrator.Settings.AwgProfiles
                    .FirstOrDefault(p => p.Name.Equals(prevSelectedName, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    _orchestrator.Settings.SelectedAwgProfileId = match.Id;
            }

            if (_orchestrator.Settings.AwgProfiles.All(p => p.Id != _orchestrator.Settings.SelectedAwgProfileId))
            {
                _orchestrator.Settings.SelectedAwgProfileId = _orchestrator.Settings.AwgProfiles.FirstOrDefault()?.Id;
            }

            _orchestrator.SaveSettings();
            RefreshSettingsUi();

            if (totalUpdated == 0)
            {
                System.Windows.MessageBox.Show(this, Loc.Get("Configs_SubsUpdateFailed"),
                    Loc.Get("Configs_Subscriptions"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        finally
        {
            RefreshSubsBtn.Content = Loc.Get("Configs_Subscriptions");
            RefreshSubsBtn.IsEnabled = true;
        }
    }

    private void DeleteAwgProfile_Click(object sender, RoutedEventArgs e)
    {
        if (AwgProfilesList.SelectedItem is not AwgProfile profile) return;
        _orchestrator.Settings.AwgProfiles.RemoveAll(p => p.Id == profile.Id);
        if (_orchestrator.Settings.SelectedAwgProfileId == profile.Id)
        {
            _orchestrator.Settings.SelectedAwgProfileId = _orchestrator.Settings.AwgProfiles.FirstOrDefault()?.Id;
        }
        _orchestrator.SaveSettings();
        RefreshSettingsUi();
    }

    private void ZapretDirBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _orchestrator.Settings.ZapretDirectory = ZapretDirBox.Text.Trim();
        _orchestrator.SaveSettings();
        UpdateWinwsStatus();
    }

    private void BrowseZapretDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc.Get("Configs_BrowseZapretTitle")
        };
        if (dialog.ShowDialog(this) == true)
        {
            ZapretDirBox.Text = dialog.FolderName;
            _orchestrator.RefreshZapretPresets();
            _suppressUiEvents = true;
            UpdateWinwsStatus();
            PopulateZapretPresets();
            _suppressUiEvents = false;
            _orchestrator.SaveSettings();
        }
    }

    private async void DownloadZapret_Click(object sender, RoutedEventArgs e)
    {
        if (_zapretDownloadCts is not null)
        {
            _zapretDownloadCts.Cancel();
            return;
        }

        if (_orchestrator.ActiveMode == OperatingMode.Zapret)
        {
            System.Windows.MessageBox.Show(
                this,
                Loc.Get("Configs_ZapretBusyMsg"),
                Loc.Get("Configs_ZapretBusyTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string currentDir = ZapretDirBox.Text.Trim();
        string targetDir = !string.IsNullOrWhiteSpace(currentDir)
            ? currentDir
            : ZapretDownloader.DefaultInstallDirectory;

        var cts = new CancellationTokenSource();
        _zapretDownloadCts = cts;
        DownloadZapretBtn.Content = Loc.Get("Common_Cancel");
        ZapretDirBox.IsEnabled = false;

        string? downloadedTag = null;
        var progress = new Progress<ZapretDownloadProgress>(p =>
        {
            if (_zapretDownloadCts != cts) return;

            string text;
            if (p.TotalBytes is > 0 && p.Stage.StartsWith("Скачивание", StringComparison.Ordinal))
            {
                double pct = Math.Clamp((double)p.BytesDownloaded / p.TotalBytes.Value * 100.0, 0, 100);
                double curMb = p.BytesDownloaded / (1024.0 * 1024.0);
                double totMb = p.TotalBytes.Value / (1024.0 * 1024.0);
                text = Loc.Format("Configs_DownloadProgress", p.Stage, pct, curMb, totMb);
            }
            else
            {
                text = $"● {p.Stage}";
            }

            WinwsStatusText.Text = text;
            WinwsStatusText.SetResourceReference(ForegroundProperty, "XboxStatusWarnBrush");
        });

        try
        {
            var result = await ZapretDownloader.DownloadLatestAsync(targetDir, progress, cts.Token);
            downloadedTag = result.TagName;

            _orchestrator.Settings.ZapretDirectory = result.DirectoryPath;
            _orchestrator.RefreshZapretPresets();
            _orchestrator.SaveSettings();

            _suppressUiEvents = true;
            ZapretDirBox.Text = result.DirectoryPath;
            PopulateZapretPresets();
            _suppressUiEvents = false;

            _orchestrator.Log(LogLevel.Info, Loc.Format("Log_ZapretDownloaded", result.TagName, result.DirectoryPath, _orchestrator.ZapretPresets.Count));
        }
        catch (OperationCanceledException)
        {
            _orchestrator.Log(LogLevel.Info, Loc.Get("Log_ZapretCancelled"));
        }
        catch (Exception ex)
        {
            _orchestrator.Log(LogLevel.Error, Loc.Format("Log_ZapretError", ex.Message));
            System.Windows.MessageBox.Show(
                this,
                Loc.Format("Configs_ZapretDownloadError", ex.Message),
                Loc.Get("Configs_DownloadErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (_zapretDownloadCts == cts)
            {
                _zapretDownloadCts = null;
            }
            cts.Dispose();

            ZapretDirBox.IsEnabled = true;

            if (downloadedTag is not null)
            {
                string? winws = ZapretBatParser.ResolveWinwsPath(_orchestrator.Settings.ZapretDirectory);
                WinwsStatusText.Text = winws is not null
                    ? Loc.Format("Configs_FileFoundTag", Path.GetFileName(winws), downloadedTag)
                    : Loc.Format("Configs_ZapretDownloaded", downloadedTag);
                WinwsStatusText.SetResourceReference(ForegroundProperty, "XboxStatusOkBrush");
                DownloadZapretBtn.Content = Loc.Get("Common_Refresh");
            }
            else
            {
                UpdateWinwsStatus();
            }
        }
    }

    private void RefreshPresets_Click(object sender, RoutedEventArgs e)
    {
        _orchestrator.RefreshZapretPresets();
        _suppressUiEvents = true;
        UpdateWinwsStatus();
        PopulateZapretPresets();
        _suppressUiEvents = false;
        _orchestrator.Log(LogLevel.Info, Loc.Format("Log_PresetsFound", _orchestrator.ZapretPresets.Count));
    }

    private void ConfigZapretPresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || ConfigZapretPresetCombo.SelectedItem is not string presetName) return;
        _orchestrator.Settings.SelectedZapretPresetName = presetName;
        _orchestrator.SaveSettings();
        _suppressUiEvents = true;
        PopulateZapretPresets();
        _suppressUiEvents = false;
    }

    private void ZapretArgsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (string.Equals(_orchestrator.Settings.SelectedZapretPresetName, CustomPresetName, StringComparison.OrdinalIgnoreCase))
        {
            _orchestrator.Settings.CustomZapretArguments = ZapretArgsBox.Text;
            _orchestrator.SaveSettings();
        }
    }

    // --- Event Handlers: Settings & Logs Tab ---

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || LanguageCombo.SelectedValue is not string lang) return;
        string normalized = AppLanguage.Normalize(lang);
        _orchestrator.Settings.Language = normalized;
        _orchestrator.SaveSettings();

        Loc.Apply(normalized);
        _app.ApplyLanguage();

        _suppressUiEvents = true;
        try
        {
            PopulateStartupModeCombo();
            PopulateGameRuleActionCombo();
            RefreshSettingsUi();
            RefreshUpdateUi();
            UpdateModeVisuals(_orchestrator.State, _orchestrator.ActiveMode, _orchestrator.LastError);
            UpdateGameBadge(animate: false);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void AutostartCheck_Click(object sender, RoutedEventArgs e)
    {
        bool wantEnable = AutostartCheck.IsChecked == true;
        try
        {
            if (wantEnable)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    throw new InvalidOperationException(Loc.Get("Log_ExePathError"));
                AutostartManager.Enable(exePath);
                _orchestrator.Log(LogLevel.Info, Loc.Get("Log_AutostartOn"));
            }
            else
            {
                AutostartManager.Disable();
                _orchestrator.Log(LogLevel.Info, Loc.Get("Log_AutostartOff"));
            }
        }
        catch (Exception ex)
        {
            RefreshAutostartStateAsync();
            System.Windows.MessageBox.Show(this, ex.Message, Loc.Get("Settings_AutostartErrorTitle"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void HotkeyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        bool enabled = HotkeyCheck.IsChecked == true;
        _orchestrator.Settings.GlobalHotkeyEnabled = enabled;
        _orchestrator.SaveSettings();
        _app.ApplyGlobalHotkeySetting(enabled);
    }

    private void AppSettings_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _orchestrator.Settings.StartMinimized = StartMinimizedCheck.IsChecked == true;
        _orchestrator.Settings.FlushDnsOnSwitch = FlushDnsCheck.IsChecked == true;
        _orchestrator.Settings.ShowStatsOnHome = ShowStatsCheck.IsChecked == true;
        _orchestrator.Settings.AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true;
        _orchestrator.SaveSettings();

        if (!_orchestrator.Settings.ShowStatsOnHome)
        {
            StatsPanel.Visibility = Visibility.Hidden;
        }
        else if (_orchestrator.State is EngineState.Vpn or EngineState.Zapret)
        {
            _ = UpdateStatsTickAsync();
        }
    }

    private void StartupModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || StartupModeCombo.SelectedValue is not OperatingMode mode) return;
        _orchestrator.Settings.StartupMode = mode;
        _orchestrator.SaveSettings();
    }

    private void CopyLogs_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(LogTextBox.Text))
            System.Windows.Clipboard.SetText(LogTextBox.Text);
    }

    private void ClearLogs_Click(object sender, RoutedEventArgs e)
    {
        lock (_logLock)
        {
            _logLines.Clear();
            _logUpdatePending = false;
        }
        LogTextBox.Clear();
    }

    // --- App Auto-Update ---

    public void ScheduleStartupUpdateCheck()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() => CheckForUpdatesAsync(userInitiated: false));
        });
    }

    private void RefreshUpdateUi()
    {
        var current = AppUpdater.GetCurrentAppVersion();
        CurrentVersionText.Text = $"Relay — {Loc.Format("Settings_VersionLabel", $"v{current}")}";

        if (_updateDownloadCts is null)
        {
            BtnUpdateInstall.Content = Loc.Get("Update_InstallButton");
            BtnSettingsInstallUpdate.Content = Loc.Get("Update_InstallButton");
        }

        if (_availableUpdate is not null)
        {
            UpdateBannerTitle.Text = Loc.Format("Update_BannerTitle", _availableUpdate.TagName);
            if (_updateDownloadCts is null)
            {
                string summary = AppUpdater.GetFirstReleaseNoteLine(_availableUpdate.ReleaseNotes);
                UpdateBannerSubtitle.Text = string.IsNullOrWhiteSpace(summary)
                    ? Loc.Get("Update_BannerSubtitleDefault")
                    : summary;
            }
            BtnSettingsInstallUpdate.Visibility = Visibility.Visible;
        }
        else
        {
            BtnSettingsInstallUpdate.Visibility = Visibility.Collapsed;
        }

        if (_updateDownloadCts is null && !string.IsNullOrWhiteSpace(_updateStatusKey))
        {
            UpdateStatusText.Text = _updateStatusArg is not null
                ? Loc.Format(_updateStatusKey, _updateStatusArg)
                : Loc.Get(_updateStatusKey);
        }
        else if (_updateDownloadCts is null && string.IsNullOrWhiteSpace(UpdateStatusText.Text))
        {
            UpdateStatusText.Text = Loc.Get("Settings_UpdatesTitle");
        }
    }

    private void SetUpdateStatus(string key, string? arg = null, string brushKey = "XboxTextMutedBrush")
    {
        _updateStatusKey = key;
        _updateStatusArg = arg;
        UpdateStatusText.Text = arg is not null ? Loc.Format(key, arg) : Loc.Get(key);
        UpdateStatusText.SetResourceReference(ForegroundProperty, brushKey);
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        await CheckForUpdatesAsync(userInitiated: true);
    }

    private async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (_isCheckingUpdates || _updateDownloadCts is not null) return;

        _isCheckingUpdates = true;
        BtnCheckUpdates.IsEnabled = false;
        if (userInitiated)
        {
            SetUpdateStatus("Settings_CheckingUpdates");
        }

        try
        {
            var current = AppUpdater.GetCurrentAppVersion();
            var result = await AppUpdater.CheckForUpdateAsync(current);

            if (result.IsUpdateAvailable && result.LatestRelease is not null)
            {
                _availableUpdate = result.LatestRelease;
                bool wasVisible = UpdateBanner.Visibility == Visibility.Visible;
                UpdateBanner.Visibility = Visibility.Visible;
                SetUpdateStatus("Settings_UpdateAvailable", _availableUpdate.TagName, "XboxStatusOkBrush");
                RefreshUpdateUi();
                if (!wasVisible)
                {
                    AnimateFadeSlide(UpdateBanner, fromY: -8, durationMs: 200);
                }
                _orchestrator.Log(LogLevel.Info, Loc.Format("Log_UpdateAvailable", _availableUpdate.TagName, $"v{current}"));
            }
            else if (result.LatestRelease is null)
            {
                _availableUpdate = null;
                UpdateBanner.Visibility = Visibility.Collapsed;
                RefreshUpdateUi();
                SetUpdateStatus("Settings_NoReleases");
                if (userInitiated)
                {
                    _orchestrator.Log(LogLevel.Info, Loc.Format("Log_UpdateUpToDate", $"v{current}"));
                }
            }
            else
            {
                _availableUpdate = null;
                UpdateBanner.Visibility = Visibility.Collapsed;
                RefreshUpdateUi();
                SetUpdateStatus("Settings_UpToDate", brushKey: "XboxStatusOkBrush");
                if (userInitiated)
                {
                    _orchestrator.Log(LogLevel.Info, Loc.Format("Log_UpdateUpToDate", $"v{current}"));
                }
            }
        }
        catch (Exception ex)
        {
            _orchestrator.Log(userInitiated ? LogLevel.Warn : LogLevel.Info,
                Loc.Format("Log_UpdateCheckFailed", ex.Message));
            if (userInitiated)
            {
                SetUpdateStatus("Settings_UpdateCheckError", brushKey: "XboxStatusErrBrush");
            }
        }
        finally
        {
            _isCheckingUpdates = false;
            BtnCheckUpdates.IsEnabled = true;
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_updateDownloadCts is not null)
        {
            _updateDownloadCts.Cancel();
            return;
        }

        var release = _availableUpdate;
        if (release is null) return;

        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)
            || Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            System.Windows.MessageBox.Show(
                this,
                Loc.Get("Update_DevModeMsg"),
                Loc.Get("Settings_UpdatesTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            OpenExternalUrl(release.HtmlUrl);
            return;
        }

        var cts = new CancellationTokenSource();
        _updateDownloadCts = cts;
        BtnCheckUpdates.IsEnabled = false;
        BtnUpdateDismiss.IsEnabled = false;
        BtnUpdateInstall.Content = Loc.Get("Common_Cancel");
        BtnSettingsInstallUpdate.Content = Loc.Get("Common_Cancel");
        UpdateBanner.Visibility = Visibility.Visible;

        var progress = new Progress<AppUpdateProgress>(p =>
        {
            if (_updateDownloadCts != cts) return;

            string text = p.StageKey switch
            {
                "verifying" => $"● {Loc.Get("Update_Verifying")}",
                "extracting" => $"● {Loc.Get("Update_Extracting")}",
                _ when p.TotalBytes is > 0 => Loc.Format(
                    "Configs_DownloadProgress",
                    Loc.Format("Update_Downloading", release.TagName),
                    Math.Clamp((double)p.BytesDownloaded / p.TotalBytes.Value * 100.0, 0, 100),
                    p.BytesDownloaded / (1024.0 * 1024.0),
                    p.TotalBytes.Value / (1024.0 * 1024.0)),
                _ => $"● {Loc.Format("Update_Downloading", release.TagName)}"
            };

            UpdateBannerSubtitle.Text = text;
            UpdateStatusText.Text = text;
            UpdateStatusText.SetResourceReference(ForegroundProperty, "XboxStatusWarnBrush");
        });

        bool launchingUpdate = false;
        try
        {
            _orchestrator.Log(LogLevel.Info, Loc.Format("Log_UpdateDownloading", release.TagName));
            var result = await AppUpdater.DownloadAndStageUpdateAsync(release, progress, cts.Token);

            _orchestrator.Log(LogLevel.Info, Loc.Format(
                "Log_UpdateApplying",
                release.TagName,
                result.ChecksumVerified ? "OK" : "—"));

            string restartingText = Loc.Get("Update_Restarting");
            UpdateBannerSubtitle.Text = restartingText;
            UpdateStatusText.Text = restartingText;
            BtnUpdateInstall.IsEnabled = false;
            BtnSettingsInstallUpdate.IsEnabled = false;
            BtnUpdateGitHub.IsEnabled = false;

            launchingUpdate = true;
            _allowClose = true;
            await _app.ExitAndApplyUpdateAsync(result.ExtractedExePath, result.StagingDirectory);
        }
        catch (OperationCanceledException)
        {
            _orchestrator.Log(LogLevel.Info, Loc.Get("Log_UpdateCancelled"));
            SetUpdateStatus("Settings_UpdateAvailable", release.TagName, "XboxStatusOkBrush");
        }
        catch (Exception ex)
        {
            _orchestrator.Log(LogLevel.Error, Loc.Format("Log_UpdateFailed", ex.Message));
            SetUpdateStatus("Settings_UpdateCheckError", brushKey: "XboxStatusErrBrush");
            System.Windows.MessageBox.Show(
                this,
                Loc.Format("Update_ErrorMsg", ex.Message),
                Loc.Get("Update_ErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            if (_updateDownloadCts == cts)
            {
                _updateDownloadCts = null;
            }
            cts.Dispose();

            if (!launchingUpdate)
            {
                BtnCheckUpdates.IsEnabled = true;
                BtnUpdateDismiss.IsEnabled = true;
                BtnUpdateInstall.IsEnabled = true;
                BtnSettingsInstallUpdate.IsEnabled = true;
                BtnUpdateGitHub.IsEnabled = true;
                RefreshUpdateUi();
            }
        }
    }

    private void OpenUpdateReleaseNotes_Click(object sender, RoutedEventArgs e)
    {
        OpenExternalUrl(_availableUpdate?.HtmlUrl ?? AppUpdater.ReleasesPageUrl);
    }

    private void DismissUpdateBanner_Click(object sender, RoutedEventArgs e)
    {
        if (_updateDownloadCts is not null) return;
        UpdateBanner.Visibility = Visibility.Collapsed;
    }

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failures
        }
    }

    private async void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        _allowClose = true;
        await _app.ExitApplicationAsync();
    }
}
