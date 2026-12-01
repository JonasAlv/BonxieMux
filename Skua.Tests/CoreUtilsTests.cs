using Newtonsoft.Json;
using Skua.Core.Utils;
using Skua.Core.Utils.CustomJsonConverters;
using System;
using System.Collections.Generic;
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
}
