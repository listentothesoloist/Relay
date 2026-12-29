using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using VpnZapretSwitcher.App.Localization;
using VpnZapretSwitcher.Core.Models;

namespace VpnZapretSwitcher.App;

public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _vpnItem;
    private readonly ToolStripMenuItem _zapretItem;
    private readonly ToolStripMenuItem _offItem;
    private readonly ToolStripMenuItem _autoSwitchItem;
    private readonly ToolStripMenuItem _resetItem;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly Dictionary<EngineState, Icon> _iconCache = new();
    private readonly Dictionary<EngineState, IntPtr> _iconHandles = new();
    private bool _disposed;

    public event Action<OperatingMode>? ModeSelected;
    public event Action<bool>? AutoSwitchToggled;
    public event Action? EmergencyResetRequested;
    public event Action? OpenWindowRequested;
    public event Action? ExitRequested;

    public TrayIconManager()
    {
        foreach (EngineState state in Enum.GetValues<EngineState>())
        {
            var (icon, handle) = CreateStatusIcon(state);
            _iconCache[state] = icon;
            _iconHandles[state] = handle;
        }

        var menu = new ContextMenuStrip();
        _vpnItem = new ToolStripMenuItem("VPN", null, (_, _) => ModeSelected?.Invoke(OperatingMode.Vpn));
        _zapretItem = new ToolStripMenuItem("Zapret", null, (_, _) => ModeSelected?.Invoke(OperatingMode.Zapret));
        _offItem = new ToolStripMenuItem(Loc.Get("Common_Off"), null, (_, _) => ModeSelected?.Invoke(OperatingMode.Off));
        _autoSwitchItem = new ToolStripMenuItem(Loc.Get("Home_AutoSwitch")) { CheckOnClick = true };
        _autoSwitchItem.Click += (_, _) => AutoSwitchToggled?.Invoke(_autoSwitchItem.Checked);

        _resetItem = new ToolStripMenuItem(Loc.Get("Home_NetworkReset"), null, (_, _) => EmergencyResetRequested?.Invoke());
        _openItem = new ToolStripMenuItem(Loc.Get("Tray_Open"), null, (_, _) => OpenWindowRequested?.Invoke());
        _openItem.Font = new Font(_openItem.Font, FontStyle.Bold);
        _exitItem = new ToolStripMenuItem(Loc.Get("Common_Exit"), null, (_, _) => ExitRequested?.Invoke());

        menu.Items.AddRange(
        [
            _vpnItem,
            _zapretItem,
            _offItem,
            new ToolStripSeparator(),
            _autoSwitchItem,
            _resetItem,
            new ToolStripSeparator(),
            _openItem,
            _exitItem
        ]);

        _notifyIcon = new NotifyIcon
        {
            Icon = _iconCache[EngineState.Off],
            Text = $"Relay — {Loc.Get("Common_Off")}",
            ContextMenuStrip = menu,
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => OpenWindowRequested?.Invoke();
    }

    public void UpdateLanguage()
    {
        if (_disposed) return;
        _offItem.Text = Loc.Get("Common_Off");
        _autoSwitchItem.Text = Loc.Get("Home_AutoSwitch");
        _resetItem.Text = Loc.Get("Home_NetworkReset");
        _openItem.Text = Loc.Get("Tray_Open");
        _exitItem.Text = Loc.Get("Common_Exit");
    }

    public void UpdateState(EngineState state, OperatingMode activeMode, bool autoSwitchEnabled)
    {
        if (_disposed) return;

        _notifyIcon.Icon = _iconCache.TryGetValue(state, out var icon) ? icon : _iconCache[EngineState.Off];

        _vpnItem.Checked = activeMode == OperatingMode.Vpn && state == EngineState.Vpn;
        _zapretItem.Checked = activeMode == OperatingMode.Zapret && state == EngineState.Zapret;
        _offItem.Checked = activeMode == OperatingMode.Off && state == EngineState.Off;
        _autoSwitchItem.Checked = autoSwitchEnabled;

        string stateText = state switch
        {
            EngineState.Vpn => "VPN",
            EngineState.Zapret => "Zapret",
            EngineState.Switching => "...",
            EngineState.Error => Loc.Get("Status_Error"),
            _ => Loc.Get("Common_Off")
        };

        string tooltip = $"Relay — {stateText}";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    public void ShowNotification(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.ShowBalloonTip(2500, title, text, icon);
        }
        catch
        {
            // Notifications are best-effort
        }
    }

    private static (Icon Icon, IntPtr Handle) CreateStatusIcon(EngineState state)
    {
        Color fill = state switch
        {
            EngineState.Vpn => Color.FromArgb(59, 130, 246),      // Blue
            EngineState.Zapret => Color.FromArgb(16, 185, 129),   // Emerald
            EngineState.Switching => Color.FromArgb(245, 158, 11),// Amber
            EngineState.Error => Color.FromArgb(239, 68, 68),     // Red
            _ => Color.FromArgb(107, 114, 128)                    // Gray
        };

        string letter = state switch
        {
            EngineState.Vpn => "V",
            EngineState.Zapret => "Z",
            EngineState.Switching => "•",
            EngineState.Error => "!",
            _ => ""
        };

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(fill);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);

            using var ringPen = new Pen(Color.FromArgb(200, 255, 255, 255), 1.8f);
            g.DrawEllipse(ringPen, 3, 3, 26, 26);

            if (!string.IsNullOrEmpty(letter))
            {
                using var font = new Font("Segoe UI", 14, FontStyle.Bold, GraphicsUnit.Pixel);
                using var textBrush = new SolidBrush(Color.White);
                var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                g.DrawString(letter, font, textBrush, new RectangleF(0, 1, 32, 30), sf);
            }
            else
            {
                using var dotBrush = new SolidBrush(Color.FromArgb(220, 255, 255, 255));
                g.FillEllipse(dotBrush, 12, 12, 8, 8);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        Icon managedIcon = Icon.FromHandle(hIcon);
        return (managedIcon, hIcon);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();

        foreach (var icon in _iconCache.Values)
            icon.Dispose();
        _iconCache.Clear();

        foreach (var handle in _iconHandles.Values)
            DestroyIcon(handle);
        _iconHandles.Clear();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
