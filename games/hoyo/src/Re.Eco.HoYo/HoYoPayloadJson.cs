using System.Text.Json.Serialization;

namespace Re.Eco.HoYo;

/// <summary>Source-generated payload metadata for the HoYo family's shared machine payload
/// records. Registered once from the shared composition path used by every HoYo game module.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(HoYoOpenView))]
[JsonSerializable(typeof(HoYoPlayView))]
[JsonSerializable(typeof(HoYoSetupView))]
[JsonSerializable(typeof(HoYoStatusView))]
public sealed partial class HoYoPayloadJsonContext : JsonSerializerContext;
