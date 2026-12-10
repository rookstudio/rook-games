using System.Text;
using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14ClientFilesTests
{
    [Fact]
    public async Task RecordsTheRunningClientAndReleasesItOnDispose()
    {
        var root = TestRoot.New();
        try
        {
            var server = new TestContentServer(
            [
                ("Resources/Prototypes/a.yml", Encoding.UTF8.GetBytes("a")),
            ]);
            var store = new SS14ContentStore(server.Client(), new SS14ContentOptions
            {
                Root = Path.Combine(root, "ss14"),
                RunningProbe = (pid, _) => pid == Environment.ProcessId,
            });
            var install = await store.InstallAsync(server.Build(), "298.0.0", allowDownload: true);

            using (var files = new ContentDbFileApi(store.DatabasePath, install.Version.Id))
            {
                files.AllFiles.Should().Contain("Resources/Prototypes/a.yml");
                files.TryOpen("Resources/Prototypes/a.yml", out var stream).Should().BeTrue();
                stream.Should().NotBeNull();
                stream!.Dispose();

                var running = await store.RunningClientsAsync();
                running.Should().ContainSingle();
                running[0].ProcessId.Should().Be(Environment.ProcessId);
                running[0].VersionId.Should().Be(install.Version.Id);
            }

            (await store.RunningClientsAsync()).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
