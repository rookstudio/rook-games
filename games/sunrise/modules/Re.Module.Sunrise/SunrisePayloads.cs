namespace Re.Module.Sunrise;

/// <summary>One Sunrise instance as its list, detail and status panels read it.</summary>
public sealed record SunriseInstanceView(
    string Id,
    string Name,
    string Kind,
    string Home,
    string? Icon,
    string? Group,
    bool Selected,
    string Version,
    string? VersionLabel,
    string? Minecraft,
    string? Loader,
    string? JavaHome,
    int? MemoryMiB,
    string? JvmArguments,
    string? Window,
    long PlayedSeconds,
    long? LastPlayedMilliseconds);

/// <summary>Every Sunrise instance, the instance list's typed read.</summary>
public sealed record SunriseInstanceList(IReadOnlyList<SunriseInstanceView> Instances);

/// <summary>The whole Sunrise readiness snapshot: installation, build, prepared state, selected
/// instance, Play session availability and the next command.</summary>
public sealed record SunriseStatusView(
    string Installation,
    string LauncherVersion,
    string? Build,
    bool Prepared,
    string? SelectedInstanceId,
    string PlaySession,
    string? Next,
    IReadOnlyList<SunriseInstanceView> Instances)
{
    /// <summary>The required unofficial mark, serialized with the rest of the status.</summary>
    public string Notice { get; init; } = SunriseNotices.Unofficial;
}

/// <summary>One Sunrise release and how it relates to this installation.</summary>
public sealed record SunriseVersionView(
    string Tag,
    string? Name,
    string? Date,
    bool Installed,
    bool AvailableHere,
    bool Prerelease,
    bool Selected);

/// <summary>The releases a Sunrise version picker offers, plus the selected one.</summary>
public sealed record SunriseVersionList(
    IReadOnlyList<SunriseVersionView> Versions,
    string? Selected);

/// <summary>Whether Sunrise Play can use an online session, and which account it would use. The
/// id is null when the adapter can prove session availability without resolving the account.</summary>
public sealed record SunriseAccountView(bool OnlineReady, string? AccountId, string Message);

/// <summary>One mod file installed in a Sunrise instance.</summary>
public sealed record SunriseModView(string Title, string Slug, string Version, string Source, string File);

/// <summary>The local pack archives of one Sunrise instance.</summary>
public sealed record SunrisePackList(IReadOnlyList<SunrisePackView> Packs);

/// <summary>The instance an import created, named by the launcher-owned copy rather than the
/// source launcher's record.</summary>
public sealed record SunriseImportView(string Id, string Name, string Kind, string Home);

/// <summary>The mod files of one Sunrise instance.</summary>
public sealed record SunriseModList(string InstanceId, IReadOnlyList<SunriseModView> Mods);

/// <summary>The outcome of a Sunrise install, prepare or setup, with whichever paths and follow-up
/// command that operation produced.</summary>
public sealed record SunriseResultView(
    string Operation,
    string Tag,
    string? Minecraft,
    string? Directory,
    string? Resources,
    string? Next);

/// <summary>The typed outcome of a Sunrise Play preview, launch or refusal.</summary>
public sealed record SunrisePlayView(
    string Instance,
    string Launch,
    bool Preview,
    bool Started,
    int? ExitCode,
    string? Consent,
    string? RefusalCode,
    string? Refusal,
    string? RefusalDetail,
    string? Error,
    string? Diagnostics,
    string? Caveat,
    string? Next,
    IReadOnlyList<string> Warnings);

/// <summary>The resolved Sunrise server command without starting it.</summary>
public sealed record SunriseServerCommandView(string Command, string Build);

/// <summary>The outcome of removing one Sunrise instance record.</summary>
public sealed record SunriseRemoveView(string Instance, bool Removed);
