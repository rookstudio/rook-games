using Re.Application.Reconciliation;
using Re.Eco.Minecraft;

namespace Re.Module.Minecraft;

/// <summary>One parser for the <c>--allow-sources</c> flag, shared by every Minecraft command.
/// A blank value grants nothing; <c>all</c> grants every declared host; a comma list names exact
/// declared prefixes. A named prefix without its trailing slash is matched to the declared host it
/// names, so a person can paste a host as it appears in help. An undeclared prefix is passed
/// through unchanged: the reconciliation workflow refuses it rather than silently widening it.</summary>
internal static class SourceConsent
{
    /// <summary>Parses a command-line consent value into the reconciliation model. The returned
    /// prefix list is the canonical declared form, so a consent token cannot drift from the host
    /// the ecosystem declared.</summary>
    public static ReconciliationSourceConsent Parse(string? value)
    {
        var tokens = Tokens(value);
        if (tokens.Any(token => string.Equals(token, "all", StringComparison.OrdinalIgnoreCase)))
            return ReconciliationSourceConsent.All;
        if (tokens.Count == 0)
            return ReconciliationSourceConsent.None;
        return new ReconciliationSourceConsent(
            false, tokens.Select(Canonical).Distinct(StringComparer.Ordinal).ToArray());
    }

    /// <summary>The same value in the daemon wire form: <c>all</c>, a comma list of canonical
    /// prefixes, or an empty string for no consent.</summary>
    public static string Wire(string? value)
    {
        var consent = Parse(value);
        if (consent.AllDeclared)
            return "all";
        return string.Join(',', consent.Prefixes);
    }

    /// <summary>True when the value grants at least one source. Used by paths that must choose
    /// between an offline inspection and a keyed network read before a plan exists.</summary>
    public static bool GrantsAny(string? value) => Parse(value) is { } consent
        && (consent.AllDeclared || consent.Prefixes.Count > 0);

    private static IReadOnlyList<string> Tokens(string? value) =>
        (value ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Canonical(string token)
    {
        var match = Layout.Sources.FirstOrDefault(source =>
            string.Equals(source.Prefix, token, StringComparison.OrdinalIgnoreCase)
            || string.Equals(source.Prefix.TrimEnd('/'), token.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase));
        return match?.Prefix ?? token;
    }
}
