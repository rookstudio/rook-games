using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Eco.Drg;
using UAssetAPI;

namespace Re.Module.Drg.Tests;

internal static class DrgTestHost
{
    public static (DrgOperations Operations, DrgMods Mods, DrgLayout Layout) Create(
        string root,
        Func<bool> running)
    {
        var layout = DrgLayout.Create(Path.Combine(root, "state"), null);
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        var integrator = new DrgIntegrator(layout, running, source: new TestIntegrationSource(), codec: TestPakCodec.Instance);
        var mods = new DrgMods(layout, profiles, integrator, new HttpClient(), running);
        var game = new DrgGame(layout, null, null, profiles, integrator, running);
        var launch = new DrgLaunch(game, null, running);
        return (new DrgOperations(game, profiles, mods, integrator, launch, null), mods, layout);
    }

    public static string CreatePak(string directory, string name = "Test.pak")
    {
        var path = Path.Combine(directory, name);
        using var stream = File.Create(path);
        var writer = new PakBuilder()
            .Compression([PakCompression.Zlib])
            .Writer(stream, PakVersion.V11, "../../../");
        writer.WriteFile("FSD/Content/Test/Test.uasset", [1, 2, 3]);
        writer.WriteFile("FSD/Content/Test/Test.uexp", [4, 5]);
        writer.WriteIndex();
        return path;
    }

    internal sealed class TempLayout : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "rook-drg-tests", Guid.NewGuid().ToString("n"));

        public TempLayout() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temp directory is not a test failure.
            }
        }
    }

    internal sealed class NoContext : IExecutionContext
    {
        public static readonly NoContext Instance = new();

        public PluginId Caller => new("re.module.drg.tests");

        public ILogger Log { get; } = NullLogger.Instance;

        public IJobs Jobs { get; } = new NoJobs();

        public IPrompt Prompt => throw new NotSupportedException();

        public IServiceProvider Services { get; } = new NoServices();
    }

    private sealed class NoJobs : IJobs
    {
        public Task<T> RunAsync<T>(
            string title,
            Func<IJobContext, CancellationToken, Task<T>> work,
            CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
