using FluentAssertions;

namespace Re.Eco.Drg.Tests;

/// <summary>A provider is trusted code, but the paths and arguments it hands the launcher are
/// still validated at the boundary. These tests pin the guards that do not depend on a real game
/// install.</summary>
public sealed class DrgProviderSecurityTests
{
    [Fact]
    public void UnsafeRuntimeNameIsRefusedBeforeTouchingTheGame()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var provider = new UnsafeProvider
        {
            RuntimeFile = [1, 2, 3],
            RuntimeFileName = "../outside.dll",
        };
        var integrator = new DrgIntegrator(layout, provider: () => provider);

        var plan = () => integrator.PlanRuntimeFile(force: false);

        plan.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-invalid");
    }

    [Fact]
    public void UnsafeProviderPakPathIsRefused()
    {
        var normalize = () => DrgIntegrator.NormalizeProviderFile("../../../etc/passwd");

        normalize.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-invalid");
    }

    [Fact]
    public void UnsafeProviderLaunchArgumentIsRefused()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var provider = new UnsafeProvider { LaunchArguments = ["-console"] };
        var integrator = new DrgIntegrator(layout, provider: () => provider);
        var game = new DrgGame(layout, null, null, new DrgProfiles(layout), integrator);

        var arguments = () => game.IntegrationLaunchArguments;

        arguments.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-launch-args");
    }

    [Fact]
    public void ThrowingProviderIsRefusedBeforeAWrite()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), null);
        var integrator = new DrgIntegrator(
            layout, provider: () => new ThrowingProvider());

        var guard = () => integrator.EnsureProviderUsable();

        guard.Should().Throw<DrgIntegrationException>()
            .Which.Code.Should().Be("drg.provider-misconfigured");
    }

    [Fact]
    public void RuntimeOwnershipComesFromBytesNotTheProviderPredicate()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return;
        using var temp = new TempDirectory();
        var game = Path.Combine(temp.Path, "game");
        Directory.CreateDirectory(game);
        var layout = DrgLayout.Create(Path.Combine(temp.Path, "state"), game);
        Directory.CreateDirectory(Path.GetDirectoryName(layout.RuntimeFile!)!);
        File.WriteAllBytes(layout.RuntimeFile!, [1, 2, 3]);
        var provider = new UnsafeProvider
        {
            RuntimeFile = [1, 2, 3],
            RuntimeFileName = "x3daudio1_7.dll",
            Predicate = false,
        };
        var integrator = new DrgIntegrator(layout, provider: () => provider);

        var plan = integrator.PlanRuntimeFile(force: false);

        plan.Should().NotBeNull();
        plan!.Install.Should().BeFalse("the provider's bytes already own the file");
        plan.ReplaceForeign.Should().BeFalse();
    }

    private sealed class ThrowingProvider : IDrgIntegrationProvider
    {
        public IReadOnlyList<DrgAssetEdit> Edits => [];
        public IReadOnlyDictionary<string, byte[]> Files => new Dictionary<string, byte[]>();
        public IReadOnlyList<string> LaunchArguments => [];
        public byte[]? RuntimeFile => throw new InvalidOperationException("provider failure");
        public string RuntimeFileName => "x3daudio1_7.dll";
        public bool IsCurrentRuntimeFile(string path) => false;
    }

    private sealed class UnsafeProvider : IDrgIntegrationProvider
    {
        public IReadOnlyList<DrgAssetEdit> Edits => [];
        public IReadOnlyDictionary<string, byte[]> Files => new Dictionary<string, byte[]>();
        public IReadOnlyList<string> LaunchArguments { get; init; } = [];
        public byte[]? RuntimeFile { get; init; }
        public string RuntimeFileName { get; init; } = "x3daudio1_7.dll";
        public bool Predicate { get; init; }
        public bool IsCurrentRuntimeFile(string path) => Predicate;
    }
}
