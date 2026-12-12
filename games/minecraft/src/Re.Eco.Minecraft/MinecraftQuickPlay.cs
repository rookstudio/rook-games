using System.Globalization;

namespace Re.Eco.Minecraft;

/// <summary>Whether a Minecraft game version reads the Quick Play join flag
/// (<c>--quickPlayMultiplayer</c>).</summary>
/// <remarks>Minecraft 1.20 removed <c>--server</c>/<c>--port</c>; the replacement landed during the
/// 1.20 development cycle, in snapshot <c>23w14a</c>. Starting with 2026 releases Mojang numbers
/// Java Edition as <c>YEAR.DROP[.HOTFIX]</c> (<c>26.1</c>, <c>26.1.1</c>) and names development
/// builds <c>26.4-snapshot-10</c>, <c>26.4-pre-3</c> and <c>26.4-rc-1</c>. Those are all after
/// 1.20, so they must not fall through to the legacy flag pair. A launcher that hands a modern
/// client the removed pair starts the game at its menu and says nothing, so the join flag shape is
/// chosen by the instance's game version rather than by a global setting.</remarks>
internal static class MinecraftQuickPlay
{
    /// <summary>The first snapshot that carried Quick Play (<c>23w14a</c>).</summary>
    private const int FirstSnapshotYear = 23;
    private const int FirstSnapshotWeek = 14;

    /// <summary>The first release that carried Quick Play (<c>1.20</c>).</summary>
    private const int FirstReleaseMajor = 1;
    private const int FirstReleaseMinor = 20;

    /// <summary>The first calendar-numbered release line (2026).</summary>
    private const int FirstYearDropYear = 26;

    /// <summary>The first calendar-numbered preview line: <c>25.4-snapshot-1</c>.</summary>
    private const int FirstYearDropPreviewYear = 25;
    private const int FirstYearDropPreviewDrop = 4;

    /// <summary>True for a legacy release at or after 1.20, a legacy snapshot at or after
    /// <c>23w14a</c>, or any calendar-numbered release or development build in the new scheme.
    /// Anything else — legacy pre-releases, release candidates, alphas, betas and unrecognized
    /// strings — is conservatively false, because a version the launcher cannot place is one it
    /// must not assume reads the new flag.</summary>
    public static bool Supports(string? gameVersion)
    {
        if (string.IsNullOrWhiteSpace(gameVersion))
            return false;

        var version = gameVersion.Trim();
        if (TryParseYearDrop(version, out var year, out var drop, out var development))
        {
            // 25.4 was the first preview named under the new calendar scheme. Releases started
            // with 26.1; previews carry the intended year, so 25.4 is already Quick Play-capable.
            return development
                ? year > FirstYearDropPreviewYear
                    || (year == FirstYearDropPreviewYear && drop >= FirstYearDropPreviewDrop)
                : year >= FirstYearDropYear;
        }

        if (IsPlainRelease(version, out var major, out var minor))
            return Compare(major, minor, FirstReleaseMajor, FirstReleaseMinor) >= 0;

        // A pre-release or release candidate is named on top of the release it precedes. The
        // legacy pair was already removed by 23w14a, so a 1.20 (or later) pre/rc reads Quick Play
        // exactly as its release does. A pre-1.20 pre/rc must keep the pair it still reads.
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        if (dash > 0
            && IsPlainRelease(version[..dash], out var preMajor, out var preMinor)
            && Compare(preMajor, preMinor, FirstReleaseMajor, FirstReleaseMinor) >= 0)
        {
            return true;
        }

        return IsSnapshot(version, out var snapshotYear, out var week)
            && Compare(snapshotYear, week, FirstSnapshotYear, FirstSnapshotWeek) >= 0;
    }

    /// <summary>Parse <c>YY.D[.H]</c>, optionally followed by <c>-snapshot-N</c>,
    /// <c>-pre-N</c> or <c>-rc-N</c>. Legacy versions such as <c>1.20.1</c> use a one-digit
    /// first segment and are deliberately not accepted here.</summary>
    private static bool TryParseYearDrop(
        string value, out int year, out int drop, out bool development)
    {
        year = 0;
        drop = 0;
        development = false;

        var dash = value.IndexOf('-', StringComparison.Ordinal);
        var head = dash < 0 ? value : value[..dash];
        var suffix = dash < 0 ? null : value[(dash + 1)..];
        var parts = head.Split('.');
        if (parts.Length is < 2 or > 3
            || parts[0].Length != 2
            || !TryParseDigits(parts[0], out year)
            || !TryParseDigits(parts[1], out drop))
            return false;
        if (parts.Length == 3 && !TryParseDigits(parts[2], out _))
            return false;
        if (suffix is null)
            return true;

        development = IsNumberedSuffix(suffix, "snapshot-")
            || IsNumberedSuffix(suffix, "pre-")
            || IsNumberedSuffix(suffix, "rc-");
        return development;
    }

    private static bool IsNumberedSuffix(string value, string prefix) =>
        value.StartsWith(prefix, StringComparison.Ordinal)
        && TryParseDigits(value.AsSpan(prefix.Length), out var revision)
        && revision > 0;

    /// <summary>A legacy release is <c>major.minor</c> or <c>major.minor.patch</c> of decimal
    /// digits and nothing else: a suffix means a pre-release or release candidate, which this
    /// refuses.</summary>
    private static bool IsPlainRelease(string value, out int major, out int minor)
    {
        major = 0;
        minor = 0;
        var parts = value.Split('.');
        if (parts.Length is < 2 or > 3
            || !TryParseDigits(parts[0], out major)
            || !TryParseDigits(parts[1], out minor)
            || major is not (0 or 1))
            return false;
        return parts.Length == 2 || TryParseDigits(parts[2], out _);
    }

    /// <summary>A legacy weekly snapshot is <c>YYwWWx</c>, for example <c>23w14a</c>.</summary>
    private static bool IsSnapshot(string value, out int year, out int week)
    {
        year = 0;
        week = 0;
        return value.Length >= 6
            && value[^1] is >= 'a' and <= 'z'
            && value[2] == 'w'
            && TryParseDigits(value.AsSpan(0, 2), out year)
            && TryParseDigits(value.AsSpan(3, value.Length - 4), out week);
    }

    private static bool TryParseDigits(ReadOnlySpan<char> value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);

    private static int Compare(int high, int low, int targetHigh, int targetLow) =>
        high != targetHigh ? high.CompareTo(targetHigh) : low.CompareTo(targetLow);
}
