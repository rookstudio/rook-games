using FluentAssertions;
using Re.Eco.Minecraft.Mods;

namespace Re.Eco.Minecraft.Tests.Mods;

public sealed class ModDesiredStatePlannerTests
{
    private const string Minecraft = "1.20.1";
    private const string Fabric = "fabric";

    [Fact]
    public async Task AddResolvesRequiredDependenciesIntoADeterministicCompleteGeneration()
    {
        var provider = new FakeProvider(
            Artifact("root", dependencies: [new("modrinth", "library", ModRelation.Required)]),
            Artifact("library"));
        var planner = new ModDesiredStatePlanner([provider]);

        var first = await planner.AddAsync(new(), "modrinth", "root", Minecraft, Fabric);
        var second = await planner.AddAsync(new(), "modrinth", "root", Minecraft, Fabric);

        first.State.Revision.Should().Be(1);
        first.State.Active.Should().BeNull();
        first.Lock.Mods.Select(pin => pin.Artifact.ProjectId).Should().Equal("library", "root");
        first.Recipe.Items.Select(item => item.Target).Should()
            .Equal(
                $"mod-generations/{first.Recipe.Generation}/mods/library.jar",
                $"mod-generations/{first.Recipe.Generation}/mods/root.jar");
        first.Recipe.Items.Should().OnlyContain(item => item.ExactSize == 12);
        second.Recipe.Generation.Should().Be(first.Recipe.Generation);
    }

    [Fact]
    public async Task AddHonoursAPinnedVersionAndStoresTheProviderFileId()
    {
        var provider = new FakeProvider(
            Artifact("root", version: "1.0", fileId: "root-old", rank: 1),
            Artifact("root", version: "2.0", fileId: "root-new", rank: 2));
        var planner = new ModDesiredStatePlanner([provider]);

        var pending = await planner.AddAsync(
            new(), "modrinth", "root", Minecraft, Fabric, pinnedVersion: "1.0");

        pending.Lock.Mods.Single(pin => pin.Artifact.ProjectId == "root")
            .Artifact.FileId.Should().Be("root-old");
        pending.State.Requested.Single().PinnedFileId.Should().Be("root-old");
    }

    [Fact]
    public async Task APinnedRootSurvivesEnableDisableAndOnlyAnExplicitUpdateMovesIt()
    {
        var provider = new FakeProvider(
            Artifact("root", version: "1.0", fileId: "root-old", rank: 1),
            Artifact("root", version: "2.0", fileId: "root-new", rank: 2));
        var planner = new ModDesiredStatePlanner([provider]);
        var added = (await planner.AddAsync(
            new(), "modrinth", "root", Minecraft, Fabric, pinnedVersion: "root-old")).State;

        var disabled = (await planner.DisableAsync(
            added, "modrinth", "root", Minecraft, Fabric)).State;
        disabled.Requested.Single().PinnedFileId.Should().Be("root-old");

        var enabled = await planner.EnableAsync(
            disabled, "modrinth", "root", Minecraft, Fabric);
        enabled.Lock.Mods.Single().Artifact.FileId.Should().Be("root-old");

        var updated = await planner.UpdateAsync(
            enabled.State, "modrinth", "root", Minecraft, Fabric);
        updated.Lock.Mods.Single().Artifact.FileId.Should().Be("root-new");
        updated.State.Requested.Single().PinnedFileId.Should().BeNull();
    }

    [Fact]
    public async Task AnUnknownPinIsRefusedInsteadOfFallingBackToTheNewestVersion()
    {
        var planner = new ModDesiredStatePlanner(
            [new FakeProvider(Artifact("root", version: "2.0", fileId: "root-new"))]);

        var add = async () => await planner.AddAsync(
            new(), "modrinth", "root", Minecraft, Fabric, pinnedVersion: "missing");

        await add.Should().ThrowAsync<ModResolutionException>()
            .WithMessage("*matches pinned version*missing*");
    }

    [Fact]
    public async Task UpdatingOnePinPreservesEveryUnrelatedPin()
    {
        var oldRoot = Artifact("root", version: "1", fileId: "root-1", rank: 1);
        var unrelated = Artifact("other", version: "4", fileId: "other-4", rank: 4);
        var provider = new FakeProvider(
            Artifact("root", version: "2", fileId: "root-2", rank: 2), unrelated);
        var planner = new ModDesiredStatePlanner([provider]);
        var activeRecipe = ModGeneration.Build([new ModPin(oldRoot)]);
        var active = new ResolvedModLock(7, [new(oldRoot)], activeRecipe);
        var state = new MinecraftModDesiredState
        {
            Revision = 7,
            Active = active,
            Requested =
            [
                new("modrinth", "root"),
                new("modrinth", "other", Enabled: false),
            ],
        };

        var pending = await planner.UpdateAsync(
            state, "modrinth", "root", Minecraft, Fabric);

        pending.State.Revision.Should().Be(8);
        pending.State.Active.Should().Be(active);
        pending.Lock.Mods.Single(pin => pin.Artifact.ProjectId == "root")
            .Artifact.FileId.Should().Be("root-2");
        pending.State.Requested.Single(root => root.ProjectId == "other")
            .Enabled.Should().BeFalse();
        pending.Recipe.Items.Should().ContainSingle().Which.ProjectId.Should().Be("root");
    }

    [Fact]
    public async Task UpdateAllBringsEveryRequestedRootToItsLatestInOneRevision()
    {
        var oldFirst = Artifact("first", version: "1", fileId: "first-1", rank: 1);
        var oldSecond = Artifact("second", version: "1", fileId: "second-1", rank: 1);
        var provider = new FakeProvider(
            Artifact("first", version: "2", fileId: "first-2", rank: 2),
            Artifact("second", version: "3", fileId: "second-3", rank: 3));
        var planner = new ModDesiredStatePlanner([provider]);
        var activeRecipe = ModGeneration.Build([new ModPin(oldFirst), new ModPin(oldSecond)]);
        var active = new ResolvedModLock(4, [new(oldFirst), new(oldSecond)], activeRecipe);
        var state = new MinecraftModDesiredState
        {
            Revision = 4,
            Active = active,
            Requested = [new("modrinth", "first"), new("modrinth", "second")],
        };

        var pending = await planner.UpdateAllAsync(state, Minecraft, Fabric);

        pending.State.Revision.Should().Be(5);
        pending.Lock.Mods.Select(pin => pin.Artifact.FileId).Should().Equal("first-2", "second-3");
    }

    [Fact]
    public async Task UpdateAllWithNothingRequestedIsRefused()
    {
        var planner = new ModDesiredStatePlanner([new FakeProvider(Artifact("root"))]);

        var update = async () => await planner.UpdateAllAsync(new(), Minecraft, Fabric);

        await update.Should().ThrowAsync<ModResolutionException>().WithMessage("*nothing to update*");
    }

    [Fact]
    public async Task DisableAndRemoveRefuseToBreakRequiredDependencies()
    {
        var root = Artifact("root", dependencies: [new("modrinth", "library", ModRelation.Required)]);
        var library = Artifact("library");
        var planner = new ModDesiredStatePlanner([new FakeProvider(root, library)]);
        var state = (await planner.AddAsync(new(), "modrinth", "root", Minecraft, Fabric)).State;

        var disable = async () => await planner.DisableAsync(
            state, "modrinth", "library", Minecraft, Fabric);
        var remove = async () => await planner.RemoveAsync(
            state, "modrinth", "library", Minecraft, Fabric);

        await disable.Should().ThrowAsync<ModResolutionException>();
        await remove.Should().ThrowAsync<ModResolutionException>();
    }

    [Fact]
    public async Task DisablingARequestedRootRequiredByAnotherRootIsRefusedButBulkDisableTogetherSucceeds()
    {
        var root = Artifact("root", dependencies: [new("modrinth", "library", ModRelation.Required)]);
        var library = Artifact("library");
        var planner = new ModDesiredStatePlanner([new FakeProvider(root, library)]);
        var addedLibrary = (await planner.AddAsync(
            new(), "modrinth", "library", Minecraft, Fabric)).State;
        var state = (await planner.AddAsync(
            addedLibrary, "modrinth", "root", Minecraft, Fabric)).State;

        var disable = async () => await planner.DisableAsync(
            state, "modrinth", "library", Minecraft, Fabric);
        await disable.Should().ThrowAsync<ModResolutionException>()
            .WithMessage("*cannot be disabled*require*");

        var together = await planner.SetEnabledAsync(
            state,
            [("modrinth", "library"), ("modrinth", "root")],
            enabled: false,
            minecraftVersion: Minecraft,
            loader: Fabric);

        together.State.Requested.Should().OnlyContain(request => !request.Enabled);
        together.Lock.Mods.Should().BeEmpty();
    }

    [Fact]
    public async Task ConflictingEnabledModsAreRefused()
    {
        var first = Artifact("first", dependencies: [new("modrinth", "second", ModRelation.Conflicts)]);
        var second = Artifact("second");
        var planner = new ModDesiredStatePlanner([new FakeProvider(first, second)]);
        var state = (await planner.AddAsync(new(), "modrinth", "first", Minecraft, Fabric)).State;

        var add = async () => await planner.AddAsync(
            state, "modrinth", "second", Minecraft, Fabric);

        await add.Should().ThrowAsync<ModResolutionException>().WithMessage("*conflicts*");
    }

    [Fact]
    public async Task RequiredDependencyCyclesAreRefusedByPath()
    {
        var first = Artifact("first", dependencies: [new("modrinth", "second", ModRelation.Required)]);
        var second = Artifact("second", dependencies: [new("modrinth", "first", ModRelation.Required)]);
        var planner = new ModDesiredStatePlanner([new FakeProvider(first, second)]);

        var add = async () => await planner.AddAsync(
            new(), "modrinth", "first", Minecraft, Fabric);

        await add.Should().ThrowAsync<ModResolutionException>()
            .WithMessage("*dependency cycle*first*second*first*");
    }

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(12, false, true)]
    [InlineData(12, true, false)]
    public async Task IncompletePublisherAuthorityIsRefusedBeforeARevisionIsBuilt(
        long size,
        bool hash,
        bool officialUrl)
    {
        var artifact = Artifact(
            "root",
            exactSize: size,
            hashes: hash ? null : new Dictionary<string, string>(),
            downloadUrl: officialUrl ? null : new Uri("http://downloads.invalid/root.jar"));
        var planner = new ModDesiredStatePlanner([new FakeProvider(artifact)]);

        var add = async () => await planner.AddAsync(
            new(), "modrinth", "root", Minecraft, Fabric);

        await add.Should().ThrowAsync<ModResolutionException>();
    }

    [Fact]
    public async Task CaseInsensitiveFileCollisionsAreRefused()
    {
        var first = Artifact("first", fileName: "Same.jar");
        var second = Artifact("second", fileName: "same.jar");
        var planner = new ModDesiredStatePlanner([new FakeProvider(first, second)]);
        var state = (await planner.AddAsync(new(), "modrinth", "first", Minecraft, Fabric)).State;

        var add = async () => await planner.AddAsync(
            state, "modrinth", "second", Minecraft, Fabric);

        await add.Should().ThrowAsync<ModResolutionException>().WithMessage("*collision*");
    }

    [Fact]
    public async Task AModReachedBySlugAndByDependencyIdResolvesToOneFile()
    {
        // A root added by slug and the same mod pulled in as another root's required dependency by
        // its canonical project id are two project keys for one file; the generation must collapse
        // them rather than refuse a self-inflicted file-name collision.
        var bySlug = Artifact("sodium", fileId: "shared", fileName: "sodium.jar");
        var byId = Artifact("AANobbMI", fileId: "shared", fileName: "sodium.jar");
        var extra = Artifact("extra", fileName: "extra.jar",
            dependencies: [new ModDependency("modrinth", "AANobbMI", ModRelation.Required)]);
        var planner = new ModDesiredStatePlanner([new FakeProvider(bySlug, byId, extra)]);
        var state = (await planner.AddAsync(new(), "modrinth", "sodium", Minecraft, Fabric)).State;

        var pending = await planner.AddAsync(state, "modrinth", "extra", Minecraft, Fabric);

        pending.Recipe.Items.Select(item => item.Target)
            .Should().BeEquivalentTo(
                [
                    $"mod-generations/{pending.Recipe.Generation}/mods/extra.jar",
                    $"mod-generations/{pending.Recipe.Generation}/mods/sodium.jar",
                ]);
    }

    [Fact]
    public async Task SearchUsesOnlyTheProviderNeutralMetadataSeam()
    {
        var provider = new FakeProvider(Artifact("root"));
        var planner = new ModDesiredStatePlanner([provider]);

        var results = await planner.SearchAsync(
            "modrinth", "performance", Minecraft, Fabric);

        results.Should().ContainSingle().Which.ProjectId.Should().Be("search-result");
        provider.Searches.Should().ContainSingle().Which.Should()
            .Be(("performance", Minecraft, Fabric));
    }

    private static ModArtifact Artifact(
        string projectId,
        string version = "1",
        string? fileId = null,
        string? fileName = null,
        long exactSize = 12,
        IReadOnlyDictionary<string, string>? hashes = null,
        Uri? downloadUrl = null,
        IReadOnlyList<ModDependency>? dependencies = null,
        long rank = 1) => new(
            "modrinth",
            projectId,
            fileId ?? projectId + "-file",
            version,
            downloadUrl ?? new Uri($"https://cdn.modrinth.com/{projectId}.jar"),
            new Uri($"https://modrinth.com/mod/{projectId}/version/{version}"),
            hashes ?? new Dictionary<string, string> { ["sha512"] = new('a', 128) },
            exactSize,
            fileName ?? projectId + ".jar",
            new([Minecraft], [Fabric]),
            dependencies ?? [],
            rank);

    private sealed class FakeProvider(params ModArtifact[] artifacts) : IModMetadataProvider
    {
        private readonly IReadOnlyList<ModArtifact> _artifacts = artifacts;

        public string Provider => "modrinth";
        public List<(string Query, string Minecraft, string Loader)> Searches { get; } = [];

        public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
            string query,
            string minecraftVersion,
            string loader,
            CancellationToken ct = default)
        {
            Searches.Add((query, minecraftVersion, loader));
            return Task.FromResult<IReadOnlyList<ModSearchHit>>(
                [new("modrinth", "search-result", "Search result")]);
        }

        public Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
            string projectId,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ModArtifact>>(
                _artifacts.Where(artifact => artifact.ProjectId == projectId).ToList());
    }
}
