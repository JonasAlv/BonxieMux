using System.Net;
using Skua.Plugin.Omniscope.Services;

namespace Skua.Plugin.Omniscope;

/// <summary>
/// Resolves and downloads the SWF for the map currently joined in AQW.
/// </summary>
internal static class AqwMapSwfDownloader
{
    private const string MapRoot = "https://game.aq.com/game/gamefiles/maps/";
    private static readonly Uri ReferrerUri = new("https://www.aq.com/");

    /// <summary>
    /// Returns a valid local map SWF, downloading and caching it when it is not already present.
    /// </summary>
    public static async Task<string> DownloadAsync(string mapFilePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mapFilePath))
            throw new ArgumentException("The current map did not expose a SWF path.", nameof(mapFilePath));

        if (File.Exists(mapFilePath))
        {
            string localPath = Path.GetFullPath(mapFilePath);
            if (await SwfHttpDownloader.IsValidSwfAsync(localPath, cancellationToken).ConfigureAwait(false))
                return localPath;

            throw new InvalidDataException($"The local map file is not a valid SWF: {localPath}");
        }

        (string relativePath, Uri sourceUri) = ResolveMapSource(mapFilePath);
        string cacheDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BonxieMux",
            "Omniscope",
            "MapSwf");
        string destinationPath = Path.GetFullPath(Path.Combine(
            cacheDirectory,
            relativePath.Replace('/', Path.DirectorySeparatorChar)));
        string cacheRoot = Path.GetFullPath(cacheDirectory) + Path.DirectorySeparatorChar;
        if (!destinationPath.StartsWith(cacheRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The map SWF path resolves outside OMNISCOPE's cache directory.");

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        if (await SwfHttpDownloader.IsValidSwfAsync(destinationPath, cancellationToken).ConfigureAwait(false))
            return destinationPath;

        string temporaryPath = destinationPath + ".download";
        SwfHttpDownloader.TryDeleteTemporaryFile(temporaryPath);

        for (int attempt = 1; attempt <= SwfHttpDownloader.MaximumRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using HttpRequestMessage request = SwfHttpDownloader.CreateRequest(HttpMethod.Get, sourceUri, referrer: ReferrerUri);
            HttpResponseMessage response;
            try
            {
                response = await SwfHttpDownloader.HttpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (
                attempt < SwfHttpDownloader.MaximumRetries &&
                !cancellationToken.IsCancellationRequested &&
                ex is HttpRequestException or IOException or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                {
                    if (attempt < SwfHttpDownloader.MaximumRetries)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException(
                        $"AQW rejected the map SWF download. HTTP {(int)response.StatusCode} ({response.ReasonPhrase}). URL: {sourceUri}",
                        null,
                        response.StatusCode);

                try
                {
                    await SwfHttpDownloader.StreamValidatedSwfAsync(response, temporaryPath, "map SWF", cancellationToken).ConfigureAwait(false);
                    File.Move(temporaryPath, destinationPath, true);
                    return destinationPath;
                }
                catch
                {
                    SwfHttpDownloader.TryDeleteTemporaryFile(temporaryPath);
                    throw;
                }
            }
        }

        throw new HttpRequestException($"The map SWF could not be downloaded after {SwfHttpDownloader.MaximumRetries} attempts: {sourceUri}");
    }

    /// <summary>
    /// Resolves a map path or AQW map URL to its safe relative cache path and download URI.
    /// </summary>
    private static (string RelativePath, Uri SourceUri) ResolveMapSource(string mapFilePath)
    {
        string value = mapFilePath.Trim().Replace('\\', '/');
        int queryIndex = value.IndexOfAny(['?', '#']);
        if (queryIndex >= 0)
            value = value[..queryIndex];

        Uri? directUri = null;
        if (Uri.TryCreate(value, UriKind.Absolute, out Uri? absoluteUri))
        {
            bool aqwHost = absoluteUri.Host.Equals("game.aq.com", StringComparison.OrdinalIgnoreCase) ||
                absoluteUri.Host.EndsWith(".aq.com", StringComparison.OrdinalIgnoreCase) ||
                absoluteUri.Host.EndsWith(".aqworlds.com", StringComparison.OrdinalIgnoreCase);
            if (absoluteUri.Scheme is not ("http" or "https") || !aqwHost)
                throw new InvalidDataException($"The map SWF URL is not an AQW game asset URL: {absoluteUri}");

            string absolutePath = Uri.UnescapeDataString(absoluteUri.AbsolutePath);
            int mapsIndex = absolutePath.IndexOf("/maps/", StringComparison.OrdinalIgnoreCase);
            if (mapsIndex < 0)
                throw new InvalidDataException($"The AQW map URL does not contain a maps directory: {absoluteUri}");

            value = absolutePath[(mapsIndex + "/maps/".Length)..];
            directUri = new UriBuilder(absoluteUri) { Query = string.Empty, Fragment = string.Empty }.Uri;
        }

        string[] prefixes = ["game/gamefiles/maps/", "gamefiles/maps/", "maps/"];
        foreach (string prefix in prefixes)
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..];
                break;
            }

        string[] segments = Uri.UnescapeDataString(value).Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0 ||
            segments.Any(static segment =>
                segment is "." or ".." ||
                segment.Contains(':') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw new InvalidDataException($"AQW exposed an invalid map SWF path: {mapFilePath}");
        }

        if (!segments[^1].EndsWith(".swf", StringComparison.OrdinalIgnoreCase))
            segments[^1] += ".swf";

        string relativePath = string.Join('/', segments);
        Uri sourceUri = directUri ?? new Uri(
            MapRoot + string.Join('/', segments.Select(Uri.EscapeDataString)));
        return (relativePath, sourceUri);
    }
}
