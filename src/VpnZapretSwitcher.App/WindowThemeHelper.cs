using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VpnZapretSwitcher.App;

public static class WindowThemeHelper
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwcpRound = 2;
    private const int XboxCaptionColorRef = 0x001A1716; // COLORREF BGR for #16171A

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void EnableDarkTitleBar(Window window)
    {
        window.SourceInitialized += (_, _) => ApplyWindowChrome(window);
        if (PresentationSource.FromVisual(window) is not null)
        {
            ApplyWindowChrome(window);
        }
    }

    private static void ApplyWindowChrome(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            int useDarkMode = 1;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDarkMode, sizeof(int));

            int cornerPref = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

            int captionColor = XboxCaptionColorRef;
            DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
        }
        catch
        {
            // Older Windows versions safely ignore unsupported DWM attributes
        }
    }
}
