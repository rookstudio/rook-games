using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise;

/// <summary>Describes a Sunrise instance as data. Every field is read-only here: Sunrise's own
/// launcher owns the mutations, and a schema for a form must not imply this surface writes them.</summary>
internal sealed class SunriseSettings(ISunriseLauncher launcher) : IPresentable
{
    public async Task<IReadOnlyList<SettingField>> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, SunrisePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Sunrise instance.", nameof(subject));

        var instance = await SunriseResolver.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        return Project(instance);
    }

    internal static IReadOnlyList<SettingField> Project(SunriseInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var fields = new List<SettingField>
        {
            ReadOnly("name", "string", "Instance name", instance.Name),
            ReadOnly("kind", "string", "Launcher instance kind", instance.Kind),
            ReadOnly("home", "string", "Game folder", instance.Home),
            ReadOnly("sunriseVersion", "string", "Sunrise version", instance.SunriseVersion),
            ReadOnly("group", "string", "Sidebar group", instance.Group),
            ReadOnly("selected", "bool", "Selected for Play", instance.Selected ? "true" : "false"),
            ReadOnly("icon", "string", "Icon", instance.Icon),
            ReadOnly("playedSeconds", "int", "Seconds played", instance.PlayedSeconds.ToString()),
            ReadOnly("lastPlayed", "string", "Last played", LastPlayed(instance)),
        };

        if (instance.Java is { } java)
        {
            fields.Add(ReadOnly("minecraft", "string", "Minecraft version", java.Minecraft));
            fields.Add(ReadOnly("loader", "string", "Mod loader", java.Loader));
            fields.Add(ReadOnly("javaHome", "string", "Java home", java.Home));
            fields.Add(ReadOnly("memoryMiB", "int", "Maximum JVM heap (MiB)",
                java.MemoryMiB?.ToString()));
            fields.Add(ReadOnly("jvmArgs", "string", "Extra JVM arguments", java.JvmArguments));
            fields.Add(ReadOnly("window", "string", "Game window", java.Window));
        }

        return fields;
    }

    private static string? LastPlayed(SunriseInstance instance) =>
        instance.LastPlayedMilliseconds is { } milliseconds
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
                .UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")
            : null;

    private static SettingField ReadOnly(string name, string type, string label, string? value) =>
        new(name, type, label, value, Choices: null, ReadOnly: true);
}
