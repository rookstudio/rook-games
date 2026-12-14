using FluentAssertions;
using Re.Product;

namespace Re.Module.Terraria.Tests;

/// <summary>The game contribution is also the platform's content surface. These tests read the
/// existing tModLoader roots and catalog, preview the exact closure, and prove the consented apply
/// goes through the same mods service that writes enabled.json.</summary>
public sealed class TerrariaContentTests
{
    [Fact]
    public async Task ListProfilesReadsLocalAndWorkshopModsWithoutNetwork()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteWorkshopMod(2562953970, "CalamityMod", "2.0.3");
        fixture.WriteLocalMod("CalamityModMusic");
        fixture.WriteEnabled("CalamityMod", "CalamityModMusic");

        var profile = (await fixture.Content.ListProfilesAsync())
            .Should().ContainSingle().Subject;

        profile.GameId.Should().Be(TerrariaGameStatus.EcosystemId);
        profile.InstanceId.Should().Be(ContentInstanceIds.Single);
        profile.DisplayName.Should().Be("tModLoader");
        var workshop = profile.Entries.Single(entry => entry.Id == "workshop:2562953970");
        workshop.Name.Should().Be("CalamityMod");
        workshop.Kind.Should().Be(ContentKinds.Mod);
        workshop.Enabled.Should().BeTrue();
        workshop.Source.Should().Be("workshop");
        var local = profile.Entries.Single(entry => entry.Id == "tmodloader:CalamityModMusic");
        local.Enabled.Should().BeTrue();
        local.Source.Should().Be("local");
        fixture.Http.Requests.Should().Be(0, "listing is a local read");
    }

    [Fact]
    public async Task ListProfilesHidesContentBeforeTModLoaderIsInstalled()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        (await fixture.Content.ListProfilesAsync()).Should().BeEmpty(
            "there is no tModLoader content surface to mutate yet");
    }

    [Fact]
    public async Task SearchUsesTheCatalogAndExposesWorkshopSelectors()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();

        var packages = await fixture.Content.SearchAsync(new ContentQuery(Query: "Calamity"));

        packages.Should().HaveCount(2);
        var root = packages.Single(package => package.Id == "workshop:2562953970");
        root.Name.Should().Be("Calamity Mod");
        root.Version.Should().Be("2.0.3");
        root.Source.Should().Be("workshop");
        root.Kind.Should().Be(ContentKinds.Mod);
        root.Dependencies.Should().ContainSingle()
            .Which.Id.Should().Be("tmodloader:CalamityModMusic");

        (await fixture.Content.SearchAsync(new ContentQuery(Query: string.Empty)))
            .Should().HaveCount(2, "an empty content query lists the catalog");
        fixture.Http.Paths.Should().Contain(path => path.EndsWith("/list"));
    }

    [Fact]
    public async Task ResolvePreviewsTheExactDependencyClosure()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var resolution = await fixture.Content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("workshop:2562953970")]));

        resolution.CanApply.Should().BeTrue();
        resolution.Conflicts.Should().BeEmpty();
        resolution.Packages.Select(package => package.Id).Should().BeEquivalentTo(
            "workshop:2562953970",
            "workshop:2562953971");
        resolution.Packages.Should().OnlyHaveUniqueItems(package => package.Id);
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse(
            "a resolution is a preview and writes nothing");
    }

    [Fact]
    public async Task PinnedWorkshopVersionsAreVerifiedAgainstTheCurrentCatalog()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var mismatch = await fixture.Content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("workshop:2562953970", "1.0.0")]));
        mismatch.CanApply.Should().BeFalse();
        mismatch.Conflicts.Should().ContainSingle(conflict =>
            conflict.Kind == ContentSortConflictKinds.Incompatible
            && conflict.PackageId == "workshop:2562953970");

        var current = await fixture.Content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("workshop:2562953970", "2.0.3")]));
        current.CanApply.Should().BeTrue();
        current.Conflicts.Should().BeEmpty();
    }

    [Fact]
    public async Task ConflictKindMapCoversEveryEmittedCodeWithKnownKinds()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        var source = fixture.Host.Games.Single()
            .Should().BeAssignableTo<IContentConflictKindSource>().Subject;

        var map = source.ConflictKindMap;
        map.Aliases.Keys.Should().BeEquivalentTo(
            TerrariaContentGame.ConflictIncompatible,
            TerrariaContentGame.ConflictVersion,
            TerrariaContentGame.ConflictUnverifiable);
        map.Aliases.Values.Should().OnlyContain(kind => ContentSortConflictKinds.IsKnown(kind));
        map.Map(TerrariaContentGame.ConflictIncompatible)
            .Should().Be(ContentSortConflictKinds.Incompatible);
        map.Map(TerrariaContentGame.ConflictVersion)
            .Should().Be(ContentSortConflictKinds.Incompatible);
        map.Map(TerrariaContentGame.ConflictUnverifiable)
            .Should().Be(ContentSortConflictKinds.Other);

        var unverifiable = await fixture.Content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("workshop:999999999", "1.0.0")]));

        unverifiable.CanApply.Should().BeFalse();
        unverifiable.Conflicts.Should().ContainSingle(conflict =>
            conflict.PackageId == "workshop:999999999"
            && conflict.Kind == ContentSortConflictKinds.Other);
    }

    [Fact]
    public async Task ApplyRefusesConsentAndDownloadBeforeAnyEffect()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);
        var selections = new[] { new ContentSelection("workshop:2562953970") };

        var consent = await FluentActions.Awaiting(() => fixture.ContentApply.ApplyAsync(
                new ContentApplyRequest(
                    ContentInstanceIds.Single, selections, AllowDownload: true),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();
        consent.Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);

        var download = await FluentActions.Awaiting(() => fixture.ContentApply.ApplyAsync(
                new ContentApplyRequest(
                    ContentInstanceIds.Single, selections, AllowDownload: false, Confirmed: true),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();
        download.Which.Code.Should().Be(ContentErrorCodes.DownloadNotAllowed);

        fixture.Http.Requests.Should().Be(0, "both refusals precede any catalog or Steam effect");
        File.Exists(fixture.Layout.EnabledFile).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyInstallsThroughTheExistingModsPathAndReportsStages()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteWorkshopMod(2562953970, "CalamityMod");
        fixture.WriteWorkshopMod(2562953971, "CalamityModMusic");
        var progress = new ContentProgress();

        var result = await fixture.ContentApply.ApplyAsync(
            new ContentApplyRequest(
                ContentInstanceIds.Single,
                [new ContentSelection("workshop:2562953970")],
                AllowDownload: true,
                Confirmed: true),
            progress);

        result.Applied.Should().BeTrue();
        result.Packages.Select(package => package.Id).Should().BeEquivalentTo(
            "workshop:2562953970",
            "workshop:2562953971");
        result.Next.Should().Be("rl terraria mods list");
        result.NextCommand.Should().NotBeNull();
        result.NextCommand!.Route.Should().Be("terraria mods list");
        result.NextCommand!.ToCommandLine().Should().Be(result.Next);

        var enabled = await File.ReadAllTextAsync(fixture.Layout.EnabledFile);
        enabled.Should().Contain("CalamityMod").And.Contain("CalamityModMusic");

        var stages = progress.Events.Select(evt => evt.Stage).ToArray();
        stages.Should().NotBeEmpty();
        stages[0].Should().Be(ContentApplyStages.Resolve);
        stages.Should().Contain(ContentApplyStages.Write);
        stages.Should().Contain(ContentApplyStages.Verify);
        stages[^1].Should().Be(ContentApplyStages.Complete);
    }

    [Fact]
    public async Task AnotherInstanceIdIsRefusedBeforeReadingTheCatalog()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync(withSteam: false);

        var refusal = await FluentActions.Awaiting(() => fixture.Content.ResolveAsync(
                new ContentPlanRequest(
                    "second-install",
                    [new ContentSelection("workshop:2562953970")])))
            .Should().ThrowAsync<ContentCapabilityException>();

        refusal.Which.Code.Should().Be(ContentErrorCodes.NoInstance);
        fixture.Http.Requests.Should().Be(0);
    }

    [Fact]
    public async Task ContentEditDeclaresEnableOnlyAndRefusesOrdering()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        var edit = fixture.Host.Games.Single()
            .Should().BeAssignableTo<IContentEdit>().Subject;

        edit.Edits.Should().Be(new ContentEditView(Enabled: true));

        var order = () => edit.ReorderAsync(new ContentOrderRequest(
            ContentInstanceIds.Single, ["tmodloader:CalamityModMusic"], Confirmed: true));
        (await FluentActions.Awaiting(order)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);

        var sort = () => edit.SortAsync(new ContentSortRequest(
            ContentInstanceIds.Single, Confirmed: true));
        (await FluentActions.Awaiting(sort)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);
    }

    [Fact]
    public async Task SetEnabledWritesEnabledJsonAndReturnsTheFreshProfile()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteLocalMod("CalamityModMusic");
        fixture.WriteEnabled();
        var edit = fixture.Host.Games.Single()
            .Should().BeAssignableTo<IContentEdit>().Subject;

        var unconfirmed = () => edit.SetEnabledAsync(new ContentToggleRequest(
            ContentInstanceIds.Single,
            ["tmodloader:CalamityModMusic"],
            true));
        (await FluentActions.Awaiting(unconfirmed)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        (await File.ReadAllTextAsync(fixture.Layout.EnabledFile)).Should().NotContain("CalamityModMusic");

        var updated = await edit.SetEnabledAsync(new ContentToggleRequest(
            ContentInstanceIds.Single,
            ["tmodloader:CalamityModMusic"],
            true,
            Confirmed: true));

        updated.Entries.Single(entry => entry.Id == "tmodloader:CalamityModMusic")
            .Enabled.Should().BeTrue();
        updated.Edit.Should().Be(new ContentEditView(Enabled: true));
        (await File.ReadAllTextAsync(fixture.Layout.EnabledFile))
            .Should().Contain("CalamityModMusic");
    }

    [Fact]
    public async Task SetEnabledRefusesAnEntryIdTheProfileDoesNotList()
    {
        await using var fixture = await TerrariaModuleFixture.StartAsync();
        fixture.WriteLocalMod("CalamityModMusic");
        fixture.WriteEnabled("CalamityModMusic");
        var edit = fixture.Host.Games.Single()
            .Should().BeAssignableTo<IContentEdit>().Subject;
        var before = await File.ReadAllBytesAsync(fixture.Layout.EnabledFile);

        var unknown = () => edit.SetEnabledAsync(new ContentToggleRequest(
            ContentInstanceIds.Single,
            ["tmodloader:NotInstalled"],
            false,
            Confirmed: true));
        (await FluentActions.Awaiting(unknown)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        (await File.ReadAllBytesAsync(fixture.Layout.EnabledFile)).Should().Equal(before);
    }

    private sealed class ContentProgress : IProgress<ContentApplyProgress>
    {
        public List<ContentApplyProgress> Events { get; } = [];

        public void Report(ContentApplyProgress value) => Events.Add(value);
    }
}
