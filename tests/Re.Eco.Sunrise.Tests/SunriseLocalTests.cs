using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

/// <summary>Local state is the launcher: the default instance, named instances and installed
/// builds survive without any sunrise-launcher file or process.</summary>
public sealed class SunriseLocalTests
{
    [Fact]
    public async Task CreatesTheDefaultInstanceAndSwitchesBetweenNamedOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(root);
            var state = new SunriseState(layout);

            var initial = await state.ListAsync(CancellationToken.None);
            initial.Should().ContainSingle();
            initial[0].Id.Should().Be("sunrise");
            initial[0].Selected.Should().BeTrue();
            Directory.Exists(initial[0].Home).Should().BeTrue();

            var created = await state.CreateAsync("Survival", CancellationToken.None);
            created.Selected.Should().BeTrue();
            var afterCreate = await state.ListAsync(CancellationToken.None);
            afterCreate.Should().HaveCount(2);
            afterCreate.Single(item => item.Selected).Id.Should().Be("survival");

            var selected = await state.SelectAsync("Sunrise", CancellationToken.None);
            selected.Id.Should().Be("sunrise");
            (await state.ListAsync(CancellationToken.None))
                .Single(item => item.Selected).Id.Should().Be("sunrise");

            await state.RemoveAsync("survival", CancellationToken.None);
            (await state.ListAsync(CancellationToken.None)).Should().ContainSingle()
                .Which.Id.Should().Be("sunrise");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportCopiesAPortFolderIntoAnOwnedInstance()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        var source = Path.Combine(root, "source-pack");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "options.txt"), "pack-owned");
            var state = new SunriseState(layout);
            await state.ListAsync(CancellationToken.None);

            var imported = await state.ImportAsync(
                "Packed", source, "pack", CancellationToken.None);

            imported.Kind.Should().Be("pack");
            imported.Selected.Should().BeTrue();
            File.ReadAllText(Path.Combine(imported.Home, "options.txt"))
                .Should().Be("pack-owned");
            Directory.EnumerateFiles(source).Should().ContainSingle(
                "the source remains untouched");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingInstanceIsReportedBeforeTheLastInstanceGuard()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var state = new SunriseState(new SunriseLayout(root));
            await state.ListAsync(CancellationToken.None);

            var remove = async () =>
                await state.RemoveAsync("does-not-exist", CancellationToken.None);

            await remove.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("No Sunrise instance 'does-not-exist'*");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReadsInstalledBuildsWithoutALauncher()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(root);
            var version = Path.Combine(layout.Versions, "nightly");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            File.WriteAllText(
                Path.Combine(version, "research-lock.json"),
                """{"minecraft":{"version":"26.3"}}""");
            var resources = Path.Combine(
                version, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            File.WriteAllText(
                Path.Combine(resources, "sunrise-resources.json"), "{}");
            File.WriteAllText(Path.Combine(layout.Versions, "selected"), "nightly");
            using var http = new HttpClient();
            var launcher = new SunriseLocalLauncher(
                layout,
                new SunriseState(layout),
                new SunriseInstaller(layout, http));

            var versions = await launcher.VersionsAsync(includeAvailable: false, CancellationToken.None);
            versions.Selected.Should().Be("nightly");
            versions.Entries.Should().ContainSingle().Which.Tag.Should().Be("nightly");

            var status = await launcher.StatusAsync(CancellationToken.None);
            status.LauncherVersion.Should().Be("rl built-in");
            status.SelectedInstance.Should().NotBeNull();
            status.Prepared.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
