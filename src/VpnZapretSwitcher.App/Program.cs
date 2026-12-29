using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Native;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 4 && args[0].Equals("--apply-update", StringComparison.OrdinalIgnoreCase))
        {
            if (!int.TryParse(args[1], out int oldPid))
                oldPid = 0;
            return AppUpdater.RunApplyUpdateHelper(oldPid, args[2], args[3]);
        }

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--cleanup-update", StringComparison.OrdinalIgnoreCase))
            {
                string stagingDir = args[i + 1];
                _ = Task.Run(() => AppUpdater.CleanupStagingDirectoryAsync(stagingDir, Environment.ProcessPath));
                break;
            }
        }

        if (args.Length >= 4 && args[0].Equals("--tunnel-service", StringComparison.OrdinalIgnoreCase))
        {
            return TunnelServiceHost.Run(args[1], args[2], args[3]);
        }

        if (args.Length == 3 && args[0].Equals("--tunnel-service", StringComparison.OrdinalIgnoreCase))
        {
            return TunnelServiceHost.Run(AwgEngine.TunnelName, args[1], args[2]);
        }

        if (args.Length >= 1 && args[0].Equals("--test-vpn", StringComparison.OrdinalIgnoreCase))
        {
            return RunVpnSelfTestAsync().GetAwaiter().GetResult();
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    private static async Task<int> RunVpnSelfTestAsync()
    {
        Directory.CreateDirectory(AwgEngine.TunnelConfigDirectory);
        string reportPath = Path.Combine(AwgEngine.TunnelConfigDirectory, "test-vpn.log");
        var sb = new StringBuilder();

        void Emit(string line)
        {
            string entry = $"[{DateTime.Now:HH:mm:ss}] {line}";
            sb.AppendLine(entry);
            try { Console.WriteLine(entry); } catch { }
            try { File.WriteAllText(reportPath, sb.ToString()); } catch { }
        }

        var engine = new AwgEngine();
        var store = new SettingsStore();
        var settings = store.Load();

        try
        {
            var profile = settings.AwgProfiles.FirstOrDefault(p => p.Id == settings.SelectedAwgProfileId)
                          ?? settings.AwgProfiles.FirstOrDefault();

            if (profile is null)
            {
                Emit("FAIL: No AWG profile found in settings.json");
                return 1;
            }

            Emit("Stopping any running winws/winws2 and WinDivert before VPN test...");
            await ZapretEngine.KillOrphanWinwsProcessesAsync();
            await ZapretEngine.StopWinDivertDriversAsync();
            DnsNative.FlushResolverCache();

            Emit($"Starting test for profile: {profile.Name}");
            await engine.StartAsync(settings.AmneziaWgExePath, profile, msg => Emit($"INFO: {msg}"));
            Emit($"StartAsync completed. IsRunning={engine.IsRunning()}");

            // Discover named pipes matching tunnel name
            try
            {
                var pipes = Directory.GetFiles(@"\\.\pipe\", $"*{AwgEngine.TunnelName}*");
                Emit($"Named pipes: {(pipes.Length > 0 ? string.Join(", ", pipes) : "NONE")}");
            }
            catch (Exception ex)
            {
                Emit($"Pipe enum error: {ex.Message}");
            }

            TunnelStats stats = new();
            for (int i = 1; i <= 8; i++)
            {
                await Task.Delay(1000);
                stats = await engine.QueryStatsAsync(settings.AmneziaWgExePath);
                Emit($"Tick {i}s: IsUp={stats.IsUp}, Endpoint={stats.Endpoint ?? "—"}, Rx={stats.RxBytes}, Tx={stats.TxBytes}, HS={stats.LatestHandshake?.ToString("u") ?? "—"}");
                if (stats.LatestHandshake is not null)
                    break;
            }

            // Log interface IP, DNS, MTU, and index while connected
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.Name.Equals(AwgEngine.TunnelName, StringComparison.OrdinalIgnoreCase)))
                {
                    var props = ni.GetIPProperties();
                    var v4 = props.GetIPv4Properties();
                    var ips = string.Join(", ", props.UnicastAddresses.Select(u => $"{u.Address}/{u.PrefixLength}({u.DuplicateAddressDetectionState})"));
                    var dns = string.Join(", ", props.DnsAddresses.Select(d => d.ToString()));
                    Emit($"Interface {ni.Name}: Status={ni.OperationalStatus}, Index={v4.Index}, MTU={v4.Mtu}, IPs=[{ips}], DNS=[{dns}]");
                }
            }
            catch (Exception ex) { Emit($"NI inspect error: {ex.Message}"); }

            try
            {
                var rpsi = new System.Diagnostics.ProcessStartInfo("route", "print 0.0.0.0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };
                using var rp = System.Diagnostics.Process.Start(rpsi);
                string rout = rp!.StandardOutput.ReadToEnd();
                rp.WaitForExit(3000);
                foreach (var line in rout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(l => l.Contains("0.0.0.0")))
                    Emit($"ROUTE: {line.Trim()}");
            }
            catch (Exception ex) { Emit($"Route inspect error: {ex.Message}"); }

            try
            {
                var npsi = new System.Diagnostics.ProcessStartInfo("netsh", "interface ipv4 show interfaces")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };
                using var np = System.Diagnostics.Process.Start(npsi);
                string nout = np!.StandardOutput.ReadToEnd();
                np.WaitForExit(3000);
                foreach (var line in nout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    Emit($"IF: {line.Trim()}");
            }
            catch (Exception ex) { Emit($"netsh inspect error: {ex.Message}"); }

            bool pingOk = false;
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync("1.1.1.1", 2500);
                pingOk = reply.Status == IPStatus.Success;
                Emit($"Ping 1.1.1.1: {reply.Status} ({reply.RoundtripTime} ms)");
            }
            catch (Exception ex)
            {
                Emit($"Ping 1.1.1.1 error: {ex.Message} | Inner: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}");
            }

            bool httpOk = false;
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(4) };
                var resp = await http.GetAsync("https://1.1.1.1/cdn-cgi/trace");
                httpOk = resp.IsSuccessStatusCode;
                string body = await resp.Content.ReadAsStringAsync();
                string ipLine = body.Split('\n').FirstOrDefault(l => l.StartsWith("ip=")) ?? "";
                Emit($"HTTPS 1.1.1.1: {(int)resp.StatusCode} {ipLine}");
            }
            catch (Exception ex)
            {
                Emit($"HTTPS 1.1.1.1 error: {ex.Message} | Inner: {ex.InnerException?.GetType().Name}: {ex.InnerException?.Message}");
            }

            bool dnsOk = false;
            try
            {
                var addrs = await Dns.GetHostAddressesAsync("google.com");
                dnsOk = addrs.Length > 0;
                Emit($"DNS google.com: {string.Join(", ", addrs.Take(3).Select(a => a.ToString()))}");
            }
            catch (Exception ex)
            {
                Emit($"DNS google.com error: {ex.Message}");
            }

            bool runningOk = engine.IsRunning();
            Emit("Stopping tunnel...");
            await engine.StopAsync(settings.AmneziaWgExePath);
            await Task.Delay(500);
            bool gone = !WindowsServiceNative.ServiceExists(AwgEngine.ServiceName);
            Emit($"Stopped. ServiceExists={!gone}");

            if (runningOk && gone && stats.LatestHandshake is not null && pingOk && httpOk && dnsOk)
            {
                Emit("RESULT: PASS");
                return 0;
            }

            Emit($"RESULT: PARTIAL/FAIL (running={runningOk}, gone={gone}, hs={stats.LatestHandshake is not null}, ping={pingOk}, https={httpOk}, dns={dnsOk})");
            return 1;
        }
        catch (Exception ex)
        {
            Emit($"FAIL: {ex.GetType().Name}: {ex.Message}");
            try { await engine.StopAsync(settings.AmneziaWgExePath); } catch { }
            return 1;
        }
    }
}
