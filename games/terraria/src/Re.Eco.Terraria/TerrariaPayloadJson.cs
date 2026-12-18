using System.Text.Json.Serialization;

namespace Re.Eco.Terraria;

/// <summary>Source-generated payload metadata for every machine payload the Terraria module
/// declares or returns. Registered once by the Terraria module with the host payload registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(TerrariaActionResult))]
[JsonSerializable(typeof(TerrariaLocalDeleteView))]
[JsonSerializable(typeof(TerrariaLocalFile))]
[JsonSerializable(typeof(TerrariaLocalListView))]
[JsonSerializable(typeof(TerrariaLogsView))]
[JsonSerializable(typeof(TerrariaModInstallResult))]
[JsonSerializable(typeof(TerrariaModSearchView))]
[JsonSerializable(typeof(TerrariaModToggle))]
[JsonSerializable(typeof(TerrariaModpack))]
[JsonSerializable(typeof(TerrariaModpackImport))]
[JsonSerializable(typeof(TerrariaModsView))]
[JsonSerializable(typeof(TerrariaServerCommandView))]
[JsonSerializable(typeof(TerrariaServerConfig))]
[JsonSerializable(typeof(TerrariaStatus))]
internal sealed partial class TerrariaPayloadJsonContext : JsonSerializerContext;
