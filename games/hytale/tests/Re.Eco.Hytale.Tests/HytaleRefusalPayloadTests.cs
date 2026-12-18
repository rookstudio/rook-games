using FluentAssertions;
using Re.Eco.Hytale;
using Re.Module.Hytale;
using Re.Module.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed partial class HytaleModuleTests
{
    [Fact]
    public async Task MirrorNoneRefusalsExposeTypedNextWithoutCommandProse()
    {
        var root = TestTree.NewRoot();
        try
        {
            await using var host = await StartAsync(root, gameDirectory: null);

            var install = await host.RunAsync(
                "--json", "hytale", "install", "--mirror", "auto", "--allow-download");
            install.Succeeded.Should().BeFalse();
            var installError = Error(install.StandardOutput);
            installError.GetProperty("code").GetString().Should().Be("hytale.mirror-none");
            installError.GetProperty("message").GetString().Should()
                .NotContain("rl ").And.NotContain("Run:");
            Payload(install.StandardOutput).GetProperty("next").GetString()
                .Should().Be("rl hytale mirror add");

            var check = await host.RunAsync(
                "--json", "hytale", "mirror", "check", "--allow-network");
            check.Succeeded.Should().BeFalse();
            var checkError = Error(check.StandardOutput);
            checkError.GetProperty("code").GetString().Should().Be("hytale.mirror-none");
            checkError.GetProperty("message").GetString().Should()
                .NotContain("rl ").And.NotContain("Run:");
            Payload(check.StandardOutput).GetProperty("next").GetString()
                .Should().Be("rl hytale mirror add");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AccountMissingRefusalExposesTypedNextWithoutCommandProse()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaHome = Path.Combine(root, "jre");
            TestTree.Java(javaHome);
            await using var host = await StartAsync(
                root, game, accounts: new TestAccounts());
            var setup = await host.RunAsync(
                "hytale", "setup", "--name", "Player",
                "--java", HytaleLayout.JavaIn(javaHome));
            setup.Succeeded.Should().BeTrue(setup.StandardOutput + setup.StandardError);

            var run = await host.RunAsync("--json", "hytale", "play", "--online");

            run.Succeeded.Should().BeFalse();
            var error = Error(run.StandardOutput);
            error.GetProperty("code").GetString().Should().Be("hytale.account-missing");
            error.GetProperty("message").GetString().Should()
                .NotContain("rl ").And.NotContain("Run:");
            var payload = Payload(run.StandardOutput);
            payload.GetProperty("next").GetString().Should().Be("rl account login hytale");
            payload.GetProperty("online").GetBoolean().Should().BeTrue();
            payload.GetProperty("launch").GetString().Should().Be("refused");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task JavaIncompatibleRefusalExposesTypedNextWithoutCommandProse()
    {
        var root = TestTree.NewRoot();
        try
        {
            var game = Path.Combine(root, "game");
            TestTree.Client(game);
            var javaExecutable = Path.Combine(root, "java21", "bin", "java");
            Directory.CreateDirectory(Path.GetDirectoryName(javaExecutable)!);
            await File.WriteAllTextAsync(javaExecutable, string.Empty);
            await using var host = await StartAsync(root, game, javaMajor: 21);
            var setup = await host.RunAsync(
                "hytale", "setup", "--name", "Player", "--java", javaExecutable);
            setup.Succeeded.Should().BeTrue(setup.StandardOutput + setup.StandardError);

            var run = await host.RunAsync("--json", "hytale", "play", "--allow-launch");

            run.Succeeded.Should().BeFalse();
            var error = Error(run.StandardOutput);
            error.GetProperty("code").GetString().Should().Be("hytale.java.incompatible");
            error.GetProperty("message").GetString().Should()
                .NotContain("rl ").And.NotContain("Run:");
            var payload = Payload(run.StandardOutput);
            payload.GetProperty("next").GetString().Should()
                .Be("rl hytale java install --allow-download");
            payload.GetProperty("online").GetBoolean().Should().BeFalse();
            payload.GetProperty("launch").GetString().Should().Be("refused");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
