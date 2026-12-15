using System.Text;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib;
using ReLib.Engine.Abstractions.Java;
using ReLib.Engine.Abstractions.Launch;
using ReLib.Engine.Abstractions.Placeholders;
using ReLib.Engine.Abstractions.Process;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft;

/// <summary>Lets ReLib own Minecraft's full launch pipeline while replacing its final process seam
/// with the platform boundary. Paths remain opaque targets until the supervisor resolves
/// them.</summary>
internal sealed class MinecraftLaunch : ILaunchable
{
    private const string Area = "${re_area}";
    private const string Libraries = "${re_libraries}";
    private const string Assets = "${re_assets}";
    private const string Natives = "${re_natives}";
    private const string ClientArea = "${re_client}";
    internal const string AccessToken = "${re_minecraft_access_token}";
    internal const string JavaSessionCapability = "minecraft:java-session";
    internal const string SessionCapability = "minecraft:game-session";
    private const string Java = "${re_java}";
    private const string Mods = "${re_mods}";

    private readonly MinecraftEngine _engine;
    private readonly BindableMinecraftInstanceResolver _instances;
    private readonly BindableManagedJavaState _managedJava;
    private readonly BindableMinecraftModState _mods;
    private readonly string? _javaTarget;
    private readonly string? _worldRoot;

    public MinecraftLaunch(
        MinecraftEngine engine,
        BindableMinecraftInstanceResolver instances,
        BindableManagedJavaState managedJava,
        BindableMinecraftModState mods,
        string? javaTarget,
        string? worldRoot = null)
    {
        _engine = engine;
        _instances = instances;
        _managedJava = managedJava;
        _mods = mods;
        _javaTarget = javaTarget;
        _worldRoot = worldRoot;
    }

    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        var resolved = await _instances.ResolveAsync(subject, ct: ct);
        var instance = resolved.Instance;
        var profile = MinecraftComponents.ApplyProfile(
            await _engine.ResolveAsync(resolved.Roots, instance.Components, ct), instance, _worldRoot);
        var identity = MinecraftIdentity.From(request.Identity?.Id, request.Offline);
        var managed = await ManagedRuntimeAsync(
            instance, profile, ct, hasExplicitOverride: request.ExecutableTarget is not null);

        // A managed runtime is a confined world target, not a machine path: the override locator
        // passes exactly it through ReLib's strict inspection, so the approved executable is the
        // generation's own target rather than a discovered or explicit absolute path.
        using var client = _engine.Create(locatorOverride: managed?.Locator);
        // Resolve the explicit/managed target directly; only an instance that names no runtime
        // falls through to ReLib's strict locator. Passing an already selected path to the describe
        // step keeps a preview from triggering a managed-runtime install.
        var javaTarget = managed?.Target ?? request.ExecutableTarget ?? _javaTarget;
        if (javaTarget is null)
        {
            javaTarget = (await client.SelectJavaAsync(
                profile, explicitJavaPath: null, ct).ConfigureAwait(false)).JavaPath;
        }
        var mods = await ActiveModsAsync(instance, ct);
        var launchOptions = LaunchOptionsFor(instance.GameVersion, instance.Launch, request);
        var launch = await client.DescribeLaunchAsync(
            profile,
            Context(
                instance.GameVersion, profile, identity, javaTarget,
                instance.Loader?.Uid, mods, launchOptions, instance.Launch.QuickPlayWorld,
                instance.Launch.ExtraJvmArguments),
            Paths(instance.StorageRoot),
            launchOptions,
            ct);
        var arguments = launch.JvmArguments
            .Append(launch.MainClass)
            .Concat(launch.GameArguments)
            .ToArray();

        var pre = HooksFor(
            instance.Launch.PreLaunchCommand, "Pre-launch hook",
            instance.StorageRoot, instance.Launch.EnvironmentVariables);
        var post = HooksFor(
            instance.Launch.PostExitCommand, "Post-exit hook",
            instance.StorageRoot, instance.Launch.EnvironmentVariables);

        var caveat = pre is null && post is null
            ? ExactCommandCaveat
            : ExactCommandCaveat + "; " + HookCaveat;

        return new LaunchDescription(
            Executable: launch.JavaPath,
            Arguments: arguments,
            WorkingArea: instance.StorageRoot,
            Areas: Areas(
                instance.StorageRoot,
                instance.GameVersion,
                AssetsRoot(instance.StorageRoot, profile),
                NativeTarget(instance.StorageRoot, profile),
                mods),
            Secrets: new Dictionary<string, SecretRef>(),
            Ownership: ProcessOwnership.Platform,
            Caveat: caveat,
            PreLaunch: pre,
            PostExit: post,
            Play: new PlayDescriptor(
                "eco:minecraft",
                "Minecraft",
                instance.Id,
                instance.DisplayName,
                request.Identity?.Id,
                instance.GameVersion,
                instance.Loader?.Uid))
        {
            // The approved description is the one source of the game's environment. StartAsync
            // recomputes the instance's environment only to prove it still matches; the process is
            // never handed a variable this map did not carry.
            Environment = new Dictionary<string, string>(
                instance.Launch.EnvironmentVariables, StringComparer.Ordinal),
        };
    }

    /// <summary>The arguments are ReLib's exact final command, not a placeholder. Area and secret
    /// tokens are still opaque until the supervisor resolves them at the process boundary, and a
    /// start refuses when the command no longer matches what was approved.</summary>
    private const string ExactCommandCaveat =
        "the command line is the exact JVM invocation ReLib assembled for this profile; area and "
        + "secret tokens are resolved by the supervisor at the process boundary, and a launch is "
        + "refused if the instance, its active mods or its environment no longer produce it - "
        + "preview the launch again";

    // A launch hook is the person's own command. It is declared up front as a fully tokenized shell
    // invocation the platform grants, supervises and journals exactly like the game, and it is
    // sequenced with — and cancelled with — the launch. Unlike the game it is not confined to a
    // storage boundary: an operator asking to run a shell command is asking for one, so the honest
    // caveat is that a hook runs arbitrary code with the game's working directory and environment.
    private const string HookCaveat =
        "a launch hook runs your own shell command: it is declared, journalled, sequenced with the "
        + "launch and cancelled with it, but unlike the game it is not sandboxed to the instance's "
        + "storage boundary";

    /// <summary>Turns a configured hook command into the single tokenized shell invocation the
    /// platform supervises, choosing the platform shell so the kernel never splits a string itself;
    /// null when no command is configured.</summary>
    private static IReadOnlyList<LaunchHook>? HooksFor(
        string? command,
        string label,
        string workingArea,
        IReadOnlyDictionary<string, string> environment)
    {
        if (string.IsNullOrWhiteSpace(command))
            return null;

        var (shell, arguments) = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("ComSpec")
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
               (IReadOnlyList<string>)["/c", command])
            : ("/bin/sh", (IReadOnlyList<string>)["-c", command]);

        return [new LaunchHook(
            label,
            shell,
            arguments,
            workingArea,
            new Dictionary<string, string>(StringComparer.Ordinal),
            environment)];
    }

    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        var identity = MinecraftIdentity.From(request.Identity?.Id, request.Offline);
        var resolved = await _instances.ResolveAsync(subject, ct: ct);
        var instance = resolved.Instance;
        var profile = MinecraftComponents.ApplyProfile(
            await _engine.ResolveAsync(resolved.Roots, instance.Components, ct), instance, _worldRoot);
        var managed = await ManagedRuntimeAsync(
            instance, profile, ct, hasExplicitOverride: request.ExecutableTarget is not null);
        var mods = await ActiveModsAsync(instance, ct);

        // Recompute exactly what DescribeAsync saw. Approval is a promise about these values, not
        // about a moment: an instance edit, a newly active mod generation or a changed environment
        // between preview and start must refuse the launch rather than reach the process.
        RequireApproved(
            approved,
            instance.StorageRoot,
            Areas(
                instance.StorageRoot,
                instance.GameVersion,
                AssetsRoot(instance.StorageRoot, profile),
                NativeTarget(instance.StorageRoot, profile),
                mods),
            instance.Launch.EnvironmentVariables);

        var adapter = new ReLibProcessStarter(
            starter,
            approved.WorkingArea,
            approved.Executable,
            approved.Areas,
            approved.Secrets,
            approved.Environment);

        // The launch executor inspects context.Runtime.JavaPath again through this client's locator;
        // for a managed runtime that is the same override that keeps the confined target intact.
        using var client = _engine.Create(adapter, managed?.Locator);

        // BuildContextAsync is deliberately not used here: it creates directories and can write
        // options.txt. The context below names only existing, kernel-materialized targets, and it
        // carries the instance's launch settings as extra JVM and game arguments through the shared
        // LaunchOptions translation, exactly as ReLib's own context builder would. Memory, window and
        // auto-join are therefore already folded into the context. The environment was verified
        // above against the instance and is handed to the process boundary from the approved map
        // alone: ReLib's own per-process environment is never merged in, so a variable outside the
        // approval cannot reach ProcessSpec.Environment.
        // Pre/post shell hooks are NOT passed to ReLib: ReLib's own hook runner would shell out
        // below the kernel. They are surfaced instead through LaunchDescription.PreLaunch/PostExit,
        // which the platform runs as declared, journalled, capability-granted kernel steps around
        // this one — see DescribeAsync and rook/docs/known-gaps.md.
        var launchOptions = LaunchOptionsFor(instance.GameVersion, instance.Launch, request);
        var context = Context(
            instance.GameVersion, profile, identity, approved.Executable,
            instance.Loader?.Uid, mods, launchOptions, instance.Launch.QuickPlayWorld,
            instance.Launch.ExtraJvmArguments);
        var launch = await client.DescribeLaunchAsync(
            profile, context, Paths(instance.StorageRoot), launchOptions, ct);
        var arguments = launch.JvmArguments
            .Append(launch.MainClass)
            .Concat(launch.GameArguments)
            .ToArray();
        if (!string.Equals(launch.JavaPath, approved.Executable, StringComparison.Ordinal)
            || !arguments.SequenceEqual(approved.Arguments, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "the launch command changed after approval; preview the launch again");
        }
        var result = await client.LaunchAsync(launch, waitForExit: true, ct);

        return adapter.Outcome ?? new ProcessOutcome(
            result.Started,
            result.Successful,
            result.Started ? result.ExitCode : null,
            result.Stdout,
            result.Stderr,
            result.ErrorMessage,
            result.Duration ?? TimeSpan.Zero);
    }

    /// <summary>The managed runtime this launch should use, or null when the instance falls through
    /// to discovery. Read from durable state confirmed by a prior apply: only an Active generation is
    /// trusted, because a Pending one may not be on disk yet.
    ///
    /// <para>This encodes the default Java resolution order for the two modes that reach durable
    /// managed state. An explicit per-launch override wins for either mode, handled by the caller
    /// before this. <see cref="MinecraftJavaMode.Managed"/> then requires an active generation and is
    /// refused when none is installed, never silently discovered. <see
    /// cref="MinecraftJavaMode.Automatic"/> merely prefers a compatible installed generation; when
    /// none exists it returns null so the caller falls through to compatible discovery. The final
    /// tier of the order — a consented managed install — is the effectful <c>java install</c>
    /// command, never triggered from this pure launch path.</para></summary>
    private async Task<ManagedRuntime?> ManagedRuntimeAsync(
        MinecraftInstance instance,
        LaunchProfile profile,
        CancellationToken ct,
        bool hasExplicitOverride)
    {
        // An explicit per-launch executable is the exact instance override: it wins over both a
        // managed generation and discovery, so managed state is not even read.
        if (hasExplicitOverride
            || instance.Java.Mode is not (MinecraftJavaMode.Managed or MinecraftJavaMode.Automatic))
            return null;

        var state = await _managedJava.GetAsync(instance.Id, ct);
        if (state.Active is not { } generation)
        {
            // Automatic falls through to discovery; Managed insists on its runtime being installed.
            return instance.Java.Mode == MinecraftJavaMode.Automatic
                ? null
                : throw new InvalidOperationException(
                    $"instance '{instance.Id}' selects managed Java but no runtime generation is "
                    + "installed yet; install it before launching");
        }

        // A managed generation is a pin, not a guess. A version edit can leave an older major
        // installed; ReLib would refuse it at the last moment, after approval, so say it here with
        // the command that repairs the selection. Automatic may fall through to discovery; Managed
        // must be re-selected deliberately.
        var required = profile.JavaRequirement?.MajorVersions ?? [];
        if (required.Count > 0 && !required.Contains(generation.MajorVersion))
        {
            if (instance.Java.Mode == MinecraftJavaMode.Automatic)
                return null;
            throw new InvalidOperationException(
                $"instance '{instance.Id}' selects managed Java {generation.MajorVersion}, but "
                + $"Minecraft {instance.GameVersion} requires Java "
                + $"{string.Join("/", required)}; run: rl minecraft java select {instance.Id} "
                + "managed");
        }

        return new ManagedRuntime(
            generation.ExecutableTarget,
            new ManagedJavaLocator(generation.ExecutableTarget, generation.MajorVersion));
    }

    private sealed record ManagedRuntime(string Target, IJavaRuntimeLocator Locator);

    /// <summary>A locator that answers only for one confined managed target, passing it through
    /// ReLib's strict inspection unchanged and never discovering anything else. The realm resolves
    /// the target to a concrete path at the process boundary; here it stays an opaque address.</summary>
    private sealed class ManagedJavaLocator(string target, int majorVersion) : IJavaRuntimeLocator
    {
        public Task<JavaRuntimeResult?> InspectAsync(string javaPath, CancellationToken ct = default) =>
            Task.FromResult<JavaRuntimeResult?>(
                string.Equals(javaPath, target, StringComparison.Ordinal)
                    ? Runtime()
                    : null);

        public Task<JavaRuntimeResult?> FindAnyAsync(CancellationToken ct = default) =>
            Task.FromResult<JavaRuntimeResult?>(Runtime());

        public Task<JavaRuntimeResult?> FindAsync(
            JavaRequirement requirement, CancellationToken ct = default) =>
            Task.FromResult<JavaRuntimeResult?>(
                requirement.MajorVersions.Count == 0
                || requirement.MajorVersions.Contains(majorVersion)
                    ? Runtime()
                    : null);

        private JavaRuntimeResult Runtime() => new()
        {
            JavaPath = target,
            Version = $"{majorVersion}.0.0",
            MajorVersion = majorVersion,
        };
    }

    /// <summary>The directory the loader should read this instance's mods from, or null when the
    /// instance loads no generated mods at all.
    ///
    /// <para>Mods are installed into a content-addressed generation directory rather than into
    /// <c>mods/</c> itself, because a platform apply may only ever create targets: nothing can
    /// delete a file, so removing or disabling a mod is only honest as a new generation that
    /// simply does not contain it. A launch therefore has to name the generation it trusts, and it
    /// names the Active one - a Pending generation may not be on disk yet, and a launch that read
    /// it would load a set nobody confirmed. A knot loader (Fabric or Quilt) can be pointed at a
    /// generation through its own <c>addMods</c> property; the ModLauncher loaders scan
    /// <c>mods/</c> themselves and are not delivered a generation this way, for the same reason mod
    /// install stays Fabric- and Quilt-shaped.</para></summary>
    private async Task<string?> ActiveModsAsync(MinecraftInstance instance, CancellationToken ct)
    {
        if (!IsKnotLoader(instance.Loader?.Uid))
            return null;

        var state = await _mods.GetAsync(instance.Id, ct);
        return state.Active is { Recipe.Items.Count: > 0 } active
            ? Layout.ModGeneration(instance.StorageRoot, active.Recipe.Generation)
            // An empty generation is a real state - removing or disabling the last mod produces one -
            // but nothing materializes its directory, because a generation is created by the files
            // written into it. Naming a directory that does not exist would be a claim about content
            // this launch cannot make, and the loader behaves exactly as it does with no mods at all.
            : null;
    }

    /// <summary>True for a knot loader (Fabric or Quilt), the two loaders whose generation of mods a
    /// launch delivers through an <c>addMods</c> system property rather than the <c>mods/</c> scan the
    /// ModLauncher loaders perform themselves.</summary>
    private static bool IsKnotLoader(string? uid) =>
        uid is WellKnownUids.Fabric or WellKnownUids.Quilt;

    /// <summary>The <c>addMods</c> JVM system property a knot loader reads to load an external mod
    /// directory. Fabric and Quilt split the value on <see cref="Path.PathSeparator"/> but disagree
    /// on the property name: Fabric reads <c>fabric.addMods</c>, Quilt <c>loader.addMods</c>. The
    /// value is the same opaque area token the supervisor resolves at the process boundary.</summary>
    private static string? AddModsArgument(string? loaderUid, string? mods) =>
        mods is null || !IsKnotLoader(loaderUid)
            ? null
            : loaderUid == WellKnownUids.Quilt
                ? $"-Dloader.addMods={Mods}"
                : $"-Dfabric.addMods={Mods}";

    /// <summary>The instance's launch settings as ReLib per-call options: memory becomes the heap
    /// bounds (<c>-Xms</c>/<c>-Xmx</c>, in MiB), and the window size, fullscreen and auto-join
    /// address become the game's own flags. The join flag shape follows the game version: 1.20
    /// (23w14a) removed the legacy <c>--server</c>/<c>--port</c> pair in favour of
    /// <c>--quickPlayMultiplayer</c>, so a modern client gets the flag it reads and an older one
    /// keeps the pair it reads. The caller folds the resulting arguments into the launch context
    /// instead of passing these options to the executor, so no directory is created and no
    /// options.txt is written on this kernel-materialized path.</summary>
    private static LaunchOptions LaunchOptionsFor(
        string gameVersion,
        MinecraftLaunchSettings launch,
        LaunchRequest request) => new()
    {
        InitialMemory = $"{launch.MinimumMemoryMiB}M",
        MaxMemory = $"{launch.MaximumMemoryMiB}M",
        WindowWidth = launch.Width,
        WindowHeight = launch.Height,
        Fullscreen = launch.Fullscreen ? true : null,
        // A netplay join is a per-launch selection; it must not rewrite the instance's own
        // auto-join setting. The address and port are one pair: a per-launch address must not
        // borrow the instance's port (or vice versa) and send the guest somewhere unintended.
        ServerAddress = request.ServerAddress ?? launch.ServerAddress,
        ServerPort = request.ServerAddress is not null
            ? request.ServerPort
            : request.ServerPort ?? launch.ServerPort,
        QuickPlayServer = MinecraftQuickPlay.Supports(gameVersion),
    };

    /// <summary>The extra JVM arguments a launch contributes: a knot loader's addMods property (when
    /// the instance loads a mod generation), then the heap bounds the launch settings declare, then
    /// the user's own extra JVM arguments (last, so a user value overrides a heap default), or null
    /// when there are none. Independent sources kept in one list because the context exposes a single
    /// extra-JVM-argument slot.</summary>
    private static IReadOnlyList<string>? ExtraJvmArguments(
        string? loaderUid, string? mods, LaunchOptions options, IReadOnlyList<string> userJvmArguments)
    {
        var args = new List<string>();
        if (AddModsArgument(loaderUid, mods) is { } addMods)
            args.Add(addMods);
        args.AddRange(options.ToJvmArguments());
        args.AddRange(userJvmArguments);
        return args.Count > 0 ? args : null;
    }

    private static PlaceholderContext Context(
        string version,
        LaunchProfile profile,
        MinecraftIdentity identity,
        string? javaTarget,
        string? loaderUid,
        string? mods,
        LaunchOptions options,
        string? quickPlayWorld,
        IReadOnlyList<string> userJvmArguments) => new()
    {
        Player = new PlayerPlaceholders
        {
            Name = identity.Name,
            Uuid = identity.Uuid,
            AccessToken = identity.AccessToken,
            UserType = identity.UserType,
            UserProperties = "{}",
        },
        GamePaths = new GamePathsPlaceholders
        {
            GameDirectory = Area,
            AssetsRoot = Assets,
            AssetsIndexName = profile.AssetIndex?.Id ?? string.Empty,
            NativesDirectory = Natives,
            LibraryDirectory = Libraries,
            ClasspathSeparator = Path.PathSeparator.ToString(),
            ClientJarPath = ClientArea,
        },
        Version = new VersionPlaceholders
        {
            Name = version,
            Type = "release",
            ProfileId = version,
        },
        Launcher = new LauncherPlaceholders
        {
            Name = "Rook",
            Version = "preview",
        },
        Runtime = new RuntimePlaceholders
        {
            JavaPath = string.IsNullOrWhiteSpace(javaTarget) ? null : javaTarget,

            // Two independent sources of extra JVM arguments, joined here: a knot loader's addMods
            // property (the loader's own documented way to point at a mods directory the game would
            // not otherwise scan, its name differing between Fabric and Quilt), and the instance's
            // launch settings turned into heap bounds through the shared LaunchOptions translation.
            // Both are opaque tokens the supervisor resolves at the process boundary like the areas.
            ExtraJvmArguments = ExtraJvmArguments(loaderUid, mods, options, userJvmArguments),

            // The window and auto-join flags the launch settings contribute, through that same
            // translation, so this hand-built context applies exactly what ReLib's context builder
            // would rather than a divergent copy.
            ExtraGameArguments = GameArguments(options, quickPlayWorld, version, identity.Demo),

            // A ModLauncher instance (Forge/NeoForge) launches through ForgeWrapper, which runs the
            // loader installer at launch time and needs its jar named. The mapper already injected
            // -Dforgewrapper.installer=${forge_installer_path} into the profile's JVM arguments and
            // planned the installer toolchain onto disk; this resolves that placeholder to the
            // installer jar under the libraries area, itself an opaque token the supervisor resolves
            // at the process boundary exactly like every classpath entry.
            ForgeInstallerPath = InstallerJarArea(profile),

            // No censor filter. An offline access token is the literal "0" - published, not
            // secret - and replacing it would rewrite every zero the process ever printed: a
            // version becomes "1.2[token].1" and a path becomes unreadable. Real secrets need no
            // declaration here at all: the supervisor censors the values it resolved from the
            // vault, by value, whether or not an ecosystem remembered to ask.
        },
    };

    /// <summary>The game arguments a launch contributes: the settings' window/join flags plus the
    /// Quick Play singleplayer target when one is configured. Quick Play landed in 1.20 (23w14a);
    /// an older client has no flag to read, so a configured world is a refusal rather than a silent
    /// menu launch.</summary>
    private static IReadOnlyList<string>? GameArguments(
        LaunchOptions options, string? quickPlayWorld, string version, bool demo)
    {
        var args = options.ToGameArguments().ToList();
        // The official demo is the ordinary client started with --demo; metadata rules omit the
        // flag for a normal launch, so the module adds it exactly for the demo identity.
        if (demo)
            args.Add("--demo");
        if (quickPlayWorld is null)
            return args.Count > 0 ? args : null;
        if (!MinecraftQuickPlay.Supports(version))
            throw new InvalidOperationException(
                $"instance selects Quick Play world '{quickPlayWorld}', but Minecraft {version} "
                + "does not read the Quick Play flag; clear the world or move to 1.20+");
        args.Add("--quickPlaySingleplayer");
        args.Add(quickPlayWorld);
        return args;
    }

    /// <summary>The installer jar an mrpack-free ModLauncher launch hands ForgeWrapper, as an area
    /// placeholder path, or null when the profile declares no installer (every non-ModLauncher
    /// loader). Keyed on the <c>:installer</c> classifier, the same coordinate the engine's own
    /// context builder resolves, so the launcher and engine name one file.</summary>
    private static string? InstallerJarArea(LaunchProfile profile)
    {
        var installer = profile.InstallerLibraries.FirstOrDefault(
            l => l.Name.Contains(":installer", StringComparison.OrdinalIgnoreCase));
        return installer is null
            ? null
            : $"{Libraries}/{Layout.MavenToRelativePath(installer.Name)}";
    }

    private static PathsConfig Paths(string subject) => new()
    {
        GameDirectory = Area,
        LibrariesDirectory = Libraries,
        AssetsDirectory = Assets,
        NativesDirectory = Natives,
        ClientJarPath = ClientArea,
        RuntimeDirectory = $"{subject}/runtime",
        MetadataCacheDirectory = null,
    };

    /// <summary>Every directory the process is handed, as placeholder to realm target. This is also
    /// exactly the set a launch step declares as reads, so an area that appears here without being
    /// granted is refused before any process starts.</summary>
    private static IReadOnlyDictionary<string, string> Areas(
        string root,
        string version,
        string assets,
        string natives,
        string? mods)
    {
        var areas = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Area] = root,
            [Libraries] = $"{root}/libraries",
            [Assets] = assets,
            [Natives] = natives,
            [ClientArea] = Layout.ClientJar(root, version),
        };
        if (mods is not null)
            areas[Mods] = mods;
        return areas;
    }

    /// <summary>Refuses a launch whose approved description no longer describes the instance as it
    /// is now. Comparison is by content, never by dictionary reference: a rebuilt but equal map is
    /// the same approval, while a changed instance, active mod generation or environment is a
    /// different launch and needs a new preview.</summary>
    private static void RequireApproved(
        LaunchDescription approved,
        string workingArea,
        IReadOnlyDictionary<string, string> areas,
        IReadOnlyDictionary<string, string> environment)
    {
        if (!string.Equals(approved.WorkingArea, workingArea, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "the approved launch's working area no longer matches the instance: approved "
                + $"'{approved.WorkingArea}', current '{workingArea}'; preview the launch again");
        }

        if (!SameContent(approved.Areas, areas))
        {
            throw new InvalidOperationException(
                "the approved launch's areas no longer match the instance; differing keys: "
                + $"{string.Join(", ", DifferingKeys(approved.Areas, areas))}; "
                + "preview the launch again");
        }

        if (!SameContent(approved.Environment, environment))
        {
            throw new InvalidOperationException(
                "the approved launch's environment no longer matches the instance; differing keys: "
                + $"{string.Join(", ", DifferingKeys(approved.Environment, environment))}; "
                + "preview the launch again");
        }
    }

    private static bool SameContent(
        IReadOnlyDictionary<string, string> approved,
        IReadOnlyDictionary<string, string> current)
    {
        if (approved.Count != current.Count)
            return false;

        foreach (var pair in approved)
        {
            if (!current.TryGetValue(pair.Key, out var value)
                || !string.Equals(pair.Value, value, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static IEnumerable<string> DifferingKeys(
        IReadOnlyDictionary<string, string> approved,
        IReadOnlyDictionary<string, string> current)
    {
        foreach (var pair in approved)
        {
            if (!current.TryGetValue(pair.Key, out var value)
                || !string.Equals(pair.Value, value, StringComparison.Ordinal))
                yield return pair.Key;
        }

        foreach (var key in current.Keys)
        {
            if (!approved.ContainsKey(key))
                yield return key;
        }
    }

    /// <summary>The directory the game reads its assets from — <c>{root}/assets</c> for the modern
    /// hash-based layout, but the layout's own root for the two pre-1.8 layouts, where the game
    /// reads objects under their published names: <c>assets/virtual/{id}</c> for a legacy index and
    /// <c>resources</c> for a pre-1.6 one. This is the directory the install materializes the named
    /// objects into, so the launch names the same place it filled.</summary>
    private static string AssetsRoot(string root, LaunchProfile profile) =>
        profile.AssetIndex?.Id is { } id
            ? LegacyAssetIndex.LayoutForId(id) switch
            {
                AssetLayout.Virtual => $"{root}/assets/virtual/{id}",
                AssetLayout.MapToResources => $"{root}/resources",
                _ => $"{root}/assets",
            }
            : $"{root}/assets";

    private string NativeTarget(string subject, LaunchProfile profile) =>
        NativeProjection.Build(subject, _engine.DescribeNatives(profile, subject)).Target;

    /// <summary>The launch identity for an offline player. A supplied UUID is the one stored for
    /// this consumer, so a rename does not change the player's profile; a null UUID keeps the bare
    /// name that makes the launcher derive the legacy name-based UUID.</summary>
    internal static string OfflineIdentity(string username, string? uuid) =>
        Guid.TryParse(uuid, out _)
            ? $"offline|{username}|{uuid}"
            : username;

    /// <summary>The UUID Minecraft derives for an offline name: an MD5 of
    /// <c>OfflinePlayer:&lt;name&gt;</c> with the RFC 4122 version/variant bits set. The same value is
    /// stored per consumer when an offline identity is created, so a legacy account with no stored
    /// UUID still launches under the value the game has always used for its name.</summary>
    internal static string OfflineUuid(string name)
    {
        var bytes = System.Security.Cryptography.MD5.HashData(
            Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString();
    }

    /// <summary>The launch identity of an online session issued by any account provider. The
    /// provider supplies the username, Minecraft profile UUID and opaque user type; Minecraft
    /// normalizes the UUID and passes the user type to <c>--userType</c>.</summary>
    internal static string SessionIdentity(string username, string profileId, string userType) =>
        $"session|{username}|{profileId}|{userType}";

    /// <summary>The identity of the official account-free demo: a local name, the legacy token and
    /// the <c>--demo</c> flag the module adds to the command line.</summary>
    internal static string DemoIdentity(string username) => $"demo|{username}";

    /// <summary>Validates a provider-supplied user type as a safe, non-empty ASCII argument token
    /// that cannot break the <c>|</c>-delimited identity encoding.</summary>
    internal static void ValidateSessionUserType(string userType)
    {
        if (string.IsNullOrEmpty(userType) || userType.Any(character =>
                character is < '!' or > '~' || character == '|'))
        {
            throw new InvalidOperationException(
                "Minecraft session user type must be a non-empty printable ASCII token without "
                + "'|'");
        }
    }

    private sealed record MinecraftIdentity(
        string Name,
        string Uuid,
        string AccessToken,
        string UserType,
        bool Demo = false)
    {
        public static MinecraftIdentity From(string? value, bool offline = false)
        {
            // Demo is checked before the offline branch: a demo launch is offline by definition but
            // must still be told apart from a plain offline profile.
            if (value?.Split('|') is ["demo", var demoName])
            {
                ValidateName(demoName);
                return new MinecraftIdentity(
                    demoName, OfflineUuid(demoName), "0", "legacy", Demo: true);
            }

            if (offline)
                return Offline(OfflineName(value));

            if (value?.Split('|') is ["session", var username, var profileId, var userType])
            {
                ValidateName(username);
                if (!Guid.TryParse(profileId, out var uuid))
                    throw new InvalidOperationException(
                        "Minecraft session profile id must be a UUID.");
                ValidateSessionUserType(userType);
                return new MinecraftIdentity(
                    username, uuid.ToString(), MinecraftLaunch.AccessToken, userType);
            }

            if (value?.Split('|') is ["offline", var offlineName, var offlineUuid])
            {
                ValidateName(offlineName);
                if (!Guid.TryParse(offlineUuid, out var storedUuid))
                    throw new InvalidOperationException(
                        "A stored Minecraft offline profile id must be a UUID.");
                return new MinecraftIdentity(
                    offlineName, storedUuid.ToString(), "0", "legacy");
            }

            return Offline(value);
        }

        private static string? OfflineName(string? value)
        {
            if (value is not null)
            {
                var parts = value.Split('|');
                if (parts.Length >= 2
                    && parts[0] is "session" or "offline" or "demo")
                {
                    return parts[1];
                }
            }

            // A bare selection is the player name itself. A malformed composite is passed through
            // so ValidateName reports the honest problem instead of silently accepting a prefix.
            return value;
        }

        private static MinecraftIdentity Offline(string? name)
        {
            if (name is null)
                throw new InvalidOperationException(
                    "Minecraft offline launch requires an identity; provide --identity NAME");
            ValidateName(name);

            return new MinecraftIdentity(name, OfflineUuid(name), "0", "legacy");
        }

        private static void ValidateName(string name)
        {
            if (name.Length is < 3 or > 16 || name.Any(character =>
                    !IsAsciiLetterOrDigit(character) && character != '_'))
            {
                throw new InvalidOperationException(
                    "Minecraft identity must be 3 to 16 ASCII letters, digits, or underscores");
            }
        }

        private static bool IsAsciiLetterOrDigit(char character) =>
            character is >= 'A' and <= 'Z'
                or >= 'a' and <= 'z'
                or >= '0' and <= '9';
    }

    /// <summary>Bridges ReLib's process launcher to the platform boundary, keeping the approved
    /// description authoritative: the areas and environment the process receives are the ones the
    /// kernel already declared as reads and validated against the session's grants, not a set
    /// rebuilt here that could drift from what was approved.</summary>
    private sealed class ReLibProcessStarter(
        IProcessStarter starter,
        string workingArea,
        string javaTarget,
        IReadOnlyDictionary<string, string> areas,
        IReadOnlyDictionary<string, SecretRef> secrets,
        IReadOnlyDictionary<string, string> approvedEnvironment) : IProcessLauncher
    {
        public ProcessOutcome? Outcome { get; private set; }

        public async Task<ProcessResult> RunAsync(
            ProcessLaunchConfig config,
            bool waitForExit = true,
            CancellationToken ct = default)
        {
            var executable = config.JavaPath;
            if (!string.Equals(executable, javaTarget, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"ReLib selected Java '{executable}', but '{javaTarget}' was approved");
            }

            var arguments = config.JvmArguments
                .Append(config.MainClass)
                .Concat(config.GameArguments)
                .ToList();
            // The approved description is the only source of environment additions. ReLib's
            // per-process config can name variables nobody approved; merging them would put
            // unapproved data in ProcessSpec.Environment, so they are deliberately ignored and the
            // approved map is copied exactly as consented.
            var environment = new Dictionary<string, string>(
                approvedEnvironment, StringComparer.Ordinal);
            var spec = new ProcessSpec(
                executable,
                arguments,
                workingArea,
                areas,
                environment,
                secrets,
                waitForExit,
                config.CensorFilter ?? new Dictionary<string, string>(),
                waitForExit ? ProcessOwnership.Platform : ProcessOwnership.Detached);

            Outcome = await starter.StartAsync(spec, ct);
            return new ProcessResult
            {
                Started = Outcome.Started,
                Successful = Outcome.Successful,
                ExitCode = Outcome.ExitCode ?? (Outcome.Started ? 0 : -1),
                Stdout = Outcome.StandardOutput,
                Stderr = Outcome.StandardError,
                ErrorMessage = Outcome.Error,
                Duration = Outcome.Duration,
            };
        }

        public string BuildCommandLine(ProcessLaunchConfig config) =>
            // The preview is a display surface: ReLib hands this adapter the same censor filter
            // the platform process spec uses, so a token in an argument cannot reach a log.
            config.Censor(string.Join(" ", config.JvmArguments
                .Prepend(javaTarget)
                .Append(config.MainClass)
                .Concat(config.GameArguments)));
    }
}
