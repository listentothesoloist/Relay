using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VpnZapretSwitcher.App;

public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x9001;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkV = 0x56;

    private readonly Window _window;
    private HwndSource? _source;
    private bool _registered;
    private bool _disposed;

    public event Action? HotkeyPressed;

    public GlobalHotkeyManager(Window window)
    {
        _window = window;
    }

    public bool IsRegistered => _registered;

    public bool SetEnabled(bool enabled)
    {
        if (_disposed) return false;

        EnsureHook();
        if (_source is null) return false;

        if (enabled && !_registered)
        {
            _registered = RegisterHotKey(_source.Handle, HotkeyId, ModControl | ModAlt | ModNoRepeat, VkV);
            return _registered;
        }
        if (!enabled && _registered)
        {
            UnregisterHotKey(_source.Handle, HotkeyId);
            _registered = false;
        }
        return _registered;
    }

    private void EnsureHook()
    {
        if (_source is not null) return;

        var helper = new WindowInteropHelper(_window);
        if (helper.Handle == IntPtr.Zero)
        {
            helper.EnsureHandle();
        }

        _source = HwndSource.FromHwnd(helper.Handle);
        _source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            HotkeyPressed?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_source is not null)
        {
            if (_registered)
            {
                UnregisterHotKey(_source.Handle, HotkeyId);
                _registered = false;
            }
            _source.RemoveHook(WndProc);
            _source = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
