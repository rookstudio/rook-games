using System.Text.Json.Serialization;
using Re.Eco.Hytale;

namespace Re.Module.Hytale;

/// <summary>Source-generated payload metadata for every machine payload the Hytale module
/// declares or returns, including catalog records defined by the ecosystem assembly. Registered
/// once by <see cref="HytaleModule"/> with the host payload registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(HytaleCatalogFileList))]
[JsonSerializable(typeof(HytaleCatalogProject))]
[JsonSerializable(typeof(HytaleCatalogSearch))]
[JsonSerializable(typeof(HytaleDiscoveryView))]
[JsonSerializable(typeof(HytaleDoctorView))]
[JsonSerializable(typeof(HytaleImportView))]
[JsonSerializable(typeof(HytaleInstallResultView))]
[JsonSerializable(typeof(HytaleInstanceEditView))]
[JsonSerializable(typeof(HytaleInstanceList))]
[JsonSerializable(typeof(HytaleInstanceRemoveView))]
[JsonSerializable(typeof(HytaleInstanceView))]
[JsonSerializable(typeof(HytaleJavaView))]
[JsonSerializable(typeof(HytaleLogFollowView))]
[JsonSerializable(typeof(HytaleLogList))]
[JsonSerializable(typeof(HytaleLogTail))]
[JsonSerializable(typeof(HytaleMirrorList))]
[JsonSerializable(typeof(HytaleMirrorRemoveView))]
[JsonSerializable(typeof(HytaleMirrorSpeedList))]
[JsonSerializable(typeof(HytaleMirrorView))]
[JsonSerializable(typeof(HytaleModList))]
[JsonSerializable(typeof(HytaleModPlan))]
[JsonSerializable(typeof(HytaleModUpdatePlan))]
[JsonSerializable(typeof(HytaleModsResult))]
[JsonSerializable(typeof(HytaleModsToggleView))]
[JsonSerializable(typeof(HytalePackageExportView))]
[JsonSerializable(typeof(HytalePackageImportView))]
[JsonSerializable(typeof(HytalePlayView))]
[JsonSerializable(typeof(HytaleProfileDeleteView))]
[JsonSerializable(typeof(HytaleProfileList))]
[JsonSerializable(typeof(HytaleProfileView))]
[JsonSerializable(typeof(HytaleRuntimeView))]
[JsonSerializable(typeof(HytaleSetupView))]
[JsonSerializable(typeof(HytaleStatusView))]
[JsonSerializable(typeof(HytaleWorldDeleteView))]
[JsonSerializable(typeof(HytaleWorldList))]
[JsonSerializable(typeof(HytaleWorldView))]
internal sealed partial class HytalePayloadJsonContext : JsonSerializerContext;
