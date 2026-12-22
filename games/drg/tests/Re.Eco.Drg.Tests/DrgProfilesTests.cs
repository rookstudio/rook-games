using FluentAssertions;

namespace Re.Eco.Drg.Tests;

public sealed class DrgProfilesTests
{
    [Fact]
    public void DefaultProfileIsCreatedOnceAndCanBeSwitched()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);

        profiles.EnsureDefaultActive().Should().Be("default");
        profiles.EnsureDefaultActive().Should().Be("default");
        profiles.List().Should().ContainSingle(profile => profile.Name == "default" && profile.Active);

        profiles.Create("testing");
        profiles.List().Should().HaveCount(2);
        profiles.Use("testing").Previous.Should().Be("default");
        profiles.ActiveName.Should().Be("testing");
        profiles.List().Single(profile => profile.Name == "testing").Active.Should().BeTrue();

        profiles.Invoking(store => store.Delete("testing"))
            .Should().Throw<InvalidOperationException>();
        profiles.Use("default");
        profiles.Delete("testing");
        profiles.List().Should().ContainSingle(profile => profile.Name == "default");
    }

    [Fact]
    public void ProfileDocumentRoundTripsWithMods()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        profiles.Create("default");
        var document = profiles.Read("default");
        var mod = new DrgProfileMod(
            "Test",
            true,
            new string('a', 64),
            42,
            "/tmp/Test.pak",
            null,
            "V11",
            "../../../",
            [],
            [],
            DateTimeOffset.UtcNow);
        profiles.Save(document with { Mods = [mod] });

        var read = profiles.Read("default");
        read.Mods.Should().ContainSingle();
        read.Mods[0].Name.Should().Be("Test");
        read.Mods[0].Sha256.Should().Be(new string('a', 64));
    }



    [Fact]
    public void CloneCopiesTheProfileDocumentWithoutActivatingIt()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        profiles.Create("default");
        var clone = profiles.Clone("default", "testing");

        clone.Name.Should().Be("testing");
        clone.Mods.Should().Be(0);
        profiles.List().Should().HaveCount(2);
        profiles.ActiveName.Should().BeNull();
    }


    [Fact]
    public async Task StatusDoesNotCreateAProfileOrMutateState()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var integrator = new DrgIntegrator(layout, () => false, codec: TestPakCodec.Instance);
        var game = new DrgGame(layout, null, null, profiles, integrator, () => false);

        var status = await game.StatusAsync(CancellationToken.None);

        status.ActiveProfile.Should().BeNull();
        status.Audit.Should().BeNull();
        File.Exists(layout.ActiveProfileFile).Should().BeFalse();
        Directory.Exists(layout.ProfilesRoot).Should().BeFalse();
    }

    [Fact]
    public void MalformedProfileIsRejectedInsteadOfCrashingStatus()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        profiles.Create("default");
        File.WriteAllText(
            layout.ProfileFile("default"),
            "{\"name\":\"default\",\"schemaVersion\":1,\"createdAt\":\"2026-01-01T00:00:00Z\",\"mods\":null}");

        profiles.Invoking(store => store.Read("default"))
            .Should().Throw<InvalidDataException>().WithMessage("*mod list*");
        profiles.TryRead("default").Should().BeNull();
    }

    [Fact]
    public void LibraryPathNeverEscapesTheContentRoot()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        layout.Invoking(value => value.LibraryFile("../escape"))
            .Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void UnsafeProfileNameIsRefused()
    {
        using var temp = new TempDirectory();
        var profiles = new DrgProfiles(DrgLayout.Create(temp.Path, null));
        profiles.Invoking(store => store.Create("../escape"))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void UnsafeActivePointerFallsBackToTheDefaultProfile()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        Directory.CreateDirectory(layout.LauncherRoot);
        File.WriteAllText(layout.ActiveProfileFile, "../escape\n");
        var profiles = new DrgProfiles(layout);

        profiles.ActiveName.Should().BeNull();
        profiles.EnsureDefaultActive().Should().Be("default");
        profiles.ActiveName.Should().Be("default");
    }
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "rook-drg-tests-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Test cleanup is best effort.
        }
    }
}
