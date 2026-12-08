using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Skua.Core.Interfaces;

namespace Skua.Shared.Avalonia.Services;

/// <summary>
/// Shared client that requests high-resolution item previews from Skua.AS3
/// (<c>requestItemPreview</c> -> <c>itemPreviewReady</c>) and caches decoded Avalonia bitmaps.
/// </summary>
public sealed class FlashItemPreviewClient : IDisposable
{
    private const int MaxCachedPreviews = 120;
    private readonly IScriptInterface _bot;
    private readonly ConcurrentDictionary<string, Bitmap> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> _pending = new(StringComparer.Ordinal);
    private long _nextId;
    private bool _disposed;

    public FlashItemPreviewClient(IScriptInterface bot)
    {
        _bot = bot;
        _bot.Flash.FlashCall += OnFlashCall;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _bot.Flash.FlashCall -= OnFlashCall;
        foreach (TaskCompletionSource<string?> tcs in _pending.Values)
            tcs.TrySetCanceled();
        _pending.Clear();
    }

    private void OnFlashCall(string function, params object[] args)
    {
        if (!string.Equals(function, "itemPreviewReady", StringComparison.Ordinal) || args.Length < 2)
            return;

        string? requestId = args[0]?.ToString();
        string? b64 = args[1]?.ToString();
        if (!string.IsNullOrEmpty(requestId) && _pending.TryRemove(requestId, out TaskCompletionSource<string?>? tcs))
            tcs.TrySetResult(b64);
    }

    public Task<Bitmap?> GetPreviewAsync(
        string? fileLink,
        string? fileName,
        string? itemGroup,
        string? category,
        CancellationToken ct)
    {
        if (_disposed || !_bot.Player.LoggedIn)
            return Task.FromResult<Bitmap?>(null);

        string safeFile = fileLink ?? string.Empty;
        string safeLink = fileName ?? string.Empty;
        string safeGroup = itemGroup ?? string.Empty;
        string safeCat = category ?? string.Empty;

        string cacheKey = $"{safeGroup}|{safeFile}|{safeLink}|{safeCat}";
        return RequestAndCacheAsync(
            cacheKey,
            requestId => _bot.Flash.Call("requestItemPreview", requestId, safeFile, safeLink, safeGroup, safeCat, string.Empty),
            ct);
    }

    public Task<Bitmap?> GetSetPreviewAsync(string cacheKey, object spec, CancellationToken ct)
    {
        if (_disposed || !_bot.Player.LoggedIn)
            return Task.FromResult<Bitmap?>(null);

        string specJson = JsonSerializer.Serialize(spec);
        return RequestAndCacheAsync(
            cacheKey,
            requestId => _bot.Flash.Call("requestSetPreview", requestId, specJson),
            ct);
    }

    private async Task<Bitmap?> RequestAndCacheAsync(
        string cacheKey,
        Action<string> sendRequest,
        CancellationToken ct)
    {
        if (_cache.TryGetValue(cacheKey, out Bitmap? cached))
            return cached;

        string requestId = Interlocked.Increment(ref _nextId).ToString();
        TaskCompletionSource<string?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = tcs;

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
        using CancellationTokenRegistration reg = timeoutCts.Token.Register(() =>
        {
            if (_pending.TryRemove(requestId, out TaskCompletionSource<string?>? pending))
                pending.TrySetCanceled();
        });

        try
        {
            sendRequest(requestId);

            string? b64 = await tcs.Task.ConfigureAwait(false);
            if (string.IsNullOrEmpty(b64))
                return null;

            Bitmap? bitmap = DecodeArgbBase64ToBitmap(b64);
            if (bitmap is null)
                return null;

            if (_cache.TryAdd(cacheKey, bitmap))
            {
                _order.Enqueue(cacheKey);
                while (_order.Count > MaxCachedPreviews && _order.TryDequeue(out string? oldKey))
                    _cache.TryRemove(oldKey, out _);
            }

            return bitmap;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    private static Bitmap? DecodeArgbBase64ToBitmap(string b64)
    {
        byte[] raw = Convert.FromBase64String(b64);
        if (raw.Length < 4)
            return null;

        int width = (raw[0] << 8) | raw[1];
        int height = (raw[2] << 8) | raw[3];
        int pixelBytes = width * height * 4;
        if (width <= 0 || height <= 0 || raw.Length < 4 + pixelBytes)
            return null;

        // Flash BitmapData.getPixels writes big-endian ARGB; Avalonia Bgra8888 expects B, G, R, A.
        byte[] bgra = new byte[pixelBytes];
        for (int i = 0, src = 4; i < pixelBytes; i += 4, src += 4)
        {
            bgra[i] = raw[src + 3];
            bgra[i + 1] = raw[src + 2];
            bgra[i + 2] = raw[src + 1];
            bgra[i + 3] = raw[src];
        }

        WriteableBitmap wb = new(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
        using ILockedFramebuffer fb = wb.Lock();
        Marshal.Copy(bgra, 0, fb.Address, pixelBytes);
        return wb;
    }
}
