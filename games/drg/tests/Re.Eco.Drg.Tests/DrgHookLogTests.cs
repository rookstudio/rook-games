using FluentAssertions;

namespace Re.Eco.Drg.Tests;

public sealed class DrgHookLogTests
{
    [Fact]
    public void MissingLogWarnsOnlyWhenIntegrationIsInstalled()
    {
        DrgHookLog.Inspect(null, false).Status.Should().Be(DrgCheckStatus.Pass);
        DrgHookLog.Inspect(null, true).Status.Should().Be(DrgCheckStatus.Warning);
    }

    [Fact]
    public void InitializedLogIsHealthy()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "mint_hook.log");
        File.WriteAllText(path, "2026-12-05T00:00:00Z INFO hook: hook initialized\n");
        DrgHookLog.Inspect(path, true).Status.Should().Be(DrgCheckStatus.Pass);
    }

    [Fact]
    public void ErrorLogIsAFailure()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "mint_hook.log");
        File.WriteAllText(path, "ERROR hook: failed to resolve UFunctionBind\n");
        var state = DrgHookLog.Inspect(path, true);
        state.Status.Should().Be(DrgCheckStatus.Fail);
        state.Detail.Should().Contain("failed");
    }
}
