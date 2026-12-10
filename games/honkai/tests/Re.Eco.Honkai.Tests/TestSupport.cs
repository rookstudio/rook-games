using Re.Eco.Honkai;
using Re.Testing;

namespace Re.Eco.Honkai.Tests;

internal sealed class TestHonkaiPlatform : IHonkaiPlatform
{
    private readonly Dictionary<string, string> _environment =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _registry =
        new(StringComparer.Ordinal);

    public bool IsWindows { get; set; }

    public string? ProgramFiles { get; set; }

    public string? ProgramFilesX86 { get; set; }

    public string? LocalAppData { get; set; }

    public bool StartResult { get; set; } = true;

    public string? StartError { get; set; }

    public List<HonkaiProcessRequest> Started { get; } = [];

    public TestHonkaiPlatform SetEnvironment(string name, string? value)
    {
        if (value is null)
            _environment.Remove(name);
        else
            _environment[name] = value;
        return this;
    }

    public TestHonkaiPlatform SetRegistry(string keyPath, string? installLocation)
    {
        _registry[keyPath] = installLocation;
        return this;
    }

    public string? GetEnvironmentVariable(string name) =>
        _environment.TryGetValue(name, out var value) ? value : null;

    public bool MachineRegistryKeyExists(string keyPath) => _registry.ContainsKey(keyPath);

    public string? ReadMachineRegistryString(string keyPath, string valueName) =>
        _registry.TryGetValue(keyPath, out var value) ? value : null;

    public HonkaiProcessStart Start(HonkaiProcessRequest request)
    {
        Started.Add(request);
        return new HonkaiProcessStart(StartResult, StartError);
    }
}

internal sealed class TempTree : IDisposable
{
    public string Root { get; } = Path.Combine(
        Path.GetTempPath(), "re-honkai-tests", Guid.NewGuid().ToString("n"));

    public TempTree() => Directory.CreateDirectory(Root);

    public string Install(
        string version = "9.1.0",
        long executableBytes = 128 * 1024,
        string appInfo = "miHoYo\nbh3_global",
        string config = "")
    {
        var root = Path.Combine(Root, "Honkai Impact 3rd glb", "Games");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "BH3_Data"));
        if (executableBytes >= 0)
        {
            var executable = Path.Combine(root, "BH3.exe");
            using var stream = File.Create(executable);
            stream.SetLength(executableBytes);
        }

        if (config.Length == 0)
        {
            config = "[General]\r\n"
                + "game_version = " + version + "\r\n"
                + "channel = 1\r\n"
                + "sub_channel = 1\r\n"
                + "cps = bilibili\r\n"
                + "sdk_version = 5.3.0\r\n";
        }

        File.WriteAllText(Path.Combine(root, "config.ini"), config);
        File.WriteAllText(Path.Combine(root, "BH3_Data", "app.info"), appInfo);
        return root;
    }

    public string EmptyInstall()
    {
        var root = Path.Combine(Root, "empty-install");
        Directory.CreateDirectory(root);
        return root;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover temp tree is not a test failure.
        }
    }
}

internal static class Wait
{
    public static T Sync<T>(this Task<T> task) => task.GetAwaiter().GetResult();
}
