using System.Runtime.InteropServices;
using System.Text;

namespace VpnZapretSwitcher.Core.Services;

/// <summary>
/// Headless Windows Service entry point invoked by SCM when running AmneziaVPN's tunnel.dll
/// (WireGuardTunnelService) directly without the official AmneziaVPN GUI/service.
/// </summary>
public static class TunnelServiceHost
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte WireGuardTunnelServiceDelegate(
        [MarshalAs(UnmanagedType.LPWStr)] string configContent,
        [MarshalAs(UnmanagedType.LPWStr)] string tunnelName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    public static int Run(string tunnelName, string dllDir, string confPath)
    {
        string logPath = AwgEngine.TunnelHostLogPath;
        try
        {
            Directory.CreateDirectory(AwgEngine.TunnelConfigDirectory);
            Log(logPath, $"Starting tunnel host. tunnelName={tunnelName}, dllDir={dllDir}, confPath={confPath}");

            if (!Directory.Exists(dllDir))
            {
                Log(logPath, $"ERROR: DLL directory not found: {dllDir}");
                return 1;
            }

            string dllPath = Path.Combine(dllDir, "tunnel.dll");
            if (!File.Exists(dllPath))
            {
                Log(logPath, $"ERROR: tunnel.dll not found: {dllPath}");
                return 1;
            }

            if (!File.Exists(confPath))
            {
                Log(logPath, $"ERROR: Config file not found: {confPath}");
                return 1;
            }

            string configContent = File.ReadAllText(confPath, Encoding.UTF8);
            Log(logPath, $"Loaded config content ({configContent.Length} chars)");

            SetDllDirectoryW(dllDir);

            string wintunPath = Path.Combine(dllDir, "wintun.dll");
            if (File.Exists(wintunPath))
            {
                bool loaded = NativeLibrary.TryLoad(wintunPath, out _);
                Log(logPath, $"Preload wintun.dll: {(loaded ? "OK" : "FAILED")}");
            }

            IntPtr libHandle = NativeLibrary.Load(dllPath);
            IntPtr procPtr = NativeLibrary.GetExport(libHandle, "WireGuardTunnelService");
            var runTunnel = Marshal.GetDelegateForFunctionPointer<WireGuardTunnelServiceDelegate>(procPtr);

            Log(logPath, "Invoking WireGuardTunnelService(configContent, tunnelName)...");
            byte result = runTunnel(configContent, tunnelName);
            Log(logPath, $"WireGuardTunnelService returned: {result}");

            return result != 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Log(logPath, $"FATAL: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static void Log(string logPath, string message)
    {
        try
        {
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging is best-effort inside service host
        }
    }
}
