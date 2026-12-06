namespace Re.Eco.Minecraft.Catalog;

internal static class VersionRange
{
    public static bool Contains(string range, string version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(range);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);

        var trimmed = range.Trim();
        if (trimmed.Length < 2
            || (trimmed[0] is not '[' and not '(')
            || (trimmed[^1] is not ']' and not ')'))
        {
            return VersionStringComparer.Instance.Compare(trimmed, version) == 0;
        }

        var inner = trimmed[1..^1];
        var separator = inner.IndexOf(',', StringComparison.Ordinal);
        if (separator < 0)
        {
            return trimmed[0] == '['
                && trimmed[^1] == ']'
                && VersionStringComparer.Instance.Compare(inner.Trim(), version) == 0;
        }

        var minimum = inner[..separator].Trim();
        var maximum = inner[(separator + 1)..].Trim();

        if (minimum.Length > 0)
        {
            var comparison = VersionStringComparer.Instance.Compare(version, minimum);
            if (comparison < 0 || (comparison == 0 && trimmed[0] == '('))
                return false;
        }

        if (maximum.Length > 0)
        {
            var comparison = VersionStringComparer.Instance.Compare(version, maximum);
            if (comparison > 0 || (comparison == 0 && trimmed[^1] == ')'))
                return false;
        }

        return true;
    }
}

internal sealed class VersionStringComparer : IComparer<string>
{
    public static VersionStringComparer Instance { get; } = new();

    private VersionStringComparer()
    {
    }

    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return -1;
        if (right is null)
            return 1;

        // Calendar-numbered Minecraft versions (26.1, 26.4-snapshot-10, 26.4-pre-3,
        // 26.4-rc-1) need stage- and revision-aware ordering: a plain dotted split compares
        // "10" with "9" as text and puts snapshot 10 before snapshot 9. Releases and loaders
        // keep the dotted fallback.
        if (TryParseYearDrop(left, out var leftVersion)
            && TryParseYearDrop(right, out var rightVersion))
        {
            return CompareYearDrop(leftVersion, rightVersion);
        }

        if (TryParseLegacySnapshot(left, out var leftSnapshot)
            && TryParseLegacySnapshot(right, out var rightSnapshot))
        {
            return CompareLegacySnapshot(leftSnapshot, rightSnapshot);
        }

        return CompareDotted(left, right);
    }

    private static int CompareYearDrop(YearDrop left, YearDrop right)
    {
        var comparison = left.Year.CompareTo(right.Year);
        if (comparison != 0)
            return comparison;
        comparison = left.Drop.CompareTo(right.Drop);
        if (comparison != 0)
            return comparison;
        comparison = left.Hotfix.CompareTo(right.Hotfix);
        if (comparison != 0)
            return comparison;
        comparison = left.Stage.CompareTo(right.Stage);
        if (comparison != 0)
            return comparison;
        return left.Revision.CompareTo(right.Revision);
    }

    private static int CompareLegacySnapshot(LegacySnapshot left, LegacySnapshot right)
    {
        var comparison = left.Year.CompareTo(right.Year);
        if (comparison != 0)
            return comparison;
        comparison = left.Week.CompareTo(right.Week);
        return comparison != 0 ? comparison : left.Revision.CompareTo(right.Revision);
    }

    private static int CompareDotted(string left, string right)
    {
        var leftParts = left.Split('.');
        var rightParts = right.Split('.');

        for (var index = 0; index < Math.Max(leftParts.Length, rightParts.Length); index++)
        {
            var leftPart = index < leftParts.Length ? leftParts[index] : "0";
            var rightPart = index < rightParts.Length ? rightParts[index] : "0";

            int comparison;
            if (int.TryParse(leftPart, out var leftNumber)
                && int.TryParse(rightPart, out var rightNumber))
            {
                comparison = leftNumber.CompareTo(rightNumber);
            }
            else
            {
                comparison = string.Compare(leftPart, rightPart, StringComparison.Ordinal);
            }

            if (comparison != 0)
                return comparison;
        }

        return 0;
    }

    private static bool TryParseYearDrop(string value, out YearDrop version)
    {
        version = default;
        var dash = value.IndexOf('-', StringComparison.Ordinal);
        var head = dash < 0 ? value : value[..dash];
        var suffix = dash < 0 ? null : value[(dash + 1)..];
        var parts = head.Split('.');
        if (parts.Length is < 2 or > 3
            || parts[0].Length != 2
            || !int.TryParse(parts[0], out var year)
            || !int.TryParse(parts[1], out var drop)
            || (parts.Length == 3 && !int.TryParse(parts[2], out _)))
            return false;

        var hotfix = parts.Length == 3 ? int.Parse(parts[2]) : 0;
        if (suffix is null)
        {
            version = new YearDrop(year, drop, hotfix, StageRelease, 0);
            return true;
        }

        if (TryReadRevision(suffix, "rc-", out var revision))
            version = new YearDrop(year, drop, hotfix, StageReleaseCandidate, revision);
        else if (TryReadRevision(suffix, "pre-", out revision))
            version = new YearDrop(year, drop, hotfix, StagePreRelease, revision);
        else if (TryReadRevision(suffix, "snapshot-", out revision))
            version = new YearDrop(year, drop, hotfix, StageSnapshot, revision);
        else
            return false;
        return true;
    }

    private static bool TryReadRevision(string value, string prefix, out int revision)
    {
        revision = 0;
        return value.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(value.AsSpan(prefix.Length), out revision)
            && revision > 0;
    }

    private static bool TryParseLegacySnapshot(string value, out LegacySnapshot snapshot)
    {
        snapshot = default;
        if (value.Length < 6
            || value[^1] is not (>= 'a' and <= 'z')
            || value[2] != 'w'
            || !int.TryParse(value.AsSpan(0, 2), out var year)
            || !int.TryParse(value.AsSpan(3, value.Length - 4), out var week))
            return false;
        snapshot = new LegacySnapshot(year, week, value[^1]);
        return true;
    }

    private const int StageSnapshot = 1;
    private const int StagePreRelease = 2;
    private const int StageReleaseCandidate = 3;
    private const int StageRelease = 4;

    private readonly record struct YearDrop(int Year, int Drop, int Hotfix, int Stage, int Revision);

    private readonly record struct LegacySnapshot(int Year, int Week, char Revision);
}
