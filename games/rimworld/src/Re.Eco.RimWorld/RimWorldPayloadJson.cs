using System.Text.Json.Serialization;

namespace Re.Eco.RimWorld;

/// <summary>Source-generated payload metadata for every machine payload the RimWorld module
/// declares or returns. Registered once by the RimWorld module with the host payload registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(RimWorldDependencyView))]
[JsonSerializable(typeof(RimWorldImportView))]
[JsonSerializable(typeof(RimWorldModsView))]
[JsonSerializable(typeof(RimWorldPlayView))]
[JsonSerializable(typeof(RimWorldProfileView))]
[JsonSerializable(typeof(RimWorldProfilesView))]
[JsonSerializable(typeof(RimWorldRulesImportView))]
[JsonSerializable(typeof(RimWorldRulesView))]
[JsonSerializable(typeof(RimWorldSetupView))]
[JsonSerializable(typeof(RimWorldSortView))]
[JsonSerializable(typeof(RimWorldStatus))]
[JsonSerializable(typeof(RimWorldValidationView))]
[JsonSerializable(typeof(RimWorldWorkshopIntegrityView))]
internal sealed partial class RimWorldPayloadJsonContext : JsonSerializerContext;
