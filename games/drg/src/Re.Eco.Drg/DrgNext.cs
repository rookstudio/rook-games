using Re.Product;

namespace Re.Eco.Drg;

/// <summary>Chooses the one command a person should run next from local DRG facts alone. The prose
/// sentence and the typed command share one decision, so a surface never parses the other.</summary>
public static class DrgNext
{
    private enum Step
    {
        Running,
        NotInstalled,
        MissingMainPak,
        Foreign,
        Invalid,
        MissingRuntimeFile,
        NoMods,
        AuditErrors,
        DisableMods,
        Apply,
        SelectProfile,
        Play,
    }

    /// <summary>The exact next command, when the status names one a surface can dispatch without
    /// parsing prose. A running game, a missing external install and an unmanaged integration stay
    /// prose because they need a decision or an action outside the launcher.</summary>
    public static LauncherNextCommand? TypedCommand(
        DrgStatus status,
        bool providerAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(status);
        return Typed(Decide(
            status.App,
            status.ActiveProfile,
            status.EnabledMods,
            status.Integration,
            status.Running,
            status.RuntimeFilePresent,
            status.Audit,
            providerAvailable));
    }

    /// <summary>Plans the next step from the same facts <see cref="TypedCommand"/> reads.</summary>
    public static string Command(DrgStatus status, bool providerAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(status);
        return Command(
            status.App,
            status.ActiveProfile,
            status.EnabledMods,
            status.Integration,
            status.Running,
            status.RuntimeFilePresent,
            status.Audit,
            providerAvailable);
    }

    /// <summary>Plans the next step from the same facts <see cref="TypedCommand"/> reads.</summary>
    public static string Command(
        DrgAppState app,
        DrgProfileSummary? profile,
        int enabled,
        DrgIntegrationState integration,
        bool running,
        bool runtimePresent,
        DrgAuditReport? audit,
        bool providerAvailable = true) =>
        Prose(Decide(
            app, profile, enabled, integration, running, runtimePresent, audit, providerAvailable));

    private static Step Decide(
        DrgAppState app,
        DrgProfileSummary? profile,
        int enabled,
        DrgIntegrationState integration,
        bool running,
        bool runtimePresent,
        DrgAuditReport? audit,
        bool providerAvailable)
    {
        if (running)
            return Step.Running;
        if (!app.Installed)
            return Step.NotInstalled;
        if (!app.MainPakPresent)
            return Step.MissingMainPak;
        if (integration.Kind == DrgIntegrationKind.Foreign)
            return Step.Foreign;
        if (integration.Kind == DrgIntegrationKind.Invalid)
            return Step.Invalid;
        if (providerAvailable && integration.Installed && !runtimePresent)
            return Step.MissingRuntimeFile;
        if (enabled == 0 && integration.Kind == DrgIntegrationKind.None)
            return Step.NoMods;
        if (audit is { ErrorCount: > 0 })
            return Step.AuditErrors;
        if (enabled == 0 && integration.Installed)
            return Step.DisableMods;
        if (integration.Kind is DrgIntegrationKind.None or DrgIntegrationKind.Stale)
            return Step.Apply;
        if (profile is null)
            return Step.SelectProfile;
        return Step.Play;
    }

    private static string Prose(Step step) => step switch
    {
        Step.Running =>
            "Close Deep Rock Galactic before changing mods or launching another session.",
        Step.NotInstalled =>
            "Install Deep Rock Galactic in Steam, then run: rl drg status",
        Step.MissingMainPak =>
            "The main pak is missing; verify the Steam files, then run: rl drg status",
        Step.Foreign =>
            "Remove the other integration (or use --force), then apply the Rook profile.",
        Step.Invalid => "Run: rl drg mods apply --allow-write --force",
        Step.MissingRuntimeFile =>
            "The external integration is installed without its runtime file; run: "
            + "rl drg mods apply --allow-write",
        Step.NoMods =>
            "rl drg mods add --file <path> (or a URL), then: rl drg mods apply --allow-write",
        Step.AuditErrors => "rl drg mods lint",
        Step.DisableMods => "rl drg mods uninstall --yes",
        Step.Apply => "rl drg mods apply --allow-write",
        Step.SelectProfile => "rl drg profiles use default --yes",
        _ => "rl drg play --allow-launch",
    };

    private static LauncherNextCommand? Typed(Step step) => step switch
    {
        Step.Invalid => new LauncherNextCommand("drg mods apply", ["--allow-write", "--force"]),
        Step.MissingRuntimeFile => new LauncherNextCommand("drg mods apply", ["--allow-write"]),
        Step.NoMods => new LauncherNextCommand("drg mods add", ["--file", "<path>"]),
        Step.AuditErrors => new LauncherNextCommand("drg mods lint", []),
        Step.DisableMods => new LauncherNextCommand("drg mods uninstall", ["--yes"]),
        Step.Apply => new LauncherNextCommand("drg mods apply", ["--allow-write"]),
        Step.SelectProfile => new LauncherNextCommand("drg profiles use", ["default", "--yes"]),
        Step.Play => new LauncherNextCommand("drg play", ["--allow-launch"]),
        _ => null,
    };
}
