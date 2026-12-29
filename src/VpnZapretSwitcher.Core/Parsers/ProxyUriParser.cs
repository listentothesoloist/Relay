using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Services;

namespace VpnZapretSwitcher.Core.Parsers;

public static class ProxyUriParser
{
    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true
    };

    public static List<AwgProfile> ParseImportText(string rawText, string? fallbackName = null)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            throw new FormatException("Входной текст пуст.");

        string trimmed = rawText.Trim();

        // 1. WireGuard / AmneziaWG INI config
        if (trimmed.Contains("[Interface]", StringComparison.OrdinalIgnoreCase)
            && trimmed.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
        {
            var (isValid, error, normalized) = AmneziaUriDecoder.ValidateAwgConfig(trimmed);
            if (!isValid)
                throw new FormatException($"Некорректный конфиг WireGuard/AmneziaWG: {error}");

            var proto = AwgEngine.DetectWireGuardProtocol(normalized);
            string name = string.IsNullOrWhiteSpace(fallbackName)
                ? $"{proto switch { VpnProtocol.WireGuard => "WireGuard", _ => "AmneziaWG" }} {DateTime.Now:HH:mm}"
                : fallbackName.Trim();

            return
            [
                new AwgProfile
                {
                    Name = name,
                    Protocol = proto,
                    ConfigContent = normalized
                }
            ];
        }

        // 2. sing-box JSON (full config or single outbound)
        if (trimmed.StartsWith('{'))
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(trimmed);
            }
            catch (Exception ex)
            {
                throw new FormatException($"Некорректный JSON конфиг sing-box: {ex.Message}", ex);
            }

            if (node is not JsonObject obj)
                throw new FormatException("JSON конфиг sing-box должен быть объектом.");

            bool hasOutbounds = obj["outbounds"] is JsonArray arr && arr.Count > 0;
            bool isSingleOutbound = obj["type"] is JsonValue && obj["server"] is JsonValue;
            if (!hasOutbounds && !isSingleOutbound)
                throw new FormatException("В JSON не найден массив outbounds или одиночный outbound (type + server).");

            string name = string.IsNullOrWhiteSpace(fallbackName)
                ? TryExtractJsonProfileName(obj) ?? $"sing-box {DateTime.Now:HH:mm}"
                : fallbackName.Trim();

            return
            [
                new AwgProfile
                {
                    Name = name,
                    Protocol = VpnProtocol.SingBoxJson,
                    ConfigContent = obj.ToJsonString(IndentedJson)
                }
            ];
        }

        // 3. One or more URIs (vpn://, vless://, hy2://, hysteria2://, trojan://, ss://)
        var lines = trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var profiles = new List<AwgProfile>();
        Exception? firstError = null;

        foreach (var line in lines)
        {
            if (line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            try
            {
                profiles.Add(ParseSingleUri(line, lines.Length == 1 ? fallbackName : null));
            }
            catch (Exception ex)
            {
                firstError ??= ex;
            }
        }

        if (profiles.Count == 0)
        {
            if (firstError is not null)
                throw firstError;

            throw new FormatException("Не найдено ни одной поддерживаемой ссылки (vpn://, vless://, hy2://, trojan://, ss://) или конфига.");
        }

        return profiles;
    }

    public static AwgProfile ParseSingleUri(string uri, string? fallbackName = null)
    {
        if (string.IsNullOrWhiteSpace(uri))
            throw new FormatException("Пустая ссылка.");

        string trimmed = uri.Trim();

        if (trimmed.StartsWith("vpn://", StringComparison.OrdinalIgnoreCase))
        {
            var (name, proto, config) = AmneziaUriDecoder.DecodeUniversalVpnUri(trimmed);
            return new AwgProfile
            {
                Name = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName.Trim() : name,
                Protocol = proto,
                ConfigContent = config
            };
        }

        if (trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
        {
            var (name, _) = ParseVlessUri(trimmed);
            return new AwgProfile
            {
                Name = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName.Trim() : name,
                Protocol = VpnProtocol.Vless,
                ConfigContent = trimmed
            };
        }

        if (trimmed.StartsWith("hy2://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase))
        {
            var (name, _) = ParseHysteria2Uri(trimmed);
            return new AwgProfile
            {
                Name = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName.Trim() : name,
                Protocol = VpnProtocol.Hysteria2,
                ConfigContent = trimmed
            };
        }

        if (trimmed.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase))
        {
            var (name, _) = ParseTrojanUri(trimmed);
            return new AwgProfile
            {
                Name = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName.Trim() : name,
                Protocol = VpnProtocol.Trojan,
                ConfigContent = trimmed
            };
        }

        if (trimmed.StartsWith("ss://", StringComparison.OrdinalIgnoreCase))
        {
            var (name, _) = ParseShadowsocksUri(trimmed);
            return new AwgProfile
            {
                Name = !string.IsNullOrWhiteSpace(fallbackName) ? fallbackName.Trim() : name,
                Protocol = VpnProtocol.Shadowsocks,
                ConfigContent = trimmed
            };
        }

        throw new FormatException("Неподдерживаемый формат. Поддерживаются: vpn://, vless://, hy2://, trojan://, ss://, .conf и sing-box JSON.");
    }

    public static string? ExtractEndpointDisplay(AwgProfile profile)
    {
        try
        {
            switch (profile.Protocol)
            {
                case VpnProtocol.Vless:
                {
                    var (_, ob) = ParseVlessUri(profile.ConfigContent);
                    return FormatEndpointFromOutbound(ob);
                }
                case VpnProtocol.Hysteria2:
                {
                    var (_, ob) = ParseHysteria2Uri(profile.ConfigContent);
                    return FormatEndpointFromOutbound(ob);
                }
                case VpnProtocol.Trojan:
                {
                    var (_, ob) = ParseTrojanUri(profile.ConfigContent);
                    return FormatEndpointFromOutbound(ob);
                }
                case VpnProtocol.Shadowsocks:
                {
                    var (_, ob) = ParseShadowsocksUri(profile.ConfigContent);
                    return FormatEndpointFromOutbound(ob);
                }
                case VpnProtocol.SingBoxJson:
                {
                    var node = JsonNode.Parse(profile.ConfigContent) as JsonObject;
                    if (node is null) return null;
                    if (node["server"] is not null) return FormatEndpointFromOutbound(node);
                    if (node["outbounds"] is JsonArray outbounds)
                    {
                        var proxy = outbounds.OfType<JsonObject>()
                            .FirstOrDefault(o =>
                            {
                                string? t = o["type"]?.GetValue<string>();
                                return t is not ("direct" or "block" or "dns" or "selector" or "urltest");
                            });
                        return proxy is not null ? FormatEndpointFromOutbound(proxy) : null;
                    }
                    return null;
                }
                default:
                    return null;
            }
        }
        catch
        {
            return null;
        }
    }

    public static string BuildSingBoxConfig(
        AwgProfile profile,
        int majorVersion = 1,
        int minorVersion = 12,
        int clashApiPort = 9090,
        string interfaceName = "relay_tun")
    {
        if (profile.Protocol == VpnProtocol.SingBoxJson)
        {
            return BuildFromRawSingBoxJson(profile.ConfigContent, majorVersion, minorVersion, clashApiPort, interfaceName);
        }

        JsonObject proxyOutbound = profile.Protocol switch
        {
            VpnProtocol.Vless => ParseVlessUri(profile.ConfigContent).Outbound,
            VpnProtocol.Hysteria2 => ParseHysteria2Uri(profile.ConfigContent).Outbound,
            VpnProtocol.Trojan => ParseTrojanUri(profile.ConfigContent).Outbound,
            VpnProtocol.Shadowsocks => ParseShadowsocksUri(profile.ConfigContent).Outbound,
            _ => throw new NotSupportedException($"Протокол {profile.Protocol} не поддерживается движком sing-box.")
        };

        return WrapOutboundInTunConfig(proxyOutbound, majorVersion, minorVersion, clashApiPort, interfaceName);
    }

    private static string BuildFromRawSingBoxJson(
        string rawJson,
        int majorVersion,
        int minorVersion,
        int clashApiPort,
        string interfaceName)
    {
        var root = JsonNode.Parse(rawJson) as JsonObject
                   ?? throw new FormatException("JSON конфиг sing-box должен быть объектом.");

        bool hasInbounds = root["inbounds"] is JsonArray inb && inb.Count > 0;
        bool hasOutbounds = root["outbounds"] is JsonArray outb && outb.Count > 0;

        if (hasInbounds && hasOutbounds)
        {
            var experimental = root["experimental"] as JsonObject ?? new JsonObject();
            root["experimental"] = experimental;
            var clashApi = experimental["clash_api"] as JsonObject ?? new JsonObject();
            experimental["clash_api"] = clashApi;
            if (clashApi["external_controller"] is null)
            {
                clashApi["external_controller"] = $"127.0.0.1:{clashApiPort}";
            }
            return root.ToJsonString(IndentedJson);
        }

        if (!hasOutbounds && root["type"] is JsonValue && root["server"] is JsonValue)
        {
            var cloned = (JsonObject)root.DeepClone();
            cloned["tag"] = "proxy";
            return WrapOutboundInTunConfig(cloned, majorVersion, minorVersion, clashApiPort, interfaceName);
        }

        if (hasOutbounds && root["outbounds"] is JsonArray arr)
        {
            var proxyObj = arr.OfType<JsonObject>()
                .FirstOrDefault(o =>
                {
                    string? t = o["type"]?.GetValue<string>();
                    return t is not ("direct" or "block" or "dns");
                });

            if (proxyObj is null)
                throw new FormatException("В sing-box JSON не найден прокси-outbound.");

            var cloned = (JsonObject)proxyObj.DeepClone();
            cloned["tag"] = "proxy";
            return WrapOutboundInTunConfig(cloned, majorVersion, minorVersion, clashApiPort, interfaceName);
        }

        throw new FormatException("Некорректный формат sing-box JSON.");
    }

    private static string WrapOutboundInTunConfig(
        JsonObject proxyOutbound,
        int majorVersion,
        int minorVersion,
        int clashApiPort,
        string interfaceName)
    {
        bool isV11Plus = majorVersion > 1 || (majorVersion == 1 && minorVersion >= 11);
        bool isV12Plus = majorVersion > 1 || (majorVersion == 1 && minorVersion >= 12);

        proxyOutbound["tag"] = "proxy";

        var tunInbound = new JsonObject
        {
            ["type"] = "tun",
            ["tag"] = "tun-in",
            ["interface_name"] = interfaceName,
            ["mtu"] = 1500,
            ["auto_route"] = true,
            ["strict_route"] = true,
            ["stack"] = "mixed"
        };

        if (isV11Plus)
        {
            tunInbound["address"] = new JsonArray("172.19.0.1/30");
        }
        else
        {
            tunInbound["inet4_address"] = "172.19.0.1/30";
            tunInbound["sniff"] = true;
        }

        JsonObject dns;
        if (isV12Plus)
        {
            dns = new JsonObject
            {
                ["servers"] = new JsonArray(
                    new JsonObject
                    {
                        ["tag"] = "dns-remote",
                        ["type"] = "https",
                        ["server"] = "1.1.1.1",
                        ["detour"] = "proxy"
                    },
                    new JsonObject
                    {
                        ["tag"] = "dns-direct",
                        ["type"] = "udp",
                        ["server"] = "1.1.1.1"
                    }),
                ["final"] = "dns-remote",
                ["strategy"] = "ipv4_only"
            };
        }
        else
        {
            dns = new JsonObject
            {
                ["servers"] = new JsonArray(
                    new JsonObject
                    {
                        ["tag"] = "dns-remote",
                        ["address"] = "https://1.1.1.1/dns-query",
                        ["detour"] = "proxy"
                    },
                    new JsonObject
                    {
                        ["tag"] = "dns-direct",
                        ["address"] = "1.1.1.1",
                        ["detour"] = "direct"
                    }),
                ["rules"] = new JsonArray(
                    new JsonObject
                    {
                        ["outbound"] = "any",
                        ["server"] = "dns-direct"
                    }),
                ["final"] = "dns-remote",
                ["strategy"] = "ipv4_only"
            };
        }

        var outbounds = new JsonArray(
            proxyOutbound,
            new JsonObject
            {
                ["tag"] = "direct",
                ["type"] = "direct"
            });

        if (!isV11Plus)
        {
            outbounds.Add(new JsonObject
            {
                ["tag"] = "dns-out",
                ["type"] = "dns"
            });
        }

        var routeRules = new JsonArray();
        if (isV11Plus)
        {
            routeRules.Add(new JsonObject { ["action"] = "sniff" });
            routeRules.Add(new JsonObject { ["protocol"] = "dns", ["action"] = "hijack-dns" });
        }
        else
        {
            routeRules.Add(new JsonObject { ["protocol"] = "dns", ["outbound"] = "dns-out" });
        }

        routeRules.Add(new JsonObject { ["ip_is_private"] = true, ["outbound"] = "direct" });

        var route = new JsonObject
        {
            ["auto_detect_interface"] = true,
            ["rules"] = routeRules,
            ["final"] = "proxy"
        };

        if (isV12Plus)
        {
            route["default_domain_resolver"] = "dns-direct";
        }

        var root = new JsonObject
        {
            ["log"] = new JsonObject
            {
                ["level"] = "warn",
                ["timestamp"] = true
            },
            ["dns"] = dns,
            ["inbounds"] = new JsonArray(tunInbound),
            ["outbounds"] = outbounds,
            ["route"] = route,
            ["experimental"] = new JsonObject
            {
                ["clash_api"] = new JsonObject
                {
                    ["external_controller"] = $"127.0.0.1:{clashApiPort}"
                }
            }
        };

        return root.ToJsonString(IndentedJson);
    }

    private static (string Name, JsonObject Outbound) ParseVlessUri(string uri)
    {
        var parts = SplitUriComponents(uri, "vless");
        string uuid = Uri.UnescapeDataString(parts.UserInfo ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(uuid) || !Guid.TryParse(uuid, out _))
            throw new FormatException("Некорректный UUID в ссылке vless://.");

        var query = parts.Query;
        var outbound = new JsonObject
        {
            ["type"] = "vless",
            ["tag"] = "proxy",
            ["server"] = parts.Host,
            ["server_port"] = parts.Port,
            ["uuid"] = uuid
        };

        string? flow = GetQueryValue(query, "flow");
        if (!string.IsNullOrWhiteSpace(flow))
            outbound["flow"] = flow;

        string? packetEncoding = GetQueryValue(query, "packetEncoding") ?? GetQueryValue(query, "packet_encoding");
        if (!string.IsNullOrWhiteSpace(packetEncoding))
            outbound["packet_encoding"] = packetEncoding;

        string security = (GetQueryValue(query, "security") ?? "none").ToLowerInvariant();
        if (security is "tls" or "reality")
        {
            outbound["tls"] = BuildTlsObject(query, parts.Host, isReality: security == "reality");
        }

        var transport = BuildTransportObject(query);
        if (transport is not null)
            outbound["transport"] = transport;

        string name = !string.IsNullOrWhiteSpace(parts.Fragment)
            ? parts.Fragment
            : $"VLESS {parts.Host}:{parts.Port}";

        return (name, outbound);
    }

    private static (string Name, JsonObject Outbound) ParseHysteria2Uri(string uri)
    {
        string scheme = uri.StartsWith("hysteria2://", StringComparison.OrdinalIgnoreCase) ? "hysteria2" : "hy2";
        var parts = SplitUriComponents(uri, scheme);
        string password = Uri.UnescapeDataString(parts.UserInfo ?? string.Empty);
        if (string.IsNullOrWhiteSpace(password))
            throw new FormatException("В ссылке Hysteria2 отсутствует пароль.");

        var query = parts.Query;
        var outbound = new JsonObject
        {
            ["type"] = "hysteria2",
            ["tag"] = "proxy",
            ["server"] = parts.Host,
            ["server_port"] = parts.Port,
            ["password"] = password
        };

        if (int.TryParse(GetQueryValue(query, "upmbps") ?? GetQueryValue(query, "up"), out int up) && up > 0)
            outbound["up_mbps"] = up;
        if (int.TryParse(GetQueryValue(query, "downmbps") ?? GetQueryValue(query, "down"), out int down) && down > 0)
            outbound["down_mbps"] = down;

        string? obfsType = GetQueryValue(query, "obfs");
        string? obfsPassword = GetQueryValue(query, "obfs-password") ?? GetQueryValue(query, "obfs_password");
        if (string.Equals(obfsType, "salamander", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(obfsPassword))
        {
            outbound["obfs"] = new JsonObject
            {
                ["type"] = "salamander",
                ["password"] = obfsPassword
            };
        }

        var tls = new JsonObject
        {
            ["enabled"] = true,
            ["server_name"] = GetQueryValue(query, "sni") ?? GetQueryValue(query, "peer") ?? parts.Host
        };

        if (IsTruthy(GetQueryValue(query, "insecure") ?? GetQueryValue(query, "allowInsecure")))
            tls["insecure"] = true;

        var alpn = ParseCsv(GetQueryValue(query, "alpn"));
        if (alpn.Count > 0)
            tls["alpn"] = new JsonArray(alpn.Select(a => (JsonNode)a).ToArray());

        outbound["tls"] = tls;

        string name = !string.IsNullOrWhiteSpace(parts.Fragment)
            ? parts.Fragment
            : $"HY2 {parts.Host}:{parts.Port}";

        return (name, outbound);
    }

    private static (string Name, JsonObject Outbound) ParseTrojanUri(string uri)
    {
        var parts = SplitUriComponents(uri, "trojan");
        string password = Uri.UnescapeDataString(parts.UserInfo ?? string.Empty);
        if (string.IsNullOrWhiteSpace(password))
            throw new FormatException("В ссылке trojan:// отсутствует пароль.");

        var query = parts.Query;
        var outbound = new JsonObject
        {
            ["type"] = "trojan",
            ["tag"] = "proxy",
            ["server"] = parts.Host,
            ["server_port"] = parts.Port,
            ["password"] = password
        };

        string security = (GetQueryValue(query, "security") ?? "tls").ToLowerInvariant();
        if (security != "none")
        {
            outbound["tls"] = BuildTlsObject(query, parts.Host, isReality: security == "reality");
        }

        var transport = BuildTransportObject(query);
        if (transport is not null)
            outbound["transport"] = transport;

        string name = !string.IsNullOrWhiteSpace(parts.Fragment)
            ? parts.Fragment
            : $"Trojan {parts.Host}:{parts.Port}";

        return (name, outbound);
    }

    private static (string Name, JsonObject Outbound) ParseShadowsocksUri(string uri)
    {
        string body = uri["ss://".Length..].Trim();
        string? fragment = null;
        int hashIdx = body.IndexOf('#');
        if (hashIdx >= 0)
        {
            fragment = Uri.UnescapeDataString(body[(hashIdx + 1)..]).Trim();
            body = body[..hashIdx];
        }

        Dictionary<string, string> query = new(StringComparer.OrdinalIgnoreCase);
        int qIdx = body.IndexOf('?');
        if (qIdx >= 0)
        {
            query = ParseQueryString(body[(qIdx + 1)..]);
            body = body[..qIdx];
        }

        string method;
        string password;
        string host;
        int port;

        int atIdx = body.LastIndexOf('@');
        if (atIdx >= 0)
        {
            // SIP002: ss://BASE64(method:password)@host:port or ss://method:password@host:port
            string userPart = body[..atIdx];
            string hostPort = body[(atIdx + 1)..];
            (host, port) = ParseHostPort(hostPort);

            string decodedUser;
            if (userPart.Contains(':'))
            {
                decodedUser = Uri.UnescapeDataString(userPart);
            }
            else
            {
                decodedUser = Encoding.UTF8.GetString(DecodeBase64Flexible(Uri.UnescapeDataString(userPart)));
            }

            int colonIdx = decodedUser.IndexOf(':');
            if (colonIdx <= 0)
                throw new FormatException("Некорректные данные method:password в ссылке ss://.");

            method = decodedUser[..colonIdx];
            password = decodedUser[(colonIdx + 1)..];
        }
        else
        {
            // Legacy: ss://BASE64(method:password@host:port)
            string decoded;
            try
            {
                decoded = Encoding.UTF8.GetString(DecodeBase64Flexible(body));
            }
            catch (Exception ex)
            {
                throw new FormatException($"Не удалось декодировать legacy ссылку ss://: {ex.Message}", ex);
            }

            int legacyAt = decoded.LastIndexOf('@');
            if (legacyAt <= 0)
                throw new FormatException("Некорректная ссылка ss:// (отсутствует '@').");

            string userPart = decoded[..legacyAt];
            string hostPort = decoded[(legacyAt + 1)..];
            (host, port) = ParseHostPort(hostPort);

            int colonIdx = userPart.IndexOf(':');
            if (colonIdx <= 0)
                throw new FormatException("Некорректные данные method:password в legacy ссылке ss://.");

            method = userPart[..colonIdx];
            password = userPart[(colonIdx + 1)..];
        }

        if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
            throw new FormatException("Некорректные параметры в ссылке ss://.");

        var outbound = new JsonObject
        {
            ["type"] = "shadowsocks",
            ["tag"] = "proxy",
            ["server"] = host,
            ["server_port"] = port,
            ["method"] = method,
            ["password"] = password
        };

        string? pluginRaw = GetQueryValue(query, "plugin");
        if (!string.IsNullOrWhiteSpace(pluginRaw))
        {
            int semi = pluginRaw.IndexOf(';');
            if (semi >= 0)
            {
                outbound["plugin"] = pluginRaw[..semi];
                outbound["plugin_opts"] = pluginRaw[(semi + 1)..];
            }
            else
            {
                outbound["plugin"] = pluginRaw;
            }
        }

        string name = !string.IsNullOrWhiteSpace(fragment)
            ? fragment
            : $"SS {host}:{port}";

        return (name, outbound);
    }

    private static JsonObject BuildTlsObject(Dictionary<string, string> query, string fallbackHost, bool isReality)
    {
        var tls = new JsonObject
        {
            ["enabled"] = true,
            ["server_name"] = GetQueryValue(query, "sni") ?? GetQueryValue(query, "peer") ?? fallbackHost
        };

        if (IsTruthy(GetQueryValue(query, "insecure") ?? GetQueryValue(query, "allowInsecure")))
            tls["insecure"] = true;

        var alpn = ParseCsv(GetQueryValue(query, "alpn"));
        if (alpn.Count > 0)
            tls["alpn"] = new JsonArray(alpn.Select(a => (JsonNode)a).ToArray());

        string? fp = GetQueryValue(query, "fp");
        if (isReality)
        {
            // sing-box requires uTLS to be enabled for Reality connections
            tls["utls"] = new JsonObject
            {
                ["enabled"] = true,
                ["fingerprint"] = string.IsNullOrWhiteSpace(fp) ? "chrome" : fp
            };

            string? pbk = GetQueryValue(query, "pbk");
            if (string.IsNullOrWhiteSpace(pbk))
                throw new FormatException("Для Reality отсутствует параметр pbk (public_key).");

            var reality = new JsonObject
            {
                ["enabled"] = true,
                ["public_key"] = pbk
            };

            string? sid = GetQueryValue(query, "sid");
            if (sid is not null)
                reality["short_id"] = sid;

            tls["reality"] = reality;
        }
        else if (!string.IsNullOrWhiteSpace(fp))
        {
            tls["utls"] = new JsonObject
            {
                ["enabled"] = true,
                ["fingerprint"] = fp
            };
        }

        return tls;
    }

    private static JsonObject? BuildTransportObject(Dictionary<string, string> query)
    {
        string type = (GetQueryValue(query, "type") ?? GetQueryValue(query, "net") ?? "tcp").ToLowerInvariant();
        switch (type)
        {
            case "ws":
            {
                var ws = new JsonObject { ["type"] = "ws" };
                string? path = GetQueryValue(query, "path");
                if (!string.IsNullOrWhiteSpace(path)) ws["path"] = path;
                string? host = GetQueryValue(query, "host");
                if (!string.IsNullOrWhiteSpace(host))
                {
                    ws["headers"] = new JsonObject { ["Host"] = host };
                }
                return ws;
            }
            case "grpc":
            {
                var grpc = new JsonObject { ["type"] = "grpc" };
                string? serviceName = GetQueryValue(query, "serviceName") ?? GetQueryValue(query, "path");
                if (!string.IsNullOrWhiteSpace(serviceName)) grpc["service_name"] = serviceName;
                return grpc;
            }
            case "httpupgrade":
            {
                var hu = new JsonObject { ["type"] = "httpupgrade" };
                string? path = GetQueryValue(query, "path");
                if (!string.IsNullOrWhiteSpace(path)) hu["path"] = path;
                string? host = GetQueryValue(query, "host");
                if (!string.IsNullOrWhiteSpace(host)) hu["host"] = host;
                return hu;
            }
            case "http":
            case "h2":
            {
                var http = new JsonObject { ["type"] = "http" };
                string? path = GetQueryValue(query, "path");
                if (!string.IsNullOrWhiteSpace(path)) http["path"] = path;
                var hosts = ParseCsv(GetQueryValue(query, "host"));
                if (hosts.Count > 0)
                    http["host"] = new JsonArray(hosts.Select(h => (JsonNode)h).ToArray());
                return http;
            }
            default:
                return null;
        }
    }

    private sealed record UriParts(
        string? UserInfo,
        string Host,
        int Port,
        Dictionary<string, string> Query,
        string? Fragment);

    private static UriParts SplitUriComponents(string uri, string expectedScheme)
    {
        string prefix = expectedScheme + "://";
        if (!uri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Ссылка должна начинаться с {prefix}.");

        string body = uri[prefix.Length..].Trim();

        string? fragment = null;
        int hashIdx = body.IndexOf('#');
        if (hashIdx >= 0)
        {
            fragment = Uri.UnescapeDataString(body[(hashIdx + 1)..]).Trim();
            body = body[..hashIdx];
        }

        Dictionary<string, string> query = new(StringComparer.OrdinalIgnoreCase);
        int qIdx = body.IndexOf('?');
        if (qIdx >= 0)
        {
            query = ParseQueryString(body[(qIdx + 1)..]);
            body = body[..qIdx];
        }

        // Remove optional trailing path after host:port
        int slashIdx = body.IndexOf('/');
        if (slashIdx >= 0)
            body = body[..slashIdx];

        string? userInfo = null;
        int atIdx = body.LastIndexOf('@');
        if (atIdx >= 0)
        {
            userInfo = body[..atIdx];
            body = body[(atIdx + 1)..];
        }

        var (host, port) = ParseHostPort(body);
        return new UriParts(userInfo, host, port, query, fragment);
    }

    private static (string Host, int Port) ParseHostPort(string hostPort)
    {
        string trimmed = hostPort.Trim().TrimEnd('/');
        if (trimmed.StartsWith('['))
        {
            int endBracket = trimmed.IndexOf(']');
            if (endBracket <= 1 || endBracket + 2 >= trimmed.Length || trimmed[endBracket + 1] != ':')
                throw new FormatException($"Некорректный IPv6 адрес: {hostPort}");

            string ipv6 = trimmed[1..endBracket];
            if (!int.TryParse(trimmed[(endBracket + 2)..], out int v6Port) || v6Port is < 1 or > 65535)
                throw new FormatException($"Некорректный порт в адресе: {hostPort}");

            return (ipv6, v6Port);
        }

        int lastColon = trimmed.LastIndexOf(':');
        if (lastColon <= 0 || lastColon == trimmed.Length - 1)
            throw new FormatException($"В адресе отсутствует порт: {hostPort}");

        string host = trimmed[..lastColon].Trim();
        if (!int.TryParse(trimmed[(lastColon + 1)..], out int port) || port is < 1 or > 65535)
            throw new FormatException($"Некорректный порт в адресе: {hostPort}");

        if (string.IsNullOrWhiteSpace(host))
            throw new FormatException($"Пустой хост в адресе: {hostPort}");

        return (host, port);
    }

    private static Dictionary<string, string> ParseQueryString(string rawQuery)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0)
            {
                result[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                string key = Uri.UnescapeDataString(pair[..eq]);
                string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
                result[key] = val;
            }
        }
        return result;
    }

    private static string? GetQueryValue(Dictionary<string, string> query, string key)
    {
        return query.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val) ? val : null;
    }

    private static List<string> ParseCsv(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        return value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static bool IsTruthy(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)
               || value.Equals("yes", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] DecodeBase64Flexible(string input)
    {
        string s = input.Trim().Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("Некорректная длина Base64 строки.");
        }
        return Convert.FromBase64String(s);
    }

    private static string? FormatEndpointFromOutbound(JsonObject ob)
    {
        string? server = ob["server"]?.GetValue<string>();
        int? port = ob["server_port"]?.GetValue<int>();
        if (string.IsNullOrWhiteSpace(server)) return null;
        return port is > 0 ? $"{server}:{port}" : server;
    }

    private static string? TryExtractJsonProfileName(JsonObject obj)
    {
        if (obj["outbounds"] is JsonArray arr)
        {
            var proxy = arr.OfType<JsonObject>()
                .FirstOrDefault(o =>
                {
                    string? t = o["type"]?.GetValue<string>();
                    return t is not ("direct" or "block" or "dns");
                });
            string? ep = proxy is not null ? FormatEndpointFromOutbound(proxy) : null;
            if (!string.IsNullOrWhiteSpace(ep)) return $"sing-box {ep}";
        }
        else
        {
            string? ep = FormatEndpointFromOutbound(obj);
            if (!string.IsNullOrWhiteSpace(ep)) return $"sing-box {ep}";
        }
        return null;
    }
}
