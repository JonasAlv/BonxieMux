using Newtonsoft.Json;
using Skua.Core.Models.Items;

namespace Skua.Core.Models.Converters;

public class QuestRewardConverter : JsonConverter
{
    public override bool CanConvert(Type objectType)
    {
        return objectType == typeof(List<ItemBase>);
    }

    public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
    {
        Dictionary<string, Dictionary<int, ItemBase>>? dict = serializer.Deserialize<Dictionary<string, Dictionary<int, ItemBase>>>(reader);
        return dict is null
            ? new List<ItemBase>()
            : dict.Values.Where(static x => x is not null).SelectMany(static x => x.Values).ToList();
    }

    public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
    {
        serializer.Serialize(writer, value);
    }
}