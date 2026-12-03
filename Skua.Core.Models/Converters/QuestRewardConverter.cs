using Newtonsoft.Json;
using Skua.Core.Models.Items;

namespace Skua.Core.Models.Converters;

public class QuestRewardConverter : JsonConverter
{
    public override bool CanConvert(Type objectType)
    {
        return objectType == typeof(List<ItemBase>);
    }

    public override object ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return new List<ItemBase>();

        if (reader.TokenType == JsonToken.StartArray)
        {
            List<ItemBase> list = new();
            while (reader.Read() && reader.TokenType != JsonToken.EndArray)
            {
                ItemBase? item = serializer.Deserialize<ItemBase>(reader);
                if (item is not null)
                    list.Add(item);
            }
            return list;
        }

        return serializer.Deserialize<Dictionary<string, Dictionary<int, ItemBase>>>(reader)?
            .Values.Where(static x => x is not null).SelectMany(static x => x.Values).ToList() ?? new List<ItemBase>();
    }

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer)
    {
        writer.WriteStartArray();
        if (value is IEnumerable<ItemBase> items)
        {
            foreach (ItemBase item in items)
                serializer.Serialize(writer, item);
        }
        writer.WriteEndArray();
    }
}