using System.IO.Compression;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg.Tests;

/// <summary>Exercises the content capability the module registers on the same contribution as
/// status: local profiles, the existing mod.io provider and the existing mods mutation path.</summary>
public sealed class DrgContentTests
{
    private const string CatalogPrefix =
        "https://mod.io/v1/games/@drg/mods?_limit=";

    private const string MainUri = "https://mod.io/v1/games/@drg/mods/@mod-hub";

    private const string DownloadUri = "https://cdn.test/modhub.zip";

    [Fact]
    public async Task ListsEveryLocalProfileAsAnInstance()
    {
        await using var fixture = await StartedAsync();
        await fixture.Ok("--json", "drg", "profiles", "create", "testing");

        var profiles = await Content(fixture).ListProfilesAsync();

        profiles.Select(profile => profile.InstanceId)
            .Should().BeEquivalentTo("default", "testing");
        var profile = profiles.Single(item => item.InstanceId == "default");
        profile.DisplayName.Should().Be("default");
        profile.Entries.Should().BeEmpty();
        profile.Sources.Should().Contain(source => source.Prefix == "https://mod.io");
        profile.Policy.ResolveDependencies.Should().BeTrue();
    }

    [Fact]
    public async Task SearchUsesTheExistingModIoProvider()
    {
        await using var fixture = await StartedAsync();
        MapCatalog(fixture, pak: null);

        var packages = await Content(fixture).SearchAsync(
            new ContentQuery("default", "hub", Limit: 5));

        var package = packages.Should().ContainSingle().Subject;
        package.Id.Should().Be("modio:mod-hub");
        package.Name.Should().Be("Mod Hub");
        package.Version.Should().Be("1.2.5");
        package.Source.Should().Be("modio");
        package.Summary.Should().Be("Hub helpers");
        package.Facts["fileId"].Should().Be("4904179");
        fixture.Http.Requests.Should().ContainSingle(request =>
            request.RequestUri!.ToString().StartsWith(CatalogPrefix, StringComparison.Ordinal)
            && request.RequestUri.Query.Contains("_q=hub", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResolvePreviewsTheExactModIoFile()
    {
        await using var fixture = await StartedAsync();
        MapCatalog(fixture, pak: null);

        var plan = await Content(fixture).ResolveAsync(new ContentPlanRequest(
            "default",
            [new ContentSelection("modio:mod-hub")]));

        plan.CanApply.Should().BeTrue();
        plan.Conflicts.Should().BeEmpty();
        var package = plan.Packages.Should().ContainSingle().Subject;
        package.Id.Should().Be("modio:mod-hub");
        package.Version.Should().Be("1.2.5");
        package.Facts["modId"].Should().Be("1792770");
        package.Facts["fileId"].Should().Be("4904179");
    }

    [Fact]
    public async Task ResolvePinsAnExplicitFileId()
    {
        await using var fixture = await StartedAsync();
        MapCatalog(fixture, pak: null);

        var plan = await Content(fixture).ResolveAsync(new ContentPlanRequest(
            "default",
            [new ContentSelection("modio:mod-hub", "4904179")]));

        plan.CanApply.Should().BeTrue();
        plan.Packages.Should().ContainSingle(package => package.Id == "modio:mod-hub");
        fixture.Http.Requests.Should().Contain(request =>
            request.RequestUri!.ToString()
                == "https://mod.io/v1/games/@drg/mods/1792770/files/4904179");
    }

    [Fact]
    public async Task ResolveRefusesAnUnknownProfile()
    {
        await using var fixture = await StartedAsync();

        var resolve = () => Content(fixture).ResolveAsync(new ContentPlanRequest(
            "missing",
            [new ContentSelection("modio:mod-hub")]));

        var refusal = await resolve.Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.NoInstance);
    }

    [Fact]
    public async Task ApplyRefusesWithoutConsentOrDownloadBeforeAnyEffect()
    {
        await using var fixture = await StartedAsync();
        MapCatalog(fixture, pak: null);

        var noConfirmation = () => Contently(fixture).ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                AllowDownload: true),
            progress: null);

        var consent = await noConfirmation.Should().ThrowAsync<ContentCapabilityException>();
        consent.Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);

        var noDownload = () => Contently(fixture).ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true),
            progress: null);

        var network = await noDownload.Should().ThrowAsync<ContentCapabilityException>();
        network.Which.Code.Should().Be(ContentErrorCodes.DownloadNotAllowed);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyRefusesAProfileThatIsNotActive()
    {
        await using var fixture = await StartedAsync();
        await fixture.Ok("--json", "drg", "profiles", "create", "testing");
        MapCatalog(fixture, pak: null);

        var apply = () => Contently(fixture).ApplyAsync(
            new ContentApplyRequest(
                "testing",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        var refusal = await apply.Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.NoInstance);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyWritesTheResolvedClosureThroughTheModsService()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        var content = new DrgContentGame(profiles, mods, _ => Task.CompletedTask);
        var progress = new CaptureProgress();

        var result = await content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true,
                AllowDownload: true),
            progress);

        result.Applied.Should().BeTrue();
        result.Next.Should().Be("rl drg play --allow-launch");
        result.NextCommand.Should().NotBeNull();
        result.NextCommand!.ToCommandLine().Should().Be("rl drg play --allow-launch");
        var package = result.Packages.Should().ContainSingle().Subject;
        package.Id.Should().Be("modio:mod-hub");
        package.Version.Should().Be("1.2.5");
        package.Facts["fileId"].Should().Be("4904179");

        var profile = (await content.ListProfilesAsync())
            .Single(item => item.InstanceId == "default");
        profile.Entries.Should().ContainSingle(entry =>
            entry.Id == "modio:mod-hub" && entry.Source == "modio" && entry.Enabled);

        progress.Values.Select(value => value.Stage).Should().ContainInOrder(
            ContentApplyStages.Resolve,
            ContentApplyStages.Download,
            ContentApplyStages.Write,
            ContentApplyStages.Verify,
            ContentApplyStages.Complete);
    }

    [Fact]
    public async Task ApplyInvokesTheDeploymentSeamAndReturnsPlay()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        var deployments = 0;
        var content = new DrgContentGame(
            profiles,
            mods,
            _ =>
            {
                deployments++;
                return Task.CompletedTask;
            });

        var result = await content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        deployments.Should().Be(1, "apply deploys through the same service as mods apply");
        result.Applied.Should().BeTrue();
        result.NextCommand!.Route.Should().Be("drg play");
        result.NextCommand.Arguments.Should().Equal("--allow-launch");
    }

    [Fact]
    public async Task ApplyRestoresTheProfileWhenDeploymentFails()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        var before = profiles.Read("default").Mods;
        var content = new DrgContentGame(
            profiles,
            mods,
            _ => throw new InvalidOperationException("deployment failed"));

        var apply = () => content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        var refusal = await apply.Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        profiles.Read("default").Mods.Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task ApplyEnablesAnExistingDisabledEntryWhenSelected()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        var content = new DrgContentGame(profiles, mods, _ => Task.CompletedTask);
        var request = new ContentApplyRequest(
            "default",
            [new ContentSelection("modio:mod-hub")],
            Confirmed: true,
            AllowDownload: true);
        await content.ApplyAsync(request, progress: null);
        var installed = profiles.Read("default");
        profiles.Save(installed with
        {
            Mods = installed.Mods
                .Select(mod => mod with { Enabled = false })
                .ToList(),
        });

        var result = await content.ApplyAsync(request, progress: null);

        result.Applied.Should().BeTrue();
        profiles.Read("default").Mods.Should().ContainSingle(mod =>
            mod.ModIoModId == 1792770 && mod.Enabled);
    }

    [Fact]
    public async Task ApplyHonoursADisabledSelection()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        var deployed = 0;
        var content = new DrgContentGame(
            profiles,
            mods,
            _ =>
            {
                deployed++;
                return Task.CompletedTask;
            });

        var result = await content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub", Enabled: false)],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        result.Applied.Should().BeTrue("the installed profile matches the disabled selection");
        profiles.Read("default").Mods.Should().ContainSingle(mod =>
            mod.ModIoModId == 1792770 && !mod.Enabled);
        deployed.Should().Be(0, "a disabled selection installs nothing into the pak");
        result.NextCommand!.Route.Should().Be("drg mods uninstall");
    }

    [Fact]
    public async Task ApplyReportsNoMatchWhenTheEffectiveProfileDiffersFromThePlan()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        var content = new DrgContentGame(
            profiles,
            mods,
            _ =>
            {
                // A concurrent writer disables the entry after apply prepared it.
                var document = profiles.Read("default");
                profiles.Save(document with
                {
                    Mods = document.Mods.Select(mod => mod with { Enabled = false }).ToList(),
                });
                return Task.CompletedTask;
            });

        var result = await content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-hub")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        result.Applied.Should().BeFalse();
        result.Warnings.Should().Contain(warning =>
            warning.StartsWith("Verification:", StringComparison.Ordinal)
            && warning.Contains("disabled"));
        result.NextCommand.Should().BeNull();
    }

    private static async Task<DrgModuleFixture> StartedAsync()
    {
        var fixture = await DrgModuleFixture.StartAsync();
        await fixture.Ok("--json", "drg", "profiles", "create", "default");
        await fixture.Ok("--json", "drg", "profiles", "use", "default", "--yes");
        return fixture;
    }

    private static IContentGame Content(DrgModuleFixture fixture) =>
        fixture.Host.Games.Single(game => game.Id == "eco:drg")
            .Should().BeAssignableTo<IContentGame>().Subject;

    private static IContentApply Contently(DrgModuleFixture fixture) =>
        fixture.Host.Games.Single(game => game.Id == "eco:drg")
            .Should().BeAssignableTo<IContentApply>().Subject;

    private static void MapCatalog(DrgModuleFixture fixture, byte[]? pak)
    {
        fixture.Http.Map(
            request => request.RequestUri!.ToString()
                .StartsWith(CatalogPrefix, StringComparison.Ordinal),
            _ => Json("""
            {
              "data": [
                {
                  "id": 1792770,
                  "name": "Mod Hub",
                  "name_id": "mod-hub",
                  "summary": "Hub helpers",
                  "modfile": {
                    "id": 4904179,
                    "filename": "modhub.zip",
                    "filesize": 123,
                    "version": "1.2.5"
                  }
                }
              ]
            }
            """));
        fixture.Http.Map(MainUri, $$"""
        {
          "id": 1792770,
          "name": "Mod Hub",
          "name_id": "mod-hub",
          "dependencies": false,
          "modfile": {
            "id": 4904179,
            "filename": "modhub.zip",
            "filesize": {{pak?.Length ?? 123}},
            "version": "1.2.5",
            "download": { "binary_url": "{{DownloadUri}}" }
          }
        }
        """);
        fixture.Http.Map(
            "https://mod.io/v1/games/@drg/mods/1792770/files/4904179",
            $$"""
            {
              "id": 4904179,
              "filename": "modhub.zip",
              "filesize": {{pak?.Length ?? 123}},
              "version": "1.2.5",
              "download": { "binary_url": "{{DownloadUri}}" }
            }
            """);
        if (pak is null)
            return;
        fixture.Http.Map(
            request => request.RequestUri!.ToString() == DownloadUri,
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pak),
            });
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

    private sealed class CaptureProgress : IProgress<ContentApplyProgress>
    {
        public List<ContentApplyProgress> Values { get; } = [];

        public void Report(ContentApplyProgress value) => Values.Add(value);
    }
}
