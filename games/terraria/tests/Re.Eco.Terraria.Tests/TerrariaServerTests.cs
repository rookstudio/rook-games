using FluentAssertions;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaServerTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-server", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ConfigRedactsPasswordsAndReportsAWorld()
    {
        var install = Path.Combine(_root, "tModLoader");
        Directory.CreateDirectory(install);
        File.WriteAllText(
            Path.Combine(install, "serverconfig.txt"),
            "world=Worlds/Test.wld\nport=7777\npassword=secret\n");

        var config = TerrariaServer.Read(
            TerrariaLayout.FromDataRoot(Path.Combine(_root, "save")),
            install);

        config.HasWorld.Should().BeTrue();
        config.Values["port"].Should().Be("7777");
        config.Values["password"].Should().Be("<redacted>");
        config.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void MissingConfigAndEntrypointAreExplicit()
    {
        var config = TerrariaServer.Read(
            TerrariaLayout.FromDataRoot(Path.Combine(_root, "save")),
            Path.Combine(_root, "missing"));
        config.File.Should().BeNull();
        config.Warnings.Should().NotBeEmpty();
        TerrariaServer.Command(Path.Combine(_root, "missing")).Should().BeNull();
    }

    [Fact]
    public void CommandFindsTheInstalledServerEntrypoint()
    {
        var install = Path.Combine(_root, "tModLoader");
        Directory.CreateDirectory(install);
        var script = Path.Combine(install, "start-tModLoaderServer.sh");
        File.WriteAllText(script, "#!/bin/sh\n");
        TerrariaServer.Command(install).Should().Be(script);
    }

    [Fact]
    public void CommandFindsTheWindowsBatchScriptAndPrefersItOnWindows()
    {
        var install = Path.Combine(_root, "tModLoader");
        Directory.CreateDirectory(install);
        var batch = Path.Combine(install, "start-tModLoaderServer.bat");
        File.WriteAllText(batch, "@echo off\n");

        TerrariaServer.Command(install, windows: true).Should().Be(batch);
        TerrariaServer.Command(install, windows: false).Should().Be(batch,
            "a distribution that ships only the batch file is still a usable entrypoint");

        var shell = Path.Combine(install, "start-tModLoaderServer.sh");
        File.WriteAllText(shell, "#!/bin/sh\n");
        TerrariaServer.Command(install, windows: true).Should().Be(batch);
        TerrariaServer.Command(install, windows: false).Should().Be(shell);
    }
}
