using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.SS14;

/// <summary>One tolerant JSON policy for every upstream SS14 document. Servers, hubs and forks
/// add fields over time and occasionally send numbers as strings; none of that should make a
/// server unreadable.</summary>
internal static class SS14Json
{
    /// <summary>The shared serializer options.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}
