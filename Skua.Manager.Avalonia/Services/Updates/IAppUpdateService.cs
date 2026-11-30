using System;
using System.Threading;
using System.Threading.Tasks;

namespace Skua.Manager.Avalonia.Services.Updates;

public sealed record ReleaseAssetInfo(
    string FileName,
    string DownloadUrl,
    string? Digest,
    long Size,
    DateTimeOffset UpdatedAt);

public sealed record AppUpdateRelease(
    string TagName,
    DateTimeOffset ReleaseUpdatedAt,
    ReleaseAssetInfo ClientAsset,
    ReleaseAssetInfo? ManagerAsset);

public sealed record AppUpdateCheckResult(
    bool UpdateAvailable,
    bool CanForceUpdate,
    string StatusMessage,
    AppUpdateRelease? Release);

public sealed record AppUpdateProgress(string StatusMessage, int? Percent = null);

public interface IAppUpdateService
{
    Task<AppUpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default);
    Task<string?> DownloadAndInstallAsync(AppUpdateRelease release, IProgress<AppUpdateProgress>? progress = null, CancellationToken ct = default);
}
