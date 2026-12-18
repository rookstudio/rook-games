using System.Text.Json.Serialization;
using Re.Product;

namespace Re.Module.SS14;

/// <summary>Source-generated payload metadata for every machine payload the SS14 module declares
/// or returns, including the shared server-browser and join payloads its browser produces.
/// Registered once by <see cref="SS14Module"/> with the host payload registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(LauncherServerBrowserList))]
[JsonSerializable(typeof(LauncherServerJoin))]
[JsonSerializable(typeof(SS14AccountList))]
[JsonSerializable(typeof(SS14AccountRemoval))]
[JsonSerializable(typeof(SS14AccountRow))]
[JsonSerializable(typeof(SS14BundleView))]
[JsonSerializable(typeof(SS14ClientView))]
[JsonSerializable(typeof(SS14ContentCleanView))]
[JsonSerializable(typeof(SS14ContentList))]
[JsonSerializable(typeof(SS14ContentVerifyView))]
[JsonSerializable(typeof(SS14DoctorView))]
[JsonSerializable(typeof(SS14EngineList))]
[JsonSerializable(typeof(SS14EngineRemoval))]
[JsonSerializable(typeof(SS14EngineRow))]
[JsonSerializable(typeof(SS14FavoriteList))]
[JsonSerializable(typeof(SS14FavoriteRemoval))]
[JsonSerializable(typeof(SS14FavoriteRow))]
[JsonSerializable(typeof(SS14HistoryCleared))]
[JsonSerializable(typeof(SS14HistoryList))]
[JsonSerializable(typeof(SS14HubList))]
[JsonSerializable(typeof(SS14HubRemoval))]
[JsonSerializable(typeof(SS14HubRow))]
[JsonSerializable(typeof(SS14LogView))]
[JsonSerializable(typeof(SS14PlayView))]
[JsonSerializable(typeof(SS14RedialView))]
[JsonSerializable(typeof(SS14RepairView))]
[JsonSerializable(typeof(SS14ServerDetail))]
[JsonSerializable(typeof(SS14ServerList))]
[JsonSerializable(typeof(SS14SessionList))]
[JsonSerializable(typeof(SS14SettingsView))]
[JsonSerializable(typeof(SS14StatusView))]
[JsonSerializable(typeof(SS14StopView))]
[JsonSerializable(typeof(SS14StorageView))]
internal sealed partial class SS14PayloadJsonContext : JsonSerializerContext;
