using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise;

/// <summary>Starts Sunrise's game binary directly under the platform's process boundary. A selected
/// Microsoft account in <c>rl</c> supplies a read-once session; <c>--offline</c> starts a local
/// profile instead. No sunrise-launcher process is involved.</summary>
internal sealed class SunriseLaunch(
    ISunriseLauncher launcher,
    ISunriseGames? games = null,
    ISunriseSessionSource? sessions = null) : ILaunchable
{
    private readonly ISunriseGames _games = games ?? new SunriseGameLocator();

    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        var resolved = await ResolveAsync(subject, request.Offline, ct).ConfigureAwait(false);
        string? sessionFile = null;
        if (!request.Offline)
        {
            sessionFile = sessions is null
                ? NewSessionPath()
                : (await sessions.ReserveSessionFileAsync(ct).ConfigureAwait(false))?.Path
                    ?? NewSessionPath();
        }
        return new LaunchDescription(
            Executable: resolved.Game.Executable,
            Arguments: ["--resources", resolved.Game.ResourcesDirectory],
            WorkingArea: resolved.Game.Home,
            Areas: new Dictionary<string, string>(StringComparer.Ordinal),
            Secrets: new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            Ownership: ProcessOwnership.Platform,
            Caveat: request.Offline
                ? SunrisePlugin.OfflineLaunchCaveat
                : SunrisePlugin.LaunchCaveat,
            Play: new PlayDescriptor(
                "eco:sunrise",
                "Sunrise",
                resolved.Instance.Id,
                resolved.Instance.Name,
                request.Identity?.Id,
                resolved.Instance.SunriseVersion))
        {
            Environment = EnvironmentFor(request, resolved.Game.Home, sessionFile),
        };
    }

    /// <summary>The non-secret environment the game reads. The session file path is fixed here so
    /// the approved process is exactly what the preview showed; the read-once file itself is
    /// created only when the launch starts.</summary>
    private static Dictionary<string, string> EnvironmentFor(
        LaunchRequest request,
        string home,
        string? sessionFile)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SUNRISE_HOME"] = home,
        };
        if (request.Offline)
        {
            var player = request.Identity?.Id?.Trim();
            environment["SUNRISE_PLAYER_NAME"] = string.IsNullOrEmpty(player)
                ? "Player"
                : player;
        }
        else
        {
            environment["SUNRISE_SESSION_FILE"] = sessionFile ?? NewSessionPath();
        }
        if (Environment.GetEnvironmentVariable("PIPEWIRE_PROPS") is null)
        {
            environment["PIPEWIRE_PROPS"] =
                "{ application.name = \"Sunrise\" media.role = \"Game\" }";
        }
        return environment;
    }

    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(starter);

        // The approved description is the exact process a person consented to. Re-resolve only to
        // prove the subject and its installed files still exist; never rebuild the executable.
        var resolved = await ResolveAsync(subject, request.Offline, ct).ConfigureAwait(false);
        var expected = new[] { "--resources", resolved.Game.ResourcesDirectory };
        if (!string.Equals(approved.Executable, resolved.Game.Executable, StringComparison.Ordinal)
            || !approved.Arguments.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new SunriseLauncherException(
                "Sunrise's installed game changed after the preview. Run the Play again so the "
                + "new process is described and approved.");
        }

        if (!Directory.Exists(resolved.Game.Home))
        {
            throw new SunriseGameException(
                $"Sunrise instance '{resolved.Instance.Id}' has no game folder at "
                + $"'{resolved.Game.Home}'. Create it with: rl sunrise create Sunrise");
        }

        if (!approved.Environment.TryGetValue("SUNRISE_HOME", out var approvedHome)
            || !string.Equals(approvedHome, resolved.Game.Home, StringComparison.Ordinal))
        {
            throw new SunriseLauncherException(
                "Sunrise's home changed after the preview. Run the Play again so the new process "
                + "is described and approved.");
        }

        string? session = null;
        ISunriseSessionFileLease? hostLease = null;
        var legacyWritten = false;
        try
        {
            if (!request.Offline)
            {
                if (!approved.Environment.TryGetValue("SUNRISE_SESSION_FILE", out session)
                    || string.IsNullOrWhiteSpace(session))
                {
                    throw new SunriseLauncherException(
                        "The approved Sunrise launch carried no session file; describe it again.");
                }

                hostLease = sessions is null
                    ? null
                    : await sessions.MaterializeSessionFileAsync(session, ct).ConfigureAwait(false);
                if (hostLease is not null)
                {
                    if (!string.Equals(hostLease.Path, session, StringComparison.Ordinal))
                    {
                        await hostLease.DisposeAsync().ConfigureAwait(false);
                        hostLease = null;
                        throw new SunriseLauncherException(
                            "The host materialized a session file at a different path than the approved launch.");
                    }
                }
                else
                {
                    if (sessions is null)
                    {
                        throw new SunriseLauncherException(
                            "No Mojang session is available for this Sunrise Play. Select an online "
                            + "account with a Minecraft Java session in rl, or pass --offline.");
                    }
                    var platformSession = await sessions.GetAsync(ct).ConfigureAwait(false);
                    if (platformSession is null)
                    {
                        throw new SunriseLauncherException(
                            "No Mojang session is available for this Sunrise Play. Select an online "
                            + "account with a Minecraft Java session in rl, or pass --offline.");
                    }
                    WriteSession(platformSession, session);
                    legacyWritten = true;
                }
            }

            var spec = new ProcessSpec(
                approved.Executable,
                approved.Arguments,
                approved.WorkingArea,
                approved.Areas,
                approved.Environment,
                approved.Secrets,
                WaitForExit: true,
                new Dictionary<string, string>(StringComparer.Ordinal),
                ProcessOwnership.Platform);

            return await starter.StartAsync(spec, ct).ConfigureAwait(false);
        }
        finally
        {
            // A session file is read-once. Whether the game consumed it or never started, it must
            // not outlive this launch. Offline has none.
            if (hostLease is not null)
                await hostLease.DisposeAsync().ConfigureAwait(false);
            if (legacyWritten && session is not null)
                TryDelete(session);
        }
    }

    private async Task<ResolvedSunrise> ResolveAsync(
        EntityRef subject,
        bool offline,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, SunrisePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Sunrise instance.", nameof(subject));

        var instance = await SunriseResolver.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        if (instance.Java is not null)
        {
            throw new SunriseGameException(
                $"'{instance.Name}' is a Minecraft: Java Edition instance, not a Sunrise build. "
                + "Launch it with --kind eco:minecraft/instance.");
        }
        // Imported port/pack folders are local copies owned by this launcher; the source launcher
        // was untouched, and the copy is launched exactly like an own instance.
        if (string.IsNullOrWhiteSpace(instance.Home))
        {
            throw new SunriseLauncherException(
                $"Sunrise instance '{instance.Id}' has no game folder in the launcher's answer.");
        }

        var tag = instance.Version?.Trim();
        if (string.IsNullOrEmpty(tag))
        {
            var versions = await launcher.VersionsAsync(includeAvailable: false, ct)
                .ConfigureAwait(false);
            tag = versions.Selected?.Trim();
        }
        if (string.IsNullOrEmpty(tag))
        {
            throw new SunriseGameException(
                "No Sunrise version is selected. Install one with: rl sunrise install "
                + "--allow-network --allow-write");
        }

        if (sessions is null
            || !await sessions.CanProvideAsync(ct).ConfigureAwait(false))
        {
            throw new SunriseLauncherException(
                offline
                    ? "Offline Sunrise Play still needs a Microsoft account that owns Minecraft: "
                        + "Java Edition. Sign in with an account that proves that ownership, "
                        + "select it for Sunrise, and run Play again: "
                        + SunrisePlugin.LicenseCommand
                    : "Sunrise needs an online Microsoft account that owns Minecraft: Java "
                        + "Edition. Sign in and select it with '" + SunrisePlugin.LicenseCommand
                        + "', then 'rl account use NAME --for sunrise'.");
        }

        return new ResolvedSunrise(instance, _games.Locate(instance, tag));
    }

    private static string NewSessionPath() =>
        Path.Combine(Path.GetTempPath(), "rl-sunrise-sessions", $"{Guid.NewGuid():n}.json");

    private static void WriteSession(SunriseSession session, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Uuid);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.AccessToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.UserType);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["name"] = session.Name,
            ["uuid"] = session.Uuid,
            ["access_token"] = session.AccessToken,
            ["user_type"] = session.UserType,
        };
        if (!string.IsNullOrWhiteSpace(session.Xuid))
            fields["xuid"] = session.Xuid;

        using (var stream = new FileStream(path, options))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(JsonSerializer.Serialize(fields));
        }
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // The game consumed it; a read-once file that is already gone is the successful case.
        }
        catch (UnauthorizedAccessException)
        {
            // Cleanup must never turn into a second failure after the game has already started.
        }
    }

    private sealed record ResolvedSunrise(
        SunriseInstance Instance,
        SunriseGameInstallation Game);
}
