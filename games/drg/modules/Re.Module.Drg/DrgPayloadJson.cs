using System.Text.Json.Serialization;

namespace Re.Module.Drg;

/// <summary>Source-generated payload metadata for every machine payload the DRG module declares
/// or returns. Registered once by <see cref="DrgModule"/> with the host payload registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(DrgAuditView))]
[JsonSerializable(typeof(DrgBackupsView))]
[JsonSerializable(typeof(DrgDoctorView))]
[JsonSerializable(typeof(DrgGcView))]
[JsonSerializable(typeof(DrgInstallView))]
[JsonSerializable(typeof(DrgIntegrationView))]
[JsonSerializable(typeof(DrgModsView))]
[JsonSerializable(typeof(DrgPlayView))]
[JsonSerializable(typeof(DrgProfileView))]
[JsonSerializable(typeof(DrgProfilesView))]
[JsonSerializable(typeof(DrgRollbackView))]
[JsonSerializable(typeof(DrgStatusView))]
[JsonSerializable(typeof(DrgVerifyView))]
internal sealed partial class DrgPayloadJsonContext : JsonSerializerContext;
