using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
    private const int MaxCachedAnimations = 16;
    private readonly IScriptInterface _bot;
    private readonly ConcurrentDictionary<string, Bitmap> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _order = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<Bitmap>> _animCache = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _animOrder = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<string?>> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AnimPendingState> _animPending = new(StringComparer.Ordinal);
    private long _nextId;
    private bool _disposed;

    private sealed class AnimPendingState
    {
        public readonly object Gate = new();
        public int ExpectedTotal;
        public Bitmap?[]? Frames;
        public int ReceivedCount;
        public readonly TaskCompletionSource<IReadOnlyList<Bitmap>?> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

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
        foreach (AnimPendingState state in _animPending.Values)
            state.Tcs.TrySetCanceled();
        _animPending.Clear();
    }

    private void OnFlashCall(string function, params object[] args)
    {
        if (string.Equals(function, "itemPreviewReady", StringComparison.Ordinal) && args.Length >= 2)
        {
            string? requestId = args[0]?.ToString();
            string? b64 = args[1]?.ToString();
            if (!string.IsNullOrEmpty(requestId) && _pending.TryRemove(requestId, out TaskCompletionSource<string?>? tcs))
                tcs.TrySetResult(b64);
            return;
        }

        if (string.Equals(function, "itemPreviewFrame", StringComparison.Ordinal) && args.Length >= 4)
        {
            string? requestId = args[0]?.ToString();
            if (string.IsNullOrEmpty(requestId) || !_animPending.TryGetValue(requestId, out AnimPendingState? state))
                return;

            if (!int.TryParse(args[1]?.ToString(), out int index) ||
                !int.TryParse(args[2]?.ToString(), out int total) ||
                total <= 0)
                return;

            string? b64 = args[3]?.ToString();
            Bitmap? bmp = string.IsNullOrEmpty(b64) ? null : DecodeArgbBase64ToBitmap(b64);

            bool complete = false;
            IReadOnlyList<Bitmap>? result = null;
            lock (state.Gate)
            {
                if (state.Frames is null)
                {
                    state.ExpectedTotal = total;
                    state.Frames = new Bitmap?[total];
                }

                if (index >= 0 && index < state.Frames.Length)
                {
                    state.Frames[index] = bmp;
                    state.ReceivedCount++;
                }

                if (state.ReceivedCount >= state.ExpectedTotal)
                {
                    complete = true;
                    List<Bitmap> list = new(state.ExpectedTotal);
                    foreach (Bitmap? frame in state.Frames)
                    {
                        if (frame is not null)
                            list.Add(frame);
                    }
                    result = list.Count > 0 ? list : null;
                }
            }

            if (complete)
            {
                _animPending.TryRemove(requestId, out _);
                state.Tcs.TrySetResult(result);
            }
        }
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

    public async Task<IReadOnlyList<Bitmap>?> GetSetAnimationFramesAsync(
        string cacheKey,
        object spec,
        CancellationToken ct,
        int frameCount = 12,
        int frameStep = 2)
    {
        if (_disposed || !_bot.Player.LoggedIn)
            return null;

        if (_animCache.TryGetValue(cacheKey, out IReadOnlyList<Bitmap>? cached))
            return cached;

        string specJson = JsonSerializer.Serialize(spec);
        string requestId = Interlocked.Increment(ref _nextId).ToString();
        AnimPendingState state = new();
        _animPending[requestId] = state;

        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));
        using CancellationTokenRegistration reg = timeoutCts.Token.Register(() =>
        {
            if (_animPending.TryRemove(requestId, out AnimPendingState? pending))
                pending.Tcs.TrySetCanceled();
        });

        try
        {
            _bot.Flash.Call("requestSetAnimationPreview", requestId, specJson, frameCount, frameStep);
            IReadOnlyList<Bitmap>? frames = await state.Tcs.Task.ConfigureAwait(false);
            if (frames is null || frames.Count == 0)
                return null;

            if (_animCache.TryAdd(cacheKey, frames))
            {
                _animOrder.Enqueue(cacheKey);
                while (_animOrder.Count > MaxCachedAnimations && _animOrder.TryDequeue(out string? oldKey))
                    _animCache.TryRemove(oldKey, out _);
            }

            return frames;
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
            _animPending.TryRemove(requestId, out _);
        }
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
