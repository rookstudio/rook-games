using System.Text.Json;

namespace Re.Module.Minecraft;

// Linked into the desktop companion. These records travel only over a private exchange,
// never in the launcher overview, command history or the public game contract.
internal sealed record EditorSettings(
    string Name, string Group, string Notes, int MinMemory, int MaxMemory,
    int Width, int Height, bool Fullscreen, string Server, int Port, string World,
    string JavaMode, string JavaPath, string Arguments);

internal sealed record EditorComponents(
    string Version, string Loader, string LoaderVersion, string[] Pins, string Java);

internal sealed record EditorChoices(string[] Versions, string[] Loaders);
internal sealed record EditorPins(string Version, string Loader, string LoaderVersion);
internal sealed record EditorWorld(
    string Id, string Name, string Version, DateTimeOffset? LastPlayed, bool Broken, string Path);
internal sealed record EditorFolder(string Label, string Path);
internal sealed record EditorFiles(string Root, EditorFolder[] Folders, EditorWorld[] Worlds);
internal sealed record EditorSnapshot(EditorSettings Settings, EditorComponents Components);

internal sealed record PackSource(string Id, string Title, string? UnavailableReason);
internal sealed record PackHit(string Id, string Title, string Summary, long Downloads);
internal sealed record PackQuery(string Provider, string Query, string? GameVersion);
internal sealed record PackCreate(
    string Provider, string Project, string Name, string? GameVersion, string? Version);

internal static class EditorWire
{
    internal const string Tab = "minecraft.editor.tab";
    internal const string Read = "editor.read";
    internal const string Catalog = "editor.catalog";
    internal const string Files = "editor.files";
    internal const string Save = "editor.save";
    internal const string Change = "editor.versions";
    internal const string Copy = "editor.copy";
    internal const string Import = "editor.import";
    internal const string PackSources = "editor.packs.sources";
    internal const string PackSearch = "editor.packs.search";
    internal const string PackAdd = "editor.packs.add";

    internal static string Encode<T>(T value) => JsonSerializer.Serialize(value);
    internal static T Decode<T>(string? text) where T : class =>
        JsonSerializer.Deserialize<T>(text ?? "") ?? throw new JsonException();
}
