using System.Text;
using VpnZapretSwitcher.Core.Models;
using VpnZapretSwitcher.Core.Parsers;

namespace VpnZapretSwitcher.Core.Services;

public static class SubscriptionService
{
    private static readonly string[] KnownSchemes =
    [
        "vless://",
        "hy2://",
        "hysteria2://",
        "trojan://",
        "ss://",
        "vpn://"
    ];

    public static bool IsSubscriptionUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        if (trimmed.Contains('\n') || trimmed.Contains('\r')) return false;

        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
               && (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                   || uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase));
    }

    public static List<AwgProfile> ParseSubscriptionPayload(string payload, string? subscriptionId = null)
    {
        if (string.IsNullOrWhiteSpace(payload))
            throw new FormatException("Подписка вернула пустой ответ.");

        string trimmed = payload.Trim();
        string decodedText = trimmed;

        bool alreadyContainsUri = KnownSchemes.Any(s =>
            trimmed.Contains(s, StringComparison.OrdinalIgnoreCase));

        if (!alreadyContainsUri)
        {
            // Most subscriptions (3x-ui, Marzban, Hiddify) return Base64-encoded newline-separated URIs
            string compact = new string(trimmed.Where(c => !char.IsWhiteSpace(c)).ToArray());
            if (TryDecodeBase64Flexible(compact, out byte[] rawBytes))
            {
                string candidate = Encoding.UTF8.GetString(rawBytes).Trim();
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    decodedText = candidate;
                }
            }
        }

        var profiles = ProxyUriParser.ParseImportText(decodedText);
        if (!string.IsNullOrWhiteSpace(subscriptionId))
        {
            foreach (var p in profiles)
            {
                p.SubscriptionId = subscriptionId;
            }
        }

        return profiles;
    }

    public static async Task<(string SuggestedName, List<AwgProfile> Profiles)> FetchSubscriptionAsync(
        string url,
        string? subscriptionId = null,
        CancellationToken ct = default)
    {
        if (!IsSubscriptionUrl(url))
            throw new FormatException("Некорректный URL подписки (ожидается http:// или https://).");

        var uri = new Uri(url.Trim());
        using var http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Relay/1.0");

        using var resp = await http.GetAsync(uri, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var profiles = ParseSubscriptionPayload(body, subscriptionId);

        string suggestedName = uri.Host;
        if (resp.Headers.TryGetValues("profile-title", out var titleValues))
        {
            string? rawTitle = titleValues.FirstOrDefault()?.Trim();
            if (!string.IsNullOrWhiteSpace(rawTitle))
            {
                if (rawTitle.StartsWith("base64:", StringComparison.OrdinalIgnoreCase))
                {
                    string b64 = rawTitle["base64:".Length..].Trim();
                    if (TryDecodeBase64Flexible(b64, out byte[] titleBytes))
                    {
                        string decodedTitle = Encoding.UTF8.GetString(titleBytes).Trim();
                        if (!string.IsNullOrWhiteSpace(decodedTitle))
                            suggestedName = decodedTitle;
                    }
                }
                else
                {
                    suggestedName = rawTitle;
                }
            }
        }

        return (suggestedName, profiles);
    }

    private static bool TryDecodeBase64Flexible(string input, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(input)) return false;

        string s = input.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: return false;
        }

        try
        {
            bytes = Convert.FromBase64String(s);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
