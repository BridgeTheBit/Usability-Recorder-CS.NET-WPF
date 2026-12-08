using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
namespace Atlas.Services;
public sealed record AvailableRelease(string Version, Uri Url, string Digest);
public static class AppUpdater
{
    private const string Repository = "BridgeTheBit/Usability-Recorder-CS.NET-WPF";
    internal static Version InstalledVersion { get; } = typeof(AppUpdater).Assembly.GetName().Version is { } version
        ? new Version(version.Major, version.Minor, Math.Max(version.Build, 0))
        : new Version(0, 0, 0);
    private static string UserAgent => $"Atlas-WPF-Updater/{InstalledVersion}";

    internal static bool IsNewerRelease(string tag) =>
        Version.TryParse(tag.TrimStart('v', 'V'), out var latest) && latest > InstalledVersion;
    public static async Task<AvailableRelease?> Latest()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        using var stream = await client.GetStreamAsync($"https://api.github.com/repos/{Repository}/releases/latest");
        using var json = await JsonDocument.ParseAsync(stream);
        string tag = json.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!IsNewerRelease(tag)) return null;
        var asset = json.RootElement.GetProperty("assets").EnumerateArray().FirstOrDefault(x => x.GetProperty("name").GetString()?.EndsWith("-portable.zip", StringComparison.OrdinalIgnoreCase) == true);
        if (asset.ValueKind != JsonValueKind.Object) return null;
        string digest = asset.GetProperty("digest").GetString() ?? "";
        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Release checksum is missing.");
        return new(tag, new Uri(asset.GetProperty("browser_download_url").GetString()!), digest[7..]);
    }
    public static async Task<string> Download(AvailableRelease release, IProgress<int> progress)
    {
        var folder = Path.Combine(Path.GetTempPath(), "AtlasUpdate", release.Version);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "update.zip");
        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        using var response = await client.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using (var source = await response.Content.ReadAsStreamAsync())
        await using (var destination = File.Create(path))
        {
            var buffer = new byte[1024 * 128]; long received = 0;
            int count;
            while ((count = await source.ReadAsync(buffer)) != 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, count)); received += count;
                if (response.Content.Headers.ContentLength is long total && total > 0)
                    progress.Report((int)Math.Min(100, received * 100 / total));
            }
        }
        await using var verified = File.OpenRead(path);
        string actual = Convert.ToHexString(await SHA256.HashDataAsync(verified));
        if (!actual.Equals(release.Digest, StringComparison.OrdinalIgnoreCase)) { File.Delete(path); throw new InvalidDataException("Update checksum mismatch."); }
        return path;
    }
    public static void Apply(string zip)
    {
        var script = Path.Combine(AppContext.BaseDirectory, "packaging", "update.ps1");
        if (!File.Exists(script)) throw new FileNotFoundException("Update helper missing.", script);
        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var value in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Zip", zip, "-App", AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), "-ParentPid", Environment.ProcessId.ToString() }) info.ArgumentList.Add(value);
        if (Process.Start(info) == null) throw new IOException("Could not start updater.");
    }
}
