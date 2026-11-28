namespace Re.Eco.Sunrise;

/// <summary>One Sunrise instance managed by rl or present in a legacy launcher record.</summary>
/// <param name="Id">Stable instance id.</param>
/// <param name="Name">Display name.</param>
/// <param name="Kind">The instance kind: <c>default</c>, <c>own</c>, <c>port</c> or <c>pack</c>.</param>
/// <param name="Home">The instance's game folder.</param>
/// <param name="Icon">A texture name, a colour, or null.</param>
/// <param name="Group">Sidebar group, or null.</param>
/// <param name="Selected">Whether Play starts this instance by default.</param>
/// <param name="Version">A pinned Sunrise tag, or null when it follows latest.</param>
/// <param name="VersionLabel">The human label of <paramref name="Version"/>.</param>
/// <param name="Java">Set when the instance runs Minecraft: Java Edition instead of Sunrise.</param>
/// <param name="PlayedSeconds">Seconds recorded for this instance.</param>
/// <param name="LastPlayedMilliseconds">Unix milliseconds of the last run, or null.</param>
public sealed record SunriseInstance(
    string Id,
    string Name,
    string Kind,
    string Home,
    string? Icon,
    string? Group,
    bool Selected,
    string? Version,
    string? VersionLabel,
    SunriseJava? Java,
    long PlayedSeconds,
    long? LastPlayedMilliseconds)
{
    /// <summary>The version label a person should read; a pinless instance follows latest.</summary>
    public string SunriseVersion => VersionLabel ?? Version ?? "latest";
}

/// <summary>The Java half of a legacy Sunrise launcher record, when it is a Minecraft: Java Edition
/// instance rather than a Sunrise instance.</summary>
public sealed record SunriseJava(
    string Minecraft,
    string? Home,
    uint? MemoryMiB,
    string JvmArguments,
    string? Window,
    string? LoaderKind,
    string? LoaderVersion)
{
    /// <summary>The loader as one human token, or null when the instance is vanilla.</summary>
    public string? Loader => LoaderKind is null
        ? null
        : string.IsNullOrWhiteSpace(LoaderVersion) ? LoaderKind : $"{LoaderKind} {LoaderVersion}";
}

/// <summary>One Sunrise release the installer knows about.</summary>
/// <param name="Tag">Release tag.</param>
/// <param name="Name">Release name, when the available list supplied one.</param>
/// <param name="Date">Publication date, when the available list supplied one.</param>
/// <param name="Installed">Whether the release is installed.</param>
/// <param name="AvailableHere">Whether a build exists for this platform.</param>
/// <param name="Prerelease">Whether the release is a pre-release.</param>
public sealed record SunriseVersion(
    string Tag,
    string? Name,
    string? Date,
    bool Installed,
    bool AvailableHere,
    bool Prerelease);

/// <summary>The installed or available releases, plus the version the selected instance resolves.</summary>
public sealed record SunriseVersions(
    IReadOnlyList<SunriseVersion> Entries,
    string? Selected);

/// <summary>A legacy Sunrise launcher account record.</summary>
public sealed record SunriseAccount(
    string Name,
    string Uuid,
    bool Selected,
    string AuthenticationState,
    string? AuthenticationMessage);

/// <summary>Account metadata; tokens never cross this boundary.</summary>
public sealed record SunriseAccounts(
    IReadOnlyList<SunriseAccount> Accounts,
    bool SignInConfigured,
    bool Owner);

/// <summary>One entry the Sunrise mod browser installed in an instance.</summary>
public sealed record SunriseMod(
    string Title,
    string Version,
    string Source,
    string Slug,
    string File,
    string? Checksum,
    string? Kind);

/// <summary>Everything the read-only status command needs, gathered from local state.</summary>
public sealed record SunriseStatus(
    string LauncherPath,
    string LauncherVersion,
    IReadOnlyList<SunriseInstance> Instances,
    SunriseVersions Versions,
    SunriseAccounts Accounts,
    bool Prepared = false)
{
    /// <summary>The selected instance, or null when no instance is selected.</summary>
    public SunriseInstance? SelectedInstance =>
        Instances.FirstOrDefault(instance => instance.Selected);
}
