namespace Re.Eco.Drg;

/// <summary>The normalized published approval category a mod.io DRG entry declares. Only the
/// game's Approval Category tags map here; type tags such as Auto-Verified or requested
/// categories such as [AimedForVerified] do not. Unknown is the honest answer when no tag, an
/// unrecognized tag, or conflicting tags were read.</summary>
public enum DrgModApproval
{
    /// <summary>No single known approval category was published or recorded.</summary>
    Unknown = 0,

    /// <summary>mod.io tag <c>Verified</c>.</summary>
    Verified = 1,

    /// <summary>mod.io tag <c>Approved</c>.</summary>
    Approved = 2,

    /// <summary>mod.io tag <c>Sandbox</c>.</summary>
    Sandbox = 3,
}

/// <summary>Maps mod.io tag names to the normalized approval category and stable persisted
/// tokens. It never guesses from type tags, file contents, the Mint integration or local state.</summary>
public static class DrgModApprovalTags
{
    /// <summary>The stable persisted token for <see cref="DrgModApproval.Unknown"/>.</summary>
    public const string UnknownToken = "unknown";

    /// <summary>The stable persisted token for <see cref="DrgModApproval.Verified"/>.</summary>
    public const string VerifiedToken = "verified";

    /// <summary>The stable persisted token for <see cref="DrgModApproval.Approved"/>.</summary>
    public const string ApprovedToken = "approved";

    /// <summary>The stable persisted token for <see cref="DrgModApproval.Sandbox"/>.</summary>
    public const string SandboxToken = "sandbox";

    /// <summary>Normalizes mod.io tag names. A missing list, no approval-category tag, only other
    /// tags, or contradictory approval-category tags all produce Unknown.</summary>
    public static DrgModApproval FromTags(IEnumerable<string?>? tags)
    {
        if (tags is null)
            return DrgModApproval.Unknown;
        var found = DrgModApproval.Unknown;
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            var value = raw.Trim();
            DrgModApproval candidate;
            if (string.Equals(value, "Verified", StringComparison.OrdinalIgnoreCase))
                candidate = DrgModApproval.Verified;
            else if (string.Equals(value, "Approved", StringComparison.OrdinalIgnoreCase))
                candidate = DrgModApproval.Approved;
            else if (string.Equals(value, "Sandbox", StringComparison.OrdinalIgnoreCase))
                candidate = DrgModApproval.Sandbox;
            else
                continue;
            if (found != DrgModApproval.Unknown && found != candidate)
                return DrgModApproval.Unknown;
            found = candidate;
        }
        return found;
    }

    /// <summary>The stable lowercase token stored in profiles, provider caches and entry facts.</summary>
    public static string Token(DrgModApproval approval) => approval switch
    {
        DrgModApproval.Verified => VerifiedToken,
        DrgModApproval.Approved => ApprovedToken,
        DrgModApproval.Sandbox => SandboxToken,
        _ => UnknownToken,
    };

    /// <summary>Parses a normalized token. Null, blank, unknown or unrecognized values all map to
    /// Unknown so an old or unexpected profile is never promoted to an approval it did not have.</summary>
    public static DrgModApproval Parse(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return DrgModApproval.Unknown;
        return token.Trim().ToLowerInvariant() switch
        {
            VerifiedToken => DrgModApproval.Verified,
            ApprovedToken => DrgModApproval.Approved,
            SandboxToken => DrgModApproval.Sandbox,
            _ => DrgModApproval.Unknown,
        };
    }

    /// <summary>True when the value is one of the stable tokens this provider persists,
    /// compared case-insensitively and trimmed.</summary>
    public static bool IsKnownToken(string? token) =>
        token is not null
        && (string.Equals(token.Trim(), UnknownToken, StringComparison.OrdinalIgnoreCase)
            || string.Equals(token.Trim(), VerifiedToken, StringComparison.OrdinalIgnoreCase)
            || string.Equals(token.Trim(), ApprovedToken, StringComparison.OrdinalIgnoreCase)
            || string.Equals(token.Trim(), SandboxToken, StringComparison.OrdinalIgnoreCase));
}
