using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Servers;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Reads and edits the launch metadata of one inspected Minecraft instance. A save
/// settles organization, launch preferences and the Java policy into one validated descriptor
/// write through the ecosystem's own rules; hooks, environment variables, components, install
/// state, pack provenance, storage and any selection are left exactly as stored. Editing neither
/// probes nor executes a Java runtime.</summary>
internal static class InstanceLaunchEditor
{
    /// <summary>Projects the editable settings of one instance for the editor form. Optional
    /// absence is an empty string, a missing auto-join port shows the game default, extra JVM
    /// arguments are one token per line, and the legacy discovered Java mode is shown as
    /// automatic.</summary>
    public static EditorSettings Read(MinecraftInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var launch = instance.Launch;
        return new EditorSettings(
            instance.DisplayName,
            instance.Group ?? string.Empty,
            instance.Notes ?? string.Empty,
            launch.MinimumMemoryMiB,
            launch.MaximumMemoryMiB,
            launch.Width,
            launch.Height,
            launch.Fullscreen,
            launch.ServerAddress ?? string.Empty,
            launch.ServerPort ?? MinecraftServers.DefaultPort,
            launch.QuickPlayWorld ?? string.Empty,
            JavaModeToken(instance.Java.Mode),
            instance.Java.Target ?? string.Empty,
            string.Join('\n', launch.ExtraJvmArguments));
    }

    /// <summary>Validates every editable field and persists the settled organization, launch
    /// preferences and Java policy in one registry write. Invalid input is refused as a bounded
    /// surface error before anything is written; fields outside the editor and the active
    /// selection stay untouched.</summary>
    public static async Task SaveAsync(
        MinecraftInstanceRegistry registry,
        MinecraftInstance instance,
        EditorSettings settings,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(settings);
        ct.ThrowIfCancellationRequested();

        var name = ValidateName(settings.Name);
        string? group;
        string? notes;
        try
        {
            group = MinecraftInstanceRules.Group(settings.Group, nameof(settings.Group));
            notes = MinecraftInstanceRules.Notes(settings.Notes, nameof(settings.Notes));
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }

        if (settings.MinMemory <= 0 || settings.MaxMemory < settings.MinMemory)
            throw Refusal("Memory must be positive, with maximum memory at least the minimum.");
        if (settings.Width <= 0 || settings.Height <= 0)
            throw Refusal("Window width and height must be positive.");

        if (settings.Port is < 0 or > ushort.MaxValue)
            throw Refusal($"Port must be between 0 and {ushort.MaxValue}.");

        var server = (settings.Server ?? string.Empty).Trim();
        if (server.Any(char.IsWhiteSpace) || server.Any(char.IsControl)
            || server.IndexOfAny(['/', '\\']) >= 0)
            throw Refusal("The server address must be a single host or host:port without "
                + "whitespace or path characters.");
        var serverAddress = server.Length == 0 ? null : server;
        var serverPort = serverAddress is null || settings.Port == 0
            ? (ushort?)null
            : (ushort)settings.Port;

        var world = (settings.World ?? string.Empty).Trim();
        var quickPlayWorld = world.Length == 0 ? null : world;

        var java = ParseJavaPolicy(instance.Java, settings.JavaMode, settings.JavaPath);
        var launch = instance.Launch with
        {
            MinimumMemoryMiB = settings.MinMemory,
            MaximumMemoryMiB = settings.MaxMemory,
            Width = settings.Width,
            Height = settings.Height,
            Fullscreen = settings.Fullscreen,
            ServerAddress = serverAddress,
            ServerPort = serverPort,
            QuickPlayWorld = quickPlayWorld,
            ExtraJvmArguments = ParseArguments(settings.Arguments),
        };

        try
        {
            MinecraftInstanceRules.Java(java, nameof(settings.JavaMode));
            MinecraftInstanceRules.Launch(launch, nameof(settings));
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }

        try
        {
            await registry
                .SetEditorAsync(instance.Id, name, group, notes, launch, java, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (MinecraftInstanceNotFoundException)
        {
            throw Refusal("The instance no longer exists; reopen the editor.");
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw Refusal("The instance settings could not be saved.");
        }
    }

    private static string ValidateName(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            throw Refusal("A display name is required.");
        try
        {
            return MinecraftInstanceRules.DisplayName(trimmed, nameof(value));
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }
    }

    private static MinecraftJavaPolicy ParseJavaPolicy(
        MinecraftJavaPolicy current,
        string? modeValue,
        string? pathValue)
    {
        var token = (modeValue ?? string.Empty).Trim();
        var mode = token.ToLowerInvariant() switch
        {
            "automatic" => MinecraftJavaMode.Automatic,
            "managed" => MinecraftJavaMode.Managed,
            "explicit" => MinecraftJavaMode.Explicit,
            _ => throw Refusal("Java mode must be automatic, managed, or explicit."),
        };

        string? target = null;
        if (mode == MinecraftJavaMode.Explicit)
        {
            var path = (pathValue ?? string.Empty).Trim();
            if (path.Length == 0)
                throw Refusal("An explicit Java mode needs an absolute Java executable path.");
            if (path.Any(char.IsControl))
                throw Refusal("The Java path contains an unsupported character.");
            var absolute = false;
            try
            {
                absolute = Path.IsPathFullyQualified(path);
            }
            catch (ArgumentException)
            {
                absolute = false;
            }
            if (!absolute)
                throw Refusal("The Java path must be an absolute path.");
            target = path;
        }

        // The required major is a hint from a prior runtime inspection, not an editable field.
        // Keep it when the selection itself is unchanged and drop it when mode or explicit path
        // moves, so a new policy never inherits a stale requirement from another runtime.
        var unchanged = mode == current.Mode
            && (mode != MinecraftJavaMode.Explicit
                || string.Equals(target, current.Target, StringComparison.Ordinal));
        return new MinecraftJavaPolicy(
            mode,
            target,
            unchanged ? current.RequiredMajor : null);
    }

    private static IReadOnlyList<string> ParseArguments(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        var normalized = value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var arguments = new List<string>();
        foreach (var rawLine in normalized.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            if (line.Contains('\0'))
                throw Refusal("JVM arguments must be single-line tokens without NUL.");
            arguments.Add(line);
        }
        return arguments;
    }

    private static string JavaModeToken(MinecraftJavaMode mode) => mode switch
    {
        MinecraftJavaMode.Managed => "managed",
        MinecraftJavaMode.Explicit => "explicit",
        _ => "automatic",
    };

    private static SurfaceEditException Refusal(string message) =>
        new(SurfaceErrorCodes.SurfaceEditRejected, message);
}
