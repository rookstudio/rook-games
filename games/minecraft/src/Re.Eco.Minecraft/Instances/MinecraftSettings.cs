using Re.Abi;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Instances;

/// <summary>Describes one named instance's launch settings as data: the same fields
/// <c>instance configure</c> edits, with their current values as the surface's pre-filled defaults.
/// This is a schema, not a writer; the configure command owns mutation.</summary>
internal sealed class MinecraftSettings : IPresentable
{
    private IStore? _store;

    public void Bind(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<IReadOnlyList<SettingField>> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, MinecraftPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Minecraft instance.", nameof(subject));

        var store = _store
            ?? throw new InvalidOperationException("The Minecraft settings provider is not active.");
        var instance = await store.GetAsync<MinecraftInstance>(subject, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(subject.Id);
        return Project(instance);
    }

    internal static IReadOnlyList<SettingField> Project(MinecraftInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var launch = instance.Launch;

        return
        [
            ReadOnly("group", "string", "Instance group", instance.Group),
            ReadOnly("notes", "string", "Instance notes", instance.Notes),
            ReadOnly("gameVersion", "string", "Minecraft version", instance.GameVersion),
            ReadOnly("loader", "string", "Mod loader", Loader(instance.Loader)),
            Setting("minMemoryMiB", "int", "Minimum JVM heap (MiB)",
                launch.MinimumMemoryMiB.ToString()),
            Setting("maxMemoryMiB", "int", "Maximum JVM heap (MiB)",
                launch.MaximumMemoryMiB.ToString()),
            Setting("width", "int", "Game window width (px)", launch.Width.ToString()),
            Setting("height", "int", "Game window height (px)", launch.Height.ToString()),
            Setting("fullscreen", "bool", "Start fullscreen", launch.Fullscreen ? "true" : "false"),
            Setting("server", "string", "Server to auto-join", launch.ServerAddress),
            Setting("port", "int", "Auto-join server port",
                (launch.ServerPort ?? 25565).ToString()),
            Setting("quickPlayWorld", "string", "World to open through Quick Play",
                launch.QuickPlayWorld),
            Setting("jvmArgs", "string", "Extra JVM argument tokens",
                launch.ExtraJvmArguments.Count == 0
                    ? null
                    : string.Join(' ', launch.ExtraJvmArguments)),
            Setting("environment", "string", "Extra environment variables (NAME=VALUE,...)",
                launch.EnvironmentVariables.Count == 0
                    ? null
                    : string.Join(',', launch.EnvironmentVariables.Select(pair =>
                        $"{pair.Key}={pair.Value}"))),
            Setting("preLaunch", "string", "Pre-launch shell command",
                launch.PreLaunchCommand),
            Setting("postExit", "string", "Post-exit shell command",
                launch.PostExitCommand),
            Setting("javaMode", "enum", "Java selection mode",
                instance.Java.Mode.ToString().ToLowerInvariant(),
                ["automatic", "managed", "explicit"]),
            Setting("javaTarget", "string", "Explicit Java executable", instance.Java.Target),
            ReadOnly("modRevision", "int", "Applied mod revision",
                instance.DesiredModRevision.ToString()),
        ];
    }

    private static SettingField Setting(
        string name,
        string type,
        string label,
        string? value,
        IReadOnlyList<string>? choices = null) =>
        new(name, type, label, value, choices, ReadOnly: false);

    private static SettingField ReadOnly(string name, string type, string label, string? value) =>
        new(name, type, label, value, Choices: null, ReadOnly: true);

    private static string Loader(MinecraftLoader? loader)
    {
        if (loader is null || string.Equals(loader.Uid, "vanilla", StringComparison.Ordinal))
            return "vanilla";
        var name = loader.Uid switch
        {
            WellKnownUids.Fabric => "fabric",
            WellKnownUids.Quilt => "quilt",
            WellKnownUids.Forge => "forge",
            WellKnownUids.NeoForge => "neoforge",
            WellKnownUids.LiteLoader => "liteloader",
            var uid => uid,
        };
        return $"{name} {loader.Version}";
    }
}
