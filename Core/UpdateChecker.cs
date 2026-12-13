using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace AizoAutoDraw.Core;

public record UpdateInfo(string TagName, string Version, string ReleaseUrl);

public static class UpdateChecker
{
    public const string CurrentVersion = "2.2.0";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/aizo0010/aizo-autodraw/releases/latest";

    private static readonly HttpClient Client = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(4)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"aizo-autodraw/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static bool IsNewerVersion(string? latestTag, string currentVersion)
    {
        if (!TryParseSemVer(latestTag, out var latest)) return false;
        if (!TryParseSemVer(currentVersion, out var current)) return false;
        return latest > current;
    }

    private static bool TryParseSemVer(string? raw, out Version parsed)
    {
        parsed = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string clean = raw.Trim();
        if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            clean = clean[1..];
        int dashIdx = clean.IndexOf('-');
        if (dashIdx >= 0)
            clean = clean[..dashIdx];
        int plusIdx = clean.IndexOf('+');
        if (plusIdx >= 0)
            clean = clean[..plusIdx];

        if (!Version.TryParse(clean, out var v) || v is null)
            return false;

        int major = Math.Max(0, v.Major);
        int minor = Math.Max(0, v.Minor);
        int build = v.Build >= 0 ? v.Build : 0;
        parsed = new Version(major, minor, build);
        return true;
    }

    public static async Task<UpdateInfo?> CheckLatestReleaseAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Client.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var obj = JObject.Parse(body);
            string? tag = obj["tag_name"]?.Value<string>();
            string? url = obj["html_url"]?.Value<string>();
            if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(url))
                return null;

            if (!IsNewerVersion(tag, CurrentVersion))
                return null;

            string versionText = tag.Trim().TrimStart('v', 'V');
            return new UpdateInfo(tag.Trim(), versionText, url.Trim());
        }
        catch
        {
            return null;
        }
    }
}
