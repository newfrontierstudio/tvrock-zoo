using System.Text.Json;
using ZooStorage;

namespace TsScheduler;

internal static class LocalStationNameStore
{
    static readonly object Gate = new();

    static Dictionary<string,string> Parse(string text) =>
        JsonSerializer.Deserialize<Dictionary<string,string>>(text)
        ?? throw new JsonException("局名データが空です。");

    static bool IsStationMap(string text) => Parse(text) != null;

    internal static Dictionary<string,string> Read(string path, Dictionary<string,string> fallback)
    {
        lock (Gate)
            return DurableJson.ReadOptional(path, IsStationMap) is {} text ? Parse(text) : new(fallback);
    }

    internal static void Set(string path, string key, string value, Dictionary<string,string> legacy, Func<string,string> normalize)
    {
        lock (Gate)
        {
            var names = Read(path, legacy);
            foreach (string old in names.Keys.Where(k => normalize(k) == key).ToArray()) names.Remove(old);
            if (value.Length > 0) names[key] = value;
            DurableJson.Write(path, JsonSerializer.Serialize(names), IsStationMap);
        }
    }
}
