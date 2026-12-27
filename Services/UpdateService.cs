using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Taskbar.Services;

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string LatestVersion,
    string? DownloadUrl,
    string? ExpectedSha256,
    string? FileName);

/// <summary>
/// Checks GitHub Releases for newer versions, downloads the update,
/// and verifies its SHA-256 checksum before launching it.
/// </summary>
public static class UpdateService
{
    private const string LatestReleaseApi = "https://api.github.com/repos/arham-dev/orbital-bar/releases/latest";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OrbitalBar-Updater/1.0");
        return client;
    }

    public static async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi, ct);
            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult(false, "", null, null, null);

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            string tag = root.GetProperty("tag_name").GetString() ?? "";
            string latestStr = tag.TrimStart('v', 'V');

            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            if (!Version.TryParse(latestStr, out var latest) || latest <= current)
                return new UpdateCheckResult(false, latestStr, null, null, null);

            string? downloadUrl = null;
            string? fileName = null;
            string? sha256Url = null;

            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                    if (name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = url;
                        fileName = name;
                    }
                    else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        sha256Url = url;
                    }
                }
            }

            string? expectedSha256 = null;
            if (!string.IsNullOrEmpty(sha256Url))
            {
                var shaText = await Http.GetStringAsync(sha256Url, ct);
                expectedSha256 = shaText.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0];
            }

            return new UpdateCheckResult(downloadUrl != null, latestStr, downloadUrl, expectedSha256, fileName);
        }
        catch
        {
            return new UpdateCheckResult(false, "", null, null, null);
        }
    }

    public static async Task<bool> DownloadAndVerifyAsync(UpdateCheckResult update, CancellationToken ct = default)
    {
        if (!update.UpdateAvailable || string.IsNullOrEmpty(update.DownloadUrl) || string.IsNullOrEmpty(update.FileName))
            return false;

        string targetPath = Path.Combine(Path.GetTempPath(), update.FileName);
        using (var stream = await Http.GetStreamAsync(update.DownloadUrl, ct))
        using (var fs = File.Create(targetPath))
        {
            await stream.CopyToAsync(fs, ct);
        }

        if (!string.IsNullOrWhiteSpace(update.ExpectedSha256))
        {
            using var fs = File.OpenRead(targetPath);
            var hash = await SHA256.HashDataAsync(fs, ct);
            string actual = Convert.ToHexString(hash);
            if (!actual.Equals(update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(targetPath); } catch { }
                return false;
            }
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = targetPath,
            Arguments = "/SILENT",
            UseShellExecute = true
        });
        return true;
    }
}

