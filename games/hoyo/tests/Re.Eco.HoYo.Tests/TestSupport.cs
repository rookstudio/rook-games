using Re.Eco.HoYo;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

internal sealed class TestHoYoPlatform : IHoYoPlatform
{
    private readonly Dictionary<string, string> _environment =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> _registry =
        new(StringComparer.Ordinal);

    public bool IsWindows { get; set; }

    public string? ProgramFiles { get; set; }

    public string? ProgramFilesX86 { get; set; }

    public string? LocalAppData { get; set; }

    public string? UserProfile { get; set; }

    public bool StartResult { get; set; } = true;

    public string? StartError { get; set; }

    public List<HoYoProcessRequest> Started { get; } = [];

    public TestHoYoPlatform SetEnvironment(string name, string? value)
    {
        if (value is null)
            _environment.Remove(name);
        else
            _environment[name] = value;
        return this;
    }

    public TestHoYoPlatform SetRegistry(string keyPath, string? installLocation)
    {
        _registry[keyPath] = installLocation;
        return this;
    }

    public string? GetEnvironmentVariable(string name) =>
        _environment.TryGetValue(name, out var value) ? value : null;

    public bool MachineRegistryKeyExists(string keyPath) => _registry.ContainsKey(keyPath);

    public string? ReadMachineRegistryString(string keyPath, string valueName) =>
        _registry.TryGetValue(keyPath, out var value) ? value : null;

    public HoYoProcessStart Start(HoYoProcessRequest request)
    {
        Started.Add(request);
        return new HoYoProcessStart(StartResult, StartError);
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

/// <summary>The descriptor the shared tests exercise. It carries Honkai Impact 3rd's verified values
/// so the same tests that used to run against the game-specific ecosystem now exercise the generic
/// code; the real descriptor facts are asserted by the game module tests.</summary>
internal static class Game
{
    public static readonly HoYoGameDescriptor Descriptor = new()
    {
        EcosystemId = "eco:honkai",
        ModuleId = "honkai",
        DisplayName = "Honkai Impact 3rd",
        BranchBiz = "bh3_global",
        BranchGameId = "5TIVvvcwtM",
        LauncherId = "VYTpXlbWo8",
        ExecutableName = "BH3.exe",
        DataDirectoryName = "BH3_Data",
        ConfigFileName = "config.ini",
        AppInfoFileName = "app.info",
        MinimumExecutableBytes = 64 * 1024,
        DefaultInstallPaths =
        [
            "HoYoPlay/games/Honkai Impact 3rd game",
            "Honkai Impact 3rd glb/Games",
            "Honkai Impact 3rd/Games",
        ],
        ScreenshotDirectoryName = "ScreenShot",
        LogDirectorySegments = ["AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd"],
        CrashDirectorySegments =
            ["AppData", "LocalLow", "miHoYo", "Honkai Impact 3rd", "Crashes"],
        SteamAppId = "1671200",
        SettingsNamespace = "honkai",
        GameDirectoryVariable = "RL_HONKAI_DIR",
        UserDataSegments = ["Low", "miHoYo", "Honkai Impact 3rd"],
    };
}
