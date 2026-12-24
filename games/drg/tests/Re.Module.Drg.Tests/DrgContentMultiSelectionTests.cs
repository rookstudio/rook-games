using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg.Tests;

/// <summary>Multi-selection content planning and applying over DRG's mod.io profiles: shared
/// dependencies, conflict refusal before writes, version pins, cycles and stale profiles.</summary>
public sealed class DrgContentMultiSelectionTests
{
    [Fact]
    public async Task PlanAndApplyMultipleModsShareOneDependencyAndPreserveOtherRoots()
    {
        await using var harness = await ContentHarness.StartAsync(profiles =>
        {
            profiles.Save(profiles.Read("default") with
            {
                Mods = [ExistingLocalMod()],
            });
        });
        var first = Mod(harness.Fixture, 10, "mod-a", "Mod A", 100, dependencies: [30]);
        var second = Mod(harness.Fixture, 20, "mod-b", "Mod B", 200, dependencies: [30]);
        var shared = Mod(harness.Fixture, 30, "shared", "Shared Dep", 300);
        MapMods(harness.Fixture, first, second, shared);
        ContentSelection[] selections =
        [
            new("modio:mod-a"),
            new("modio:mod-b"),
        ];

        var plan = await harness.Content.ResolveAsync(new ContentPlanRequest("default", selections));

        plan.CanApply.Should().BeTrue();
        plan.Conflicts.Should().BeEmpty();
        plan.Packages.Select(package => package.Id).Should().BeEquivalentTo(
            ["modio:mod-a", "modio:mod-b", "modio:shared"]);
        plan.Packages.Single(package => package.Id == "modio:mod-a")
            .Dependencies.Select(dependency => dependency.Id)
            .Should().Equal("modio:shared");
        plan.Packages.Single(package => package.Id == "modio:mod-b")
            .Dependencies.Select(dependency => dependency.Id)
            .Should().Equal("modio:shared");

        var applied = await harness.Content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                selections,
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        applied.Applied.Should().BeTrue();
        applied.Packages.Select(package => package.Id).Should().BeEquivalentTo(
            ["modio:mod-a", "modio:mod-b", "modio:shared"]);
        var document = harness.Profiles.Read("default");
        document.Mods.Select(mod => mod.Name).Should().BeEquivalentTo(
            ["Existing Local", "Mod A", "Mod B", "Shared Dep"]);
        document.Mods.Should().ContainSingle(mod => mod.ModIoModId == 30);
        document.Mods.Single(mod => mod.Name == "Existing Local").Sha256
            .Should().Be(new string('9', 64));
        harness.Deployments[0].Should().Be(1);
        harness.Fixture.Http.Requests
            .Count(request => request.RequestUri!.ToString() == "https://cdn.test/shared.zip")
            .Should().Be(1, "the shared dependency is fetched once");
    }

    [Fact]
    public async Task DuplicateAndMissingDependencyConflictsRefuseApplyWithoutChanges()
    {
        await using var harness = await ContentHarness.StartAsync(profiles =>
        {
            profiles.Save(profiles.Read("default") with
            {
                Mods = [ExistingLocalMod()],
            });
        });
        var mod = Mod(harness.Fixture, 10, "mod-a", "Mod A", 100);
        var broken = Mod(harness.Fixture, 40, "mod-broken", "Broken Mod", 400, dependencies: [999]);
        MapMods(harness.Fixture, mod, broken);
        var before = await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"));

        var duplicate = await harness.Content.ResolveAsync(new ContentPlanRequest(
            "default",
            [new ContentSelection("modio:mod-a"), new ContentSelection("modio:mod-a")]));

        duplicate.CanApply.Should().BeFalse();
        duplicate.Conflicts.Should().Contain(conflict =>
            conflict.PackageId == "modio:mod-a" && conflict.Kind == "duplicate");
        var duplicateApply = () => harness.Content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-a"), new ContentSelection("modio:mod-a")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);
        var duplicateRefusal = await duplicateApply.Should()
            .ThrowAsync<ContentCapabilityException>();
        duplicateRefusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        duplicateRefusal.Which.Message.Should().Contain("selected more than once");

        var missing = await harness.Content.ResolveAsync(new ContentPlanRequest(
            "default",
            [new ContentSelection("modio:mod-broken")]));

        missing.CanApply.Should().BeFalse();
        missing.Conflicts.Should().Contain(conflict =>
            conflict.PackageId == "modio:mod-broken"
            && conflict.Kind == "missing"
            && conflict.Message.Contains("no published file", StringComparison.Ordinal));
        var missingApply = () => harness.Content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:mod-broken")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);
        var missingRefusal = await missingApply.Should()
            .ThrowAsync<ContentCapabilityException>();
        missingRefusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        missingRefusal.Which.Message.Should().Contain("no published file");

        (await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"))).Should().Equal(before);
        harness.Fixture.Http.Requests.Should().NotContain(request =>
            request.RequestUri!.ToString().StartsWith("https://cdn.test/", StringComparison.Ordinal));
        harness.Deployments[0].Should().Be(0);
    }

    [Fact]
    public async Task CycleConflictRefusesPlanAndApplyWithoutChangingTheProfile()
    {
        await using var harness = await ContentHarness.StartAsync(profiles =>
        {
            profiles.Save(profiles.Read("default") with
            {
                Mods = [ExistingLocalMod()],
            });
        });
        var left = Mod(harness.Fixture, 50, "cycle-a", "Cycle A", 500, dependencies: [60]);
        var right = Mod(harness.Fixture, 60, "cycle-b", "Cycle B", 600, dependencies: [50]);
        MapMods(harness.Fixture, left, right);
        ContentSelection[] selections =
        [
            new("modio:cycle-a"),
            new("modio:cycle-b"),
        ];
        var before = await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"));

        var plan = await harness.Content.ResolveAsync(new ContentPlanRequest("default", selections));

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().OnlyContain(conflict => conflict.Kind == "cycle");
        plan.Conflicts.Select(conflict => conflict.PackageId).Should().BeEquivalentTo(
            ["modio:cycle-a", "modio:cycle-b"]);
        plan.Conflicts.Should().OnlyContain(conflict =>
            conflict.Message.Contains("Dependency cycle:", StringComparison.Ordinal));

        var refusal = await FluentActions.Awaiting(() => harness.Content.ApplyAsync(
                new ContentApplyRequest(
                    "default",
                    selections,
                    Confirmed: true,
                    AllowDownload: true),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        refusal.Which.Message.Should().Contain("Dependency cycle:");

        (await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"))).Should().Equal(before);
        harness.Fixture.Http.Requests.Should().NotContain(request =>
            request.RequestUri!.ToString().StartsWith("https://cdn.test/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MismatchedPinnedDependencyVersionRefusesApplyWithoutWriting()
    {
        await using var harness = await ContentHarness.StartAsync();
        var main = Mod(harness.Fixture, 70, "pin-main", "Pin Main", 700, dependencies: [80]);
        var dependency = Mod(harness.Fixture, 80, "pin-dep", "Pin Dep", 800);
        MapMods(harness.Fixture, main, dependency);
        var before = await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"));

        var matching = await harness.Content.ResolveAsync(new ContentPlanRequest(
            "default",
            [new ContentSelection("modio:pin-main"), new ContentSelection("modio:pin-dep", "800")]));

        matching.CanApply.Should().BeTrue();
        matching.Conflicts.Should().BeEmpty();
        matching.Packages.Select(package => package.Id).Should().BeEquivalentTo(
            ["modio:pin-main", "modio:pin-dep"]);

        ContentSelection[] mismatched =
        [
            new("modio:pin-main"),
            new("modio:pin-dep", "801"),
        ];
        var plan = await harness.Content.ResolveAsync(
            new ContentPlanRequest("default", mismatched));

        plan.CanApply.Should().BeFalse();
        plan.Conflicts.Should().ContainSingle(conflict =>
            conflict.PackageId == "modio:pin-dep"
            && conflict.Kind == "incompatible"
            && conflict.Message.Contains("800", StringComparison.Ordinal)
            && conflict.Message.Contains("801", StringComparison.Ordinal));
        var refusal = await FluentActions.Awaiting(() => harness.Content.ApplyAsync(
                new ContentApplyRequest(
                    "default",
                    mismatched,
                    Confirmed: true,
                    AllowDownload: true),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);

        (await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"))).Should().Equal(before);
        harness.Fixture.Http.Requests.Should().NotContain(request =>
            request.RequestUri!.ToString().StartsWith("https://cdn.test/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StaleActiveProfilePointerRefusesApplyWithoutChanges()
    {
        await using var harness = await ContentHarness.StartAsync();
        harness.Profiles.Create("alt");
        var mod = Mod(harness.Fixture, 90, "stale-mod", "Stale Mod", 900);
        MapMods(harness.Fixture, mod);
        File.WriteAllText(harness.Layout.ActiveProfileFile, "ghost\n");
        var before = await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"));

        var refusal = await FluentActions.Awaiting(() => harness.Content.ApplyAsync(
                new ContentApplyRequest(
                    "default",
                    [new ContentSelection("modio:stale-mod")],
                    Confirmed: true,
                    AllowDownload: true),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();

        refusal.Which.Code.Should().Be(ContentErrorCodes.NoInstance);
        refusal.Which.Message.Should().Contain("active profile 'ghost'");
        (await File.ReadAllBytesAsync(harness.Fixture.ProfileFile("default"))).Should().Equal(before);
        harness.Fixture.Http.Requests.Should().BeEmpty();
    }

    private static DrgFakeMod Mod(
        DrgModuleFixture fixture,
        long id,
        string slug,
        string name,
        long fileId,
        long[]? dependencies = null)
    {
        var pak = fixture.CreatePak(slug + ".pak");
        var zipPath = Path.Combine(Path.GetDirectoryName(pak)!, slug + ".zip");
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(pak, Path.GetFileName(pak));
        return new DrgFakeMod(
            id,
            slug,
            name,
            fileId,
            File.ReadAllBytes(zipPath),
            dependencies ?? []);
    }

    private static void MapMods(DrgModuleFixture fixture, params DrgFakeMod[] mods)
    {
        var byId = mods.ToDictionary(mod => mod.Id);
        foreach (var mod in mods)
        {
            var mainUri = $"https://mod.io/v1/games/@drg/mods/@{mod.Slug}";
            fixture.Http.Map(
                request => request.RequestUri!.ToString() == mainUri,
                _ => Json(ModJson(mod, mod.FileId)));
            var dependenciesUri =
                $"https://mod.io/v1/games/@drg/mods/{mod.Id.ToString(CultureInfo.InvariantCulture)}"
                + "/dependencies?_limit=100";
            fixture.Http.Map(
                request => request.RequestUri!.ToString() == dependenciesUri,
                _ => Json(DependenciesJson(mod, byId)));
            var filePrefix =
                $"https://mod.io/v1/games/@drg/mods/{mod.Id.ToString(CultureInfo.InvariantCulture)}"
                + "/files/";
            fixture.Http.Map(
                request => request.RequestUri!.ToString().StartsWith(
                    filePrefix, StringComparison.Ordinal),
                request =>
                {
                    var url = request.RequestUri!.ToString();
                    var fileId = long.Parse(
                        url[filePrefix.Length..], CultureInfo.InvariantCulture);
                    return Json(FileJson(mod, fileId));
                });
            var downloadUri = $"https://cdn.test/{mod.Slug}.zip";
            fixture.Http.Map(
                request => request.RequestUri!.ToString() == downloadUri,
                _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(mod.Zip),
                });
        }
    }

    private static string DependenciesJson(
        DrgFakeMod mod,
        IReadOnlyDictionary<long, DrgFakeMod> byId)
    {
        var data = mod.Dependencies.Select(id => byId.TryGetValue(id, out var dependency)
            ? ModJson(dependency, dependency.FileId)
            : $$"""
              {
                "id": {{id.ToString(CultureInfo.InvariantCulture)}},
                "name": "Missing {{id.ToString(CultureInfo.InvariantCulture)}}",
                "name_id": "missing-{{id.ToString(CultureInfo.InvariantCulture)}}",
                "dependencies": false
              }
              """);
        return """{"data":[""" + string.Join(",", data) + "]}";
    }

    private static string ModJson(DrgFakeMod mod, long fileId)
    {
        var id = mod.Id.ToString(CultureInfo.InvariantCulture);
        var file = fileId.ToString(CultureInfo.InvariantCulture);
        var size = mod.Zip.Length.ToString(CultureInfo.InvariantCulture);
        var hasDependencies = mod.Dependencies.Count > 0 ? "true" : "false";
        return $$"""
        {
          "id": {{id}},
          "name": "{{mod.Name}}",
          "name_id": "{{mod.Slug}}",
          "summary": "",
          "dependencies": {{hasDependencies}},
          "modfile": {
            "id": {{file}},
            "filename": "{{mod.Slug}}.zip",
            "filesize": {{size}},
            "version": "1.0.0",
            "download": { "binary_url": "https://cdn.test/{{mod.Slug}}.zip" }
          }
        }
        """;
    }

    private static string FileJson(DrgFakeMod mod, long fileId)
    {
        var file = fileId.ToString(CultureInfo.InvariantCulture);
        var size = mod.Zip.Length.ToString(CultureInfo.InvariantCulture);
        return $$"""
        {
          "id": {{file}},
          "filename": "{{mod.Slug}}.zip",
          "filesize": {{size}},
          "version": "1.0.0",
          "download": { "binary_url": "https://cdn.test/{{mod.Slug}}.zip" }
        }
        """;
    }

    private static DrgProfileMod ExistingLocalMod()
    {
        var sha = new string('9', 64);
        return new DrgProfileMod(
            "Existing Local",
            true,
            sha,
            128,
            "/tmp/existing-local.pak",
            null,
            "V11",
            "../../../",
            [],
            [],
            DateTimeOffset.UtcNow);
    }

    private static HttpResponseMessage Json(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private sealed record DrgFakeMod(
        long Id,
        string Slug,
        string Name,
        long FileId,
        byte[] Zip,
        IReadOnlyList<long> Dependencies);

    private sealed class ContentHarness : IAsyncDisposable
    {
        private readonly HttpClient _http;

        private ContentHarness(
            DrgModuleFixture fixture,
            HttpClient http,
            DrgLayout layout,
            DrgProfiles profiles,
            DrgMods mods,
            DrgContentGame content,
            int[] deployments)
        {
            Fixture = fixture;
            _http = http;
            Layout = layout;
            Profiles = profiles;
            Mods = mods;
            Content = content;
            Deployments = deployments;
        }

        public DrgModuleFixture Fixture { get; }

        public DrgLayout Layout { get; }

        public DrgProfiles Profiles { get; }

        public DrgMods Mods { get; }

        public DrgContentGame Content { get; }

        public int[] Deployments { get; }

        public static async Task<ContentHarness> StartAsync(Action<DrgProfiles>? seed = null)
        {
            var fixture = await DrgModuleFixture.StartAsync();
            var layout = DrgLayout.Create(fixture.LayoutRoot, fixture.GameDirectory);
            var profiles = new DrgProfiles(layout);
            profiles.Create("default");
            profiles.Use("default");
            seed?.Invoke(profiles);
            var http = new HttpClient(fixture.Http);
            var mods = new DrgMods(
                layout,
                profiles,
                new DrgIntegrator(layout, codec: TestPakCodec.Instance),
                http,
                () => false);
            var deployments = new[] { 0 };
            var content = new DrgContentGame(
                profiles,
                mods,
                _ =>
                {
                    deployments[0]++;
                    return Task.CompletedTask;
                });
            return new ContentHarness(
                fixture, http, layout, profiles, mods, content, deployments);
        }

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await Fixture.DisposeAsync().ConfigureAwait(false);
        }
    }
}
