using Re.Product;

namespace Re.Eco.Honkai;

/// <summary>Read-only integrity of the declared install shape. Verification never fetches bytes or
/// writes anything; repair delegates to the official launcher because Rook does not own the patch
/// transport. Findings use the stable <c>missing</c>, <c>mismatch</c> and <c>unreadable</c> kinds.</summary>
public sealed class HonkaiClientVerify(
    HonkaiDiscovery discovery,
    IHonkaiPlatform platform) : IGameVerify
{
    private const int Checks = 6;

    private readonly HonkaiDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly IHonkaiPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));

    /// <inheritdoc />
    public string GameId => HonkaiIdentity.EcosystemId;

    /// <inheritdoc />
    public async Task<GameVerifyResult> VerifyAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Honkai Impact 3rd was not found. Point Rook at the install with: "
                + "rl honkai setup --game-dir \"<install root>\"");
        return Inspect(instanceId, install);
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
                "Honkai Impact 3rd was not found. Point Rook at the install with: "
                + "rl honkai setup --game-dir \"<install root>\"");

        if (install.IsSteam)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                "Steam owns this Honkai Impact 3rd install. Use Steam's \"Verify integrity of "
                + $"game files\", or run: {HonkaiIdentity.ExternalUpdateCommand}.");
        }

        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Repairing the Honkai Impact 3rd install needs explicit confirmation.");
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.NotOwned,
            "Rook does not implement Honkai Impact 3rd's Sophon chunk repair, so it will not write "
            + $"the install. Run: {HonkaiIdentity.ExternalUpdateCommand} and use the official "
            + "launcher's repair, or reinstall the client through HoYoPlay.");
    }

    private GameVerifyResult Inspect(string? instanceId, HonkaiInstall install)
    {
        var findings = new List<GameVerifyFinding>();
        var warnings = new List<string>(install.Warnings);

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
                "Steam owns this Honkai Impact 3rd install and its location is unknown.")
            {
                Findings = findings,
                Warnings = warnings,
            };
        }

        var root = install.Root!;

        // 1. The executable exists and is a real client, not a stub.
        var executable = Path.Combine(root, HonkaiIdentity.ExecutableName);
        if (!File.Exists(executable))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{HonkaiIdentity.ExecutableName} is missing.",
                HonkaiIdentity.ExecutableName));
        }
        else
        {
            try
            {
                var bytes = new FileInfo(executable).Length;
                if (bytes <= HonkaiIdentity.MinimumExecutableBytes)
                {
                    findings.Add(new GameVerifyFinding(
                        "mismatch",
                        $"{HonkaiIdentity.ExecutableName} is {bytes} bytes; the declared minimum "
                        + $"is greater than {HonkaiIdentity.MinimumExecutableBytes} bytes.",
                        HonkaiIdentity.ExecutableName));
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(new GameVerifyFinding(
                    "unreadable",
                    $"{HonkaiIdentity.ExecutableName} could not be inspected: {exception.Message}",
                    HonkaiIdentity.ExecutableName));
            }
        }

        // 2. The data folder is part of the declared layout.
        if (!Directory.Exists(Path.Combine(root, HonkaiIdentity.DataDirectoryName)))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{HonkaiIdentity.DataDirectoryName}/ is missing.",
                HonkaiIdentity.DataDirectoryName));
        }

        // 3. config.ini is readable and its [General] section parses.
        HonkaiConfig? config = null;
        var configPath = Path.Combine(root, HonkaiIdentity.ConfigFileName);
        if (!File.Exists(configPath))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{HonkaiIdentity.ConfigFileName} is missing.",
                HonkaiIdentity.ConfigFileName));
        }
        else if (!HonkaiConfig.TryReadFile(configPath, out config, out var error))
        {
            findings.Add(new GameVerifyFinding(
                "unreadable",
                error ?? $"{HonkaiIdentity.ConfigFileName} could not be read.",
                HonkaiIdentity.ConfigFileName));
        }

        // 4. The version is present; any x.y or x.y.z string is accepted as written.
        if (config is not null && string.IsNullOrWhiteSpace(config.GameVersion))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{HonkaiIdentity.ConfigFileName} has no [General] game_version.",
                HonkaiIdentity.ConfigFileName));
        }

        // 5. app.info is exactly two lines; a mismatch is evidence, not a failed claim about bytes.
        var appInfo = Path.Combine(
            root,
            HonkaiIdentity.DataDirectoryName,
            HonkaiIdentity.AppInfoFileName);
        if (!File.Exists(appInfo))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                $"{HonkaiIdentity.DataDirectoryName}/{HonkaiIdentity.AppInfoFileName} is missing.",
                $"{HonkaiIdentity.DataDirectoryName}/{HonkaiIdentity.AppInfoFileName}"));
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
                        $"{HonkaiIdentity.DataDirectoryName}/{HonkaiIdentity.AppInfoFileName} "
                        + $"has {lines.Length} line(s); the documented document has exactly two "
                        + "non-empty lines.",
                        $"{HonkaiIdentity.DataDirectoryName}/{HonkaiIdentity.AppInfoFileName}"));
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                findings.Add(new GameVerifyFinding(
                    "unreadable",
                    $"{HonkaiIdentity.DataDirectoryName}/{HonkaiIdentity.AppInfoFileName} could "
                    + $"not be read: {exception.Message}",
                    $"{HonkaiIdentity.DataDirectoryName}/{HonkaiIdentity.AppInfoFileName}"));
            }
        }

        // 6. The user-data folder is outside the install and created on first run: a warning only.
        var userData = string.IsNullOrWhiteSpace(_platform.LocalAppData)
            ? null
            : HonkaiIdentity.UserDataRoot(_platform.LocalAppData);
        if (userData is { Length: > 0 } && !Directory.Exists(userData))
        {
            warnings.Add(
                $"The user-data folder '{userData}' does not exist yet; the game creates it on "
                + "first launch.");
        }

        var missing = findings.Count(finding => finding.Kind == "missing");
        var complete = findings.Count == 0;
        return new GameVerifyResult(
            GameId,
            instanceId,
            complete,
            Checks,
            missing,
            0,
            complete
                ? $"Honkai Impact 3rd at '{root}' declares every checked file"
                    + (config?.GameVersion is { Length: > 0 } version
                        ? $"; local version {version}."
                        : ".")
                : $"Honkai Impact 3rd at '{root}' has {findings.Count} issue(s) across "
                    + $"{Checks} declared checks.")
        {
            Findings = findings,
            Warnings = warnings,
        };
    }
}
