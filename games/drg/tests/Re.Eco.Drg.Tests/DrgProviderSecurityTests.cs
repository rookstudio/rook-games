using FluentAssertions;

namespace Re.Eco.Drg.Tests;

/// <summary>A provider is trusted code, but the paths and arguments it hands the launcher are
/// still validated at the boundary. These tests pin the guards that do not depend on a real game
/// install.</summary>
public sealed class DrgProviderSecurityTests
{
    [Fact]
    public async Task UnsafeRuntimeNameIsRefusedBeforeTouchingTheGame()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var source = new TestIntegrationProvider
        {
            RuntimeFileName = "../outside.dll",
        };
        var integrator = new DrgIntegrator(layout, source: source, codec: TestPakCodec.Instance);

        var plan = async () => await integrator.PlanRuntimeFileAsync(force: false);

        var exception = await plan.Should().ThrowAsync<DrgIntegrationException>();
        exception.Which.Code.Should().Be("drg.provider-invalid");
    }

    [Fact]
    public void UnsafeProviderPakPathIsRefused()
    {
        var normalize = () => DrgIntegrator.NormalizeProviderFile("../../../etc/passwd");

        normalize.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-invalid");
    }

    [Fact]
    public async Task UnsafeProviderLaunchArgumentIsRefused()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var source = new TestIntegrationProvider { LaunchArguments = ["-console"] };
        var integrator = new DrgIntegrator(layout, source: source, codec: TestPakCodec.Instance);
        var game = new DrgGame(layout, null, null, new DrgProfiles(layout), integrator);
        await integrator.RefreshProviderAsync();

        var arguments = () => game.IntegrationLaunchArguments;

        arguments.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-launch-args");
    }

    [Fact]
    public async Task ThrowingProviderIsRefusedBeforeAWrite()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var integrator = new DrgIntegrator(
            layout,
            source: new TestIntegrationProvider { ThrowOnSnapshot = true },
            codec: TestPakCodec.Instance);
        await integrator.RefreshProviderAsync();

        var guard = () => integrator.EnsureProviderUsable();

        guard.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-misconfigured");
    }

    [Fact]
    public async Task RuntimeOwnershipComesFromDescriptorHashNotAnExportCall()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        Directory.CreateDirectory(game);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        Directory.CreateDirectory(Path.GetDirectoryName(layout.RuntimeFile!)!);
        File.WriteAllBytes(layout.RuntimeFile!, [1, 2, 3]);
        var source = new TestIntegrationProvider
        {
            RuntimeBytes = [1, 2, 3],
            RuntimeFileName = "x3daudio1_7.dll",
            ThrowOnExport = true,
        };
        var integrator = new DrgIntegrator(layout, source: source, codec: TestPakCodec.Instance);

        var plan = await integrator.PlanRuntimeFileAsync(force: false);

        plan.Should().NotBeNull();
        plan!.Install.Should().BeFalse("the descriptor's runtime hash already owns the file");
        plan.ReplaceForeign.Should().BeFalse();
    }
}
