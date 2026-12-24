using System.Net;
using System.Text;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Multi-mod catalog resolution is additive over the instance's existing requested roots:
/// existing disabled and pinned roots survive, a shared dependency resolves once, names come from
/// metadata already in hand, conflicts are mapped to the requested ids, and a differing duplicate
/// selection is refused before any network request.</summary>
public sealed class MinecraftContentSelectionTests
{
    private static readonly string Sha512 = new('a', 128);

    [Fact]
    public async Task ResolveMergesMultipleSelectionsWithExistingRootsAndSharesDependencies()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        var entity = new EntityRef(MinecraftModDesiredState.ComponentId, instanceId);
        await fixture.Host.ModuleStore.SetAsync(entity, new MinecraftModDesiredState
        {
            Revision = 3,
            Requested =
            [
                new RequestedModRoot("modrinth", "pinned", PinnedFileId: "pinned-old"),
                new RequestedModRoot("modrinth", "off", Enabled: false),
            ],
        });
        MapVersions(
            fixture,
            "pinned",
            Version("pinned-old", "1.0.0", "pinned-1.0.0.jar"),
            Version("pinned-new", "2.0.0", "pinned-2.0.0.jar"));
        MapVersions(fixture, "first",
            Version("first-1", "1.0.0", "first-1.0.0.jar",
                ("lib", "required")));
        MapVersions(fixture, "second",
            Version("second-1", "1.0.0", "second-1.0.0.jar",
                ("lib", "required")));
        MapVersions(fixture, "lib", Version("lib-1", "1.2.0", "shared-lib-1.2.0.jar"));

        var content = await ContentAsync(fixture);
        var plan = await content.ResolveAsync(new ContentPlanRequest(
            instanceId,
            [
                new ContentSelection("modrinth:first"),
                new ContentSelection("modrinth:second"),
            ]));

        plan.CanApply.Should().BeTrue();
        plan.Conflicts.Should().BeEmpty();
        plan.Packages.Select(package => package.Id).Should().Equal(
            "modrinth:first", "modrinth:lib", "modrinth:pinned", "modrinth:second");
        var lib = plan.Packages.Single(package => package.Id == "modrinth:lib");
        lib.Version.Should().Be("1.2.0");
        plan.Packages.Single(package => package.Id == "modrinth:pinned")
            .Version.Should().Be("1.0.0");
        var first = plan.Packages.Single(package => package.Id == "modrinth:first");
        first.Name.Should().Be("first-1.0.0");
        first.Facts["projectId"].Should().Be("first");
        first.Dependencies.Should().ContainSingle(dependency =>
            dependency.Id == "modrinth:lib" && dependency.Required);
        fixture.Http.Requests.Should().NotContain(request =>
            request.RequestUri!.AbsolutePath == "/v2/project/off/version");

        var stored = await fixture.Host.ModuleStore
            .GetAsync<MinecraftModDesiredState>(entity);
        stored!.Revision.Should().Be(3);
        stored.Pending.Should().BeNull();
        stored.Requested.Select(root => (root.ProjectId, root.Enabled, root.PinnedFileId))
            .Should().Equal(
                ("pinned", true, (string?)"pinned-old"),
                ("off", false, (string?)null));
    }

    [Fact]
    public async Task ResolveMapsConflictToTheSelectedIdThatCausesIt()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            new MinecraftModDesiredState
            {
                Requested = [new RequestedModRoot("modrinth", "existing")],
            });
        MapVersions(fixture, "newcomer",
            Version("newcomer-1", "1.0.0", "newcomer-1.0.0.jar",
                ("existing", "incompatible")));
        MapVersions(fixture, "existing",
            Version("existing-1", "1.0.0", "existing-1.0.0.jar"));

        var plan = await (await ContentAsync(fixture)).ResolveAsync(new ContentPlanRequest(
            instanceId, [new ContentSelection("modrinth:newcomer")]));

        plan.CanApply.Should().BeFalse();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.PackageId.Should().Be("modrinth:newcomer");
        conflict.Kind.Should().Be(ContentSortConflictKinds.Incompatible);
        conflict.Message.Should().Contain("modrinth:existing");
    }

    [Fact]
    public async Task ResolveMapsMissingDependencyToTheSelectionThatNeedsIt()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        MapVersions(fixture, "needs-gone",
            Version("needs-gone-1", "1.0.0", "needs-gone-1.0.0.jar",
                ("gone", "required")));
        MapVersions(fixture, "gone");

        var plan = await (await ContentAsync(fixture)).ResolveAsync(new ContentPlanRequest(
            instanceId, [new ContentSelection("modrinth:needs-gone")]));

        plan.CanApply.Should().BeFalse();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.PackageId.Should().Be("modrinth:needs-gone");
        conflict.Kind.Should().Be(ContentSortConflictKinds.Missing);
        conflict.Message.Should().Contain("modrinth:gone");
    }

    [Fact]
    public async Task DifferingDuplicateSelectionIsRefusedBeforeNetworkOrWrite()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var content = game.Should().BeAssignableTo<IContentGame>().Subject;
        var apply = game.Should().BeAssignableTo<IContentApply>().Subject;
        ContentSelection[] selections =
        [
            new("modrinth:dup", "1.0.0"),
            new("modrinth:dup", "2.0.0"),
        ];

        var plan = await content.ResolveAsync(new ContentPlanRequest(instanceId, selections));

        plan.CanApply.Should().BeFalse();
        var conflict = plan.Conflicts.Should().ContainSingle().Subject;
        conflict.PackageId.Should().Be("modrinth:dup");
        conflict.Kind.Should().Be(ContentSortConflictKinds.Duplicate);
        var applying = () => apply.ApplyAsync(
            new ContentApplyRequest(
                instanceId,
                selections,
                ContentVersionPolicies.Exact,
                AllowDownload: true,
                Confirmed: true),
            progress: null);
        var refused = await FluentActions.Awaiting(applying)
            .Should().ThrowAsync<ContentCapabilityException>();
        refused.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        fixture.Http.Requests.Should().BeEmpty();
        var stored = await fixture.Host.ModuleStore
            .GetAsync<MinecraftModDesiredState>(
                new EntityRef(MinecraftModDesiredState.ComponentId, instanceId));
        stored.Should().BeNull();
    }

    [Fact]
    public async Task PlanAndApplyReturnTheSameExactClosureForAnAlreadyActiveSelection()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        var artifact = new ModArtifact(
            "modrinth",
            "sodium",
            "file-1",
            "0.5.0",
            new Uri("https://cdn.modrinth.com/sodium.jar"),
            new Uri("https://modrinth.com/mod/sodium/version/0.5.0"),
            new Dictionary<string, string> { ["sha512"] = Sha512 },
            123,
            "sodium-0.5.0.jar",
            new ModCompatibility(["1.20.1"], ["fabric"]),
            [],
            Rank: 1,
            DependencyClosureKnown: true);
        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            new MinecraftModDesiredState
            {
                Revision = 1,
                Requested = [new RequestedModRoot("modrinth", "sodium")],
                Active = new ResolvedModLock(
                    1,
                    [new ModPin(artifact)],
                    new ModGenerationRecipe("g1", [])),
            });
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var content = game.Should().BeAssignableTo<IContentGame>().Subject;
        var apply = game.Should().BeAssignableTo<IContentApply>().Subject;
        ContentSelection[] selections = [new("modrinth:sodium")];

        var plan = await content.ResolveAsync(new ContentPlanRequest(instanceId, selections));
        var result = await apply.ApplyAsync(
            new ContentApplyRequest(
                instanceId,
                selections,
                AllowDownload: true,
                Confirmed: true),
            progress: null);

        plan.CanApply.Should().BeTrue();
        plan.Packages.Select(package => package.Id)
            .Should().Equal(result.Packages.Select(package => package.Id));
        var package = plan.Packages.Should().ContainSingle().Subject;
        package.Version.Should().Be("0.5.0");
        package.Name.Should().Be("sodium-0.5.0");
        result.Applied.Should().BeTrue();
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static void MapVersions(
        MinecraftModuleFixture fixture,
        string projectId,
        params string[] versions)
    {
        var path = $"/v2/project/{projectId}/version";
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.modrinth.com"
                && uri.AbsolutePath == path,
            _ => Json("[" + string.Join(",", versions) + "]"));
    }

    private static string Version(
        string id,
        string version,
        string fileName,
        params (string ProjectId, string Type)[] dependencies)
    {
        var deps = string.Join(",", dependencies.Select(dependency =>
            $$"""{"project_id":"{{dependency.ProjectId}}","dependency_type":"{{dependency.Type}}"}"""));
        return $$"""
            {
              "id": "{{id}}",
              "project_id": "unused",
              "version_number": "{{version}}",
              "game_versions": ["1.20.1"],
              "loaders": ["fabric"],
              "date_published": "2024-01-01T00:00:00Z",
              "files": [
                {
                  "url": "https://cdn.modrinth.com/{{fileName}}",
                  "filename": "{{fileName}}",
                  "primary": true,
                  "size": 123,
                  "hashes": { "sha512": "{{Sha512}}" }
                }
              ],
              "dependencies": [{{deps}}]
            }
            """;
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json"),
    };

    private static async Task<IContentGame> ContentAsync(MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return game.Should().BeAssignableTo<IContentGame>().Subject;
    }
}
