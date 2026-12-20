using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace GeminiDesk.Services;

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool UpdateAvailable,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? InstallerDownloadUrl,
    string? ReleaseNotes,
    string? ErrorMessage = null);

/// <summary>
/// Lightweight GitHub Releases update checker for GeminiDesk.
/// Never throws on network errors; designed for both silent startup checks and manual user checks.
/// </summary>
public static class UpdateService
{
    public const string RepoOwner = "Alzayer-ali";
    public const string RepoName = "GeminiDesk";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"GeminiDesk/{GetCurrentVersionString()}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static string GetCurrentVersionString()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            int plusIdx = info.IndexOf('+');
            return plusIdx > 0 ? info[..plusIdx] : info;
        }

        var v = asm.GetName().Version;
        return v is not null ? $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}" : "1.0.0";
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        string currentStr = GetCurrentVersionString();
        try
        {
            using var response = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string msg = (int)response.StatusCode == 404
                    ? "No published releases found yet."
                    : $"GitHub returned HTTP {(int)response.StatusCode}.";
                return new UpdateCheckResult(false, false, currentStr, null, ReleasesPageUrl, null, null, msg);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            string latestStr = tagName.Trim().TrimStart('v', 'V');
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl) && !string.IsNullOrWhiteSpace(urlEl.GetString())
                ? urlEl.GetString()!
                : ReleasesPageUrl;
            string? notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;

            string archToken = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
            string? matchingInstallerUrl = null;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? string.Empty : string.Empty;
                    string dlUrl = asset.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() ?? string.Empty : string.Empty;
                    if (string.IsNullOrWhiteSpace(dlUrl))
                        continue;

                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains(archToken, StringComparison.OrdinalIgnoreCase))
                    {
                        matchingInstallerUrl = dlUrl;
                        break;
                    }
                }
            }

            bool hasUpdate = IsNewerVersion(latestStr, currentStr);
            return new UpdateCheckResult(
                Succeeded: true,
                UpdateAvailable: hasUpdate,
                CurrentVersion: currentStr,
                LatestVersion: string.IsNullOrWhiteSpace(latestStr) ? tagName : latestStr,
                ReleaseUrl: htmlUrl,
                InstallerDownloadUrl: matchingInstallerUrl,
                ReleaseNotes: notes);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Update check skipped/failed: {ex.Message}");
            return new UpdateCheckResult(false, false, currentStr, null, ReleasesPageUrl, null, null, ex.Message);
        }
    }

    public static void OpenUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to open URL '{url}': {ex.Message}");
        }
    }

    private static bool IsNewerVersion(string latest, string current)
    {
        if (!TryParseSemVer(latest, out var latestVer) || !TryParseSemVer(current, out var currentVer))
            return false;

        return latestVer > currentVer;
    }

    private static bool TryParseSemVer(string raw, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string clean = raw.Trim().TrimStart('v', 'V');
        int dashIdx = clean.IndexOf('-');
        if (dashIdx > 0)
            clean = clean[..dashIdx];

        return Version.TryParse(clean, out version!);
    }
}
