using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Updates;

/// <summary>
/// Deep AppImage release updater owning GitHub Releases JSON parsing, semver/digest
/// change detection, streaming download, single-path SHA-256 verification, atomic
/// AppImage replacement, and install metadata persistence.
/// </summary>
public sealed class GitHubAppImageUpdater : IAppUpdateService
{
    private const string RepoOwner = "JonasAlv";
    private const string RepoName = "BonxieMux";
    private const string UserAgent = "BonxieMux-Manager-Updater";

    private readonly ISettingsService _settingsService;
    private readonly Func<HttpClient> _httpClientFactory;
    private readonly Func<string> _targetDirResolver;
    private readonly string _updatesRoot;

    public GitHubAppImageUpdater(
        ISettingsService settingsService,
        Func<HttpClient>? httpClientFactory = null,
        Func<string>? targetDirResolver = null,
        string? updatesRoot = null)
    {
        _settingsService = settingsService;
        _httpClientFactory = httpClientFactory ?? CreateDefaultHttpClient;
        _targetDirResolver = targetDirResolver ?? AppImageUtils.ResolveAppImageDirectory;
        _updatesRoot = string.IsNullOrEmpty(updatesRoot)
            ? Path.Combine(ClientFileSources.SkuaDIR, ".updates")
            : updatesRoot;
    }

    public static bool IsTagNewer(string remoteTag, string localDisplayVersion)
    {
        string remoteVerClean = remoteTag.TrimStart('v', 'V');
        string localVerClean = localDisplayVersion.TrimStart('v', 'V');
        string remoteVerCore = remoteVerClean.Split('-')[0];
        string localVerCore = localVerClean.Split('-')[0];

        if (Version.TryParse(remoteVerCore, out Version? remoteV) && Version.TryParse(localVerCore, out Version? localV))
            return remoteV > localV;

        return !string.Equals(remoteVerClean, localVerClean, StringComparison.OrdinalIgnoreCase);
    }

    public static AppUpdateRelease? ParseReleaseJson(string json, out string? tagName)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        tagName = root.TryGetProperty("tag_name", out JsonElement tagEl)
            ? tagEl.GetString()
            : null;
        if (string.IsNullOrEmpty(tagName))
            return null;

        DateTimeOffset releaseUpdatedAt = default;
        if (root.TryGetProperty("updated_at", out JsonElement relUpEl) &&
            DateTimeOffset.TryParse(relUpEl.GetString(), out DateTimeOffset relUp))
        {
            releaseUpdatedAt = relUp;
        }

        ReleaseAssetInfo? clientAsset = null;
        ReleaseAssetInfo? managerAsset = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out JsonElement nameEl)
                    ? nameEl.GetString() ?? string.Empty
                    : string.Empty;
                if (!name.EndsWith(AppImageUtils.AppImageSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                string? url = asset.TryGetProperty("browser_download_url", out JsonElement urlEl)
                    ? urlEl.GetString()
                    : null;
                if (string.IsNullOrEmpty(url))
                    continue;

                string? digest = asset.TryGetProperty("digest", out JsonElement digestEl)
                    ? digestEl.GetString()
                    : null;
                long size = asset.TryGetProperty("size", out JsonElement sizeEl)
                    ? sizeEl.GetInt64()
                    : 0;
                DateTimeOffset assetUp = default;
                if (asset.TryGetProperty("updated_at", out JsonElement assetUpEl) &&
                    DateTimeOffset.TryParse(assetUpEl.GetString(), out DateTimeOffset aUp))
                {
                    assetUp = aUp;
                }

                ReleaseAssetInfo info = new(name, url, digest, size, assetUp);
                if (name.StartsWith(AppImageUtils.ManagerPrefix, StringComparison.OrdinalIgnoreCase))
                    managerAsset = info;
                else if (name.StartsWith(AppImageUtils.ClientPrefix, StringComparison.OrdinalIgnoreCase))
                    clientAsset = info;
            }
        }

        return clientAsset is null
            ? null
            : new AppUpdateRelease(tagName, releaseUpdatedAt, clientAsset, managerAsset);
    }

    public async Task<AppUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using HttpClient client = _httpClientFactory();
        string apiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
        using HttpResponseMessage response = await client.GetAsync(apiUrl, ct);

        if (!response.IsSuccessStatusCode)
        {
            string message = response.StatusCode == HttpStatusCode.NotFound
                ? "No releases found on GitHub."
                : $"GitHub check failed: {response.ReasonPhrase}";
            return new AppUpdateCheckResult(false, false, message, null);
        }

        string json = await response.Content.ReadAsStringAsync(ct);
        AppUpdateRelease? release = ParseReleaseJson(json, out string? tagName);
        if (string.IsNullOrEmpty(tagName))
            return new AppUpdateCheckResult(false, false, "No valid release tag found.", null);

        if (release is null)
            return new AppUpdateCheckResult(false, false, $"Release {tagName} found, but AppImage asset is missing.", null);

        if (IsTagNewer(release.TagName, ClientFileSources.DisplayVersion))
        {
            return new AppUpdateCheckResult(
                true,
                false,
                $"Update {release.TagName} available! (Current: V{ClientFileSources.DisplayVersion})",
                release);
        }

        string targetDir = _targetDirResolver();
        string? localClient = AppImageUtils.FindLocalAppImage(targetDir, isManager: false, release.ClientAsset.FileName);
        string? localManager = AppImageUtils.FindLocalAppImage(targetDir, isManager: true, release.ManagerAsset?.FileName);

        string? runningApp = AppImageUtils.GetRunningAppImagePath();
        if (!string.IsNullOrEmpty(runningApp))
        {
            string runningName = Path.GetFileName(runningApp);
            if (runningName.StartsWith(AppImageUtils.ManagerPrefix, StringComparison.OrdinalIgnoreCase))
                localManager = runningApp;
            else if (runningName.StartsWith(AppImageUtils.ClientPrefix, StringComparison.OrdinalIgnoreCase))
                localClient = runningApp;
        }

        string? changeReason = null;
        if (release.ManagerAsset is not null)
            changeReason = await DetectAssetChangeReasonAsync("Manager", release.ManagerAsset, localManager);

        changeReason ??= await DetectAssetChangeReasonAsync("BonxieMux client", release.ClientAsset, localClient);

        if (changeReason is null)
        {
            string lastClientDigest = _settingsService.Get("LastInstalledClientDigest", string.Empty);
            if (!string.IsNullOrEmpty(lastClientDigest) &&
                !string.IsNullOrEmpty(release.ClientAsset.Digest) &&
                !string.Equals(lastClientDigest, release.ClientAsset.Digest, StringComparison.OrdinalIgnoreCase))
            {
                changeReason = "New client asset uploaded to release";
            }

            string lastManagerDigest = _settingsService.Get("LastInstalledManagerDigest", string.Empty);
            if (changeReason is null &&
                release.ManagerAsset is not null &&
                !string.IsNullOrEmpty(lastManagerDigest) &&
                !string.IsNullOrEmpty(release.ManagerAsset.Digest) &&
                !string.Equals(lastManagerDigest, release.ManagerAsset.Digest, StringComparison.OrdinalIgnoreCase))
            {
                changeReason = "New manager asset uploaded to release";
            }
        }

        if (changeReason is not null)
        {
            return new AppUpdateCheckResult(
                true,
                false,
                $"New build for {release.TagName} detected! ({changeReason})",
                release);
        }

        return new AppUpdateCheckResult(
            false,
            true,
            $"You are up to date! ({release.TagName} build is current)",
            release);
    }

    public async Task<string?> DownloadAndInstallAsync(
        AppUpdateRelease release,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        string tempDir = Path.Combine(_updatesRoot, "update_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(_updatesRoot);
            ClientFileSources.RestrictDirectoryPermissions(_updatesRoot);
            Directory.CreateDirectory(tempDir);
            ClientFileSources.RestrictDirectoryPermissions(tempDir);

            string targetDir = _targetDirResolver();
            List<ReleaseAssetInfo> assets = new() { release.ClientAsset };
            if (release.ManagerAsset is not null)
                assets.Add(release.ManagerAsset);

            using (HttpClient client = _httpClientFactory())
            {
                client.Timeout = Timeout.InfiniteTimeSpan;
                long totalBytesAll = assets.Sum(a => a.Size);
                long totalReadAll = 0;

                foreach (ReleaseAssetInfo asset in assets)
                {
                    string filePath = Path.Combine(tempDir, asset.FileName);
                    using HttpResponseMessage resp = await client.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();

                    await using Stream contentStream = await resp.Content.ReadAsStreamAsync(ct);
                    await using (FileStream fileStream = new(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                    {
                        ClientFileSources.RestrictFilePermissions(filePath);
                        byte[] buffer = new byte[81920];
                        int read;
                        while ((read = await contentStream.ReadAsync(buffer, ct)) > 0)
                        {
                            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                            totalReadAll += read;
                            if (totalBytesAll > 0)
                            {
                                int pct = (int)((totalReadAll * 100) / totalBytesAll);
                                progress?.Report(new AppUpdateProgress(
                                    $"Downloading {pct}% ({totalReadAll / (1024 * 1024)} MB / {totalBytesAll / (1024 * 1024)} MB)...",
                                    pct));
                            }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(asset.Digest) &&
                        asset.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                    {
                        string expectedSha256 = asset.Digest["sha256:".Length..].Trim();
                        progress?.Report(new AppUpdateProgress($"Verifying SHA-256 for {asset.FileName}..."));
                        string actualHex = await AppImageUtils.ComputeFileSha256Async(filePath);
                        if (!actualHex.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"SHA-256 verification failed for {asset.FileName} (expected {expectedSha256}, got {actualHex}).");
                    }
                }
            }

            progress?.Report(new AppUpdateProgress("Applying update..."));
            InstallDownloadedAppImages(tempDir, targetDir);
            PersistInstallMetadata(release);

            string restartPath = release.ManagerAsset is not null
                ? Path.Combine(targetDir, release.ManagerAsset.FileName)
                : Path.Combine(targetDir, release.ClientAsset.FileName);
            return File.Exists(restartPath) ? restartPath : null;
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    private static async Task<string?> DetectAssetChangeReasonAsync(string label, ReleaseAssetInfo remote, string? localPath)
    {
        if (localPath is null || !File.Exists(localPath))
            return $"{label} AppImage not installed locally";

        if (!string.IsNullOrWhiteSpace(remote.Digest) &&
            remote.Digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            string expectedSha = remote.Digest["sha256:".Length..].Trim();
            string localSha = await AppImageUtils.ComputeFileSha256Async(localPath);
            if (!localSha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                return $"{label} build updated on GitHub";
            return null;
        }

        if (remote.Size > 0 && new FileInfo(localPath).Length != remote.Size)
            return $"{label} file size changed on GitHub";

        if (remote.UpdatedAt != default && remote.UpdatedAt > File.GetLastWriteTimeUtc(localPath).AddMinutes(2))
            return $"{label} re-uploaded on GitHub";

        return null;
    }

    internal static void InstallDownloadedAppImages(string tempDir, string targetDir)
    {
        UnixFileMode execMode =
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        foreach (string downloaded in Directory.GetFiles(tempDir, "*.AppImage"))
        {
            string fileName = Path.GetFileName(downloaded);
            bool isManager = fileName.StartsWith(AppImageUtils.ManagerPrefix, StringComparison.OrdinalIgnoreCase);
            string destination = Path.Combine(targetDir, fileName);
            string stagedPath = Path.Combine(targetDir, $".{fileName}.{Guid.NewGuid():N}.tmp");

            try
            {
                try
                {
                    File.Move(downloaded, stagedPath, overwrite: true);
                }
                catch
                {
                    File.Copy(downloaded, stagedPath, overwrite: true);
                    try { File.Delete(downloaded); } catch { }
                }

                try { File.SetUnixFileMode(stagedPath, execMode); } catch { }
                File.Move(stagedPath, destination, overwrite: true);
                try { File.SetUnixFileMode(destination, execMode); } catch { }
            }
            catch
            {
                try { if (File.Exists(stagedPath)) File.Delete(stagedPath); } catch { }
                throw;
            }

            foreach (string existing in Directory.GetFiles(targetDir, "*.AppImage"))
            {
                if (string.Equals(existing, destination, StringComparison.OrdinalIgnoreCase))
                    continue;

                string existingName = Path.GetFileName(existing);
                bool existingIsManager = existingName.StartsWith(AppImageUtils.ManagerPrefix, StringComparison.OrdinalIgnoreCase);
                bool existingIsClient = existingName.StartsWith(AppImageUtils.ClientPrefix, StringComparison.OrdinalIgnoreCase) && !existingIsManager;

                if ((isManager && existingIsManager) || (!isManager && existingIsClient))
                {
                    try { File.Delete(existing); } catch { }
                }
            }
        }
    }

    private void PersistInstallMetadata(AppUpdateRelease release)
    {
        try
        {
            _settingsService.Set("LastInstalledReleaseTag", release.TagName);
            if (release.ReleaseUpdatedAt != default)
                _settingsService.Set("LastInstalledReleaseUpdated", release.ReleaseUpdatedAt.ToString("O"));
            if (!string.IsNullOrEmpty(release.ClientAsset.Digest))
                _settingsService.Set("LastInstalledClientDigest", release.ClientAsset.Digest);
            if (release.ClientAsset.UpdatedAt != default)
                _settingsService.Set("LastInstalledClientUpdated", release.ClientAsset.UpdatedAt.ToString("O"));
            if (!string.IsNullOrEmpty(release.ManagerAsset?.Digest))
                _settingsService.Set("LastInstalledManagerDigest", release.ManagerAsset.Digest);
            if (release.ManagerAsset is { UpdatedAt: var mgrUp } && mgrUp != default)
                _settingsService.Set("LastInstalledManagerUpdated", mgrUp.ToString("O"));
        }
        catch { }
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        HttpClient client = new() { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    }
}
