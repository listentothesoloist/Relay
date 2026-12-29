using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Native;
using VpnZapretSwitcher.Core.Parsers;
using VpnZapretSwitcher.Core.Services;

int passed = 0;
int failed = 0;

async Task RunTest(string name, Func<Task> test)
{
    try
    {
        await test();
        Console.WriteLine($"PASS: {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"FAIL: {name} -> {ex.Message}");
        failed++;
    }
}

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

// 1. AmneziaUriDecoder tests
await RunTest("AmneziaUriDecoder decodes valid qCompress vpn:// URI", () =>
{
    const string sampleConfig = """
        [Interface]
        Address = 10.8.1.2/32
        DNS = 1.1.1.1
        PrivateKey = AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=
        Jc = 4
        Jmin = 40
        Jmax = 70
        S1 = 15
        S2 = 20
        H1 = 100
        H2 = 200
        H3 = 300
        H4 = 400

        [Peer]
        PublicKey = BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=
        Endpoint = 1.2.3.4:51820
        AllowedIPs = 0.0.0.0/0
        """;

    string lastConfigJson = JsonSerializer.Serialize(new { config = sampleConfig });
    string rootJson = JsonSerializer.Serialize(new
    {
        description = "My Selfhosted VPS",
        containers = new[]
        {
            new
            {
                container = "amnezia-awg",
                awg = new
                {
                    last_config = lastConfigJson
                }
            }
        }
    });

    byte[] rawBytes = Encoding.UTF8.GetBytes(rootJson);
    using var zlibStream = new MemoryStream();
    using (var compressor = new ZLibStream(zlibStream, CompressionLevel.Optimal, leaveOpen: true))
    {
        compressor.Write(rawBytes, 0, rawBytes.Length);
    }
    byte[] zlibBytes = zlibStream.ToArray();

    byte[] qCompressed = new byte[4 + zlibBytes.Length];
    BinaryPrimitives.WriteUInt32BigEndian(qCompressed.AsSpan(0, 4), (uint)rawBytes.Length);
    Buffer.BlockCopy(zlibBytes, 0, qCompressed, 4, zlibBytes.Length);

    string base64Url = Convert.ToBase64String(qCompressed).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    string uri = "vpn://" + base64Url;

    var (profileName, configContent) = AmneziaUriDecoder.DecodeVpnUri(uri);
    Assert(profileName == "My Selfhosted VPS", $"Unexpected profile name: {profileName}");
    Assert(configContent.Contains("[Interface]", StringComparison.Ordinal), "Missing [Interface]");
    Assert(configContent.Contains("Jc = 4", StringComparison.Ordinal), "Missing AWG Jc parameter");
    Assert(configContent.Contains("Endpoint = 1.2.3.4:51820", StringComparison.Ordinal), "Missing Endpoint");
    return Task.CompletedTask;
});

await RunTest("AmneziaUriDecoder rejects invalid URI and ValidateAwgConfig catches missing fields", () =>
{
    bool threw = false;
    try { AmneziaUriDecoder.DecodeVpnUri("http://not-a-vpn-uri"); }
    catch (FormatException) { threw = true; }
    Assert(threw, "Expected FormatException for non-vpn:// URI");

    var (valid, err, _) = AmneziaUriDecoder.ValidateAwgConfig("[Interface]\nPrivateKey = abc\n");
    Assert(!valid && !string.IsNullOrEmpty(err), "Expected validation error for incomplete AWG config");

    const string dnsPlaceholderConfig = """
        [Interface]
        Address = 10.8.1.2/32
        DNS = $PRIMARY_DNS, $SECONDARY_DNS
        PrivateKey = AAAA=
        [Peer]
        PublicKey = BBBB=
        Endpoint = 1.2.3.4:51820
        """;
    var (dnsValid, _, normalizedDns) = AmneziaUriDecoder.ValidateAwgConfig(dnsPlaceholderConfig);
    Assert(dnsValid, "Config with DNS placeholders should validate");
    Assert(normalizedDns.Contains("DNS = 1.1.1.1, 1.0.0.1", StringComparison.Ordinal),
        $"Expected DNS placeholders replaced, got: {normalizedDns}");
    return Task.CompletedTask;
});

// 2. ZapretBatParser tests
await RunTest("ZapretBatParser parses multi-line Flowseal bat with GameFilter toggle", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_zapret_test_" + Guid.NewGuid().ToString("N"));
    try
    {
        string binDir = Path.Combine(tempDir, "bin");
        string listsDir = Path.Combine(tempDir, "lists");
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(listsDir);
        File.WriteAllBytes(Path.Combine(binDir, "winws.exe"), []);

        string batContent = """
            @echo off
            set "BIN=%~dp0bin\"
            set "LISTS=%~dp0lists\"
            start "zapret: general" /min "%BIN%winws.exe" --wf-tcp=80,443 --wf-udp=443,%GameFilter% ^
            --filter-udp=443 --hostlist="%LISTS%list-general.txt" --dpi-desync=fake ^
            --dpi-desync-repeats=6
            """;
        File.WriteAllText(Path.Combine(tempDir, "general (ALT).bat"), batContent);
        File.WriteAllText(Path.Combine(tempDir, "service.bat"), "echo utility script");

        string? resolvedWinws = ZapretBatParser.ResolveWinwsPath(tempDir);
        Assert(resolvedWinws is not null && resolvedWinws.EndsWith(@"bin\winws.exe", StringComparison.OrdinalIgnoreCase),
            $"Unexpected winws path: {resolvedWinws}");

        var presetsOn = ZapretBatParser.ScanDirectory(tempDir, gameFilterEnabled: true);
        Assert(presetsOn.Count == 1, $"Expected 1 preset (skipping service.bat), got {presetsOn.Count}");
        Assert(presetsOn[0].Name == "general (ALT)", $"Unexpected preset name: {presetsOn[0].Name}");
        Assert(presetsOn[0].Arguments.Contains("--wf-udp=443,1024-65535", StringComparison.Ordinal),
            $"Expected expanded GameFilter=1024-65535, got: {presetsOn[0].Arguments}");
        Assert(presetsOn[0].Arguments.Contains(listsDir, StringComparison.OrdinalIgnoreCase),
            $"Expected expanded %LISTS%, got: {presetsOn[0].Arguments}");
        Assert(presetsOn[0].Arguments.Contains("--dpi-desync-repeats=6", StringComparison.Ordinal),
            $"Expected caret continuation joined, got: {presetsOn[0].Arguments}");

        var presetsOff = ZapretBatParser.ScanDirectory(tempDir, gameFilterEnabled: false);
        Assert(presetsOff[0].Arguments.Contains("--wf-udp=443,12", StringComparison.Ordinal),
            $"Expected expanded GameFilter=12, got: {presetsOff[0].Arguments}");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 3. JobObject test
await RunTest("JobObject kills assigned child process on Dispose", async () =>
{
    var psi = new ProcessStartInfo
    {
        FileName = "cmd.exe",
        Arguments = "/c ping -n 30 127.0.0.1 >nul",
        UseShellExecute = false,
        CreateNoWindow = true
    };

    using var child = Process.Start(psi) ?? throw new Exception("Failed to start dummy child process");
    using (var job = new JobObject())
    {
        job.AssignProcess(child);
        await Task.Delay(150);
        Assert(!child.HasExited, "Child process should still be running before JobObject.Dispose()");
    }

    bool exited = child.WaitForExit(2000);
    Assert(exited, "Child process was NOT terminated within 2s after JobObject.Dispose()");
});

// 4. SettingsStore round-trip test
await RunTest("SettingsStore round-trips AppSettings atomically", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_settings_test_" + Guid.NewGuid().ToString("N"));
    string settingsFile = Path.Combine(tempDir, "settings.json");
    try
    {
        var store = new SettingsStore(settingsFile);
        var original = new AppSettings
        {
            AmneziaWgExePath = @"C:\Custom\amneziawg.exe",
            ZapretDirectory = @"C:\Zapret",
            SelectedZapretPresetName = "general (ALT)",
            AutoSwitchForGames = true,
            ReturnToVpnDelaySeconds = 12,
            StartupMode = OperatingMode.Vpn,
            GameExecutables = ["valorant.exe", "cs2.exe"],
            AwgProfiles =
            [
                new AwgProfile { Name = "VPS 1", ConfigContent = "[Interface]\nPrivateKey=x\n" }
            ]
        };

        store.Save(original);
        var loaded = store.Load();

        Assert(loaded.AmneziaWgExePath == original.AmneziaWgExePath, "AmneziaWgExePath mismatch");
        Assert(loaded.ZapretDirectory == original.ZapretDirectory, "ZapretDirectory mismatch");
        Assert(loaded.SelectedZapretPresetName == "general (ALT)", "Preset mismatch");
        Assert(loaded.ReturnToVpnDelaySeconds == 12, "Delay mismatch");
        Assert(loaded.StartupMode == OperatingMode.Vpn, "StartupMode mismatch");
        Assert(loaded.GameExecutables.Count == 2, "GameExecutables count mismatch");
        Assert(loaded.AwgProfiles.Count == 1 && loaded.AwgProfiles[0].Name == "VPS 1", "AwgProfiles mismatch");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 5. GameWatcherService tests
await RunTest("GameWatcherService switches VPN -> Zapret -> debounce -> VPN and respects manual override", async () =>
{
    var settings = new AppSettings
    {
        AutoSwitchForGames = true,
        ReturnToVpnDelaySeconds = 8,
        GameExecutables = ["cs2.exe"]
    };

    var currentMode = OperatingMode.Vpn;
    var runningProcesses = new List<string> { "explorer" };
    var now = DateTimeOffset.UtcNow;
    var switches = new List<OperatingMode>();

    using var watcher = new GameWatcherService(
        settingsProvider: () => settings,
        currentModeProvider: () => currentMode,
        switchModeAction: (target, _) =>
        {
            switches.Add(target);
            currentMode = target;
            return Task.CompletedTask;
        },
        processNameProvider: () => runningProcesses,
        clock: () => now,
        pollInterval: TimeSpan.FromHours(1));

    // Baseline: no game running
    await watcher.EvaluateOnceAsync();
    Assert(switches.Count == 0 && currentMode == OperatingMode.Vpn, "Should stay in VPN without game");

    // Game launches -> switches to Zapret
    runningProcesses = ["explorer", "cs2"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret && switches.Count == 1, "Should switch to Zapret when cs2 starts");

    // Game exits -> debounce prevents immediate return
    runningProcesses = ["explorer"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret, "Should wait for debounce before returning to VPN");

    // 5 seconds pass (< 8s) -> still Zapret
    now = now.AddSeconds(5);
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret, "Should still be in Zapret at 5s");

    // 9 seconds total (>= 8s) -> returns to VPN
    now = now.AddSeconds(4);
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn && switches.Count == 2, "Should return to VPN after debounce");

    // Manual override test: game starts -> switches to Zapret -> user forces VPN -> watcher must NOT revert it
    runningProcesses = ["explorer", "cs2"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret, "Should switch to Zapret again");

    currentMode = OperatingMode.Vpn;
    watcher.NotifyManualModeChange();
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn, "Watcher must respect manual override while game is running");

    // Closing game clears manual override; restarting game triggers switch again
    runningProcesses = ["explorer"];
    await watcher.EvaluateOnceAsync();
    runningProcesses = ["explorer", "cs2"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret, "After game restarts, auto-switch should work again");
});

// 6. Zapret 2.0.0 (winws2.exe) parser test
await RunTest("ZapretBatParser parses Zapret 2.0.0 winws2.exe bat across blank lines and expands Lua/YoutubeWS", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_zapret2_test_" + Guid.NewGuid().ToString("N"));
    try
    {
        string binDir = Path.Combine(tempDir, "bin");
        string listsDir = Path.Combine(tempDir, "lists");
        string luaDir = Path.Combine(tempDir, "lua");
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(listsDir);
        Directory.CreateDirectory(luaDir);
        File.WriteAllBytes(Path.Combine(binDir, "winws2.exe"), []);
        File.WriteAllText(Path.Combine(luaDir, "wssize-compensate.lua"), "-- dummy");

        string batContent = """
            @echo off
            set "BIN=%~dp0bin\"
            set "LISTS=%~dp0lists\"
            set "LUA=%~dp0lua\"
            cd /d %BIN%

            start "zapret: %~n0" /min "%BIN%winws2.exe" --wf-tcp-out=80,443,%GameFilterTCP% --wf-udp-out=443,%GameFilterUDP% %YoutubeWSOptions% ^

            --lua-init=@"%LUA%blobs.lua" ^
            --lua-init=@"%LUA%zapret-lib.lua" ^

            %YoutubeWSProfile% ^
            --name="Domain TLS" ^
            --filter-tcp=80,443 ^
            --hostlist="%LISTS%list-general.txt" ^
            --new ^

            --name="GameFilter UDP" ^
            --filter-udp=%GameFilterUDP% ^
            --ipset="%LISTS%ipset-all.txt" ^
            --payload=all ^
            --lua-desync=fake:blob=ACTIVE_GAME:repeats=12:payload=all
            """;
        File.WriteAllText(Path.Combine(tempDir, "general.bat"), batContent);

        string? resolved = ZapretBatParser.ResolveWinwsPath(tempDir);
        Assert(resolved is not null && resolved.EndsWith(@"bin\winws2.exe", StringComparison.OrdinalIgnoreCase),
            $"Expected bin\\winws2.exe, got: {resolved}");

        var presetsOn = ZapretBatParser.ScanDirectory(tempDir, gameFilterEnabled: true);
        Assert(presetsOn.Count == 1, $"Expected 1 preset, got {presetsOn.Count}");
        string args = presetsOn[0].Arguments;

        Assert(args.Contains("--wf-tcp-out=80,443,1024-65535", StringComparison.Ordinal),
            $"Missing expanded GameFilterTCP: {args}");
        Assert(args.Contains("--wf-udp-out=443,1024-65535", StringComparison.Ordinal),
            $"Missing expanded GameFilterUDP: {args}");
        Assert(args.Contains("--wf-tcp-empty=1", StringComparison.Ordinal),
            $"Missing expanded YoutubeWSOptions: {args}");
        Assert(args.Contains("--name=GooglevideoWS", StringComparison.Ordinal),
            $"Missing expanded YoutubeWSProfile: {args}");
        Assert(args.Contains(Path.Combine(luaDir, "blobs.lua"), StringComparison.OrdinalIgnoreCase),
            $"Missing expanded %LUA%: {args}");
        Assert(args.Contains("--name=\"GameFilter UDP\"", StringComparison.Ordinal),
            $"Did not join across blank lines after ^ to final GameFilter UDP block: {args}");
        Assert(args.Contains("ACTIVE_GAME:repeats=12", StringComparison.Ordinal),
            $"Missing trailing desync arg: {args}");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 7. AwgEngine extended AWG 2.5+ detection & backend resolution test
await RunTest("AwgEngine detects extended AWG keys and selects tunnel.dll automatically", () =>
{
    const string standardAwg = """
        [Interface]
        PrivateKey = AAAA=
        Jc = 4
        Jmin = 40
        Jmax = 70
        S1 = 15
        S2 = 20
        H1 = 1
        H2 = 2
        H3 = 3
        H4 = 4
        [Peer]
        PublicKey = BBBB=
        Endpoint = 1.2.3.4:51820
        """;

    const string extendedAwg = """
        [Interface]
        PrivateKey = AAAA=
        HeaderProtectionKey = CCCC=
        RandomTrailers = true
        DisableCookies = true
        RekeyAfterTime = 120
        [Peer]
        PublicKey = BBBB=
        Endpoint = 1.2.3.4:51820
        """;

    Assert(!AwgEngine.HasExtendedAwgKeys(standardAwg), "Standard AWG 2.0 config should not be flagged as extended");
    Assert(AwgEngine.HasExtendedAwgKeys(extendedAwg), "Config with HeaderProtectionKey/RandomTrailers/DisableCookies must be flagged as extended");

    if (File.Exists(AwgEngine.DefaultAmneziaVpnTunnelDllPath))
    {
        var (useDll, backendPath, _) = AwgEngine.ResolveBackend(AwgEngine.DefaultAmneziaWgExePath, extendedAwg);
        Assert(useDll && backendPath.Equals(AwgEngine.DefaultAmneziaVpnTunnelDllPath, StringComparison.OrdinalIgnoreCase),
            $"Expected auto-selection of tunnel.dll for extended AWG config, got useDll={useDll}, path={backendPath}");
    }
    return Task.CompletedTask;
});

// 8. VLESS Reality parsing + sing-box 1.12 / 1.11 config builder test
await RunTest("ProxyUriParser parses vless:// Reality and generates sing-box 1.12 and 1.11 configs", () =>
{
    const string uri = "vless://11111111-2222-3333-4444-555555555555@example.com:443?encryption=none&flow=xtls-rprx-vision&security=reality&sni=www.microsoft.com&fp=chrome&pbk=TEST_PUBLIC_KEY&sid=abcd1234&type=tcp#DE%20Reality";
    var profiles = ProxyUriParser.ParseImportText(uri);
    Assert(profiles.Count == 1, $"Expected 1 profile, got {profiles.Count}");
    var p = profiles[0];
    Assert(p.Protocol == VpnProtocol.Vless, $"Expected Vless protocol, got {p.Protocol}");
    Assert(p.Name == "DE Reality", $"Unexpected name: {p.Name}");
    Assert(ProxyUriParser.ExtractEndpointDisplay(p) == "example.com:443", "Unexpected endpoint display");

    // sing-box 1.12
    string json12 = ProxyUriParser.BuildSingBoxConfig(p, majorVersion: 1, minorVersion: 12, clashApiPort: 19090);
    using (var doc12 = JsonDocument.Parse(json12))
    {
        var root = doc12.RootElement;
        Assert(root.GetProperty("route").GetProperty("default_domain_resolver").GetString() == "dns-direct",
            "Expected default_domain_resolver in 1.12 config");
        var servers = root.GetProperty("dns").GetProperty("servers");
        Assert(servers[0].GetProperty("type").GetString() == "https", "Expected type=https DNS in 1.12");
        Assert(!servers[1].TryGetProperty("detour", out _), "Direct DNS in 1.12 must not set detour");
        Assert(root.GetProperty("route").GetProperty("rules")[0].GetProperty("action").GetString() == "sniff",
            "Expected sniff action rule in 1.12");
        Assert(root.GetProperty("experimental").GetProperty("clash_api").GetProperty("external_controller").GetString() == "127.0.0.1:19090",
            "Expected clash_api external_controller");

        var ob = root.GetProperty("outbounds")[0];
        Assert(ob.GetProperty("flow").GetString() == "xtls-rprx-vision", "Missing flow");
        var tls = ob.GetProperty("tls");
        Assert(tls.GetProperty("utls").GetProperty("enabled").GetBoolean(), "uTLS must be enabled for Reality");
        Assert(tls.GetProperty("reality").GetProperty("public_key").GetString() == "TEST_PUBLIC_KEY", "Missing reality pbk");
        Assert(tls.GetProperty("reality").GetProperty("short_id").GetString() == "abcd1234", "Missing reality sid");
    }

    // sing-box 1.11
    string json11 = ProxyUriParser.BuildSingBoxConfig(p, majorVersion: 1, minorVersion: 11, clashApiPort: 19091);
    using (var doc11 = JsonDocument.Parse(json11))
    {
        var root = doc11.RootElement;
        Assert(root.GetProperty("dns").GetProperty("servers")[0].GetProperty("address").GetString() == "https://1.1.1.1/dns-query",
            "Expected address-style DNS in 1.11");
        Assert(root.GetProperty("dns").TryGetProperty("rules", out _), "Expected dns.rules in 1.11");
        Assert(!root.GetProperty("route").TryGetProperty("default_domain_resolver", out _),
            "1.11 config should not have default_domain_resolver");
    }
    return Task.CompletedTask;
});

// 9. Hysteria2, Trojan, Shadowsocks (SIP002 & legacy) tests
await RunTest("ProxyUriParser parses hy2://, trojan://, and ss:// (SIP002 and legacy)", () =>
{
    var hy2 = ProxyUriParser.ParseSingleUri("hy2://secret@hy.example.com:8443?obfs=salamander&obfs-password=obfspw&sni=cdn.example.com&insecure=1#HY2-Node");
    Assert(hy2.Protocol == VpnProtocol.Hysteria2 && hy2.Name == "HY2-Node", "hy2 parse mismatch");
    using (var hyDoc = JsonDocument.Parse(ProxyUriParser.BuildSingBoxConfig(hy2)))
    {
        var ob = hyDoc.RootElement.GetProperty("outbounds")[0];
        Assert(ob.GetProperty("obfs").GetProperty("type").GetString() == "salamander", "Missing salamander obfs");
        Assert(ob.GetProperty("tls").GetProperty("insecure").GetBoolean(), "Missing insecure=true");
    }

    var trojan = ProxyUriParser.ParseSingleUri("trojan://tpass@tr.example.com:443?type=ws&path=%2Fws&host=ws.example.com&sni=ws.example.com#TR-Node");
    Assert(trojan.Protocol == VpnProtocol.Trojan && trojan.Name == "TR-Node", "trojan parse mismatch");
    using (var trDoc = JsonDocument.Parse(ProxyUriParser.BuildSingBoxConfig(trojan)))
    {
        var ob = trDoc.RootElement.GetProperty("outbounds")[0];
        Assert(ob.GetProperty("transport").GetProperty("type").GetString() == "ws", "Missing ws transport");
        Assert(ob.GetProperty("transport").GetProperty("path").GetString() == "/ws", "Missing ws path");
    }

    string sip002Creds = Convert.ToBase64String(Encoding.UTF8.GetBytes("aes-256-gcm:pass123")).TrimEnd('=');
    var ssSip = ProxyUriParser.ParseSingleUri($"ss://{sip002Creds}@ss.example.com:8388#SS-SIP");
    Assert(ssSip.Protocol == VpnProtocol.Shadowsocks && ssSip.Name == "SS-SIP", "ss SIP002 mismatch");

    string legacyPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("chacha20-ietf-poly1305:pw@legacy.example.com:9000")).TrimEnd('=');
    var ssLegacy = ProxyUriParser.ParseSingleUri($"ss://{legacyPayload}#SS-Legacy");
    Assert(ssLegacy.Protocol == VpnProtocol.Shadowsocks && ssLegacy.Name == "SS-Legacy", "ss legacy mismatch");
    Assert(ProxyUriParser.ExtractEndpointDisplay(ssLegacy) == "legacy.example.com:9000", "ss legacy endpoint mismatch");
    return Task.CompletedTask;
});

// 10. WireGuard vs AmneziaWG detection and multi-URI batch import
await RunTest("ProxyUriParser detects WireGuard vs AmneziaWG and imports multiple URIs", () =>
{
    const string plainWg = """
        [Interface]
        Address = 10.0.0.2/32
        PrivateKey = AAAA=
        [Peer]
        PublicKey = BBBB=
        Endpoint = 1.2.3.4:51820
        """;
    var wgList = ProxyUriParser.ParseImportText(plainWg, "PlainWG");
    Assert(wgList.Count == 1 && wgList[0].Protocol == VpnProtocol.WireGuard, "Plain WG must detect as WireGuard");

    const string awgCfg = """
        [Interface]
        Address = 10.0.0.2/32
        PrivateKey = AAAA=
        Jc = 3
        [Peer]
        PublicKey = BBBB=
        Endpoint = 1.2.3.4:51820
        """;
    var awgList = ProxyUriParser.ParseImportText(awgCfg, "MyAWG");
    Assert(awgList.Count == 1 && awgList[0].Protocol == VpnProtocol.AmneziaWg, "AWG config must detect as AmneziaWg");

    string batch = string.Join("\n",
    [
        "vless://11111111-2222-3333-4444-555555555555@a.example.com:443?security=tls#One",
        "hy2://pw@b.example.com:443#Two"
    ]);
    var batchProfiles = ProxyUriParser.ParseImportText(batch);
    Assert(batchProfiles.Count == 2, $"Expected 2 profiles in batch import, got {batchProfiles.Count}");
    Assert(batchProfiles[0].Protocol == VpnProtocol.Vless && batchProfiles[1].Protocol == VpnProtocol.Hysteria2,
        "Batch profile protocols mismatch");
    return Task.CompletedTask;
});

// 11. Amnezia XRay (VLESS Reality) vpn:// container decoding
await RunTest("AmneziaUriDecoder.DecodeUniversalVpnUri decodes amnezia-xray VLESS Reality", () =>
{
    string xrayConfig = JsonSerializer.Serialize(new
    {
        outbounds = new[]
        {
            new
            {
                protocol = "vless",
                settings = new
                {
                    vnext = new[]
                    {
                        new
                        {
                            address = "xray.example.com",
                            port = 443,
                            users = new[]
                            {
                                new { id = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", flow = "xtls-rprx-vision", encryption = "none" }
                            }
                        }
                    }
                },
                streamSettings = new
                {
                    network = "tcp",
                    security = "reality",
                    realitySettings = new
                    {
                        serverName = "www.apple.com",
                        publicKey = "XRAY_PBK",
                        shortId = "0123",
                        fingerprint = "firefox"
                    }
                }
            }
        }
    });

    string rootJson = JsonSerializer.Serialize(new
    {
        description = "XRay Server",
        containers = new[]
        {
            new
            {
                container = "amnezia-xray",
                xray = new { last_config = xrayConfig }
            }
        }
    });

    byte[] rawBytes = Encoding.UTF8.GetBytes(rootJson);
    using var zlibStream = new MemoryStream();
    using (var compressor = new ZLibStream(zlibStream, CompressionLevel.Optimal, leaveOpen: true))
    {
        compressor.Write(rawBytes, 0, rawBytes.Length);
    }
    byte[] zlibBytes = zlibStream.ToArray();
    byte[] qCompressed = new byte[4 + zlibBytes.Length];
    BinaryPrimitives.WriteUInt32BigEndian(qCompressed.AsSpan(0, 4), (uint)rawBytes.Length);
    Buffer.BlockCopy(zlibBytes, 0, qCompressed, 4, zlibBytes.Length);
    string uri = "vpn://" + Convert.ToBase64String(qCompressed).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    var (name, proto, vlessUri) = AmneziaUriDecoder.DecodeUniversalVpnUri(uri);
    Assert(name == "XRay Server", $"Unexpected name: {name}");
    Assert(proto == VpnProtocol.Vless, $"Expected Vless, got {proto}");
    Assert(vlessUri.StartsWith("vless://", StringComparison.OrdinalIgnoreCase), $"Expected vless:// URI, got {vlessUri}");
    Assert(vlessUri.Contains("pbk=XRAY_PBK", StringComparison.Ordinal), "Missing pbk in extracted vless:// URI");
    Assert(vlessUri.Contains("fp=firefox", StringComparison.Ordinal), "Missing fp in extracted vless:// URI");
    return Task.CompletedTask;
});

// 12. SettingsStore backward compatibility test
await RunTest("SettingsStore loads legacy settings.json without Protocol or SingBoxExePath", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_legacy_test_" + Guid.NewGuid().ToString("N"));
    string settingsFile = Path.Combine(tempDir, "settings.json");
    try
    {
        Directory.CreateDirectory(tempDir);
        const string legacyJson = """
            {
              "AmneziaWgExePath": "C:\\Program Files\\AmneziaVPN\\tunnel.dll",
              "ZapretDirectory": "C:\\Zapret",
              "AwgProfiles": [
                {
                  "Id": "abc",
                  "Name": "Netherlands",
                  "ConfigContent": "[Interface]\nPrivateKey=x\n"
                }
              ]
            }
            """;
        File.WriteAllText(settingsFile, legacyJson);
        var loaded = new SettingsStore(settingsFile).Load();
        Assert(loaded.AwgProfiles.Count == 1, "Legacy profile missing");
        Assert(loaded.AwgProfiles[0].Protocol == VpnProtocol.AmneziaWg, "Legacy profile should default to AmneziaWg");
        Assert(loaded.AwgProfiles[0].Name == "Netherlands", "Legacy profile name mismatch");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 13. SingBoxEngine version parser test
await RunTest("SingBoxEngine.ParseSingBoxVersion handles 1.12, 1.11, and fallback", () =>
{
    Assert(SingBoxEngine.ParseSingBoxVersion("sing-box version 1.12.3\n") == (1, 12), "1.12.3 parse failed");
    Assert(SingBoxEngine.ParseSingBoxVersion("sing-box version 1.11.4") == (1, 11), "1.11.4 parse failed");
    Assert(SingBoxEngine.ParseSingBoxVersion("unknown output") == (1, 12), "Fallback parse failed");
    return Task.CompletedTask;
});

// 14. SingBoxDownloader.SelectReleaseAsset test
await RunTest("SingBoxDownloader.SelectReleaseAsset selects matching non-legacy Windows asset", () =>
{
    const string releaseJson = """
        {
          "tag_name": "v1.14.12",
          "assets": [
            {
              "name": "sing-box-1.14.12-windows-386.zip",
              "browser_download_url": "https://github.com/SagerNet/sing-box/releases/download/v1.14.12/sing-box-1.14.12-windows-386.zip",
              "size": 25086676
            },
            {
              "name": "sing-box-1.14.12-windows-amd64-legacy-windows-7.zip",
              "browser_download_url": "https://github.com/SagerNet/sing-box/releases/download/v1.14.12/sing-box-1.14.12-windows-amd64-legacy-windows-7.zip",
              "size": 25400970
            },
            {
              "name": "sing-box-1.14.12-windows-amd64.zip",
              "browser_download_url": "https://github.com/SagerNet/sing-box/releases/download/v1.14.12/sing-box-1.14.12-windows-amd64.zip",
              "size": 31405525
            },
            {
              "name": "sing-box-1.14.12-windows-arm64.zip",
              "browser_download_url": "https://github.com/SagerNet/sing-box/releases/download/v1.14.12/sing-box-1.14.12-windows-arm64.zip",
              "size": 28072420
            }
          ]
        }
        """;

    var x64 = SingBoxDownloader.SelectReleaseAsset(releaseJson, Architecture.X64);
    Assert(x64.TagName == "v1.14.12", $"Unexpected tag: {x64.TagName}");
    Assert(x64.AssetName == "sing-box-1.14.12-windows-amd64.zip", $"Expected non-legacy amd64 asset, got {x64.AssetName}");
    Assert(x64.SizeBytes == 31405525, $"Unexpected size: {x64.SizeBytes}");

    var arm64 = SingBoxDownloader.SelectReleaseAsset(releaseJson, Architecture.Arm64);
    Assert(arm64.AssetName == "sing-box-1.14.12-windows-arm64.zip", $"Expected arm64 asset, got {arm64.AssetName}");
    return Task.CompletedTask;
});

// 15. SingBoxDownloader.ExtractSingBoxFromZip test
await RunTest("SingBoxDownloader.ExtractSingBoxFromZip extracts only sing-box.exe", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_sbzip_test_" + Guid.NewGuid().ToString("N"));
    string zipPath = Path.Combine(tempDir, "release.zip");
    string extractDir = Path.Combine(tempDir, "out");
    string targetExe = Path.Combine(extractDir, "sing-box.exe");

    try
    {
        Directory.CreateDirectory(tempDir);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exeEntry = zip.CreateEntry("sing-box-1.14.12-windows-amd64/sing-box.exe");
            using (var s = exeEntry.Open())
            {
                s.Write(Encoding.ASCII.GetBytes("FAKE_SING_BOX_BINARY"));
            }

            var licEntry = zip.CreateEntry("sing-box-1.14.12-windows-amd64/LICENSE");
            using (var s = licEntry.Open())
            {
                s.Write(Encoding.ASCII.GetBytes("GPL"));
            }
        }

        SingBoxDownloader.ExtractSingBoxFromZip(zipPath, targetExe);

        Assert(File.Exists(targetExe), "sing-box.exe was not extracted");
        Assert(File.ReadAllText(targetExe) == "FAKE_SING_BOX_BINARY", "Extracted binary content mismatch");
        Assert(!File.Exists(Path.Combine(extractDir, "LICENSE")), "Extra file LICENSE must not be extracted");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 16. WintunDownloader.ExtractWintunFromZip test
await RunTest("WintunDownloader.ExtractWintunFromZip extracts matching arch wintun.dll only", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_wintun_test_" + Guid.NewGuid().ToString("N"));
    string zipPath = Path.Combine(tempDir, "wintun.zip");
    string outDir = Path.Combine(tempDir, "out");
    string amd64Dll = Path.Combine(outDir, "wintun-amd64.dll");
    string arm64Dll = Path.Combine(outDir, "wintun-arm64.dll");

    try
    {
        Directory.CreateDirectory(tempDir);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("wintun/bin/amd64/wintun.dll").Open())
                s.Write(Encoding.ASCII.GetBytes("AMD64_DLL"));
            using (var s = zip.CreateEntry("wintun/bin/arm64/wintun.dll").Open())
                s.Write(Encoding.ASCII.GetBytes("ARM64_DLL"));
            using (var s = zip.CreateEntry("wintun/README.md").Open())
                s.Write(Encoding.ASCII.GetBytes("README"));
        }

        WintunDownloader.ExtractWintunFromZip(zipPath, amd64Dll, Architecture.X64);
        WintunDownloader.ExtractWintunFromZip(zipPath, arm64Dll, Architecture.Arm64);

        Assert(File.ReadAllText(amd64Dll) == "AMD64_DLL", "amd64 wintun.dll mismatch");
        Assert(File.ReadAllText(arm64Dll) == "ARM64_DLL", "arm64 wintun.dll mismatch");
        Assert(!File.Exists(Path.Combine(outDir, "README.md")), "Extra file README.md must not be extracted");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 17. ZapretDownloader.SelectReleaseAsset test
await RunTest("ZapretDownloader.SelectReleaseAsset selects .zip skipping .rar and .tar.gz", () =>
{
    const string releaseJson = """
        {
          "tag_name": "2.0.0",
          "assets": [
            {
              "name": "zapret-discord-youtube-2.0.0.rar",
              "browser_download_url": "https://github.com/Flowseal/zapret-discord-youtube/releases/download/2.0.0/zapret-discord-youtube-2.0.0.rar",
              "size": 1542139
            },
            {
              "name": "zapret-discord-youtube-2.0.0.tar.gz",
              "browser_download_url": "https://github.com/Flowseal/zapret-discord-youtube/releases/download/2.0.0/zapret-discord-youtube-2.0.0.tar.gz",
              "size": 1766465
            },
            {
              "name": "zapret-discord-youtube-2.0.0.zip",
              "browser_download_url": "https://github.com/Flowseal/zapret-discord-youtube/releases/download/2.0.0/zapret-discord-youtube-2.0.0.zip",
              "size": 1795254
            }
          ]
        }
        """;

    var asset = ZapretDownloader.SelectReleaseAsset(releaseJson);
    Assert(asset.TagName == "2.0.0", $"Unexpected tag: {asset.TagName}");
    Assert(asset.AssetName == "zapret-discord-youtube-2.0.0.zip", $"Expected .zip asset, got {asset.AssetName}");
    Assert(asset.SizeBytes == 1795254, $"Unexpected size: {asset.SizeBytes}");
    return Task.CompletedTask;
});

// 18. ZapretDownloader.ExtractZapretFromZip strips root prefix & preserves user lists
await RunTest("ZapretDownloader.ExtractZapretFromZip strips root folder and preserves user lists", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_zapretzip_test_" + Guid.NewGuid().ToString("N"));
    string zipPath = Path.Combine(tempDir, "zapret.zip");
    string targetDir = Path.Combine(tempDir, "zapret");

    try
    {
        string listsDir = Path.Combine(targetDir, "lists");
        Directory.CreateDirectory(listsDir);
        string userListPath = Path.Combine(listsDir, "list-general-user.txt");
        File.WriteAllText(userListPath, "my-custom-domain.example");

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("zapret-discord-youtube-2.0.0/bin/winws2.exe").Open())
                s.Write(Encoding.ASCII.GetBytes("WINWS2"));
            using (var s = zip.CreateEntry("zapret-discord-youtube-2.0.0/general.bat").Open())
                s.Write(Encoding.ASCII.GetBytes("@echo off"));
            using (var s = zip.CreateEntry("zapret-discord-youtube-2.0.0/lists/list-general-user.txt").Open())
                s.Write(Encoding.ASCII.GetBytes("OVERWRITE_ATTEMPT"));
        }

        ZapretDownloader.ExtractZapretFromZip(zipPath, targetDir);

        Assert(File.Exists(Path.Combine(targetDir, "bin", "winws2.exe")), "Root folder was not stripped");
        Assert(File.Exists(Path.Combine(targetDir, "general.bat")), "general.bat missing");
        Assert(File.ReadAllText(userListPath) == "my-custom-domain.example", "User list was overwritten!");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 19. SubscriptionService.ParseSubscriptionPayload test
await RunTest("SubscriptionService.ParseSubscriptionPayload decodes Base64 multi-protocol subscription", () =>
{
    string rawList = string.Join("\n",
    [
        "vless://11111111-2222-3333-4444-555555555555@sub1.example.com:443?security=tls#Sub-VLESS",
        "hy2://secret@sub2.example.com:443#Sub-HY2"
    ]);
    string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(rawList));

    var profiles = SubscriptionService.ParseSubscriptionPayload(b64, "sub_123");
    Assert(profiles.Count == 2, $"Expected 2 profiles, got {profiles.Count}");
    Assert(profiles.All(p => p.SubscriptionId == "sub_123"), "SubscriptionId not assigned");
    Assert(profiles[0].Protocol == VpnProtocol.Vless && profiles[0].Name == "Sub-VLESS", "First profile mismatch");
    Assert(profiles[1].Protocol == VpnProtocol.Hysteria2 && profiles[1].Name == "Sub-HY2", "Second profile mismatch");
    return Task.CompletedTask;
});

// 20. NetworkDiagnosticsService.ParseCloudflareTrace test
await RunTest("NetworkDiagnosticsService.ParseCloudflareTrace extracts IP and country code", () =>
{
    const string trace = """
        fl=123f45
        h=1.1.1.1
        ip=153.52.82.154
        ts=1798480000.123
        loc=NL
        tls=TLSv1.3
        """;

    var (ip, loc) = NetworkDiagnosticsService.ParseCloudflareTrace(trace);
    Assert(ip == "153.52.82.154", $"Unexpected IP: {ip}");
    Assert(loc == "NL", $"Unexpected loc: {loc}");
    return Task.CompletedTask;
});

// 21. GameWatcherService per-game Off & Ignore rules
await RunTest("GameWatcherService handles Off (clean channel) and Ignore game rules", async () =>
{
    var settings = new AppSettings
    {
        AutoSwitchForGames = true,
        ReturnToVpnDelaySeconds = 5,
        GameRules =
        [
            new GameRule { Executable = "valorant.exe", Action = GameAction.Off },
            new GameRule { Executable = "ignored.exe", Action = GameAction.Ignore }
        ]
    };

    var currentMode = OperatingMode.Vpn;
    var running = new List<string> { "explorer", "ignored" };
    var now = DateTimeOffset.UtcNow;
    var transitions = new List<(OperatingMode Mode, string? Preset)>();

    using var watcher = new GameWatcherService(
        () => settings,
        () => currentMode,
        (mode, _, preset) =>
        {
            transitions.Add((mode, preset));
            currentMode = mode;
            return Task.CompletedTask;
        },
        () => running,
        () => now,
        TimeSpan.FromHours(1));

    // Ignored game must not trigger switch
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn && transitions.Count == 0, "Ignored game should not switch mode");

    // Off game switches VPN -> Off
    running = ["explorer", "valorant"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Off && transitions.Count == 1, "Off rule should switch VPN -> Off");

    // Exit game -> debounce -> restore VPN
    running = ["explorer"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Off, "Should wait for debounce before restoring VPN");
    now = now.AddSeconds(6);
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn && transitions.Count == 2, "Should restore VPN after debounce");
});

// 22. GameWatcherService per-game Zapret preset override and Off priority
await RunTest("GameWatcherService applies per-game Zapret preset override and prioritizes Off over Zapret", async () =>
{
    var settings = new AppSettings
    {
        AutoSwitchForGames = true,
        ReturnToVpnDelaySeconds = 5,
        GameRules =
        [
            new GameRule { Executable = "cs2.exe", Action = GameAction.Zapret, ZapretPresetName = "general (ALT11)" },
            new GameRule { Executable = "faceit.exe", Action = GameAction.Off }
        ]
    };

    var currentMode = OperatingMode.Vpn;
    var running = new List<string> { "cs2" };
    string? lastPreset = null;
    var now = DateTimeOffset.UtcNow;

    using var watcher = new GameWatcherService(
        () => settings,
        () => currentMode,
        (mode, _, preset) =>
        {
            currentMode = mode;
            lastPreset = preset;
            return Task.CompletedTask;
        },
        () => running,
        () => now,
        TimeSpan.FromHours(1));

    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret && lastPreset == "general (ALT11)",
        $"Expected Zapret with ALT11 override, got {currentMode}/{lastPreset}");

    // Launching Off game while Zapret game runs -> Off wins
    running = ["cs2", "faceit"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Off && lastPreset is null, "Off rule must win over Zapret rule");

    // Closing Off game while Zapret game remains -> switches back to Zapret [ALT11]
    running = ["cs2"];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret && lastPreset == "general (ALT11)",
        "Should switch back to cs2's Zapret preset when Off game exits");

    // Closing all games -> restores original VPN mode
    running = [];
    await watcher.EvaluateOnceAsync();
    now = now.AddSeconds(6);
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn, "Should restore original VPN mode after all games exit");
});

// 23. SteamLibraryScanner VDF & ACF parsing test
await RunTest("SteamLibraryScanner parses libraryfolders.vdf and appmanifest.acf", () =>
{
    const string vdf = """
        "libraryfolders"
        {
            "0"
            {
                "path"		"C:\\Program Files (x86)\\Steam"
            }
            "1"
            {
                "path"		"D:\\SteamLibrary"
            }
        }
        """;

    var libs = SteamLibraryScanner.ParseLibraryFoldersVdf(vdf);
    Assert(libs.Count == 2, $"Expected 2 libraries, got {libs.Count}");
    Assert(libs[0] == @"C:\Program Files (x86)\Steam", $"Unexpected lib[0]: {libs[0]}");
    Assert(libs[1] == @"D:\SteamLibrary", $"Unexpected lib[1]: {libs[1]}");

    const string acf = """
        "AppState"
        {
            "appid"		"730"
            "name"		"Counter-Strike 2"
            "installdir"		"Counter-Strike Global Offensive"
        }
        """;

    var (appName, installDir) = SteamLibraryScanner.ParseAppManifestAcf(acf);
    Assert(appName == "Counter-Strike 2", $"Unexpected name: {appName}");
    Assert(installDir == "Counter-Strike Global Offensive", $"Unexpected installdir: {installDir}");
    return Task.CompletedTask;
});

// 24. SettingsStore migrates legacy GameExecutables into GameRules
await RunTest("SettingsStore migrates legacy GameExecutables into GameRules", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "vzs_gamerules_test_" + Guid.NewGuid().ToString("N"));
    string settingsFile = Path.Combine(tempDir, "settings.json");
    try
    {
        Directory.CreateDirectory(tempDir);
        const string legacyJson = """
            {
              "GameExecutables": ["cs2.exe", "dota2"]
            }
            """;
        File.WriteAllText(settingsFile, legacyJson);

        var loaded = new SettingsStore(settingsFile).Load();
        Assert(loaded.GameRules.Count == 2, $"Expected 2 migrated rules, got {loaded.GameRules.Count}");
        Assert(loaded.GameRules[0].Executable == "cs2.exe" && loaded.GameRules[0].Action == GameAction.Zapret, "cs2 rule mismatch");
        Assert(loaded.GameRules[1].Executable == "dota2.exe" && loaded.GameRules[1].Action == GameAction.Zapret, "dota2 rule mismatch");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 25. GameWatcherService Vpn rule switches Zapret -> Vpn and restores Zapret
await RunTest("GameWatcherService handles Vpn game rule (Zapret -> Vpn -> restore Zapret)", async () =>
{
    var settings = new AppSettings
    {
        AutoSwitchForGames = true,
        ReturnToVpnDelaySeconds = 5,
        GameRules =
        [
            new GameRule { Executable = "blockedgame.exe", Action = GameAction.Vpn }
        ]
    };

    var currentMode = OperatingMode.Zapret;
    var running = new List<string> { "blockedgame" };
    var now = DateTimeOffset.UtcNow;

    using var watcher = new GameWatcherService(
        () => settings,
        () => currentMode,
        (mode, _, _) =>
        {
            currentMode = mode;
            return Task.CompletedTask;
        },
        () => running,
        () => now,
        TimeSpan.FromHours(1));

    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn, "Vpn rule should switch Zapret -> Vpn");

    running = [];
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Vpn, "Should wait for debounce before restoring Zapret");
    now = now.AddSeconds(6);
    await watcher.EvaluateOnceAsync();
    Assert(currentMode == OperatingMode.Zapret, "Should restore Zapret after debounce");
});

// 26. AppUpdater version parsing & normalization test
await RunTest("AppUpdater.ParseVersion normalizes tags and build metadata", () =>
{
    Assert(AppUpdater.ParseVersion("v1.0.0") == new Version(1, 0, 0), "v1.0.0 parse mismatch");
    Assert(AppUpdater.ParseVersion("1.0.0.0") == AppUpdater.ParseVersion("v1.0.0"), "1.0.0.0 must equal v1.0.0");
    Assert(AppUpdater.ParseVersion("v1.0.1") > AppUpdater.ParseVersion("v1.0.0"), "v1.0.1 must be > v1.0.0");
    Assert(AppUpdater.ParseVersion("v1.2.3+abcdef") == new Version(1, 2, 3), "build metadata strip failed");
    Assert(AppUpdater.ParseVersion("v2.0") == new Version(2, 0, 0), "2-part version normalization failed");
    Assert(AppUpdater.ParseVersion("v1.3.0-beta.1") == new Version(1, 3, 0), "prerelease strip failed");
    return Task.CompletedTask;
});

// 27. AppUpdater.ParseReleaseJson test
await RunTest("AppUpdater.ParseReleaseJson selects win-x64 zip and checksums.txt", () =>
{
    const string json = """
        {
          "tag_name": "v1.1.0",
          "body": "## Changes\n- Added built-in auto-updater\n- Bug fixes",
          "html_url": "https://github.com/listentothesoloist/Relay/releases/tag/v1.1.0",
          "assets": [
            {
              "name": "Relay-v1.1.0-win-x64.zip",
              "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.0/Relay-v1.1.0-win-x64.zip",
              "size": 70000000
            },
            {
              "name": "checksums.txt",
              "browser_download_url": "https://github.com/listentothesoloist/Relay/releases/download/v1.1.0/checksums.txt",
              "size": 90
            }
          ]
        }
        """;

    var info = AppUpdater.ParseReleaseJson(json);
    Assert(info.TagName == "v1.1.0", $"Unexpected tag: {info.TagName}");
    Assert(info.Version == new Version(1, 1, 0), $"Unexpected version: {info.Version}");
    Assert(info.AssetName == "Relay-v1.1.0-win-x64.zip", $"Unexpected asset: {info.AssetName}");
    Assert(info.ChecksumsUrl is not null && info.ChecksumsUrl.EndsWith("/checksums.txt", StringComparison.Ordinal),
        "checksums.txt URL missing");
    Assert(AppUpdater.GetFirstReleaseNoteLine(info.ReleaseNotes) == "Changes",
        $"Unexpected first note line: {AppUpdater.GetFirstReleaseNoteLine(info.ReleaseNotes)}");

    bool rejectedHttp = false;
    try
    {
        AppUpdater.ParseReleaseJson("""
            {
              "tag_name": "v1.2.0",
              "assets": [
                {
                  "name": "Relay-v1.2.0-win-x64.zip",
                  "browser_download_url": "http://insecure.example/Relay-v1.2.0-win-x64.zip"
                }
              ]
            }
            """);
    }
    catch (InvalidOperationException)
    {
        rejectedHttp = true;
    }
    Assert(rejectedHttp, "Non-HTTPS download URL must be rejected");
    return Task.CompletedTask;
});

// 28. AppUpdater SHA-256 verification helpers test
await RunTest("AppUpdater.ParseExpectedSha256 and ComputeSha256Hex verify hashes", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "relay_sha_test_" + Guid.NewGuid().ToString("N"));
    string file = Path.Combine(tempDir, "Relay-v1.1.0-win-x64.zip");
    try
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(file, "relay-payload");
        string actual = AppUpdater.ComputeSha256Hex(file);
        Assert(actual.Length == 64, "SHA-256 hex must be 64 chars");

        string checksums = $"{actual.ToUpperInvariant()}  Relay-v1.1.0-win-x64.zip\n0000000000000000000000000000000000000000000000000000000000000000 *other.zip\n";
        string? parsed = AppUpdater.ParseExpectedSha256(checksums, "Relay-v1.1.0-win-x64.zip");
        Assert(parsed == actual, $"Expected {actual}, got {parsed}");
        Assert(AppUpdater.ParseExpectedSha256(checksums, "missing.zip") is null, "Missing asset should return null");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 29. AppUpdater.ExtractRelayExeFromZip test
await RunTest("AppUpdater.ExtractRelayExeFromZip extracts only Relay.exe", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "relay_zip_test_" + Guid.NewGuid().ToString("N"));
    string zipPath = Path.Combine(tempDir, "Relay-v1.1.0-win-x64.zip");
    string targetExe = Path.Combine(tempDir, "out", "Relay.exe");
    try
    {
        Directory.CreateDirectory(tempDir);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("Relay.exe").Open())
                s.Write(Encoding.ASCII.GetBytes("NEW_RELAY_EXE"));
            using (var s = zip.CreateEntry("README.txt").Open())
                s.Write(Encoding.ASCII.GetBytes("IGNORE_ME"));
        }

        AppUpdater.ExtractRelayExeFromZip(zipPath, targetExe);
        Assert(File.Exists(targetExe) && File.ReadAllText(targetExe) == "NEW_RELAY_EXE", "Relay.exe extraction mismatch");
        Assert(!File.Exists(Path.Combine(tempDir, "out", "README.txt")), "Extra files must not be extracted");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

// 30. AppUpdater.ReplaceTargetExecutable and IsSafeStagingDirectory test
await RunTest("AppUpdater replaces target exe and validates staging directory safety", () =>
{
    string tempDir = Path.Combine(Path.GetTempPath(), "relay_replace_test_" + Guid.NewGuid().ToString("N"));
    string staged = Path.Combine(tempDir, "staged.exe");
    string target = Path.Combine(tempDir, "Relay.exe");
    try
    {
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(staged, "V2_BINARY");
        File.WriteAllText(target, "V1_BINARY");

        AppUpdater.ReplaceTargetExecutable(staged, target);
        Assert(File.ReadAllText(target) == "V2_BINARY", "Target exe was not replaced");
        Assert(!File.Exists(target + ".bak"), "Backup file should be cleaned up");
        Assert(!File.Exists(target + ".new"), "Temp file should be cleaned up");

        string safeDir = Path.Combine(AppUpdater.StagingRootDirectory, "abc123");
        Assert(AppUpdater.IsSafeStagingDirectory(safeDir), "Child of staging root should be safe");
        Assert(!AppUpdater.IsSafeStagingDirectory(AppUpdater.StagingRootDirectory), "Staging root itself must not be considered safe");
        Assert(!AppUpdater.IsSafeStagingDirectory(@"C:\Windows\System32"), "Outside path must be rejected");
        Assert(!AppUpdater.IsSafeStagingDirectory(Path.Combine(AppUpdater.StagingRootDirectory, "..", "other")),
            "Traversal path must be rejected");
    }
    finally
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
    }
    return Task.CompletedTask;
});

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
