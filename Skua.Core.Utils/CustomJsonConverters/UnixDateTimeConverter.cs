using Newtonsoft.Json;
using System.Globalization;

namespace Skua.Core.Utils.CustomJsonConverters;

public class UnixDateTimeConverter : JsonConverter
{
    private static readonly DateTime _epoch = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public override bool CanConvert(Type objectType)
    {
        return objectType == typeof(DateTime) || objectType == typeof(DateTime?);
    }

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null || reader.Value is null)
        {
            if (Nullable.GetUnderlyingType(objectType) != null)
                return null;
            throw new JsonSerializationException("Cannot convert null value to DateTime.");
        }

        long t = reader.TokenType switch
        {
            JsonToken.Integer => Convert.ToInt64(reader.Value, CultureInfo.InvariantCulture),
            JsonToken.String when long.TryParse(reader.Value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) => parsed,
            _ => throw new JsonSerializationException($"Unexpected token {reader.TokenType} when parsing UnixDateTime.")
        };

        return _epoch.AddMilliseconds(t);
    }

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        if (value is null)
        {
            writer.WriteNull();
            return;
        }
        writer.WriteValue((long)(((DateTime)value).ToUniversalTime() - _epoch).TotalMilliseconds);
    }
}