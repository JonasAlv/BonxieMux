using System.Net;
using System.Net.Http.Headers;

namespace Skua.Plugin.Omniscope.Services;

/// <summary>
/// Shared HTTP downloader and SWF magic-byte validator used by both
/// <see cref="AqwGameClientResolver"/> and <see cref="AqwMapSwfDownloader"/>.
/// </summary>
internal static class SwfHttpDownloader
{
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
    public const long MaximumSwfBytes = 64L * 1024 * 1024;
    public const int MaximumRetries = 3;

    public static HttpClient HttpClient { get; } = new()
    {
        Timeout = TimeSpan.FromMinutes(2)
    };

    public static HttpRequestMessage CreateRequest(HttpMethod method, Uri requestUri, Uri? referrer = null, bool keepAlive = false)
    {
        HttpRequestMessage request = new(method, requestUri);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd("*/*");
        request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        if (referrer != null)
            request.Headers.Referrer = referrer;
        if (keepAlive)
            request.Headers.TryAddWithoutValidation("Connection", "keep-alive");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        return request;
    }

    public static bool IsSwfSignature(byte[] signature) =>
        signature.Length >= 3 &&
        signature[1] == (byte)'W' &&
        signature[2] == (byte)'S' &&
        (signature[0] is (byte)'F' or (byte)'C' or (byte)'Z');

    public static async Task<bool> IsValidSwfAsync(
        string filePath,
        CancellationToken cancellationToken,
        long maximumBytes = MaximumSwfBytes)
    {
        if (!File.Exists(filePath))
            return false;

        FileInfo fileInfo = new(filePath);
        if (fileInfo.Length < 3 || fileInfo.Length > maximumBytes)
            return false;

        try
        {
            await using FileStream stream = new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                3,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            byte[] signature = new byte[3];
            int bytesRead = await stream.ReadAsync(signature.AsMemory(), cancellationToken).ConfigureAwait(false);
            return bytesRead == 3 && IsSwfSignature(signature);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task StreamValidatedSwfAsync(
        HttpResponseMessage response,
        string temporaryPath,
        string label,
        CancellationToken cancellationToken,
        long maximumBytes = MaximumSwfBytes)
    {
        if (response.Content.Headers.ContentLength is { } contentLen && contentLen > maximumBytes)
            throw new InvalidDataException($"{label} exceeds the {maximumBytes / 1024 / 1024:N0} MB safety limit.");

        byte[] signature = new byte[3];
        int signatureLength = 0;
        long totalBytes = 0;

        await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using FileStream destination = new(
            temporaryPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        byte[] buffer = new byte[81920];
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (signatureLength < signature.Length)
            {
                int copyLength = Math.Min(signature.Length - signatureLength, bytesRead);
                Buffer.BlockCopy(buffer, 0, signature, signatureLength, copyLength);
                signatureLength += copyLength;
            }

            totalBytes += bytesRead;
            if (totalBytes > maximumBytes)
                throw new InvalidDataException($"{label} exceeded the {maximumBytes / 1024 / 1024:N0} MB safety limit.");

            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
        }

        if (totalBytes == 0 || signatureLength != 3 || !IsSwfSignature(signature))
            throw new InvalidDataException($"AQW returned a response that is not a valid SWF ({label}).");

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static void TryDeleteTemporaryFile(string filePath)
    {
        try
        {
            File.Delete(filePath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
