using Newtonsoft.Json;
using System.Globalization;

namespace Skua.Core.Models.Converters;

/// <summary>
/// Reads integer fields written as whole-number floats (for example, "123.0").
/// </summary>
public sealed class WholeNumberConverter : JsonConverter
{
    public override bool CanConvert(Type objectType)
    {
        Type type = Nullable.GetUnderlyingType(objectType) ?? objectType;
        return type == typeof(int) || type == typeof(long);
    }

    public override bool CanWrite => false;

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) => throw new NotSupportedException();

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        bool isNullable = Nullable.GetUnderlyingType(objectType) is not null;
        if (reader.TokenType == JsonToken.Null || reader.Value is null)
            return isNullable ? null : Activator.CreateInstance(objectType);

        Type type = Nullable.GetUnderlyingType(objectType) ?? objectType;
        if (reader.Value is string raw)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
                return isNullable ? null : Activator.CreateInstance(objectType);

            if (!decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed))
                throw new JsonSerializationException($"Cannot convert string '{raw}' to {type.Name}.");

            return Convert.ChangeType(parsed, type, CultureInfo.InvariantCulture);
        }

        return Convert.ChangeType(reader.Value, type, CultureInfo.InvariantCulture);
    }
}
