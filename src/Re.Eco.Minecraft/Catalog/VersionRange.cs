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
}
