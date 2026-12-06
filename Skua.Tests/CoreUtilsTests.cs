using Newtonsoft.Json;
using Skua.Core.Utils;
using Skua.Core.Utils.CustomJsonConverters;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Skua.Tests;

public sealed class CoreUtilsTests
{
    [Fact]
    public void DefaultProviderReturnsTypedEmptyArrayAndEnumerable()
    {
        object? arr = DefaultProvider.GetDefault<string[]>(typeof(string[]));
        Assert.IsType<string[]>(arr);
        Assert.Empty((string[])arr!);

        object? seq = DefaultProvider.GetDefault<IEnumerable<int>>(typeof(IEnumerable<int>));
        Assert.IsAssignableFrom<IEnumerable<int>>(seq);
        Assert.Empty((IEnumerable<int>)seq!);
    }

    [Fact]
    public void UnixDateTimeConverterRoundTripsUtcTimestamp()
    {
        var converter = new UnixDateTimeConverter();
        var original = new DateTime(2026, 12, 1, 12, 30, 0, DateTimeKind.Utc);
        string json = JsonConvert.SerializeObject(original, converter);

        Assert.Matches("^\\d+$", json);
        DateTime? parsed = JsonConvert.DeserializeObject<DateTime>(json, converter);
        Assert.Equal(original, parsed);
    }

    [Fact]
    public void DecamelizerDoesNotThrowOnUnclosedBrace()
    {
        var decamelizer = new Decamelizer();
        string result = decamelizer.Decamelize("HelloWorld{0", new DecamelizeOptions
        {
            TextOptions = DecamelizeTextOptions.KeepFormattingIndices | DecamelizeTextOptions.ForceFirstUpper
        });

        Assert.False(string.IsNullOrEmpty(result));
    }

    [Fact]
    public async Task GetAsyncWithRetryDoesNotRetry404ButRetries503()
    {
        int calls404 = 0;
        using HttpClient client404 = new(new StubHandler(_ =>
        {
            calls404++;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ValidatedHttpExtensions.GetAsyncWithRetry(client404, "https://example.test/missing", CancellationToken.None));
        Assert.Equal(1, calls404);

        int calls503 = 0;
        using HttpClient client503 = new(new StubHandler(_ =>
        {
            calls503++;
            return new HttpResponseMessage(calls503 < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        }));
        using HttpResponseMessage ok = await ValidatedHttpExtensions.GetAsyncWithRetry(client503, "https://example.test/flaky", CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(2, calls503);
    }

    [Fact]
    public void CryptoUtilsTryDecryptHandlesValidAndCorruptedCiphertext()
    {
        string encrypted = CryptoUtils.Encrypt("secret-pass");
        Assert.True(CryptoUtils.TryDecrypt(encrypted, out string plain));
        Assert.Equal("secret-pass", plain);

        Assert.False(CryptoUtils.TryDecrypt("enc2:not-valid-base64!!!", out string failed));
        Assert.Equal(string.Empty, failed);
        Assert.Equal(string.Empty, CryptoUtils.Decrypt("enc2:not-valid-base64!!!"));
    }

    [Fact]
    public void RangedObservableCollectionEnumeratesOnce()
    {
        int addEnumCount = 0;
        IEnumerable<int> AddSeq()
        {
            addEnumCount++;
            yield return 1;
            yield return 2;
        }

        var col = new RangedObservableCollection<int>();
        col.AddRange(AddSeq());
        Assert.Equal(1, addEnumCount);
        Assert.Equal([1, 2], col);

        int removeEnumCount = 0;
        IEnumerable<int> RemoveSeq()
        {
            removeEnumCount++;
            yield return 1;
        }

        col.RemoveRange(RemoveSeq());
        Assert.Equal(1, removeEnumCount);
        Assert.Equal([2], col);
    }

    [Fact]
    public void UnixDateTimeConverterHandlesNullAndNumericTokens()
    {
        var converter = new UnixDateTimeConverter();
        Assert.Null(JsonConvert.DeserializeObject<DateTime?>("null", converter));
        Assert.Throws<JsonSerializationException>(() => JsonConvert.DeserializeObject<DateTime>("null", converter));
        Assert.Equal(new DateTime(1970, 1, 1, 0, 0, 1, DateTimeKind.Utc), JsonConvert.DeserializeObject<DateTime>("1000", converter));
        Assert.Equal(new DateTime(1970, 1, 1, 0, 0, 2, DateTimeKind.Utc), JsonConvert.DeserializeObject<DateTime>("\"2000\"", converter));
    }

    [Fact]
    public void StringUtilsIsNumberRejectsEmptyAndNonDigits()
    {
        Assert.False(string.Empty.IsNumber());
        Assert.False("12a".IsNumber());
        Assert.True("12345".IsNumber());
    }

    [Fact]
    public async Task GetAsyncWithRetryRetriesOnHttpClientTimeout()
    {
        int attempts = 0;
        using var handler = new TimeoutOnceHandler(() => attempts++);
        using var client = new HttpClient(handler);

        using HttpResponseMessage response = await ValidatedHttpExtensions.GetAsync(client, "https://raw.githubusercontent.com/auqw/Scripts/main/test.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attempts);
    }

    private sealed class TimeoutOnceHandler(Action onAttempt) : HttpMessageHandler
    {
        private int _count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            onAttempt();
            if (Interlocked.Increment(ref _count) == 1)
            {
                using var internalTimeoutCts = new CancellationTokenSource();
                internalTimeoutCts.Cancel();
                throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.", new TimeoutException(), internalTimeoutCts.Token);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
