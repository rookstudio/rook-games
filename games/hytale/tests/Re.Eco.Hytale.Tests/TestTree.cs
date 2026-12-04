using System.Text.Json;
using Re.Module.Testing;
using Re.Platform;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

internal static class TestTree
{
    /// <summary>A probe that never starts a process and reports the given major for files that
    /// exist.</summary>
    public static TestJavaRuntimeProbe Probe(int major = 25) => new()
    {
        OnInspect = (executable, minimum) =>
        {
            var exists = File.Exists(executable);
            return new JavaRuntimeInfo(
                executable,
                exists,
                exists && major >= minimum,
                exists ? major : null,
                exists ? $"Java {major}" : "Java executable was not found.");
        },
    };

    public static string NewRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(), "re-hytale-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        return root;
    }

    public static void Client(string gameDirectory, bool assets = true)
    {
        Directory.CreateDirectory(gameDirectory);
        var client = HytaleLayout.ClientExecutable(gameDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(client)!);
        File.WriteAllText(client, "client");
        if (!assets)
            return;
        var assetsDirectory = HytaleLayout.AssetsDirectory(gameDirectory);
        Directory.CreateDirectory(assetsDirectory);
        File.WriteAllText(Path.Combine(assetsDirectory, "assets.json"), "{}");
    }

    public static void Java(string home) => JavaVersion(home, "25.0.1");

    public static void JavaVersion(string home, string version)
    {
        var executable = HytaleLayout.JavaIn(home);
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(
                executable,
                $"@echo off\r\necho openjdk version \"{version}\" 1>&2\r\n");
            return;
        }
        File.WriteAllText(
            executable,
            $"#!/bin/sh\necho 'openjdk version \"{version}\" 2025-10-21 LTS' 1>&2\n");
        File.SetUnixFileMode(
            executable,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static string Official(string dataRoot, string branch = "release")
    {
        var root = Path.Combine(dataRoot, "Hytale");
        var game = Path.Combine(root, "install", branch, "package", "game", "latest");
        Client(game);
        Java(Path.Combine(root, "install", branch, "package", "jre", "latest"));
        Directory.CreateDirectory(Path.Combine(root, "UserData"));
        return root;
    }

    public static string Hrs(string dataRoot, string branch = "release")
    {
        var root = Path.Combine(dataRoot, "hrs-launcher");
        var game = Path.Combine(root, branch, "package", "game", "latest");
        Client(game);
        Java(Path.Combine(root, "jre"));
        Directory.CreateDirectory(Path.Combine(root, "UserData"));
        return root;
    }

    public static string Hyprism(
        string dataRoot,
        string instanceId,
        string name,
        int build = 72,
        bool official = false)
    {
        var root = Path.Combine(dataRoot, "Hyprism");
        var instance = Path.Combine(root, "Instances", instanceId);
        Client(instance);
        Java(Path.Combine(root, "Jre"));
        Directory.CreateDirectory(Path.Combine(instance, "UserData"));
        File.WriteAllText(
            Path.Combine(instance, "Meta.json"),
            JsonSerializer.Serialize(new
            {
                Id = instanceId,
                Name = name,
                Branch = "release",
                Version = build,
                InstalledVersion = build,
                VersionName = "2026.09.08-e1d69dd",
            }));
        var profiles = Path.Combine(root, "Profiles");
        Directory.CreateDirectory(profiles);
        File.WriteAllText(
            Path.Combine(profiles, "Profiles.json"),
            JsonSerializer.Serialize(new[]
            {
                new
                {
                    Id = Guid.NewGuid().ToString(),
                    UUID = "11111111-1111-4111-8111-111111111111",
                    Name = "HyPlayer",
                    IsOfficial = official,
                },
                new
                {
                    Id = Guid.NewGuid().ToString(),
                    UUID = "22222222-2222-4222-8222-222222222222",
                    Name = "OfficialPlayer",
                    IsOfficial = true,
                },
            }));
        return root;
    }

    public static (HytaleState State, HytaleGame Game, HytaleInstance Instance) Instance(
        string root,
        string? java = null,
        bool ownsData = true)
    {
        var dataRoot = Path.Combine(root, "rook");
        var state = new HytaleState(new InMemoryStore(), dataRoot);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: Path.Combine(root, "game"),
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            Probe(),
            () => false);
        var instance = new HytaleInstance(
            "play",
            "Play",
            "custom",
            Path.Combine(root, "game"),
            ownsData ? state.OwnedUserData("play") : Path.Combine(root, "game", "UserData"),
            ownsData,
            java,
            "release",
            "72",
            null,
            "test");
        state.AddInstanceAsync(instance, select: true).GetAwaiter().GetResult();
        state.AddProfileAsync("Player", null, select: true).GetAwaiter().GetResult();
        return (state, game, instance);
    }
}
