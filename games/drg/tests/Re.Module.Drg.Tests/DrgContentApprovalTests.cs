using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using FluentAssertions;
using Re.Application.Launching;
using Re.Eco.Drg;
using Re.Module.Drg;
using Re.Product;

namespace Re.Module.Drg.Tests;

/// <summary>Approval projection, profile consequences and safe DRG content editing over the real
/// module host, direct content objects and the shared product contracts.</summary>
public sealed class DrgContentApprovalTests
{
    private const string CatalogPrefix = "https://mod.io/v1/games/@drg/mods?_limit=";
    private const string MainUri = "https://mod.io/v1/games/@drg/mods/@mod-hub";
    private const string FileUri = "https://mod.io/v1/games/@drg/mods/1792770/files/4904179";
    private const string DownloadUri = "https://cdn.test/modhub.zip";

    [Fact]
    public async Task SearchAndResolveProjectNormalizedApprovalBadgesAndFacts()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(fixture);
        MapCatalog(fixture, () => ["Approved", "Gameplay", "1.40"]);
        var content = Content(fixture);

        var packages = await content.SearchAsync(
            new ContentQuery("default", "hub", Kind: ContentKinds.Mod) { Source = "modio" });

        var package = packages.Should().ContainSingle().Subject;
        package.Id.Should().Be("modio:mod-hub");
        package.Badge.Should().NotBeNull();
        package.Badge!.Label.Should().Be(DrgContentGame.BadgeApprovedLabel);
        package.Badge.Tone.Should().Be(ContentBadgeTone.Neutral);
        package.Facts["approval"].Should().Be("approved");
        fixture.Http.Requests.Should().ContainSingle(request =>
            request.RequestUri!.ToString().StartsWith(CatalogPrefix, StringComparison.Ordinal));

        var plan = await content.ResolveAsync(new ContentPlanRequest(
            "default",
            [new ContentSelection("modio:mod-hub")]));
        plan.CanApply.Should().BeTrue();
        var resolved = plan.Packages.Should().ContainSingle().Subject;
        resolved.Badge!.Label.Should().Be(DrgContentGame.BadgeApprovedLabel);
        resolved.Facts["approval"].Should().Be("approved");
    }

    [Fact]
    public async Task SearchRejectsOtherKindsWithoutNetworkAndUnknownSourceIsTyped()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(fixture);
        var content = Content(fixture);

        var packages = await content.SearchAsync(new ContentQuery(
            "default", "hub", Kind: ContentKinds.ResourcePack));
        packages.Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty();

        var sourceRefusal = () => content.SearchAsync(new ContentQuery("default", "hub") { Source = "curseforge" });
        var refusal = await sourceRefusal.Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
    }

    [Fact]
    public async Task InstalledProfilesProjectBadgesWarningsOrderAndCategoriesWithoutNetwork()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(
            fixture,
            Mod("Verified Mod", true, '1', 1, 11, "verified-mod", "verified"),
            Mod("Sandbox Mod", true, '2', 2, 12, "sandbox-mod", "sandbox"),
            Mod("Approved Mod", false, '3', 3, 13, "approved-mod", "approved"),
            Mod("Local Mod", true, '4'));
        var content = Content(fixture);

        var profiles = await content.ListProfilesAsync();

        fixture.Http.Requests.Should().BeEmpty("profile listing never fetches catalogue metadata");
        var profile = profiles.Should().ContainSingle().Subject;
        profile.InstanceId.Should().Be("default");
        profile.IsActive.Should().BeTrue();
        profile.RequiresDeployment.Should().BeTrue(
            "an active profile with enabled mods and no installed pak needs deployment");
        profile.Edit.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: false));
        profile.OrderDescription.Should().Be(DrgContentGame.OrderingDescription);
        var category = profile.Categories.Should().ContainSingle().Subject;
        category.Kind.Should().Be(ContentKinds.Mod);
        category.Title.Should().Be("Mods");
        category.Catalogs.Should().ContainSingle(catalog => catalog.Id == "modio");

        profile.Entries.Select(entry => (entry.Id, entry.Enabled, entry.Order))
            .Should().Equal(
                ("modio:verified-mod", true, (int?)0),
                ("modio:sandbox-mod", true, (int?)1),
                ("modio:approved-mod", false, (int?)null),
                ("local:" + new string('4', 64), true, (int?)2));
        profile.Entries.Single(entry => entry.Id == "modio:verified-mod").Badge!.Label
            .Should().Be(DrgContentGame.BadgeVerifiedLabel);
        profile.Entries.Single(entry => entry.Id == "modio:verified-mod").Badge!.Tone
            .Should().Be(ContentBadgeTone.Positive);
        profile.Entries.Single(entry => entry.Id == "modio:sandbox-mod").Badge!.Label
            .Should().Be(DrgContentGame.BadgeSandboxLabel);
        profile.Entries.Single(entry => entry.Id == "modio:sandbox-mod").Badge!.Tone
            .Should().Be(ContentBadgeTone.Caution);
        profile.Entries.Single(entry => entry.Id == "modio:approved-mod").Badge!.Label
            .Should().Be(DrgContentGame.BadgeApprovedLabel);
        var local = profile.Entries.Single(entry => entry.Id.StartsWith("local:", StringComparison.Ordinal));
        local.Badge!.Label.Should().Be(DrgContentGame.BadgeUnknownLabel);
        local.Badge!.Tone.Should().Be(ContentBadgeTone.Caution);
        local.Facts["approval"].Should().Be("unknown");
        local.Badge!.Description.Should().Contain("does not bypass");

        profile.Warnings.Should().Contain(warning =>
            warning.Contains("Sandbox Mod", StringComparison.Ordinal)
            && warning.Contains("Sandbox save", StringComparison.Ordinal));
        profile.Warnings.Should().Contain(warning =>
            warning.Contains("Local Mod", StringComparison.Ordinal)
            && warning.Contains("without a confirmed mod.io approval category", StringComparison.Ordinal));
        profile.Warnings.Should().NotContain(warning =>
            warning.Contains("Approved Mod", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ContentEditValidatesConsentAndProtectsActiveAndInactiveDeployment()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(
            fixture,
            Mod("Verified Mod", true, '1', 1, 11, "verified-mod", "verified"),
            Mod("Sandbox Mod", true, '2', 2, 12, "sandbox-mod", "sandbox"));
        var profiles = Profiles(fixture);
        profiles.Create("alt");
        profiles.Save(profiles.Read("alt") with
        {
            Mods = [Mod("Alt Local", true, '3')],
        });
        var content = Content(fixture);
        var edit = content.Should().BeAssignableTo<IContentEdit>().Subject;
        edit.Edits.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: false));

        var activeBytes = await File.ReadAllBytesAsync(fixture.ProfileFile("default"));
        var inactiveBytes = await File.ReadAllBytesAsync(fixture.ProfileFile("alt"));

        var noConsent = () => edit.SetEnabledAsync(new ContentToggleRequest(
            "default", ["modio:sandbox-mod"], false));
        (await noConsent.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);

        var unknownProfile = () => edit.SetEnabledAsync(new ContentToggleRequest(
            "missing", ["modio:sandbox-mod"], false, Confirmed: true));
        (await unknownProfile.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.NoInstance);

        var unknownId = () => edit.SetEnabledAsync(new ContentToggleRequest(
            "default", ["modio:missing"], false, Confirmed: true));
        (await unknownId.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        var empty = () => edit.SetEnabledAsync(new ContentToggleRequest(
            "default", [], false, Confirmed: true));
        (await empty.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        (await File.ReadAllBytesAsync(fixture.ProfileFile("default"))).Should().Equal(activeBytes);
        (await File.ReadAllBytesAsync(fixture.ProfileFile("alt"))).Should().Equal(inactiveBytes);
        fixture.ModsPak.Should().NotBeNull();
        File.Exists(fixture.ModsPak!).Should().BeFalse();

        var disabled = await edit.SetEnabledAsync(new ContentToggleRequest(
            "default", ["modio:sandbox-mod"], false, Confirmed: true));
        disabled.IsActive.Should().BeTrue();
        disabled.RequiresDeployment.Should().BeTrue();
        disabled.Entries.Single(entry => entry.Id == "modio:sandbox-mod").Enabled.Should().BeFalse();
        disabled.Entries.Single(entry => entry.Id == "modio:sandbox-mod").Order.Should().BeNull();
        disabled.Warnings.Should().Contain(warning =>
            warning.Contains("was not rebuilt", StringComparison.Ordinal));
        disabled.Warnings.Should().NotContain(warning =>
            warning.Contains("Sandbox save", StringComparison.Ordinal));
        profiles.Read("default").Mods.Single(mod => mod.Name == "Sandbox Mod").Enabled.Should().BeFalse();
        File.Exists(fixture.ModsPak!).Should().BeFalse();
        File.ReadAllText(Path.Combine(fixture.LayoutRoot, "active-profile")).Trim()
            .Should().Be("default");

        var inactive = await edit.SetEnabledAsync(new ContentToggleRequest(
            "alt", ["local:" + new string('3', 64)], false, Confirmed: true));
        inactive.IsActive.Should().BeFalse();
        inactive.RequiresDeployment.Should().BeFalse(
            "only the active profile can require deployment");
        inactive.Entries.Should().ContainSingle(entry => !entry.Enabled);
        inactive.Warnings.Should().Contain(warning =>
            warning.Contains("not active", StringComparison.Ordinal));
        profiles.Read("alt").Mods.Should().ContainSingle(mod => !mod.Enabled);
        profiles.Read("default").Mods.Single(mod => mod.Name == "Verified Mod").Enabled.Should().BeTrue();
        (await File.ReadAllBytesAsync(fixture.ProfileFile("default")))
            .Should().NotEqual(activeBytes);
        File.Exists(fixture.ModsPak!).Should().BeFalse();
        (await File.ReadAllBytesAsync(fixture.ProfileFile("alt"))).Should().NotEqual(inactiveBytes);
    }

    [Fact]
    public async Task ContentEditReorderWritesExactEnabledOrderAndKeepsInactiveSlots()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(
            fixture,
            Mod("A", true, '1', 1, 11, "a", "verified"),
            Mod("B", false, '2', 2, 12, "b", "verified"),
            Mod("C", true, '3', 3, 13, "c", "verified"),
            Mod("D", true, '4', 4, 14, "d", "verified"));
        var edit = Content(fixture).Should().BeAssignableTo<IContentEdit>().Subject;
        var profiles = Profiles(fixture);

        var noConsent = () => edit.ReorderAsync(new ContentOrderRequest(
            "default", ["modio:d", "modio:a", "modio:c"]));
        (await noConsent.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);

        var unknown = () => edit.ReorderAsync(new ContentOrderRequest(
            "default", ["modio:d", "modio:a", "modio:missing"], Confirmed: true));
        (await unknown.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        var disabled = () => edit.ReorderAsync(new ContentOrderRequest(
            "default", ["modio:d", "modio:b", "modio:a"], Confirmed: true));
        (await disabled.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        var subset = () => edit.ReorderAsync(new ContentOrderRequest(
            "default", ["modio:d", "modio:a"], Confirmed: true));
        (await subset.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        var duplicate = () => edit.ReorderAsync(new ContentOrderRequest(
            "default", ["modio:d", "modio:d", "modio:a"], Confirmed: true));
        (await duplicate.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        profiles.Read("default").Mods.Select(mod => mod.Name)
            .Should().Equal("A", "B", "C", "D");

        var reordered = await edit.ReorderAsync(new ContentOrderRequest(
            "default", ["modio:d", "modio:a", "modio:c"], Confirmed: true));
        reordered.IsActive.Should().BeTrue();
        reordered.RequiresDeployment.Should().BeTrue();
        reordered.Warnings.Should().Contain(warning =>
            warning.Contains("was not rebuilt", StringComparison.Ordinal));
        reordered.Entries.Select(entry => (entry.Id, entry.Order)).Should().Equal(
            ("modio:d", (int?)0),
            ("modio:b", (int?)null),
            ("modio:a", (int?)1),
            ("modio:c", (int?)2));
        reordered.Entries.Single(entry => entry.Id == "modio:a").Order.Should().Be(1);
        reordered.Entries.Single(entry => entry.Id == "modio:b").Order.Should().BeNull();
        profiles.Read("default").Mods.Select(mod => mod.Name)
            .Should().Equal("D", "B", "A", "C");
        reordered.Entries.Single(entry => entry.Id == "modio:b").Enabled.Should().BeFalse();
        File.Exists(fixture.ModsPak!).Should().BeFalse();

        var sort = () => edit.SortAsync(new ContentSortRequest("default", Confirmed: true));
        (await sort.Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);
    }

    [Fact]
    public async Task EnableTogglesInstalledDependenciesAndDisableReportsTheMissingEdge()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(
            fixture,
            Mod("Parent", false, '5', 100, 200, "parent", "verified", dependencies: [101]),
            Mod("Dependency", false, '6', 101, 201, "dep", "verified"));
        var edit = Content(fixture).Should().BeAssignableTo<IContentEdit>().Subject;

        var enabled = await edit.SetEnabledAsync(new ContentToggleRequest(
            "default", ["modio:parent"], true, Confirmed: true));

        enabled.Entries.Should().OnlyContain(entry => entry.Enabled);
        enabled.Entries.Single(entry => entry.Id == "modio:parent").Dependencies
            .Should().Equal("modio:dep");
        enabled.Entries.Single(entry => entry.Id == "modio:parent").Order.Should().Be(0);
        enabled.Entries.Single(entry => entry.Id == "modio:dep").Order.Should().Be(1);
        enabled.RequiresDeployment.Should().BeTrue();

        var disabled = await edit.SetEnabledAsync(new ContentToggleRequest(
            "default", ["modio:dep"], false, Confirmed: true));

        disabled.Entries.Single(entry => entry.Id == "modio:parent").Enabled.Should().BeTrue();
        disabled.Entries.Single(entry => entry.Id == "modio:dep").Enabled.Should().BeFalse();
        disabled.Entries.Single(entry => entry.Id == "modio:dep").Order.Should().BeNull();
        disabled.Conflicts.Should().Contain(conflict =>
            conflict.PackageId == "modio:parent"
            && conflict.Kind == ContentSortConflictKinds.Missing
            && conflict.Message.Contains("disabled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LegacyModIoEntryBadgeComesFromExplicitUpdateCheckCacheWithoutProfileRewrite()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(fixture,
            Mod("Mod Hub", true, '1', 1792770, 4904179, "mod-hub", approval: null));
        MapCatalog(fixture, () => ["Approved", "Gameplay"]);
        var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
        var profiles = new DrgProfiles(layout);
        using var http = new HttpClient(fixture.Http);
        var mods = new DrgMods(
            layout,
            profiles,
            new DrgIntegrator(layout, codec: TestPakCodec.Instance),
            http,
            () => false);
        var content = new DrgContentGame(profiles, mods, _ => Task.CompletedTask);

        var before = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        before.Entries.Should().ContainSingle(entry =>
            entry.Id == "modio:mod-hub"
            && entry.Badge!.Label == DrgContentGame.BadgeUnknownLabel);
        before.Warnings.Should().Contain(warning =>
            warning.Contains("without a confirmed mod.io approval category", StringComparison.Ordinal));
        fixture.Http.Requests.Should().BeEmpty();
        profiles.Read("default").Mods.Should().ContainSingle(mod => mod.ModIoApproval == null);
        var bytesBefore = await File.ReadAllBytesAsync(fixture.ProfileFile("default"));

        await new DrgContentUpdateGame(mods, profiles)
            .CheckAsync("default", CancellationToken.None);

        fixture.Http.Requests.Should().NotBeEmpty();
        (await File.ReadAllBytesAsync(fixture.ProfileFile("default"))).Should().Equal(bytesBefore,
            "an explicit check must not rewrite the profile document");
        profiles.Read("default").Mods.Should().ContainSingle(mod => mod.ModIoApproval == null);
        var cache = DrgModIoApprovalCache.Load(layout);
        cache.TryFind(1792770, out var cached).Should().BeTrue();
        cached.Should().Be(DrgModApproval.Approved);

        var requests = fixture.Http.Requests.Count;
        var after = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        fixture.Http.Requests.Should().HaveCount(requests, "listing reads the cache, never the network");
        var entry = after.Entries.Should().ContainSingle().Subject;
        entry.Badge!.Label.Should().Be(DrgContentGame.BadgeApprovedLabel);
        entry.Facts["approval"].Should().Be("approved");
        after.Warnings.Should().NotContain(warning =>
            warning.Contains("without a confirmed mod.io approval category", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyPersistsApprovalAndUpdateRefreshesThePublishedCategory()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
        var profiles = new DrgProfiles(layout);
        profiles.Create("default");
        profiles.Use("default");
        var pak = fixture.CreatePak("ModHub.pak");
        var zip = ZipOfPak(pak);
        var tags = new[] { "Verified", "QoL" };
        MapCatalog(fixture, () => tags, zip);
        using var http = new HttpClient(fixture.Http);
        var mods = new DrgMods(
            layout,
            profiles,
            new DrgIntegrator(layout, codec: TestPakCodec.Instance),
            http,
            () => false);
        var content = new DrgContentGame(profiles, mods, _ => Task.CompletedTask);

        var applied = await content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        applied.Applied.Should().BeTrue();
        applied.Packages.Should().ContainSingle(package =>
            package.Badge!.Label == DrgContentGame.BadgeVerifiedLabel);
        profiles.Read("default").Mods.Should().ContainSingle(mod =>
            mod.ModIoModId == 1792770 && mod.ModIoApproval == "verified");
        var list = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        list.Entries.Should().ContainSingle(entry =>
            entry.Badge!.Label == DrgContentGame.BadgeVerifiedLabel);

        var downloads = fixture.Http.Requests.Count(request =>
            request.RequestUri!.ToString() == DownloadUri);
        downloads.Should().Be(1);
        tags = ["Sandbox", "Gameplay"];

        var refreshed = await mods.RefreshAsync("default", ["Mod Hub"], true, CancellationToken.None);

        refreshed.Unchanged.Should().Contain("Mod Hub");
        fixture.Http.Requests.Count(request =>
            request.RequestUri!.ToString() == DownloadUri).Should().Be(downloads);
        profiles.Read("default").Mods.Should().ContainSingle(mod =>
            mod.ModIoModId == 1792770 && mod.ModIoApproval == "sandbox");
        var updated = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        updated.Entries.Should().ContainSingle(entry =>
            entry.Badge!.Label == DrgContentGame.BadgeSandboxLabel);
        updated.Warnings.Should().Contain(warning =>
            warning.Contains("Sandbox save", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RequiresDeploymentTracksOnlyTheActiveProfileAndStaleEditsKeepInstalledPak()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        SeedActive(fixture,
            Mod("Verified Mod", true, '1', 1, 11, "verified-mod", "verified"));
        var profiles = Profiles(fixture);
        profiles.Create("alt");
        profiles.Save(profiles.Read("alt") with
        {
            Mods = [Mod("Alt Mod", true, '2', 2, 12, "alt-mod", "verified")],
        });
        var content = Content(fixture);

        var initial = await content.ListProfilesAsync();
        initial.Single(profile => profile.InstanceId == "default").RequiresDeployment
            .Should().BeTrue();
        initial.Single(profile => profile.InstanceId == "alt").RequiresDeployment
            .Should().BeFalse();

        fixture.SeedCurrentIntegration();
        var current = await content.ListProfilesAsync();
        current.Single(profile => profile.InstanceId == "default").RequiresDeployment
            .Should().BeFalse("the installed pak matches the active profile");
        var installedBytes = await File.ReadAllBytesAsync(fixture.ModsPak!);

        var edit = content.Should().BeAssignableTo<IContentEdit>().Subject;
        var stale = await edit.SetEnabledAsync(new ContentToggleRequest(
            "default", ["modio:verified-mod"], false, Confirmed: true));

        stale.IsActive.Should().BeTrue();
        stale.RequiresDeployment.Should().BeTrue("the active profile changed after deployment");
        stale.Warnings.Should().Contain(warning =>
            warning.Contains("stale", StringComparison.OrdinalIgnoreCase));
        stale.Warnings.Should().Contain(warning =>
            warning.Contains("was not rebuilt", StringComparison.Ordinal));
        (await File.ReadAllBytesAsync(fixture.ModsPak!)).Should().Equal(installedBytes,
            "content edits must not rewrite the deployed pak");
        profiles.Read("default").Mods.Should().ContainSingle(mod => !mod.Enabled);
    }

    [Theory]
    [InlineData(DrgTargetLaunch.VanillaId)]
    [InlineData(DrgTargetLaunch.OfficialId)]
    public async Task BuiltInModeParksRecognizedUntrackedPakOnlyAfterApproval(string mode)
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        fixture.WriteStaleIntegrationPak();
        var original = await File.ReadAllBytesAsync(fixture.ModsPak!);
        var game = fixture.Host.Games.Single(g => g.Id == "eco:drg");
        var status = await game.InspectAsync();
        status.Ready.Should().BeTrue("the selected Steam mode can safely park the old integration on launch");
        var target = status.Targets.Single(t => t.Id == mode);
        target.Facts["launch.deploy"].Should().Be("true");
        var deployment = (IContentDeployment)game;
        var plan = await deployment.PlanAsync(mode);
        plan.Operations.Should().Contain(o => o.Kind == ContentDeploymentOperationKinds.Backup);
        var stale = () => deployment.ApplyAsync(new ContentDeploymentRequest(mode, true, ExpectedPlanHash: "wrong"));
        await stale.Should().ThrowAsync<ContentCapabilityException>();
        File.Exists(fixture.ModsPak).Should().BeTrue();
        var result = await deployment.ApplyAsync(new ContentDeploymentRequest(mode, true, ExpectedPlanHash: plan.PlanHash));
        result.BackedUp.Should().Be(1);
        File.Exists(fixture.ModsPak).Should().BeFalse();
        var copy = Directory.GetFiles(Path.Combine(fixture.GameDirectory!, ".rook-backups"), "mods_P.pak",
            SearchOption.AllDirectories).Single();
        (await File.ReadAllBytesAsync(copy)).Should().Equal(original);
        var launch = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget(mode, DrgTargetLaunch.Kind), AllowLaunch: false));
        launch.Refusal.Should().BeNull();
    }

    [Fact]
    public async Task Discovery_finds_steam_but_neither_mode_can_launch_over_an_external_runtime()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(discoverSteam: true);
        var game = fixture.Host.Games.Single(g => g.Id == "eco:drg");
        var modes = (await game.InspectAsync()).Targets;
        modes.Should().NotBeEmpty().And.OnlyContain(t => t.Capabilities.Contains(GameTargetCapabilities.Launch));
        var runtime = fixture.RuntimeFile!;
        Directory.CreateDirectory(Path.GetDirectoryName(runtime)!);
        await File.WriteAllTextAsync(runtime, "external");
        var blocked = (await game.InspectAsync()).Targets;
        blocked.Select(t => t.Id).Should().BeEquivalentTo(modes.Select(t => t.Id));
        blocked.Should().OnlyContain(t => !t.Capabilities.Contains(GameTargetCapabilities.Launch));
        foreach (var mode in modes)
        {
            var preview = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
                new LaunchTarget(mode.Id, DrgTargetLaunch.Kind), AllowLaunch: false));
            preview.Refusal.Should().NotBeNull();
        }
        (await File.ReadAllTextAsync(runtime)).Should().Be("external");
    }

    [Fact]
    public async Task ZeroOneAndTwoProfilesReportActiveStateHonestlyAndAllowFirstCreation()
    {
        await using var fixture = await DrgModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single(contribution => contribution.Id == "eco:drg");
        var lifecycle = game.Should().BeAssignableTo<IGameTargetLifecycle>().Subject;
        var switchGame = game.Should().BeAssignableTo<IGameTargetSwitch>().Subject;

        var zero = await game.InspectAsync();
        zero.Capabilities.Workspace.Should().NotBeNull();
        zero.Capabilities.Workspace!.TargetKind.Should().Be(GameTargetKind.Profile);
        zero.Targets.Should().OnlyContain(t => t.Kind == GameTargetKind.Global && t.Facts["launch.mode"] == "builtin");
        var fallback = zero.Targets.Single(t => t.Active);
        fallback.Id.Should().Be(DrgTargetLaunch.OfficialId);
        fallback.Facts["content.url"].Should().Be("https://mod.io/g/drg");
        fallback.Kind.Should().Be(GameTargetKind.Global);
        zero.Ready.Should().BeTrue();
        fallback.Active.Should().BeTrue();
        fallback.HasCapability(GameTargetCapabilities.Launch).Should().BeTrue();
        fallback.Facts["launch.kind"].Should().NotBeNullOrEmpty();
        fallback.Rules.CanCreate.Should().BeTrue();
        fallback.Rules.CanSelect.Should().BeFalse();
        var official = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget(fallback.Id, fallback.Facts["launch.kind"]), AllowLaunch: false));
        official.Refusal.Should().BeNull();
        official.Preview!.Description.Arguments.Should().Equal("steam://run/" + DrgSteam.EnvironmentId);
        var clean = zero.Targets.Single(t => t.Id == DrgTargetLaunch.VanillaId);
        clean.Facts.Should().NotContainKey("content.url");
        var vanilla = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget(clean.Id, clean.Facts["launch.kind"]), AllowLaunch: false));
        vanilla.Refusal.Should().BeNull();
        vanilla.Preview!.Description.Arguments.Should().Equal("-applaunch", DrgSteam.EnvironmentId, "-disablemodding");
        vanilla.Preview.Description.Play!.InstanceId.Should().Be(clean.Id);
        (await Content(fixture).ListProfilesAsync()).Should().BeEmpty();

        var first = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest("first"));
        first.Kind.Should().Be(GameTargetKind.Profile);
        first.Active.Should().BeFalse("creating a profile must not fabricate activation");
        var oneInactive = await game.InspectAsync();
        oneInactive.Targets.Should().ContainSingle(target =>
            target.Id == "first" && target.Kind == GameTargetKind.Profile && !target.Active);
        oneInactive.SelectedIdentity.Should().BeNull(
            "no recorded active profile and no default profile means no active selection");
        (await Content(fixture).ListProfilesAsync()).Should().ContainSingle(profile =>
            profile.InstanceId == "first" && !profile.IsActive
            && !profile.RequiresDeployment);

        var activated = await switchGame.SelectTargetAsync("first");
        activated.Active.Should().BeTrue();
        var oneActive = await game.InspectAsync();
        oneActive.Targets.Should().ContainSingle(target => target.Id == "first" && target.Active);
        oneActive.SelectedIdentity!.Id.Should().Be("first");
        (await Content(fixture).ListProfilesAsync()).Should().ContainSingle(profile =>
            profile.InstanceId == "first" && profile.IsActive);

        var second = await lifecycle.CreateTargetAsync(new GameTargetCreateRequest("second"));
        second.Active.Should().BeFalse();
        var two = await game.InspectAsync();
        two.Targets.Where(target => target.Kind == GameTargetKind.Profile).Should().HaveCount(2);
        two.Targets.Where(t => t.Kind == GameTargetKind.Global).Should().OnlyContain(t => !t.Active);
        two.Targets.Single(target => target.Id == "second").Facts["launch.select"].Should().Be("true");
        var inactive = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("second", DrgTargetLaunch.Kind), AllowLaunch: false));
        inactive.Refusal.Should().NotBeNull();
        var selected = await fixture.Host.Launch.LaunchAsync(new ApplicationLaunchRequest(
            new LaunchTarget("first", DrgTargetLaunch.Kind), AllowLaunch: false));
        selected.Refusal.Should().BeNull();
        selected.Preview!.Description.Play!.InstanceId.Should().Be("first");
        two.Targets.Single(target => target.Id == "first").Active.Should().BeTrue();
        two.Targets.Single(target => target.Id == "second").Active.Should().BeFalse();
        var contentProfiles = await Content(fixture).ListProfilesAsync();
        contentProfiles.Single(profile => profile.InstanceId == "first").IsActive.Should().BeTrue();
        contentProfiles.Single(profile => profile.InstanceId == "second").IsActive.Should().BeFalse();

        await switchGame.SelectTargetAsync("second");
        two = await game.InspectAsync();
        two.Targets.Single(target => target.Id == "first").Active.Should().BeFalse();
        two.Targets.Single(target => target.Id == "second").Active.Should().BeTrue();

        var wrongKind = () => lifecycle.CreateTargetAsync(
            new GameTargetCreateRequest("instance", GameTargetKind.Instance));
        (await wrongKind.Should().ThrowAsync<GameTargetException>())
            .Which.Code.Should().Be(GameTargetErrorCodes.NoCreate);
        var deleteActive = () => lifecycle.DeleteTargetAsync("second");
        (await deleteActive.Should().ThrowAsync<GameTargetException>())
            .Which.Code.Should().Be(GameTargetErrorCodes.DeleteFailed);
        await lifecycle.DeleteTargetAsync("first");
        (await game.InspectAsync()).Targets.Should().ContainSingle(target =>
            target.Id == "second" && target.Active);
    }

    private static IContentGame Content(DrgModuleFixture fixture) =>
        fixture.Host.Games.Single(game => game.Id == "eco:drg")
            .Should().BeAssignableTo<IContentGame>().Subject;

    private static DrgProfiles Profiles(DrgModuleFixture fixture) =>
        new(DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory));

    private static void SeedActive(DrgModuleFixture fixture, params DrgProfileMod[] mods)
    {
        var profiles = Profiles(fixture);
        profiles.Create("default");
        profiles.Use("default");
        profiles.Save(profiles.Read("default") with { Mods = mods.ToList() });
    }

    private static DrgProfileMod Mod(
        string name,
        bool enabled,
        char shaCharacter,
        long? modId = null,
        long? fileId = null,
        string? slug = null,
        string? approval = null,
        IReadOnlyList<long>? dependencies = null)
    {
        var sha = new string(shaCharacter, 64);
        var page = modId is null
            ? null
            : $"https://mod.io/g/drg/m/{slug ?? "mod-" + modId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
        return new DrgProfileMod(
            name,
            enabled,
            sha,
            128,
            page ?? $"/tmp/{name}.pak",
            page,
            "V11",
            "../../../",
            [],
            [],
            DateTimeOffset.UtcNow,
            modId,
            fileId,
            modId is null ? null : "1.0",
            dependencies,
            approval);
    }

    private static void MapCatalog(
        DrgModuleFixture fixture,
        Func<string[]> tags,
        byte[]? zip = null)
    {
        string TagJson()
        {
            var names = tags();
            return "[" + string.Join(",", names.Select(name =>
                $$"""{"name":{{JsonSerializer.Serialize(name)}}}""")) + "]";
        }

        fixture.Http.Map(
            request => request.RequestUri!.ToString()
                .StartsWith(CatalogPrefix, StringComparison.Ordinal),
            _ => Json($$"""
            {
              "data": [
                {
                  "id": 1792770,
                  "name": "Mod Hub",
                  "name_id": "mod-hub",
                  "summary": "Hub helpers",
                  "tags": {{TagJson()}},
                  "modfile": {
                    "id": 4904179,
                    "filename": "modhub.zip",
                    "filesize": {{zip?.Length ?? 123}},
                    "version": "1.2.5"
                  }
                }
              ]
            }
            """));
        fixture.Http.Map(request => request.RequestUri!.ToString() == MainUri, _ => Json($$"""
        {
          "id": 1792770,
          "name": "Mod Hub",
          "name_id": "mod-hub",
          "dependencies": false,
          "tags": {{TagJson()}},
          "modfile": {
            "id": 4904179,
            "filename": "modhub.zip",
            "filesize": {{zip?.Length ?? 123}},
            "version": "1.2.5",
            "download": { "binary_url": "{{DownloadUri}}" }
          }
        }
        """));
        fixture.Http.Map(request => request.RequestUri!.ToString() == FileUri, _ => Json($$"""
            {
              "id": 4904179,
              "filename": "modhub.zip",
              "filesize": {{zip?.Length ?? 123}},
              "version": "1.2.5",
              "tags": {{TagJson()}},
              "download": { "binary_url": "{{DownloadUri}}" }
            }
            """));
        if (zip is not null)
        {
            fixture.Http.Map(
                request => request.RequestUri!.ToString() == DownloadUri,
                _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(zip),
                });
        }
    }

    private static HttpResponseMessage Json(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private static byte[] ZipOfPak(string pakPath)
    {
        var zip = Path.Combine(Path.GetDirectoryName(pakPath)!, "modhub.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(pakPath, Path.GetFileName(pakPath));
        return File.ReadAllBytes(zip);
    }
}
