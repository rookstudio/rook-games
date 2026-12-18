using System.Text.Json.Serialization;

namespace Re.Module.Sunrise;

/// <summary>Source-generated payload metadata for every machine payload the Sunrise module
/// declares or returns. Registered once by <see cref="SunriseModule"/> with the host payload
/// registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(SunriseAccountView))]
[JsonSerializable(typeof(SunriseImportView))]
[JsonSerializable(typeof(SunriseInstanceList))]
[JsonSerializable(typeof(SunriseInstanceView))]
[JsonSerializable(typeof(SunriseModList))]
[JsonSerializable(typeof(SunrisePackList))]
[JsonSerializable(typeof(SunrisePlayView))]
[JsonSerializable(typeof(SunriseRemoveView))]
[JsonSerializable(typeof(SunriseResultView))]
[JsonSerializable(typeof(SunriseServerCommandView))]
[JsonSerializable(typeof(SunriseStatusView))]
[JsonSerializable(typeof(SunriseVersionList))]
internal sealed partial class SunrisePayloadJsonContext : JsonSerializerContext;
