using System.Text.Json;
using FluentAssertions;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The Minecraft game tab and menu expose one reviewed settings form per real instance,
/// addressed by the exact instance target id, and only a fresh revision of that instance's safe
/// fields and group can write without changing the active selection.</summary>
public sealed class MinecraftSurfaceTests
{
    private static readonly string[] EditableFields =
    [
        "group",
        "minMemoryMiB",
        "maxMemoryMiB",
        "width",
        "height",
        "fullscreen",
    ];

    [Fact]
    public async Task SurfaceExposesSafeFieldsAndReadsDoNotWrite()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var provider = ProviderOf(fixture);

        var empty = await provider.ReadAsync(CancellationToken.None);
        empty.Sections.SelectMany(section => section.Items).Should().BeEmpty(
            "there is no instance to configure until one has been created");
        empty.Mounts.Should().NotBeNull().And.BeEmpty(
            "an unbound game tab invalidates the whole surface, including first-instance discovery");

        await fixture.CreateInstanceAsync("Demo");
        await fixture.Ok(
            "minecraft", "instance", "configure", "Demo",
            "--min-memory", "1024",
            "--max-memory", "2048",
            "--width", "1280",
            "--height", "720",
            "--fullscreen",
            "--server", "private.example",
            "--jvm-args", "-Dprivate=1",
            "--env", "TOKEN=secret",
            "--pre-launch", "echo secret",
            "--post-exit", "echo done",
            "--group", "friends",
            "--notes", "private note");

        var before = await fixture.Ok("--json", "minecraft", "instance", "show", "Demo");
        var surface = await provider.ReadAsync(CancellationToken.None);
        var after = await fixture.Ok("--json", "minecraft", "instance", "show", "Demo");
        after.StandardOutput.Should().Be(before.StandardOutput);

        surface.Id.Should().Be("minecraft.game");
        surface.Mounts!.Select(mount => mount.Slot)
            .Should().BeEquivalentTo(new[] { SurfaceSlots.GameTab, SurfaceSlots.GameMenu });
        surface.Mounts!.Should().OnlyContain(mount => mount.SectionId == "minecraft.settings");

        var item = surface.Sections.Should().ContainSingle().Subject
            .Items.Should().ContainSingle().Subject;
        item.GameId.Should().Be("eco:minecraft");
        item.TargetId.Should().Be("demo");
        item.Id.Should().Be("minecraft.instance-settings:demo");
        item.Subtitle.Should().Be("Demo");
        item.Form.Should().NotBeNull();
        var form = item.Form!;
        form.Submit.Should().NotBeNullOrWhiteSpace();
        form.Effects.Should().Equal("write");
        form.Revision.Should().NotBeNullOrWhiteSpace();
        form.Revision!.Length.Should().BeLessOrEqualTo(128);
        form.Revision!.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '.' or '_' or ':' or '-')
            .Should().BeTrue();

        form.Fields.Select(field => field.Name).Should().Equal(
        [
            "group",
            "gameVersion",
            "loader",
            "minMemoryMiB",
            "maxMemoryMiB",
            "width",
            "height",
            "fullscreen",
            "modRevision",
        ]);
        form.Fields.Where(field => EditableFields.Contains(field.Name))
            .Should().OnlyContain(field => !field.ReadOnly);
        form.Fields.Where(field => !EditableFields.Contains(field.Name))
            .Should().OnlyContain(field => field.ReadOnly);
        form.Fields.Single(field => field.Name == "group").Default.Should().Be("friends");
        form.Fields.Single(field => field.Name == "minMemoryMiB").Default.Should().Be("1024");
        form.Fields.Single(field => field.Name == "maxMemoryMiB").Default.Should().Be("2048");
        form.Fields.Single(field => field.Name == "width").Default.Should().Be("1280");
        form.Fields.Single(field => field.Name == "height").Default.Should().Be("720");
        form.Fields.Single(field => field.Name == "fullscreen").Default.Should().Be("true");

        var serialized = JsonSerializer.Serialize(form);
        serialized.Should().NotContain("private.example")
            .And.NotContain("-Dprivate=1")
            .And.NotContain("TOKEN=secret")
            .And.NotContain("echo secret")
            .And.NotContain("private note");
        form.Fields.Select(field => field.Default ?? string.Empty)
            .Should().NotContain(value => value.Contains('/') || value.Contains('\\'));

        var again = await provider.ReadAsync(CancellationToken.None);
        again.Sections.Single().Items.Single().Form!.Revision.Should().Be(form.Revision);
    }

    [Fact]
    public async Task EveryInstanceGetsAStableUniqueFormPinnedToItsExactTarget()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo", group: "friends");
        await fixture.CreateInstanceAsync("Second", version: "1.21.1", group: "solo");
        var provider = ProviderOf(fixture);

        var surface = await provider.ReadAsync(CancellationToken.None);
        var items = surface.Sections.Should().ContainSingle().Subject.Items;
        items.Should().HaveCount(2);
        items.Select(item => item.TargetId).Should().Equal("demo", "second");
        items.Select(item => item.Id).Should().Equal(
            "minecraft.instance-settings:demo",
            "minecraft.instance-settings:second");
        items.Select(item => item.Id).Should().OnlyHaveUniqueItems();
        items.Should().OnlyContain(item => item.GameId == "eco:minecraft" && item.Form != null);

        var demo = items.Single(item => item.TargetId == "demo");
        var second = items.Single(item => item.TargetId == "second");
        second.Subtitle.Should().Be("Second");
        second.Form!.Fields.Single(field => field.Name == "group").Default.Should().Be("solo");
        second.Form.Revision.Should().NotBe(demo.Form!.Revision);

        var again = await provider.ReadAsync(CancellationToken.None);
        again.Sections.Single().Items.Select(item => (item.Id, item.TargetId, item.Form!.Revision))
            .Should().Equal(items.Select(item => (item.Id, item.TargetId, item.Form!.Revision)));
    }

    [Fact]
    public async Task ReviewedSubmissionWritesThroughTheConfigureWriterAndPreservesUnsafeFields()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        await fixture.Ok(
            "minecraft", "instance", "configure", "Demo",
            "--min-memory", "1024",
            "--max-memory", "2048",
            "--width", "1280",
            "--height", "720",
            "--server", "private.example",
            "--jvm-args", "-Dprivate=1",
            "--env", "TOKEN=secret",
            "--pre-launch", "echo secret",
            "--group", "friends",
            "--notes", "private note");
        var provider = ProviderOf(fixture);
        var surface = await provider.ReadAsync(CancellationToken.None);
        var item = surface.Sections.Single().Items.Single();
        var form = item.Form!;

        await provider.SubmitAsync(
            new SurfaceFormRequest(
                surface.Id,
                item.Id,
                form.Revision!,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["group"] = "friends",
                    ["minMemoryMiB"] = "1536",
                    ["maxMemoryMiB"] = "3072",
                    ["width"] = "1600",
                    ["height"] = "900",
                    ["fullscreen"] = "false",
                }),
            CancellationToken.None);

        var updated = await provider.ReadAsync(CancellationToken.None);
        var updatedForm = updated.Sections.Single().Items.Single().Form!;
        updatedForm.Revision.Should().NotBe(form.Revision);
        updatedForm.Fields.Single(field => field.Name == "minMemoryMiB").Default.Should().Be("1536");
        updatedForm.Fields.Single(field => field.Name == "maxMemoryMiB").Default.Should().Be("3072");
        updatedForm.Fields.Single(field => field.Name == "width").Default.Should().Be("1600");
        updatedForm.Fields.Single(field => field.Name == "height").Default.Should().Be("900");
        updatedForm.Fields.Single(field => field.Name == "fullscreen").Default.Should().Be("false");

        var show = await fixture.Ok("--json", "minecraft", "instance", "show", "Demo");
        var facts = MinecraftModuleFixture.Payload(show.StandardOutput).GetProperty("facts");
        facts.GetProperty("memory").GetString().Should().Be("1536-3072 MiB");
        facts.GetProperty("window").GetString().Should().Be("1600x900");
        facts.GetProperty("server").GetString().Should().Be("private.example");
        facts.GetProperty("jvmArgs").GetString().Should().Be("-Dprivate=1");
        facts.GetProperty("environment").GetString().Should().Be("TOKEN=secret");
        facts.GetProperty("group").GetString().Should().Be("friends");
        facts.GetProperty("notes").GetString().Should().Be("private note");
    }

    [Fact]
    public async Task NonActiveInstanceGroupAssignChangeClearKeepsOtherValuesAndActiveSelection()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        await fixture.CreateInstanceAsync("Second");
        await fixture.Ok(
            "minecraft", "instance", "configure", "Demo",
            "--min-memory", "1024", "--max-memory", "2048",
            "--width", "1280", "--height", "720", "--group", "friends");
        await fixture.Ok(
            "minecraft", "instance", "configure", "Second",
            "--min-memory", "768", "--max-memory", "1536",
            "--width", "1024", "--height", "768",
            "--server", "second.example",
            "--group", "solo", "--notes", "second note");
        await fixture.Ok("minecraft", "instance", "use", "Demo");
        var provider = ProviderOf(fixture);

        var surface = await provider.ReadAsync(CancellationToken.None);
        var demo = ItemFor(surface, "demo");
        var second = ItemFor(surface, "second");
        var demoRevision = demo.Form!.Revision;
        var secondRevision = second.Form!.Revision;

        await SubmitGroupAsync(provider, surface.Id, second, "newgroup");

        var assigned = await provider.ReadAsync(CancellationToken.None);
        assigned.Sections.Single().Items.Single(item => item.TargetId == "second")
            .Form!.Fields.Single(field => field.Name == "group").Default.Should().Be("newgroup");
        assigned.Sections.Single().Items.Single(item => item.TargetId == "demo")
            .Form!.Revision.Should().Be(demoRevision);
        var secondAssigned = ItemFor(assigned, "second");
        secondAssigned.Form!.Revision.Should().NotBe(secondRevision);
        var secondFacts = Facts(fixture, "Second");
        secondFacts.GetProperty("group").GetString().Should().Be("newgroup");
        secondFacts.GetProperty("memory").GetString().Should().Be("768-1536 MiB");
        secondFacts.GetProperty("window").GetString().Should().Be("1024x768");
        secondFacts.GetProperty("server").GetString().Should().Be("second.example");
        secondFacts.GetProperty("notes").GetString().Should().Be("second note");

        await SubmitGroupAsync(provider, surface.Id, secondAssigned, "changed");
        Facts(fixture, "Second").GetProperty("group").GetString().Should().Be("changed");

        var changed = await provider.ReadAsync(CancellationToken.None);
        await SubmitGroupAsync(
            provider,
            surface.Id,
            ItemFor(changed, "second"),
            MinecraftSurfaceProvider.NoGroupValue);
        Facts(fixture, "Second").GetProperty("group").GetString().Should().Be("ungrouped");

        var cleared = await provider.ReadAsync(CancellationToken.None);
        var clearedItem = ItemFor(cleared, "second");
        clearedItem.Form!.Fields.Single(field => field.Name == "group").Default
            .Should().Be(MinecraftSurfaceProvider.NoGroupValue);
        await SubmitGroupAsync(provider, surface.Id, clearedItem, "later");
        Facts(fixture, "Second").GetProperty("group").GetString().Should().Be("later");
        var assignedAgain = await provider.ReadAsync(CancellationToken.None);
        await SubmitGroupAsync(provider, surface.Id, ItemFor(assignedAgain, "second"), string.Empty);
        Facts(fixture, "Second").GetProperty("group").GetString().Should().Be("ungrouped");

        var demoFacts = Facts(fixture, "Demo");
        demoFacts.GetProperty("group").GetString().Should().Be("friends");
        demoFacts.GetProperty("memory").GetString().Should().Be("1024-2048 MiB");
        demoFacts.GetProperty("window").GetString().Should().Be("1280x720");
        var listed = await fixture.Ok("--json", "minecraft", "instance", "list");
        MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("selectedInstanceId").GetString().Should().Be("demo");
    }

    [Fact]
    public async Task SubmissionRefusesInvalidSemanticsAndAStaleRevisionWithoutWriting()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        await fixture.CreateInstanceAsync("Second");
        await fixture.Ok("minecraft", "instance", "use", "Demo");
        var provider = ProviderOf(fixture);
        var surface = await provider.ReadAsync(CancellationToken.None);
        var item = ItemFor(surface, "demo");
        var form = item.Form!;

        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    item.Id,
                    form.Revision!,
                    Values(min: "4096", max: "1024")),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();
        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    item.Id,
                    form.Revision!,
                    Values(width: "0")),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();
        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    item.Id,
                    form.Revision!,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["minMemoryMiB"] = "512",
                        ["maxMemoryMiB"] = "1024",
                        ["width"] = "800",
                        ["height"] = "600",
                        ["fullscreen"] = "true",
                    }),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();
        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    item.Id,
                    form.Revision!,
                    Values(extraName: "notes", extraValue: "changed")),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();
        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    item.Id,
                    form.Revision!,
                    Values(group: new string('x', 65))),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();
        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(
                    surface.Id,
                    item.Id,
                    form.Revision!,
                    Values(group: "bad\ngroup")),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();

        var unchanged = Facts(fixture, "Demo");
        unchanged.GetProperty("memory").GetString().Should().Be("512-4096 MiB");
        unchanged.GetProperty("window").GetString().Should().Be("854x480");

        await provider.SubmitAsync(
            new SurfaceFormRequest(surface.Id, item.Id, form.Revision!, Values(width: "900")),
            CancellationToken.None);
        await FluentActions.Awaiting(() => provider.SubmitAsync(
                new SurfaceFormRequest(surface.Id, item.Id, form.Revision!, Values(width: "1000")),
                CancellationToken.None))
            .Should().ThrowAsync<SurfaceEditException>();

        var stale = Facts(fixture, "Demo");
        stale.GetProperty("memory").GetString().Should().Be("512-4096 MiB");
        stale.GetProperty("window").GetString().Should().Be("900x480");
    }

    private static Dictionary<string, string> Values(
        string min = "512",
        string max = "4096",
        string width = "854",
        string height = "480",
        string fullscreen = "false",
        string group = "(none)",
        string? extraName = null,
        string? extraValue = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["group"] = group,
            ["minMemoryMiB"] = min,
            ["maxMemoryMiB"] = max,
            ["width"] = width,
            ["height"] = height,
            ["fullscreen"] = fullscreen,
        };
        if (extraName is not null)
            values[extraName] = extraValue ?? string.Empty;
        return values;
    }

    private static SurfaceItem ItemFor(ModuleSurface surface, string targetId) =>
        surface.Sections.SelectMany(section => section.Items)
            .Single(item => item.TargetId == targetId);

    private static JsonElement Facts(MinecraftModuleFixture fixture, string instance)
    {
        var show = fixture.Ok("--json", "minecraft", "instance", "show", instance)
            .GetAwaiter().GetResult();
        return MinecraftModuleFixture.Payload(show.StandardOutput).GetProperty("facts");
    }

    private static async Task SubmitGroupAsync(
        MinecraftSurfaceProvider provider,
        string surfaceId,
        SurfaceItem item,
        string group)
    {
        var form = item.Form!;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in form.Fields.Where(field => !field.ReadOnly))
            values[field.Name] = field.Default ?? string.Empty;
        values["group"] = group;
        await provider.SubmitAsync(
            new SurfaceFormRequest(surfaceId, item.Id, form.Revision!, values),
            CancellationToken.None);
    }

    private static MinecraftSurfaceProvider ProviderOf(MinecraftModuleFixture fixture) =>
        fixture.Host.Services.Find<IModuleSurfaceRegistry>()!.Snapshot()
            .Select(registration => registration.Provider)
            .OfType<MinecraftSurfaceProvider>()
            .Should().ContainSingle().Subject;
}
