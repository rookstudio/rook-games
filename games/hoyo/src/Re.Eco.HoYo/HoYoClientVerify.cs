using Re.GameKit;
using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>Read-only integrity of one HoYo install. Verification never fetches bytes or writes
/// anything; repair delegates to the official launcher because Rook does not own the patch
/// transport. Findings use the stable <c>missing</c>, <c>mismatch</c> and <c>unreadable</c> kinds,
/// and <see cref="GameVerifyResult.ChecksKind"/> is <c>presence</c>: a HoYo client publishes no
/// per-file manifest, so these numbers are structural checks, not file counts. An optional
/// <see cref="BaselineFile"/> set (recorded with <see cref="FileBaseline"/>) adds real file evidence
/// without pretending the launcher ships one it does not.</summary>
public sealed class HoYoClientVerify(
    HoYoGameDescriptor game,
    HoYoDiscovery discovery,
    IHoYoPlatform platform,
    IReadOnlyList<BaselineFile>? baseline = null) : IGameVerify
{
    private readonly HoYoGameDescriptor _game =
        game ?? throw new ArgumentNullException(nameof(game));
    private readonly HoYoDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly IHoYoPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));
    private readonly IReadOnlyList<BaselineFile>? _baseline = baseline;

    /// <inheritdoc />
    public string GameId => _game.EcosystemId;

    /// <inheritdoc />
    public async Task<GameVerifyResult> VerifyAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                $"{_game.DisplayName} was not found. Point Rook at the install with: "
                + _game.SetupCommand);
        return await InspectAsync(instanceId, install, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                $"{_game.DisplayName} was not found. Point Rook at the install with: "
                + _game.SetupCommand);

        if (install.IsSteam)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                $"Steam owns this {_game.DisplayName} install. Use Steam's \"Verify integrity of "
                + $"game files\", or run: {_game.UpdateCommand}.");
        }

        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                $"Repairing the {_game.DisplayName} install needs explicit confirmation.");
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.NotOwned,
            $"Rook does not implement {_game.DisplayName}'s Sophon chunk repair, so it will not "
            + $"write the install. Run: {_game.UpdateCommand} and use the official launcher's "
            + "repair, or reinstall the client through HoYoPlay.");
    }

    private async Task<GameVerifyResult> InspectAsync(
        string? instanceId,
        HoYoInstall install,
        CancellationToken ct)
    {
        var findings = new List<GameVerifyFinding>();
        var warnings = new List<string>(install.Warnings);
        var checks = 5 + (_game.AppInfoFileName is null ? 0 : 1);

        if (!install.Located)
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                "The Steam uninstall entry does not record an install location, so no file can be "
                + "checked."));
            return new GameVerifyResult(
                GameId,
                instanceId,
                Complete: false,
                Checked: 0,
                Missing: 1,
                Repaired: 0,
                $"Steam owns this {_game.DisplayName} install and its location is unknown.")
            {
                Findings = findings,
                Warnings = warnings,
                ChecksKind = "presence",
            };
        }

        var root = install.Root!;

        // 1. The executable exists and is a real client, not a stub.
        var executable = Path.Combine(root, _game.ExecutableName);
        if (!File.Exists(executable))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{_game.ExecutableName} is missing.",
                _game.ExecutableName));
        }
        else
        {
            try
            {
                var bytes = new FileInfo(executable).Length;
                if (bytes <= _game.MinimumExecutableBytes)
                {
                    findings.Add(new GameVerifyFinding(
                        "mismatch",
                        $"{_game.ExecutableName} is {bytes} bytes; the declared minimum "
                        + $"is greater than {_game.MinimumExecutableBytes} bytes.",
                        _game.ExecutableName));
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(new GameVerifyFinding(
                    "unreadable",
                    $"{_game.ExecutableName} could not be inspected: {exception.Message}",
                    _game.ExecutableName));
            }
        }

        // 2. The data folder is part of the declared layout.
        if (!Directory.Exists(Path.Combine(root, _game.DataDirectoryName)))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{_game.DataDirectoryName}/ is missing.",
                _game.DataDirectoryName));
        }

        // 3. config.ini is readable and its [General] section parses.
        HoYoConfig? config = null;
        var configPath = Path.Combine(root, _game.ConfigFileName);
        if (!File.Exists(configPath))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{_game.ConfigFileName} is missing.",
                _game.ConfigFileName));
        }
        else if (!HoYoConfig.TryReadFile(configPath, out config, out var error))
        {
            findings.Add(new GameVerifyFinding(
                "unreadable",
                error ?? $"{_game.ConfigFileName} could not be read.",
                _game.ConfigFileName));
        }

        // 4. The version is present; any x.y or x.y.z string is accepted as written.
        if (config is not null && string.IsNullOrWhiteSpace(config.GameVersion))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{_game.ConfigFileName} has no [General] game_version.",
                _game.ConfigFileName));
        }

        // 5. The optional vendor document, when this game declares one.
        if (_game.AppInfoFileName is { } appInfoName)
        {
            var relative = $"{_game.DataDirectoryName}/{appInfoName}";
            var appInfo = Path.Combine(root, _game.DataDirectoryName, appInfoName);
            if (!File.Exists(appInfo))
            {
                findings.Add(new GameVerifyFinding("missing", $"{relative} is missing.", relative));
            }
            else
            {
                try
                {
                    var lines = File.ReadAllLines(appInfo);
                    if (lines.Length != 2 || lines.Any(string.IsNullOrWhiteSpace))
                    {
                        findings.Add(new GameVerifyFinding(
                            "mismatch",
                            $"{relative} has {lines.Length} line(s); the documented document has "
                            + "exactly two non-empty lines.",
                            relative));
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    findings.Add(new GameVerifyFinding(
                        "unreadable",
                        $"{relative} could not be read: {exception.Message}",
                        relative));
                }
            }
        }

        // 6. The user-data folder is outside the install and created on first run: a warning only.
        var userData = _game.UserDataRoot(_platform.LocalAppData);
        if (userData is { Length: > 0 } && !Directory.Exists(userData))
        {
            warnings.Add(
                $"The user-data folder '{userData}' does not exist yet; the game creates it on "
                + "first launch.");
        }

        var checkedFiles = checks;
        var missing = findings.Count(finding => finding.Kind == "missing");
        var complete = findings.Count == 0;
        if (_baseline is { Count: > 0 })
        {
            var comparison = await FileBaseline
                .CompareAsync(root, _baseline, ct)
                .ConfigureAwait(false);
            checkedFiles += comparison.Checked;
            missing += comparison.Missing;
            complete &= comparison.Complete;
            findings.AddRange(comparison.Findings.Select(finding =>
                new GameVerifyFinding(finding.Kind, finding.Message, finding.Path)));
        }
        else
        {
            warnings.Add(
                "Verification is presence-only: a HoYo client publishes no per-file manifest, so "
                + "file contents are not attested.");
        }

        return new GameVerifyResult(
            GameId,
            instanceId,
            complete,
            checkedFiles,
            missing,
            0,
            complete
                ? $"{_game.DisplayName} at '{root}' declares every checked file"
                    + (config?.GameVersion is { Length: > 0 } version
                        ? $"; local version {version}."
                        : ".")
                : $"{_game.DisplayName} at '{root}' has {findings.Count} issue(s) across "
                    + $"{checkedFiles} declared checks.")
        {
            Findings = findings,
            Warnings = warnings,
            ChecksKind = "presence",
        };
    }
}
