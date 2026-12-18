using System.Text.Json.Serialization;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Source-generated payload metadata for every machine payload the Minecraft module
/// declares or returns. Shared Launcher and library payloads are covered by the host's built-in
/// shared context; the server-browser payload is module-owned because no shared context covers
/// it. Registered once by <see cref="MinecraftModule"/> with the host payload registry.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(LauncherServerBrowserList))]
[JsonSerializable(typeof(LauncherServerJoin))]
[JsonSerializable(typeof(MinecraftComponentChangeView))]
[JsonSerializable(typeof(MinecraftComponentListView))]
[JsonSerializable(typeof(MinecraftContentPackListView))]
[JsonSerializable(typeof(MinecraftContentPackOrderView))]
[JsonSerializable(typeof(MinecraftContentPackRemovalView))]
[JsonSerializable(typeof(MinecraftContentPackToggleView))]
[JsonSerializable(typeof(MinecraftContentPackView))]
[JsonSerializable(typeof(MinecraftCrashListView))]
[JsonSerializable(typeof(MinecraftCrashView))]
[JsonSerializable(typeof(MinecraftDefaultsView))]
[JsonSerializable(typeof(MinecraftInstanceArchiveExportView))]
[JsonSerializable(typeof(MinecraftInstanceArchiveImportView))]
[JsonSerializable(typeof(MinecraftInstanceCopyView))]
[JsonSerializable(typeof(MinecraftInstanceDeleteView))]
[JsonSerializable(typeof(MinecraftInstanceGroupList))]
[JsonSerializable(typeof(MinecraftInstanceGroupRenameView))]
[JsonSerializable(typeof(MinecraftLaunchRefusalView))]
[JsonSerializable(typeof(MinecraftLogFollowView))]
[JsonSerializable(typeof(MinecraftLogListView))]
[JsonSerializable(typeof(MinecraftLogTailView))]
[JsonSerializable(typeof(MinecraftModApplyView))]
[JsonSerializable(typeof(MinecraftPackSearchView))]
[JsonSerializable(typeof(MinecraftServerChangeView))]
[JsonSerializable(typeof(MinecraftServerListView))]
[JsonSerializable(typeof(MinecraftShaderDisableView))]
[JsonSerializable(typeof(MinecraftShaderSelectionView))]
[JsonSerializable(typeof(MinecraftVersionRefreshView))]
[JsonSerializable(typeof(MinecraftVersionShowView))]
[JsonSerializable(typeof(MinecraftWorldArchiveView))]
[JsonSerializable(typeof(MinecraftWorldBackupList))]
[JsonSerializable(typeof(MinecraftWorldDeleteView))]
[JsonSerializable(typeof(MinecraftWorldImportView))]
[JsonSerializable(typeof(MinecraftWorldList))]
[JsonSerializable(typeof(MinecraftWorldView))]
[JsonSerializable(typeof(StatusView))]
internal sealed partial class MinecraftPayloadJsonContext : JsonSerializerContext;
