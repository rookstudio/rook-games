using Re.GameKit;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Instances;

/// <summary>One component pinned on an instance, in the same sense a Prism <c>mmc-pack.json</c>
/// component is: a uid and version the resolver must include, an order that decides which
/// component wins a library coordinate, and an enabled flag that keeps a choice without applying
/// it. A local jar is a component too, so a custom jar mod or a legacy OptiFine build is described
/// beside the metadata pins rather than in a second list with its own rules.</summary>
internal sealed record MinecraftComponent
{
    /// <summary>The metadata uid, or a stable <c>local.&lt;digest&gt;</c> id for a local jar.</summary>
    public required string Uid { get; init; }

    /// <summary>The exact version requested from the metadata source, or a local revision token.</summary>
    public required string Version { get; init; }

    /// <summary>A display name; null means the metadata component's own name.</summary>
    public string? Name { get; init; }

    /// <summary>Whether this component contributes to the resolved graph. A disabled pinned
    /// component stays in the descriptor so it can be re-enabled without retyping its version.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Merge order, lower first. A component from a higher order wins a group:artifact
    /// library collision, which is how an LWJGL pin or a jar mod overrides the game's library.</summary>
    public int Order { get; init; } = MinecraftComponents.DefaultOrder;

    /// <summary>A jar already inside the instance, relative to its storage root and forward-slashed.
    /// Null means the component's bytes come from the metadata source. A local component contributes
    /// this jar to the launch classpath and is never downloaded by the install plan.</summary>
    public string? Jar { get; init; }

    /// <summary>An optional main class override contributed by this component. The highest enabled
    /// order that names one wins, matching how a patch replaces the launch target.</summary>
    public string? MainClass { get; init; }

    /// <summary>LaunchWrapper tweaker classes, emitted as <c>--tweakClass</c> in order.</summary>
    public IReadOnlyList<string> Tweakers { get; init; } = [];

    /// <summary>Extra JVM arguments contributed after the profile's own arguments.</summary>
    public IReadOnlyList<string> JvmArguments { get; init; } = [];
}

/// <summary>The component graph an instance pins: the game and loader roots plus every enabled
/// user component, with explicit root versions taking precedence over a dependency's exact pin.
/// The graph is deliberately read from the descriptor on every plan and launch, so a pin change is
/// a new desired state rather than a cached launch command.</summary>
internal static class MinecraftComponents
{
    /// <summary>The default order a user component gets: after the game (-2) and the ordinary
    /// loaders (5/10), so a pin such as <c>org.lwjgl3</c> replaces the game's coordinate.</summary>
    public const int DefaultOrder = 20;

    /// <summary>Component uids the launcher owns as base roots; a user pin cannot replace them.</summary>
    public static readonly IReadOnlySet<string> ReservedUids = new HashSet<string>(
        StringComparer.Ordinal)
    {
        WellKnownUids.Minecraft,
        WellKnownUids.Fabric,
        WellKnownUids.Quilt,
        WellKnownUids.Forge,
        WellKnownUids.NeoForge,
        WellKnownUids.LiteLoader,
    };

    /// <summary>Enabled components, in merge order. The order is stable for a descriptor written
    /// by this launcher because every component carries an explicit number and ties retain the
    /// descriptor's own order.</summary>
    public static IReadOnlyList<MinecraftComponent> Enabled(MinecraftInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return instance.Components
            .Where(component => component.Enabled)
            .OrderBy(component => component.Order)
            .ToArray();
    }

    /// <summary>The metadata roots the resolver receives: the game, the loader, then every enabled
    /// component whose bytes come from metadata. Local jars are not metadata roots; they are applied
    /// to the resolved profile instead.</summary>
    public static IReadOnlyList<MetaComponentRef> Roots(MinecraftInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var roots = new List<MetaComponentRef>
        {
            new() { Uid = WellKnownUids.Minecraft, Version = instance.GameVersion },
        };
        if (instance.Loader is { } loader)
            roots.Add(new MetaComponentRef { Uid = loader.Uid, Version = loader.Version });
        foreach (var component in Enabled(instance))
        {
            if (component.Jar is not null)
                continue;
            roots.Add(new MetaComponentRef
            {
                Uid = component.Uid,
                Version = component.Version,
                Name = component.Name,
            });
        }
        return roots;
    }

    /// <summary>Wraps the metadata source for one instance: a selected root version replaces an
    /// exact dependency pin on the same uid, and the selected component carries the user's order.
    /// Without this, a valid request such as "pin LWJGL 3.3.5 on 1.20.1" would be a resolution
    /// conflict with the game's own exact 3.3.1 requirement rather than an override. Components the
    /// user did not select are untouched, so a loader's real dependency pins still conflict loudly.</summary>
    public static IMetaSource Overrides(IMetaSource source, MinecraftInstance instance) =>
        Overrides(source, Enabled(instance));

    /// <summary>Overload for a caller that holds the selected components but not a whole instance
    /// (the engine's pure resolve path). Local jars are not metadata roots and are ignored here.</summary>
    public static IMetaSource Overrides(
        IMetaSource source, IReadOnlyList<MinecraftComponent> components)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(components);
        var selected = components
            .Where(component => component.Enabled && component.Jar is null)
            .ToArray();
        return selected.Length == 0
            ? source
            : new ComponentOverrideSource(source, selected);
    }

    /// <summary>Applies local and patch components to a resolved profile: local jars join the
    /// classpath, a later main class replaces the earlier one, and tweakers/JVM arguments are
    /// prepended/appended in the same order the component list declares. Missing or escaping jars
    /// are refused here, before a process is assembled.</summary>
    public static LaunchProfile ApplyProfile(
        LaunchProfile profile,
        MinecraftInstance instance,
        string? worldRoot = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(instance);
        var components = Enabled(instance);
        if (components.Count == 0)
            return profile;

        var libraries = profile.Libraries.ToList();
        var gameArguments = profile.GameArguments.ToList();
        var jvmArguments = profile.JvmArguments.ToList();
        var mainClass = profile.MainClass;
        var tweakers = new List<string>();
        var changed = false;

        foreach (var component in components)
        {
            if (component.Jar is { } jar)
            {
                var storageRoot = worldRoot is null
                    ? instance.StorageRoot
                    : PathSafety.CombineWithin(worldRoot, instance.StorageRoot);
                var path = ResolveLocalJar(storageRoot, jar);
                libraries.Add(new LibraryEntry
                {
                    Name = $"com.rook.local:{LocalArtifact(component.Uid)}:{component.Version}",
                    LocalPath = path,
                });
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(component.MainClass))
            {
                mainClass = component.MainClass;
                changed = true;
            }
            tweakers.AddRange(component.Tweakers);
            jvmArguments.AddRange(component.JvmArguments);
            changed |= component.Tweakers.Count > 0 || component.JvmArguments.Count > 0;
        }

        if (!changed)
            return profile;

        if (tweakers.Count > 0)
        {
            var tweakArguments = new List<string>(tweakers.Count * 2);
            foreach (var tweaker in tweakers)
            {
                tweakArguments.Add("--tweakClass");
                tweakArguments.Add(tweaker);
            }
            tweakArguments.AddRange(gameArguments);
            gameArguments = tweakArguments;
        }

        return profile with
        {
            MainClass = mainClass,
            Libraries = libraries,
            GameArguments = gameArguments,
            JvmArguments = jvmArguments,
        };
    }

    /// <summary>Resolves a component jar against the instance storage root, refusing an absolute
    /// path or one that escapes it. A missing jar is a clear refusal: a local component is a file
    /// the person placed, not a download the plan can silently restore.</summary>
    public static string ResolveLocalJar(string storageRoot, string relative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(relative);
        if (Path.IsPathRooted(relative))
            throw new InvalidOperationException(
                $"local component jar '{relative}' must be relative to the instance.");
        var root = Path.GetFullPath(storageRoot);
        var path = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!path.StartsWith(prefix, comparison))
            throw new InvalidOperationException(
                $"local component jar '{relative}' is outside the instance storage root.");
        if (!File.Exists(path))
            throw new InvalidOperationException(
                $"local component jar '{relative}' is missing from the instance; add it again.");
        return path;
    }

    private static string LocalArtifact(string uid) =>
        uid.Replace('.', '-').Replace('_', '-').Replace(':', '-');

    private sealed class ComponentOverrideSource(
        IMetaSource source,
        IReadOnlyList<MinecraftComponent> selected) : IMetaSource
    {
        private readonly IReadOnlyDictionary<string, MinecraftComponent> _byUid =
            selected.ToDictionary(component => component.Uid, StringComparer.Ordinal);

        public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(CancellationToken ct = default) =>
            source.GetIndexAsync(ct);

        public async Task<MetaComponent?> GetComponentAsync(
            string uid, string version, CancellationToken ct = default)
        {
            var component = await source.GetComponentAsync(uid, version, ct).ConfigureAwait(false);
            if (component is null)
                return null;

            // A selected root version wins over every exact pin on that uid; no other dependency
            // is relaxed. The selected component itself keeps its own requirements.
            var overridden = _byUid.Keys;
            var requires = component.Requires
                .Where(requirement => !overridden.Contains(requirement.Uid))
                .ToArray();
            var recommends = component.Recommends
                .Where(requirement => !overridden.Contains(requirement.Uid))
                .ToArray();
            var autoResolve = component.AutoResolve
                .Where(reference => !overridden.Contains(reference.Uid))
                .ToArray();

            if (_byUid.TryGetValue(uid, out var chosen)
                && string.Equals(chosen.Version, version, StringComparison.Ordinal))
            {
                return component with
                {
                    Name = chosen.Name ?? component.Name,
                    Order = chosen.Order,
                    Requires = requires,
                    Recommends = recommends,
                    AutoResolve = autoResolve,
                };
            }

            return component with
            {
                Requires = requires,
                Recommends = recommends,
                AutoResolve = autoResolve,
            };
        }
    }
}
