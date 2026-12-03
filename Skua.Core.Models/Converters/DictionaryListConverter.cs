using Newtonsoft.Json;

namespace Skua.Core.Models.Converters;

public class DictionaryListConverter<TKey, TVal> : JsonConverter
{
    public override bool CanConvert(Type objectType)
    {
        return objectType == typeof(List<TVal>);
    }

    public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return new List<TVal>();

        if (reader.TokenType == JsonToken.StartArray)
        {
            List<TVal> list = new();
            while (reader.Read() && reader.TokenType != JsonToken.EndArray)
            {
                TVal? item = serializer.Deserialize<TVal>(reader);
                if (item is not null)
                    list.Add(item);
            }
            return list;
        }

        return serializer.Deserialize<Dictionary<TKey, TVal>>(reader)?.Values.ToList() ?? new List<TVal>();
    }

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        writer.WriteStartArray();
        if (value is IEnumerable<TVal> items)
        {
            foreach (TVal item in items)
                serializer.Serialize(writer, item);
        }
        writer.WriteEndArray();
    }
}