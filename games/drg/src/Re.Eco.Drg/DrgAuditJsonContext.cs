using System.Text.Json.Serialization;

namespace Re.Eco.Drg;

/// <summary>Compile-time serializers for the derived shallow-audit cache. Reflection-based
/// serialization of the audit report costs more than the pak-index work it is meant to avoid on a
/// short-lived CLI process; the generated metadata keeps a cache hit genuinely cheap.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DrgAuditReport))]
[JsonSerializable(typeof(DrgIntegrationStateCache))]
internal sealed partial class DrgAuditJsonContext : JsonSerializerContext;
