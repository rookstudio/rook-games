using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Install;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft;

/// <summary>States what a Minecraft instance is made of, as steps the platform is free to schedule,
/// interrupt, resume and refuse. Not one byte is written here: a plan is a claim about content, and
/// the address it comes from is declared in the step's own effects, which is the only reason a
/// capability can be issued for it at all.
///
/// <para>Every step is a fetch: one read from a declared host paired with one write to one target,
/// promised by the digest the publisher already put in its manifest. That pairing is what lets the
/// platform verify before it commits - the bytes are checked against Mojang's own digest while they
/// are still in staging, so a truncated download is discarded instead of installed.</para>
///
/// <para>The plan is a pure function of the durable descriptor and resolved metadata: called again
/// on retry it names the same steps with the same ids, which is what makes an interrupted install
/// resumable rather than restartable.</para></summary>
internal sealed class MinecraftPlan : IReconcilable
{
    private readonly MinecraftEngine _engine;
    private readonly BindableMinecraftInstanceResolver _instances;
    private readonly BindableManagedJavaState _managedJava;
    private readonly BindableMinecraftModState _mods;
    private readonly BindableMinecraftPackState _packs;

    /// <summary>Creates a planner over the shared engine and the durable desired-state readers. The
    /// engine owns the transport and metadata cache the game-file description needs, so the plan
    /// holds no transport of its own.</summary>
    /// <param name="engine">The shared ReLib metadata, profile resolver and install describer.</param>
    /// <param name="instances">The activated named-instance descriptor resolver.</param>
    /// <param name="managedJava">The activated durable managed Java state reader.</param>
    /// <param name="mods">The activated durable mod desired-state reader.</param>
    /// <param name="packs">The activated durable pack desired-state reader.</param>
    public MinecraftPlan(
        MinecraftEngine engine,
        BindableMinecraftInstanceResolver instances,
        BindableManagedJavaState managedJava,
        BindableMinecraftModState mods,
        BindableMinecraftPackState packs)
    {
        _engine = engine;
        _instances = instances;
        _managedJava = managedJava;
        _mods = mods;
        _packs = packs;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
    {
        var resolved = await _instances.ResolveAsync(subject, ct: ct);
        var version = resolved.Instance.GameVersion;
        var root = resolved.Instance.StorageRoot;
        var profile = await _engine.ResolveAsync(resolved.Roots, ct);
        var fetches = new Fetches();

        // Every downloadable game file — the client jar, the launch/module/installer libraries, the
        // asset index and its objects — is described by ReLib's own extractor over the resolved
        // profile, so the set is exactly what ReLib installs rather than a reimplementation of it.
        // Each becomes one governed fetch, keeping the platform's refusal of an unpromised or
        // unbounded artifact. Describe writes nothing into the world: the asset index is read into
        // the metadata cache, and every path here is relative to the instance root.
        var install = await _engine.DescribeInstallAsync(profile, version, root, ct);

        foreach (var file in install.Files)
        {
            // A pre-1.8 layout does not read assets/objects/: the game reads named files under its
            // --assetsDir instead, which are placed below. Skipping the objects/ downloads for those
            // versions avoids fetching every object twice.
            if (install.LegacyAssets is not null
                && file.RelativePath.StartsWith("assets/objects/", StringComparison.Ordinal))
                continue;
            fetches.Add(
                file.Url,
                Layout.Target(root, file.RelativePath),
                RequireDigest(file, version),
                RequireSize(file, version),
                Algorithm(file.DigestAlgorithm));
        }

        // The two pre-1.8 layouts read the same objects under their published names rather than from
        // the hash-based objects/ tree. ReLib describes that mapping; each named file is one governed
        // fetch of the object under the name the game expects, landing in the layout's own root
        // (assets/virtual/<id> or resources) — the same directory the launch points --assetsDir at.
        if (install.LegacyAssets is { } legacy)
            foreach (var obj in legacy.Objects)
                fetches.Add(
                    Layout.AssetObjectUrl(obj.ObjectHash),
                    Layout.Target(root, $"{legacy.DestinationRelativePath}/{obj.Name}"),
                    obj.ObjectHash,
                    obj.Size,
                    "sha1");

        var natives = NativeProjection.Build(root, install.Natives);
        var java = await ManagedJavaAsync(resolved.Instance, ct);
        var mods = await ModsAsync(resolved.Instance, ct);
        var packs = await PacksAsync(resolved.Instance, ct);
        return [.. fetches.Steps, natives.Step, .. java, .. mods, .. packs];
    }

    /// <summary>The managed Java generation this instance converges to, as steps, when its Java
    /// policy is Managed. Read purely from durable state a selection already resolved: the desired
    /// generation is Pending until an apply confirms it, and Active afterwards, so a re-plan after a
    /// successful install names the same steps rather than needing the network again. A Managed
    /// instance with neither is a selection that never ran, and refusing here is the honest answer.</summary>
    private async Task<IReadOnlyList<PlannedStep>> ManagedJavaAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        if (instance.Java.Mode != MinecraftJavaMode.Managed)
            return [];

        var state = await _managedJava.GetAsync(instance.Id, ct);
        var generation = state.Pending ?? state.Active
            ?? throw new InvalidOperationException(
                $"instance '{instance.Id}' selects managed Java but no runtime generation is "
                + "resolved yet; run java select first");
        return ManagedJavaSteps.Build(generation);
    }

    /// <summary>The mod generation this instance converges to, as governed fetches, read purely from
    /// durable desired state a request already resolved. The desired lock is Pending until an apply
    /// confirms it and Active afterwards, so a re-plan after a successful install names the same
    /// steps rather than needing Modrinth again. An instance with neither has no requested mods, and
    /// no steps is the honest answer — never a refusal, because an empty mod set is a valid one.</summary>
    private async Task<IReadOnlyList<PlannedStep>> ModsAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var state = await _mods.GetAsync(instance.Id, ct);
        var lockState = state.Pending ?? state.Active;
        if (lockState is null)
            return [];
        var fetches = ModGenerationSteps.Build(lockState.Recipe, instance.StorageRoot);
        // A loader that scans <gameDir>/mods itself (Forge and NeoForge on ModLauncher, legacy Forge
        // on LaunchWrapper — all under the net.minecraftforge uid — and LiteLoader) has no addMods
        // property, so the generation is projected into mods/ as one immutable tree the apply
        // replaces atomically. A knot loader (Fabric, Quilt) is pointed at the external generation
        // directory at launch instead, so its mods/ is left untouched here.
        return ScansModsDirectory(instance.Loader?.Uid)
            && ModTreeProjection.Build(instance.StorageRoot, lockState.Recipe) is { } projection
            ? [.. fetches, projection]
            : fetches;
    }

    /// <summary>True for a loader that discovers its mods by scanning the instance's own
    /// <c>mods/</c> directory rather than through an addMods system property: Forge and NeoForge
    /// (both eras share the net.minecraftforge / net.neoforged uids) and LiteLoader. Such a loader
    /// gets the active generation projected into <c>mods/</c>; the knot loaders do not.</summary>
    private static bool ScansModsDirectory(string? uid) =>
        uid is WellKnownUids.Forge or WellKnownUids.NeoForge or WellKnownUids.LiteLoader;

    /// <summary>The pack generation this instance converges to, as governed fetches, read purely
    /// from durable desired state an import already resolved. The desired recipe is Pending until an
    /// apply confirms it and Active afterwards, so a re-plan names the same steps rather than
    /// re-inspecting the archive. The pack's downloads are fetched, and its publisher-owned overrides
    /// are re-materialized from the content store the archive staging admitted them into, so a repair
    /// restores an override deleted from a live instance without the archive present. User-owned
    /// overrides land in sealed subtrees and stay import-time-only. An instance with no imported pack
    /// has no steps, never a refusal.</summary>
    private async Task<IReadOnlyList<PlannedStep>> PacksAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var state = await _packs.GetAsync(instance.Id, ct);
        var recipe = state?.Pending ?? state?.Active;
        return recipe is null
            ? []
            :
            [
                .. PackGenerationSteps.Build(recipe, instance.StorageRoot),
                .. PackOverrideStoreSteps.Build(recipe, instance.StorageRoot),
            ];
    }

    /// <summary>The publisher's digest, or a refusal naming exactly what could not be promised —
    /// the platform verifies every byte against a promise before committing it, so an unpromised
    /// artifact would have to be installed on trust.</summary>
    private static string RequireDigest(InstallFile file, string version)
        => file.Digest ?? throw new InvalidOperationException(
            $"'{HumanName(file, version)}' in version '{version}' publishes no SHA-1 digest. The "
            + "platform verifies every byte against a promise before committing it, and an "
            + "unpromised artifact would have to be installed on trust");

    /// <summary>A file's human name for a refusal — the library coordinate or asset name ReLib
    /// carries, except the client jar, which reads as "client jar" rather than its bare file name so
    /// the refusal names the thing a person recognizes.</summary>
    private static string HumanName(InstallFile file, string version) =>
        file.RelativePath == $"{version}.jar" ? "client jar" : file.Name;

    /// <summary>The exact publisher size, or a refusal before an unbounded fetch reaches a realm.
    /// A described file carries a null size when the publisher declared none (or zero), which is
    /// the same "no bound" case the install path refuses.</summary>
    private static long RequireSize(InstallFile file, string version)
        => file.Size is { } size and >= 0
            ? size
            : throw new InvalidOperationException(
                $"'{HumanName(file, version)}' in version '{version}' publishes no valid byte size. "
                + "The platform bounds every download before reading its body");

    /// <summary>The promise algorithm token for a described file's digest. Most publishers use
    /// SHA-1; a source that only carries SHA-256 is promised under that instead of a digest that
    /// would never match.</summary>
    private static string Algorithm(FileHashAlgorithm algorithm) => algorithm switch
    {
        FileHashAlgorithm.Sha256 => "sha256",
        _ => "sha1",
    };

    /// <summary>Collects the steps, at most one per target.</summary>
    private sealed class Fetches
    {
        private readonly HashSet<string> _targets = new(StringComparer.Ordinal);
        private readonly List<PlannedStep> _steps = [];

        /// <summary>Every step collected, in the order they were declared.</summary>
        public IReadOnlyList<PlannedStep> Steps => _steps;

        /// <summary>Adds one fetch, unless this target already has one.</summary>
        /// <param name="url">Where the bytes are published.</param>
        /// <param name="target">Where they land, as an address the realm resolves.</param>
        /// <param name="digest">The publisher's hex digest for them.</param>
        /// <param name="size">The exact byte size the publisher declared.</param>
        /// <param name="algorithm">The digest algorithm token (<c>sha1</c> or <c>sha256</c>).</param>
        public void Add(string url, string target, string digest, long size, string algorithm)
        {
            if (size < 0)
                throw new InvalidOperationException(
                    $"'{target}' publishes invalid byte size {size}");

            // Two libraries can resolve to one artifact and thousands of asset names to one object.
            // A plan naming a target twice would journal two intents for one outcome, so the first
            // one wins - they are the same content by construction, since the target is derived
            // from either the coordinate or the digest.
            if (!_targets.Add(target))
                return;

            _steps.Add(new PlannedStep(
                new StepEnvelope(
                    // The target is the step id: one step, one target, and the id a person sees in
                    // a journal is the thing that either arrived or did not.
                    new StepId(target),
                    new[]
                    {
                        new Effect(
                            "net", Layout.Declared(url), Write: false, ExactBytes: size),
                        new Effect("fs", target, Write: true),
                    },
                    // Nothing here is irreversible: content named by a digest can be placed again
                    // from the same digest, so the platform may cut a barrier anywhere it likes and
                    // interrupt any step without owing anyone a compensation.
                    Reversibility.Compensable,
                    Interruptible: true,
                    // A fetch carries no payload. The source address is already in the effect,
                    // where it had to be declared to be granted at all, and a second copy of it in
                    // a payload schema would be a format the platform then has to know.
                    new Payload("eco.minecraft/fetch@1", default)),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [target] = Promise.Published(algorithm, digest),
                }));
        }
    }
}
