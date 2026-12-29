using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.Core.Parsers;

public static class AmneziaUriDecoder
{
    public static (string ProfileName, string ConfigContent) DecodeVpnUri(string uri)
    {
        var jsonText = DecompressVpnUriToJson(uri);
        return ExtractAwgConfigFromJson(jsonText);
    }

    public static (string ProfileName, VpnProtocol Protocol, string ConfigContent) DecodeUniversalVpnUri(string uri)
    {
        var jsonText = DecompressVpnUriToJson(uri);
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;

        // 1. Try AmneziaWG / WireGuard first
        try
        {
            var (awgName, awgConfig) = ExtractAwgConfigFromRoot(root);
            var proto = AwgEngine.DetectWireGuardProtocol(awgConfig);
            return (awgName, proto, awgConfig);
        }
        catch (FormatException)
        {
            // Fall through to XRay/VLESS extraction
        }

        // 2. Try XRay (VLESS / Reality / TLS / WS / gRPC)
        var (vlessName, vlessUri) = ExtractXrayVlessUriFromRoot(root);
        return (vlessName, VpnProtocol.Vless, vlessUri);
    }

    private static string DecompressVpnUriToJson(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
            throw new FormatException("Пустой ключ vpn://.");

        string trimmed = uri.Trim();
        if (!trimmed.StartsWith("vpn://", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Ключ должен начинаться с vpn://.");

        string payload = trimmed["vpn://".Length..].Trim();
        byte[] compressed = DecodeBase64Url(payload);

        if (compressed.Length < 5)
            throw new FormatException("Повреждённые данные в ключе vpn:// (слишком короткий пакет).");

        // Qt qCompress prefixes zlib payload with 4-byte big-endian uncompressed length.
        uint expectedLen = BinaryPrimitives.ReadUInt32BigEndian(compressed.AsSpan(0, 4));
        byte[] zlibBytes = compressed[4..];

        try
        {
            using var input = new MemoryStream(zlibBytes);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            if (expectedLen > 0 && output.Length != expectedLen && expectedLen < 10_000_000)
            {
                // Still proceed if zlib decompressed cleanly, some generators differ on trailing newline
            }
            return Encoding.UTF8.GetString(output.ToArray());
        }
        catch (Exception ex)
        {
            throw new FormatException($"Не удалось распаковать данные vpn:// (zlib): {ex.Message}", ex);
        }
    }

    public static (bool IsValid, string? Error, string NormalizedConfig) ValidateAwgConfig(string configContent)
    {
        if (string.IsNullOrWhiteSpace(configContent))
            return (false, "Конфигурация пуста.", string.Empty);

        string normalized = configContent.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        var lines = normalized.Split('\n', StringSplitOptions.TrimEntries);

        bool hasInterface = lines.Any(l => l.Equals("[Interface]", StringComparison.OrdinalIgnoreCase));
        bool hasPeer = lines.Any(l => l.Equals("[Peer]", StringComparison.OrdinalIgnoreCase));
        bool hasPrivateKey = lines.Any(l => l.StartsWith("PrivateKey", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
        bool hasPublicKey = lines.Any(l => l.StartsWith("PublicKey", StringComparison.OrdinalIgnoreCase) && l.Contains('='));
        bool hasEndpoint = lines.Any(l => l.StartsWith("Endpoint", StringComparison.OrdinalIgnoreCase) && l.Contains('='));

        if (!hasInterface) return (false, "В конфиге отсутствует секция [Interface].", normalized);
        if (!hasPrivateKey) return (false, "В конфиге отсутствует PrivateKey.", normalized);
        if (!hasPeer) return (false, "В конфиге отсутствует секция [Peer].", normalized);
        if (!hasPublicKey) return (false, "В конфиге отсутствует PublicKey.", normalized);
        if (!hasEndpoint) return (false, "В конфиге отсутствует Endpoint.", normalized);

        normalized = ReplaceDnsPlaceholders(normalized, "1.1.1.1", "1.0.0.1");

        string crlfConfig = string.Join("\r\n", normalized.Split('\n')) + "\r\n";
        return (true, null, crlfConfig);
    }

    private static string ReplaceDnsPlaceholders(string config, string primaryDns, string secondaryDns)
    {
        return config
            .Replace("$PRIMARY_DNS", primaryDns, StringComparison.OrdinalIgnoreCase)
            .Replace("$SECONDARY_DNS", secondaryDns, StringComparison.OrdinalIgnoreCase);
    }

    private static (string ProfileName, string ConfigContent) ExtractAwgConfigFromJson(string jsonText)
    {
        using var doc = JsonDocument.Parse(jsonText);
        return ExtractAwgConfigFromRoot(doc.RootElement);
    }

    private static (string ProfileName, string ConfigContent) ExtractAwgConfigFromRoot(JsonElement root)
    {
        string? description = TryGetString(root, "description")
                              ?? TryGetString(root, "name")
                              ?? TryGetString(root, "hostName");

        string dns1 = TryGetString(root, "dns1") ?? "1.1.1.1";
        string dns2 = TryGetString(root, "dns2") ?? "1.0.0.1";

        string? configText = null;

        if (root.TryGetProperty("containers", out var containers) && containers.ValueKind == JsonValueKind.Array)
        {
            foreach (var container in containers.EnumerateArray())
            {
                string? containerName = TryGetString(container, "container");
                if (container.TryGetProperty("awg", out var awgObj) && awgObj.ValueKind == JsonValueKind.Object)
                {
                    configText = ExtractConfigFromProtocolObject(awgObj);
                    if (!string.IsNullOrWhiteSpace(configText)) break;
                }

                if (containerName is not null && containerName.Contains("awg", StringComparison.OrdinalIgnoreCase)
                    && container.TryGetProperty("last_config", out _))
                {
                    configText = ExtractConfigFromProtocolObject(container);
                    if (!string.IsNullOrWhiteSpace(configText)) break;
                }
            }
        }

        // Fallbacks for simplified JSON structures
        if (string.IsNullOrWhiteSpace(configText) && root.TryGetProperty("awg", out var topAwg) && topAwg.ValueKind == JsonValueKind.Object)
        {
            configText = ExtractConfigFromProtocolObject(topAwg);
        }

        if (string.IsNullOrWhiteSpace(configText))
        {
            configText = ExtractConfigFromProtocolObject(root);
        }

        if (string.IsNullOrWhiteSpace(configText))
            throw new FormatException("В ключе vpn:// не найдена конфигурация AmneziaWG (awg).");

        configText = ReplaceDnsPlaceholders(configText, dns1, dns2);

        var (isValid, error, normalized) = ValidateAwgConfig(configText);
        if (!isValid)
            throw new FormatException($"Извлечённый конфиг AmneziaWG некорректен: {error}");

        string profileName = string.IsNullOrWhiteSpace(description)
            ? $"AmneziaWG {DateTime.Now:yyyy-MM-dd HH:mm}"
            : description.Trim();

        return (profileName, normalized);
    }

    private static (string ProfileName, string VlessUri) ExtractXrayVlessUriFromRoot(JsonElement root)
    {
        string? description = TryGetString(root, "description")
                              ?? TryGetString(root, "name")
                              ?? TryGetString(root, "hostName");

        string? xrayJson = null;

        if (root.TryGetProperty("containers", out var containers) && containers.ValueKind == JsonValueKind.Array)
        {
            foreach (var container in containers.EnumerateArray())
            {
                string? containerName = TryGetString(container, "container");
                if (container.TryGetProperty("xray", out var xrayObj) && xrayObj.ValueKind == JsonValueKind.Object)
                {
                    xrayJson = TryGetRawLastConfig(xrayObj);
                    if (!string.IsNullOrWhiteSpace(xrayJson)) break;
                }

                if (containerName is not null && containerName.Contains("xray", StringComparison.OrdinalIgnoreCase))
                {
                    xrayJson = TryGetRawLastConfig(container);
                    if (!string.IsNullOrWhiteSpace(xrayJson)) break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(xrayJson) && root.TryGetProperty("xray", out var topXray) && topXray.ValueKind == JsonValueKind.Object)
        {
            xrayJson = TryGetRawLastConfig(topXray);
        }

        if (string.IsNullOrWhiteSpace(xrayJson))
            throw new FormatException("В ключе vpn:// не найдена конфигурация AmneziaWG (awg) или XRay (vless).");

        using var xrayDoc = JsonDocument.Parse(xrayJson);
        var xrayRoot = xrayDoc.RootElement;

        if (!xrayRoot.TryGetProperty("outbounds", out var outbounds) || outbounds.ValueKind != JsonValueKind.Array)
            throw new FormatException("В конфигурации XRay отсутствует массив outbounds.");

        JsonElement vlessOutbound = default;
        bool found = false;
        foreach (var ob in outbounds.EnumerateArray())
        {
            if (string.Equals(TryGetString(ob, "protocol"), "vless", StringComparison.OrdinalIgnoreCase))
            {
                vlessOutbound = ob;
                found = true;
                break;
            }
        }

        if (!found)
            throw new FormatException("В конфигурации XRay не найден outbound с протоколом vless.");

        if (!vlessOutbound.TryGetProperty("settings", out var settings)
            || !settings.TryGetProperty("vnext", out var vnext)
            || vnext.ValueKind != JsonValueKind.Array
            || vnext.GetArrayLength() == 0)
        {
            throw new FormatException("В XRay VLESS outbound отсутствует settings.vnext.");
        }

        var serverObj = vnext[0];
        string? address = TryGetString(serverObj, "address");
        int port = serverObj.TryGetProperty("port", out var portProp) && portProp.TryGetInt32(out int p) ? p : 0;

        if (string.IsNullOrWhiteSpace(address) || port is < 1 or > 65535)
            throw new FormatException("В XRay VLESS outbound некорректный адрес или порт.");

        if (!serverObj.TryGetProperty("users", out var users)
            || users.ValueKind != JsonValueKind.Array
            || users.GetArrayLength() == 0)
        {
            throw new FormatException("В XRay VLESS outbound отсутствует users.");
        }

        var userObj = users[0];
        string? uuid = TryGetString(userObj, "id");
        if (string.IsNullOrWhiteSpace(uuid))
            throw new FormatException("В XRay VLESS outbound отсутствует UUID (users[0].id).");

        var query = new List<string> { "encryption=none" };

        string? flow = TryGetString(userObj, "flow");
        if (!string.IsNullOrWhiteSpace(flow))
            query.Add($"flow={Uri.EscapeDataString(flow)}");

        if (vlessOutbound.TryGetProperty("streamSettings", out var stream) && stream.ValueKind == JsonValueKind.Object)
        {
            string? network = TryGetString(stream, "network");
            if (!string.IsNullOrWhiteSpace(network))
                query.Add($"type={Uri.EscapeDataString(network)}");

            string? security = TryGetString(stream, "security");
            if (!string.IsNullOrWhiteSpace(security))
                query.Add($"security={Uri.EscapeDataString(security)}");

            if (string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase)
                && stream.TryGetProperty("realitySettings", out var reality)
                && reality.ValueKind == JsonValueKind.Object)
            {
                AddIfPresent(query, "sni", TryGetString(reality, "serverName"));
                AddIfPresent(query, "pbk", TryGetString(reality, "publicKey"));
                AddIfPresent(query, "sid", TryGetString(reality, "shortId"));
                AddIfPresent(query, "fp", TryGetString(reality, "fingerprint") ?? "chrome");
                AddIfPresent(query, "spx", TryGetString(reality, "spiderX"));
            }
            else if (string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase)
                     && stream.TryGetProperty("tlsSettings", out var tls)
                     && tls.ValueKind == JsonValueKind.Object)
            {
                AddIfPresent(query, "sni", TryGetString(tls, "serverName"));
                AddIfPresent(query, "fp", TryGetString(tls, "fingerprint"));
                if (tls.TryGetProperty("allowInsecure", out var ins) && ins.ValueKind == JsonValueKind.True)
                    query.Add("insecure=1");
                if (tls.TryGetProperty("alpn", out var alpn) && alpn.ValueKind == JsonValueKind.Array)
                {
                    var alpnList = alpn.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .ToList();
                    if (alpnList.Count > 0)
                        query.Add($"alpn={Uri.EscapeDataString(string.Join(",", alpnList))}");
                }
            }

            if (stream.TryGetProperty("wsSettings", out var ws) && ws.ValueKind == JsonValueKind.Object)
            {
                AddIfPresent(query, "path", TryGetString(ws, "path"));
                if (ws.TryGetProperty("headers", out var hdrs) && hdrs.ValueKind == JsonValueKind.Object)
                    AddIfPresent(query, "host", TryGetString(hdrs, "Host") ?? TryGetString(hdrs, "host"));
            }
            else if (stream.TryGetProperty("grpcSettings", out var grpc) && grpc.ValueKind == JsonValueKind.Object)
            {
                AddIfPresent(query, "serviceName", TryGetString(grpc, "serviceName"));
            }
            else if (stream.TryGetProperty("httpupgradeSettings", out var hu) && hu.ValueKind == JsonValueKind.Object)
            {
                AddIfPresent(query, "path", TryGetString(hu, "path"));
                AddIfPresent(query, "host", TryGetString(hu, "host"));
            }
        }

        string profileName = string.IsNullOrWhiteSpace(description)
            ? $"VLESS {address}:{port}"
            : description.Trim();

        string formattedHost = address.Contains(':') && !address.StartsWith('[') ? $"[{address}]" : address;
        string vlessUri = $"vless://{Uri.EscapeDataString(uuid)}@{formattedHost}:{port}?{string.Join("&", query)}#{Uri.EscapeDataString(profileName)}";
        return (profileName, vlessUri);
    }

    private static string? TryGetRawLastConfig(JsonElement obj)
    {
        if (obj.TryGetProperty("last_config", out var lastConfig))
        {
            if (lastConfig.ValueKind == JsonValueKind.String)
            {
                string? raw = lastConfig.GetString();
                if (!string.IsNullOrWhiteSpace(raw) && raw.TrimStart().StartsWith('{'))
                    return raw;
            }
            else if (lastConfig.ValueKind == JsonValueKind.Object)
            {
                return lastConfig.GetRawText();
            }
        }

        return null;
    }

    private static void AddIfPresent(List<string> query, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            query.Add($"{key}={Uri.EscapeDataString(value)}");
    }

    private static string? ExtractConfigFromProtocolObject(JsonElement obj)
    {
        if (obj.TryGetProperty("last_config", out var lastConfig))
        {
            if (lastConfig.ValueKind == JsonValueKind.String)
            {
                string? raw = lastConfig.GetString();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (raw.TrimStart().StartsWith('{'))
                    {
                        try
                        {
                            using var inner = JsonDocument.Parse(raw);
                            string? innerCfg = TryGetString(inner.RootElement, "config");
                            if (!string.IsNullOrWhiteSpace(innerCfg)) return innerCfg;
                        }
                        catch
                        {
                            // fall through
                        }
                    }
                    else if (raw.Contains("[Interface]", StringComparison.OrdinalIgnoreCase))
                    {
                        return raw;
                    }
                }
            }
            else if (lastConfig.ValueKind == JsonValueKind.Object)
            {
                string? nestedCfg = TryGetString(lastConfig, "config");
                if (!string.IsNullOrWhiteSpace(nestedCfg)) return nestedCfg;
            }
        }

        string? directCfg = TryGetString(obj, "config");
        if (!string.IsNullOrWhiteSpace(directCfg) && directCfg.Contains("[Interface]", StringComparison.OrdinalIgnoreCase))
            return directCfg;

        return null;
    }

    private static string? TryGetString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static byte[] DecodeBase64Url(string input)
    {
        string s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("Некорректная длина Base64Url строки в vpn://.");
        }
        return Convert.FromBase64String(s);
    }
}
