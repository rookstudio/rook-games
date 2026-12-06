using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Install;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests;

/// <summary>What a plan from this ecosystem is: one read from a host somebody consented to, paired
/// with one write to one target, promised by the digest the publisher already published for it.
/// Every test here is that one sentence taken apart, because it is the whole reason the platform
/// can issue a capability for a step it does not understand and check the bytes before it commits
/// them.</summary>
public sealed class PlanningTests
{
    private const string Libraries = Fake.Version + "/libraries";
    private const string PlatformJar =
        Libraries + "/org/lwjgl/lwjgl/lwjgl-platform/2.9.4/lwjgl-platform-2.9.4.jar";

    private static readonly string ClientJar = $"{Fake.Version}/{Fake.Version}.jar";
    private static readonly string PlainJar = $"{Libraries}/com/example/plain/1.0/plain-1.0.jar";
    private static readonly string CoordJar = $"{Libraries}/com/example/coord/2.0/coord-2.0.jar";
    private static readonly string LwjglJar = $"{Libraries}/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1.jar";

    private static readonly string LwjglNative =
        $"{Libraries}/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1-{Fake.NativeClassifier}.jar";

    private static readonly string PlatformNative =
        $"{Libraries}/org/lwjgl/lwjgl/lwjgl-platform/2.9.4/lwjgl-platform-2.9.4"
        + $"-{Fake.NativeClassifier}.jar";

    private static readonly string AssetIndex = $"{Fake.Version}/assets/indexes/5.json";
    private static string Natives(IReadOnlyList<PlannedStep> steps) => steps
        .Single(step => step.Step.Body.SchemaId == "re.archive/project@1").Step.Id.Value;
    private static readonly string FirstObject = ObjectAt(Fake.AssetOne);
    private static readonly string SecondObject = ObjectAt(Fake.AssetTwo);

    /// <summary>Everything the fixture's version publishes, and nothing else: the code half is
    /// every artifact that has bytes, and the asset half is the index plus one step per object
    /// rather than one per name.</summary>
    private static IReadOnlyList<string> Everything =>
        [.. Code, AssetIndex, FirstObject, SecondObject];

    /// <summary>The artifacts a version has even when it publishes no assets at all.</summary>
    private static IReadOnlyList<string> Code =>
        [ClientJar, PlainJar, CoordJar, LwjglJar, LwjglNative, PlatformNative];

    [Fact]
    public async Task ThePlanNamesEveryArtifactTheVersionPublishesAndNoOther()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();

        steps.Where(s => s.Step.Body.SchemaId == "eco.minecraft/fetch@1")
            .Select(s => s.Step.Id.Value).Should().BeEquivalentTo(Everything);
        Natives(steps).Should().StartWith(Fake.Version + "/natives/");
    }

    [Fact]
    public async Task NamedFabricInstanceUsesMergedRootsAndItsDescriptorStorageRoot()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "fabric", "Fabric", Fake.Version, MinecraftLoader.Fabric("0.15.11")));

        var steps = await eco.PlanInstanceAsync(instance.Id);
        var targets = steps.Select(step => step.Step.Id.Value).ToArray();
        var fabric = Layout.Library(
            instance.StorageRoot, "net.fabricmc:fabric-loader:0.15.11");

        targets.Should().Contain(fabric);
        targets.Should().Contain(Layout.ClientJar(instance.StorageRoot, Fake.Version));
        targets.Should().OnlyContain(target =>
            target.StartsWith(instance.StorageRoot + "/", StringComparison.Ordinal));
        targets.Should().NotContain(target =>
            target.StartsWith(instance.Id + "/", StringComparison.Ordinal));
    }

    [Fact]
    public void NativeProjectionNormalizesMissingExcludesToAnEmptyList()
    {
        var plan = NativeProjection.Build(
            "instance",
            [
                new NativeLibrarySource
                {
                    RelativePath = "libraries/native.jar",
                    Digest = new string('a', 40),
                    DigestAlgorithm = FileHashAlgorithm.Sha1,
                    ExtractExcludes = null!,
                },
            ]);

        var promise = plan.Step.Expected.Values.Single();
        var encoded = promise["archive-projection-v1:".Length..]
            .Replace('-', '+')
            .Replace('_', '/');
        encoded += (encoded.Length % 4) switch { 2 => "==", 3 => "=", _ => string.Empty };
        var recipe = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        recipe.Should().Contain("\"excludePrefixes\":[]");
        recipe.Should().NotContain("\"excludePrefixes\":null");
    }

    [Fact]
    public async Task FetchesRemainOnePromisedReadWritePairAndExtractionIsASeparateStep()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();
        var fetches = steps.Where(s => s.Step.Body.SchemaId == "eco.minecraft/fetch@1").ToList();
        var projection = steps.Single(s => s.Step.Body.SchemaId == "re.archive/project@1");

        foreach (var step in fetches)
        {
            var target = step.Step.Id.Value;
            step.Step.Effects.Should().HaveCount(2);
            step.Step.Effects.Should().ContainSingle(
                e => e.Kind == "net" && !e.Write
                    && e.ExactBytes.HasValue && e.ExactBytes.Value >= 0);
            step.Step.Effects.Should().ContainSingle(
                e => e.Kind == "fs" && e.Write && e.Target == target
                    && !e.ExactBytes.HasValue);
            step.Expected.Should().ContainSingle().Which.Key.Should().Be(target);
        }

        projection.Step.Effects.Where(e => !e.Write).Select(e => e.Target)
            .Should().BeEquivalentTo(LwjglNative, PlatformNative);
        projection.Step.Effects.Should().ContainSingle(
            e => e.Kind == "fs" && e.Write && e.Target == projection.Step.Id.Value);
        projection.Expected.Should().ContainSingle().Which.Value
            .Should().StartWith("archive-projection-v1:");
        projection.Step.Reversibility.Should().Be(Reversibility.Compensable);
        projection.Step.Interruptible.Should().BeTrue();
        projection.Step.Body.Bytes.IsEmpty.Should().BeTrue();
        var ordered = steps.ToList();
        ordered.IndexOf(projection).Should().BeGreaterThan(ordered.IndexOf(
            ordered.Single(step => step.Step.Id.Value == PlatformNative)));
    }

    [Fact]
    public async Task EveryPromiseIsADigestThePublisherAlreadyPublished()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();

        foreach (var promise in steps
            .Where(s => s.Step.Body.SchemaId == "eco.minecraft/fetch@1")
            .SelectMany(s => s.Expected.Values))
        {
            // sha1 because that is what Mojang publishes; the platform's own Promise.Of would hash
            // the bytes with sha256 and then have nothing published to compare them against.
            promise.Should().StartWith("sha1:");
            promise.Should().Be(promise.ToLowerInvariant());
        }
    }

    [Fact]
    public async Task EveryFetchIsBoundedByTheExactSizeItsPublisherDeclared()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();
        var sizes = steps
            .Where(step => step.Step.Body.SchemaId == "eco.minecraft/fetch@1")
            .ToDictionary(
                step => step.Step.Id.Value,
                step => step.Step.Effects.Single(effect => effect.Kind == "net").ExactBytes);

        sizes[ClientJar].Should().Be(24);
        sizes[PlainJar].Should().Be(4);
        sizes[CoordJar].Should().Be(5);
        sizes[LwjglJar].Should().Be(6);
        sizes[LwjglNative].Should().Be(7);
        sizes[PlatformNative].Should().Be(7);
        sizes[AssetIndex].Should().Be(Fake.AssetIndexBody.Length);
        sizes[FirstObject].Should().Be(1);
        sizes[SecondObject].Should().Be(2);
    }

    [Fact]
    public async Task EveryAddressIsCoveredByASourceThisEcosystemDeclared()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();
        var declared = eco.Host
            .ExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources)
            .Contributions
            .Select(c => c.Value)
            .ToList();

        declared.Should().NotBeEmpty();
        foreach (var effect in steps.SelectMany(s => s.Step.Effects).Where(e => e.Kind == "net"))
        {
            // The declaration is what a person consents to and what the broker then grants. An
            // address outside it is refused before the first packet rather than found in a log.
            declared.Should().Contain(
                d => d.Kind == effect.Kind
                    && effect.Target.StartsWith(d.Prefix, StringComparison.Ordinal),
                $"'{effect.Target}' has to be a host somebody was asked about");
        }
    }

    [Fact]
    public async Task ALibraryThatIsOnlyNativesContributesItsClassifierAndNothingElse()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();
        var targets = steps.Select(s => s.Step.Id.Value).ToList();

        // Its main artifact does not exist, so a step for it would fetch a 404 under a promise.
        targets.Should().Contain(PlatformNative).And.NotContain(PlatformJar);
    }

    [Fact]
    public async Task ANativeIsPlacedForThisPlatformUnderThePublishersOwnDigest()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();
        var native = steps.Single(s => s.Step.Id.Value == PlatformNative);
        var published = Fake.PlatformClassifiers[Fake.NativeClassifier];

        native.Expected[PlatformNative].Should().Be(Promise.Published("sha1", published.Sha1!));
        Address(steps, PlatformNative).Should().Be(published.Url);
    }

    [Fact]
    public async Task ACoordinateWithoutAUrlIsResolvedUnderTheLibraryHost()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();

        // Half of Mojang's libraries publish a url and half publish a coordinate; the plan has to
        // reach the same bytes either way, and only under a host that was declared.
        Address(steps, CoordJar).Should()
            .Be($"{Fake.LibraryHost}com/example/coord/2.0/coord-2.0.jar");
        steps.Single(s => s.Step.Id.Value == CoordJar)
            .Expected[CoordJar].Should().Be($"sha1:{Fake.CoordSha1}");
    }

    [Fact]
    public async Task AnAssetObjectIsAddressedAndPromisedByItsOwnName()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();

        // The one place in this plan where content addressing is Mojang's idea rather than the
        // platform's: target, address and promise are all the same forty characters.
        steps.Single(s => s.Step.Id.Value == FirstObject)
            .Expected[FirstObject].Should().Be($"sha1:{Fake.AssetOne}");
        Address(steps, FirstObject).Should().Be(
            $"https://resources.download.minecraft.net/{Fake.AssetOne[..2]}/{Fake.AssetOne}");
    }

    [Fact]
    public async Task TwoAssetNamesSharingOneObjectAreOneStep()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var steps = await eco.PlanAsync();

        // The fixture's index lists three names over two objects. A plan naming a target twice
        // would journal two intents for one outcome.
        steps.Should().HaveCount(Everything.Count + 1);
        steps.Select(s => s.Step.Id.Value).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task PlanningTheSameVersionTwiceNamesTheSameStepsWithTheSamePromises()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        var first = await eco.PlanAsync();
        var second = await eco.PlanAsync();

        // This is what makes an interrupted install resumable instead of restartable: the kernel
        // matches a journalled step id against a freshly planned one, and a plan that renamed its
        // steps between attempts would look like a different plan every time.
        second.Select(s => s.Step.Id.Value).Should().Equal(first.Select(s => s.Step.Id.Value));
        second.SelectMany(s => s.Expected).Should()
            .BeEquivalentTo(first.SelectMany(s => s.Expected));
    }

    [Fact]
    public async Task PlanningReadsNothingButTheAssetIndexItCannotPlanWithout()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        await eco.PlanAsync();

        // A plan is a claim about content, not a download of it. The index is the exception the
        // shape of the plan forces - it is the only list of the objects - and it is a declared
        // address that gets verified against the version manifest's digest before it is believed.
        eco.Transport.Requested.Should().Equal([Fake.AssetIndexUrl]);
    }

    [Fact]
    public async Task AVersionThatPublishesNoAssetsStillPlansItsCode()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake { PublishesAssets = false });

        var steps = await eco.PlanAsync();

        steps.Where(s => s.Step.Body.SchemaId == "eco.minecraft/fetch@1")
            .Select(s => s.Step.Id.Value).Should().BeEquivalentTo(Code);
        Natives(steps).Should().StartWith(Fake.Version + "/natives/");
        eco.Transport.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task AClientJarWithoutADigestIsRefusedRatherThanInstalledOnTrust()
    {
        await using var eco = await Ecosystem.StartAsync(
            new Fake { PublishesClientDigest = false });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => eco.PlanAsync());

        refusal.Message.Should().Contain(Fake.Version).And.Contain("client jar");
    }

    [Fact]
    public async Task AnArtifactWithoutAnExactSizeIsRefusedBeforeAnyFetchCanBePlanned()
    {
        await using var eco = await Ecosystem.StartAsync(
            new Fake { PublishesClientSize = false });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => eco.PlanAsync());

        refusal.Message.Should().Contain("client jar").And.Contain("byte size");
    }

    [Fact]
    public async Task AnArtifactWithoutADigestNamesItselfInTheRefusal()
    {
        await using var eco = await Ecosystem.StartAsync(
            new Fake { PublishesLibraryDigests = false });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => eco.PlanAsync());

        // Naming it is the point: an unpromised artifact is a fact about that publisher's manifest,
        // and a refusal that does not say which one leaves nobody able to act on it.
        refusal.Message.Should().Contain("com.example:plain:1.0").And.Contain("SHA-1");
    }

    [Theory]
    [InlineData("legacy", "assets/virtual/legacy")]
    [InlineData("pre-1.6", "resources")]
    public async Task ALegacyAssetLayoutIsMaterializedUnderItsPublishedNames(string id, string dest)
    {
        await using var eco = await Ecosystem.StartAsync(new Fake { AssetIndexId = id });

        var steps = await eco.PlanAsync();
        var byId = steps.ToDictionary(step => step.Step.Id.Value);

        // A pre-1.8 layout reads objects under their published names, not from the hash-based
        // objects/ tree, so each name is placed under the layout's own root — the same directory
        // the launch points --assetsDir at.
        var lang = $"{Fake.Version}/{dest}/minecraft/lang/en_us.json";
        byId.Should().ContainKey(lang);
        byId[lang].Expected[lang].Should().Be($"sha1:{Fake.AssetTwo}");
        Address(steps, lang).Should().Be(
            $"https://resources.download.minecraft.net/{Fake.AssetTwo[..2]}/{Fake.AssetTwo}");

        // Two names sharing one object are two named files, each promised by that object's digest.
        byId.Should().ContainKey($"{Fake.Version}/{dest}/minecraft/sounds/ambient.ogg");
        byId.Should().ContainKey($"{Fake.Version}/{dest}/minecraft/sounds/ambient.copy.ogg");

        // The hash-based objects/ tree is not fetched for a legacy layout — the game never reads it.
        steps.Select(step => step.Step.Id.Value)
            .Should().NotContain(value => value.Contains("/assets/objects/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAddressOutsideEveryDeclaredSourceIsRefusedWhileItIsStillAPlan()
    {
        await using var eco = await Ecosystem.StartAsync(
            new Fake { PlainUrlOverride = "https://cdn.example.invalid/plain-1.0.jar" });

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => eco.PlanAsync());

        // The broker would refuse this too, and that refusal is the enforcement. This one is the
        // legible half: a defect in the ecosystem, reported before a person consented to anything.
        refusal.Message.Should().Contain("cdn.example.invalid").And.Contain("declared");
    }

    [Fact]
    public async Task AVersionTheSourceDoesNotPublishIsNotPlanned()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());

        await Assert.ThrowsAsync<ComponentNotFoundException>(() => eco.PlanAsync("1.21.4"));
    }

    [Fact]
    public async Task AnAssetIndexThatDoesNotHashToItsPublishedDigestPromisesNothing()
    {
        var tamperedBytes = Fake.AssetIndexBody.ToArray();
        tamperedBytes[^2] = tamperedBytes[^2] == (byte)' ' ? (byte)'\n' : (byte)' ';
        var tampered = new CannedHttp().Serve(Fake.AssetIndexUrl, tamperedBytes);
        await using var eco = await Ecosystem.StartAsync(
            new FakeSource(new Fake().Component()), tampered);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => eco.PlanAsync());

        // An index nobody checked would yield confident promises about the wrong bytes, and the
        // platform would then hold the world to them.
        refusal.Message.Should().Contain("hashed to");
    }

    [Fact]
    public async Task AnAssetIndexThatCannotBeReadIsReportedWithWhatTheHostAnswered()
    {
        await using var eco = await Ecosystem.StartAsync(
            new FakeSource(new Fake().Component()), new CannedHttp());

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => eco.PlanAsync());

        refusal.Message.Should().Contain("404").And.Contain(Fake.AssetIndexUrl);
    }

    [Fact]
    public async Task AManagedJavaInstanceAppendsItsResolvedRuntimeGenerationSteps()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "managed", "Managed", Fake.Version,
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));
        var generation = ManagedJava(instance.StorageRoot);
        await eco.PrepareManagedJavaAsync(instance.Id, generation);

        var steps = await eco.PlanInstanceAsync(instance.Id);
        var ids = steps.Select(step => step.Step.Id.Value).ToArray();

        // Every step the durable generation names, offline: one governed fetch plus the neutral
        // tree projection, appended after the game artifacts and natives.
        ids.Should().Contain(generation.Artifacts[0].Target);
        ids.Should().Contain(generation.GenerationTarget);
        steps.Single(step => step.Step.Id.Value == generation.GenerationTarget)
            .Step.Body.SchemaId.Should().Be("re.artifact-tree/project@1");
        steps.Single(step => step.Step.Id.Value == generation.Artifacts[0].Target)
            .Step.Body.SchemaId.Should().Be("eco.minecraft/java-fetch@1");
        eco.Transport.Requested.Should().NotContain(generation.Artifacts[0].Url);
    }

    [Fact]
    public async Task AManagedJavaInstanceWithNoResolvedRuntimeIsRefused()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "managed", "Managed", Fake.Version,
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => eco.PlanInstanceAsync("managed"));

        refusal.Message.Should().Contain("managed Java").And.Contain("java select");
    }

    [Fact]
    public async Task AResolvedModAppendsOneGovernedFetchPerPinnedFile()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "modded", "Modded", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var pending = await eco.PrepareModAsync(instance.Id, Mod("sodium"));

        var steps = await eco.PlanInstanceAsync(instance.Id);
        // The durable recipe stays realm-relative; the plan roots it at the instance, so the id a
        // journal shows is the address the realm resolves.
        var target = Area(instance.Id, pending.Recipe.Items.Single().Target);

        // The durable pending generation becomes governed fetches, offline: one net read paired
        // with a write, appended after the game artifacts and natives, and never fetched at plan
        // time.
        var mod = steps.Single(step => step.Step.Id.Value == target);
        mod.Step.Body.SchemaId.Should().Be("eco.minecraft/mod-fetch@1");
        mod.Step.Effects.Single(effect => effect.Kind == "net").Target
            .Should().Be("https://cdn.modrinth.com/sodium.jar");
        eco.Transport.Requested.Should().NotContain("https://cdn.modrinth.com/sodium.jar");
    }

    [Fact]
    public async Task ANeoForgeModGenerationIsProjectedIntoTheModsDirectory()
    {
        // Forge and NeoForge scan <gameDir>/mods themselves, so the generation is projected there as
        // one immutable artifact-tree the apply replaces atomically — not delivered by an addMods
        // property the way a knot loader's is.
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.NeoForgeComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "neoforge", "NeoForge", Fake.Version, MinecraftLoader.NeoForge("21.1.1")));
        var pending = await eco.PrepareModAsync(
            instance.Id, Fake.ModArtifact("jei", loader: "neoforge"));

        var steps = await eco.PlanInstanceAsync(instance.Id);

        var mods = Area(instance.Id, "mods");
        var projection = steps.Single(step => step.Step.Id.Value == mods);
        projection.Step.Body.SchemaId.Should().Be("re.artifact-tree/project@1");
        projection.Step.Effects.Should().ContainSingle(effect => effect.Write)
            .Which.Target.Should().Be(mods);
        projection.Step.Effects.Where(effect => !effect.Write).Select(effect => effect.Target)
            .Should().Contain(Area(instance.Id, pending.Recipe.Items.Single().Target));
        projection.Expected.Single().Value.Should().StartWith("artifact-tree-projection-v1:");
    }

    [Fact]
    public async Task ALiteLoaderModGenerationIsProjectedIntoTheModsDirectory()
    {
        // LiteLoader is a LaunchWrapper-tier loader that also scans <gameDir>/mods and has no
        // addMods property, so its generation is delivered by the same mods/ projection the
        // ModLauncher loaders get — proving the delivery keys on "scans mods/", not on a tier.
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.LiteLoaderComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "liteloader", "LiteLoader", Fake.Version, MinecraftLoader.LiteLoader("1.12.2")));
        var pending = await eco.PrepareModAsync(
            instance.Id, Fake.ModArtifact("armormod", loader: "liteloader"));

        var steps = await eco.PlanInstanceAsync(instance.Id);

        var mods = Area(instance.Id, "mods");
        var projection = steps.Single(step => step.Step.Id.Value == mods);
        projection.Step.Body.SchemaId.Should().Be("re.artifact-tree/project@1");
        projection.Step.Effects.Where(effect => !effect.Write).Select(effect => effect.Target)
            .Should().Contain(Area(instance.Id, pending.Recipe.Items.Single().Target));
        projection.Expected.Single().Value.Should().StartWith("artifact-tree-projection-v1:");
    }

    [Fact]
    public async Task AnActiveModStillPlansAfterItsPendingGenerationIsConfirmed()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "modded", "Modded", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var pending = await eco.PrepareModAsync(instance.Id, Mod("sodium"));
        await eco.ConfirmModAsync(instance.Id, pending.Lock.Revision, pending.Recipe.Generation);

        var steps = await eco.PlanInstanceAsync(instance.Id);

        steps.Select(step => step.Step.Id.Value)
            .Should().Contain(Area(instance.Id, pending.Recipe.Items.Single().Target));
    }

    [Fact]
    public async Task AnImportedPackAppendsOneGovernedFetchPerDeclaredDownload()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "packed", "Packed", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var pending = await eco.PreparePackAsync(instance.Id, Pack("mods/sodium.jar"));

        var steps = await eco.PlanInstanceAsync(instance.Id);
        var target = Area(instance.Id, pending.Recipe.Downloads.Single().Target);

        // The durable pending generation becomes governed fetches, offline: one net read paired
        // with a write, appended after the game artifacts, and never fetched at plan time.
        var download = steps.Single(step => step.Step.Id.Value == target);
        download.Step.Body.SchemaId.Should().Be("eco.minecraft/pack-fetch@1");
        download.Step.Effects.Single(effect => effect.Kind == "net").Target
            .Should().Be("https://cdn.modrinth.com/mods/sodium.jar");
        eco.Transport.Requested.Should().NotContain("https://cdn.modrinth.com/mods/sodium.jar");
    }

    [Fact]
    public async Task AnActivePackStillPlansAfterItsPendingGenerationIsConfirmed()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "packed", "Packed", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var pending = await eco.PreparePackAsync(instance.Id, Pack("mods/sodium.jar"));
        await eco.ConfirmPackAsync(instance.Id, pending.State.Revision, pending.Recipe.Generation);

        var steps = await eco.PlanInstanceAsync(instance.Id);

        steps.Select(step => step.Step.Id.Value)
            .Should().Contain(Area(instance.Id, pending.Recipe.Downloads.Single().Target));
    }

    /// <summary>Where a named instance's realm area begins. Written out rather than derived from the
    /// ecosystem's own layout, so a change to that layout cannot silently move the expectation.</summary>
    private static string Area(string instance, string relative) =>
        $"eco.minecraft/instance/{instance}/{relative}";

    private static Re.Eco.Minecraft.Packs.InspectedPack Pack(string target) => new(
        "mrpack",
        "Packed",
        "1.0.0",
        "packed",
        [new Re.Eco.Minecraft.Packs.PackComponentRoot("net.fabricmc.fabric-loader", "0.15.11")],
        [
            new Re.Eco.Minecraft.Packs.PackDownload(
                target,
                [new Uri($"https://cdn.modrinth.com/{target}")],
                new Dictionary<string, string> { ["sha512"] = new('a', 128) },
                4096),
        ],
        [],
        []);

    private static Re.Eco.Minecraft.Mods.ModArtifact Mod(string projectId) =>
        Fake.ModArtifact(projectId);

    private static Re.Eco.Minecraft.Java.ManagedJavaGeneration ManagedJava(string root)
    {
        var generation = "abc123def456abc123def456";
        var generationTarget = $"{root}/runtime/{generation}";
        var target = $"{root}/runtime-sources/{generation}/0000-runtime.tar.gz";
        return new Re.Eco.Minecraft.Java.ManagedJavaGeneration(
            "adoptium",
            "temurin-17.0.10+7",
            17,
            generation,
            generationTarget,
            $"{generationTarget}/bin/java",
            0x1ED,
            Re.Eco.Minecraft.Java.ManagedJavaRecipeKind.TarGzip,
            1,
            [new SourceDeclaration("net", "https://java.example/", "managed Java runtime")],
            [
                new Re.Eco.Minecraft.Java.ManagedJavaArtifact(
                    "https://java.example/runtime.tar.gz",
                    "https://java.example/",
                    target,
                    "archives/runtime.tar.gz",
                    "sha256:" + new string('a', 64),
                    1234,
                    false,
                    null),
            ]);
    }

    /// <summary>Where one step says its bytes come from.</summary>
    private static string Address(IReadOnlyList<PlannedStep> steps, string target) =>
        steps.Single(s => s.Step.Id.Value == target)
            .Step.Effects.Single(e => e.Kind == "net").Target;

    /// <summary>Where an object named by <paramref name="digest"/> lands.</summary>
    private static string ObjectAt(string digest) =>
        $"{Fake.Version}/assets/objects/{digest[..2]}/{digest}";
}
