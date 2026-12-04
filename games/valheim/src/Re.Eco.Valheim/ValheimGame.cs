using Re.GameKit;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Valheim;

/// <summary>Read-only discovery for the Steam app, its native executable, the loader and the active
/// profile. The status path never throws when Steam, the app or the loader is absent.</summary>
public sealed class ValheimGame(
    ValheimLayout layout,
    SteamEnvironment? steamEnvironment,
    SteamDiscoveryReport? steamDiscovery,
    BepInExLoader loader,
    ValheimProfiles profiles,
    Func<bool>? isGameRunning = null,
    IProcessQuery? processes = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning
        ?? (processes is null
            ? ValheimProcess.IsRunning
            : () => ProcessProbe.IsRunning(processes, ValheimProcess.Names));

    /// <summary>The launcher and game layout this status reads.</summary>
    public ValheimLayout Layout { get; } = layout;

    /// <summary>The discovered Steam environment, or null when Steam is absent.</summary>
    public SteamEnvironment? Environment { get; } = steamEnvironment;

    /// <summary>What Steam discovery searched, including when no root was found.</summary>
    public SteamDiscoveryReport? Discovery { get; } = steamDiscovery;

    /// <summary>Reads only local manifests, loader files and profile documents.</summary>
    public Task<ValheimStatus> StatusAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var app = AppState();
        var activeName = profiles.EnsureDefaultActive();
        var document = TryReadActive(activeName);
        var summary = profiles.List().FirstOrDefault(profile => string.Equals(
            profile.Name, activeName, StringComparison.Ordinal));
        var loaderState = loader.Inspect();
        var running = _isGameRunning();
        var enabled = document?.Packages.Count(package => package.Enabled) ?? 0;
        var next = Next(app, loaderState, enabled);
        return Task.FromResult(new ValheimStatus(
            Environment is not null,
            Environment?.Root,
            Environment?.ClientState ?? new SteamClientState(
                false, null, "Steam was not found."),
            Environment?.Session ?? SteamSessionState.Unknown("Steam was not found."),
            Environment?.Ownership ?? SteamOwnershipState.Unknown,
            Discovery,
            app,
            loaderState,
            summary,
            enabled,
            running,
            next));
    }

    /// <summary>The native or Windows executable path and runtime label for the install.</summary>
    public ValheimAppState AppState()
    {
        var app = Environment?.FindApp(ValheimSteam.AppId);
        var install = string.IsNullOrWhiteSpace(app?.InstallDirectory)
            ? Layout.GameDirectory
            : app.InstallDirectory;
        var installed = app is { FullyInstalled: true }
            && !string.IsNullOrWhiteSpace(install)
            && Directory.Exists(install);
        if (!installed || string.IsNullOrWhiteSpace(install))
        {
            return new ValheimAppState(
                false,
                install,
                null,
                "unknown",
                app?.InstallState ?? (Environment is null
                    ? SteamInstallState.Unavailable
                    : SteamInstallState.NotInstalled),
                app?.BuildId,
                app?.LastUpdated,
                app?.StateFlags ?? 0);
        }

        var executable = FindExecutable(install);
        var runtime = executable is null
            ? "unknown"
            : executable.EndsWith(ValheimSteam.WindowsExecutable, StringComparison.OrdinalIgnoreCase)
                ? (OperatingSystem.IsWindows() ? "windows" : "proton")
                : OperatingSystem.IsMacOS()
                    ? "macos"
                    : "native";
        return new ValheimAppState(
            true,
            install,
            executable,
            runtime,
            app?.InstallState ?? SteamInstallState.Installed,
            app?.BuildId,
            app?.LastUpdated,
            app?.StateFlags ?? 0);
    }

    /// <summary>The platform executable that exists inside one Steam install directory.</summary>
    public static string? FindExecutable(string installDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(installDirectory);
        var candidates = OperatingSystem.IsWindows()
            ? new[] { ValheimSteam.WindowsExecutable }
            : OperatingSystem.IsMacOS()
                ? [Path.Combine(ValheimSteam.MacBundle, "Contents", "MacOS", "Valheim")]
                : [ValheimSteam.LinuxExecutable, ValheimSteam.WindowsExecutable];
        foreach (var candidate in candidates)
        {
            var path = Path.Combine(installDirectory, candidate);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static string Next(
        ValheimAppState app,
        ValheimLoaderState loader,
        int enabled)
    {
        if (!app.Installed)
            return "Install Valheim in Steam, then run: rl valheim status";
        if (!loader.Installed)
            return "rl valheim loader install --allow-network --allow-write";
        if (enabled == 0)
            return "rl valheim mods install <package> --allow-network --allow-write";
        return "rl valheim play --allow-launch";
    }

    private ValheimProfileDocument? TryReadActive(string name)
    {
        try
        {
            return profiles.Read(name);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or System.Text.Json.JsonException or FileNotFoundException)
        {
            return null;
        }
    }
}
