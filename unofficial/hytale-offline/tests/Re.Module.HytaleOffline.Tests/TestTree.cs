using System.Text;
using Re.Eco.Hytale;
using Re.Module.Testing;
using Re.Platform;
using Re.Testing;

namespace Re.Module.HytaleOffline.Tests;

internal static class TestTree
{
    public static string Root()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-hytale-offline-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }

    public static string Client(string gameDirectory, bool patchable = true)
    {
        Directory.CreateDirectory(gameDirectory);
        var client = HytaleLayout.ClientExecutable(gameDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(client)!);
        var bytes = new List<byte>();
        if (patchable)
        {
            bytes.AddRange(LengthPrefixed("hytale.com"));
            bytes.AddRange(LengthPrefixed("https://tools."));
            bytes.AddRange(LengthPrefixed("https://sessions."));
            bytes.AddRange(LengthPrefixed("https://api.hytale.com"));
            bytes.AddRange(Frozen("hytale.com"));
        }
        File.WriteAllBytes(client, [.. bytes]);
        return client;
    }

    public static void Java(string home)
    {
        var executable = HytaleLayout.JavaIn(home);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(executable, "@echo off\r\necho openjdk version \"25.0.1\" 1>&2\r\n");
            return;
        }
        File.WriteAllText(executable, "#!/bin/sh\necho 'openjdk version \"25.0.1\"' 1>&2\n");
        File.SetUnixFileMode(
            executable,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static (HytaleGame Game, HytaleInstance Instance, HytaleProfile Profile) Instance(
        string root)
    {
        var gameDirectory = Path.Combine(root, "game");
        Client(gameDirectory);
        var javaHome = Path.Combine(root, "jre");
        Java(javaHome);
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var instance = state.AddInstanceAsync(
            new HytaleInstance(
                "play",
                "Play",
                "custom",
                gameDirectory,
                state.OwnedUserData("play"),
                true,
                HytaleLayout.JavaIn(javaHome),
                "release",
                "72",
                null,
                "test"),
            select: true).GetAwaiter().GetResult();
        var profile = state.AddProfileAsync("Player", null, select: true)
            .GetAwaiter().GetResult();
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            Probe(),
            () => false);
        return (game, instance, profile);
    }

    public static TestJavaRuntimeProbe Probe() => new()
    {
        OnInspect = (executable, minimum) =>
        {
            var exists = File.Exists(executable);
            return new JavaRuntimeInfo(
                executable,
                exists,
                exists && minimum <= 25,
                exists ? 25 : null,
                exists ? "Java 25" : "missing");
        },
    };

    internal static byte[] LengthPrefixed(string value)
    {
        var result = new byte[4 + value.Length * 2];
        result[0] = checked((byte)value.Length);
        for (var index = 0; index < value.Length; index++)
        {
            result[4 + index * 2] = (byte)value[index];
            result[4 + index * 2 + 1] = 0;
        }
        return result;
    }

    internal static byte[] Frozen(string value)
    {
        var utf16 = Encoding.Unicode.GetBytes(value);
        var result = new byte[4 + utf16.Length - 1];
        BitConverter.TryWriteBytes(result.AsSpan(0, 4), value.Length);
        utf16.AsSpan(0, utf16.Length - 1).CopyTo(result.AsSpan(4));
        return result;
    }
}
