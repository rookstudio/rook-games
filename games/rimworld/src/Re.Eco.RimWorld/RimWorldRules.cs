using System.Text.Json;

namespace Re.Eco.RimWorld;

/// <summary>One package's load-order rules. The shape is the RimPy/RimSort Community Rules
/// Database: <c>loadAfter</c>, <c>loadBefore</c>, <c>incompatibleWith</c>, <c>loadBottom</c>,
/// <c>loadTop</c> and <c>isFramework</c>. Rule text is kept so a diagnostic can explain why an
/// order differs from the mod's own About.xml.</summary>
public sealed record RimWorldRule(
    IReadOnlyList<string> LoadAfter,
    IReadOnlyList<string> LoadBefore,
    IReadOnlyList<string> IncompatibleWith,
    bool LoadTop,
    bool LoadBottom,
    bool IsFramework,
    string? Comment)
{
    /// <summary>A rule with no edges or tier.</summary>
    public static RimWorldRule Empty { get; } = new([], [], [], false, false, false, null);

    /// <summary>Whether this rule has anything the sorter can apply.</summary>
    public bool IsEmpty =>
        LoadAfter.Count == 0 && LoadBefore.Count == 0 && IncompatibleWith.Count == 0
        && !LoadTop && !LoadBottom && !IsFramework;

    internal RimWorldRule Merge(RimWorldRule other) => new(
        Union(LoadAfter, other.LoadAfter),
        Union(LoadBefore, other.LoadBefore),
        Union(IncompatibleWith, other.IncompatibleWith),
        LoadTop || other.LoadTop,
        LoadBottom || other.LoadBottom,
        IsFramework || other.IsFramework,
        string.IsNullOrWhiteSpace(Comment) ? other.Comment : Comment);

    private static IReadOnlyList<string> Union(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right)
    {
        if (right.Count == 0)
            return left;
        if (left.Count == 0)
            return right;
        var result = new List<string>(left);
        var seen = new HashSet<string>(left, StringComparer.OrdinalIgnoreCase);
        foreach (var item in right)
        {
            if (seen.Add(item))
                result.Add(item);
        }
        return result;
    }
}

/// <summary>Community and user rules loaded from RimPy/RimSort-compatible JSON. Both
/// <c>communityRules.json</c> and <c>userRules.json</c> use the same schema, so a file a person
/// downloads from the Community Rules Database works unchanged. Rule edges are additive; a user
/// file can refine a package without losing its community entries.</summary>
public sealed class RimWorldRules
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private readonly Dictionary<string, RimWorldRule> _rules;

    /// <summary>Creates a rule set from already-parsed entries.</summary>
    public RimWorldRules(IEnumerable<KeyValuePair<string, RimWorldRule>> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = new Dictionary<string, RimWorldRule>(StringComparer.OrdinalIgnoreCase);
        foreach (var (packageId, rule) in rules)
        {
            if (string.IsNullOrWhiteSpace(packageId) || rule.IsEmpty)
                continue;
            _rules[packageId] = _rules.TryGetValue(packageId, out var existing)
                ? existing.Merge(rule)
                : rule;
        }
    }

    /// <summary>No rules.</summary>
    public static RimWorldRules Empty { get; } = new([]);

    /// <summary>Every package id with an actionable rule.</summary>
    public IReadOnlyDictionary<string, RimWorldRule> Rules => _rules;

    /// <summary>How many package ids have a rule.</summary>
    public int Count => _rules.Count;

    /// <summary>Whether the set is empty.</summary>
    public bool IsEmpty => _rules.Count == 0;

    /// <summary>The rule for one package id, or null.</summary>
    public RimWorldRule? Find(string packageId) =>
        _rules.TryGetValue(packageId, out var rule) ? rule : null;

    /// <summary>Parses one Community Rules Database file.</summary>
    /// <exception cref="InvalidOperationException">The document is not a rules object.</exception>
    public static RimWorldRules Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(
                "The rules file is empty. Use a RimPy/RimSort community or user rules database.");
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "The rules file is not valid JSON: " + exception.Message, exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("rules", out var rules)
                || rules.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(
                    "The rules file has no 'rules' object. Use a RimPy/RimSort community or user "
                    + "rules database.");
            }

            var parsed = new Dictionary<string, RimWorldRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in rules.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object)
                    continue;
                var rule = ParseRule(entry.Value);
                if (!rule.IsEmpty)
                    parsed[entry.Name] = rule;
            }
            return new RimWorldRules(parsed);
        }
    }

    /// <summary>Merges rule sets in order; a later set adds edges and wins on a tier or framework
    /// flag only when it sets one.</summary>
    public static RimWorldRules Merge(IEnumerable<RimWorldRules> sets)
    {
        ArgumentNullException.ThrowIfNull(sets);
        var rules = new List<KeyValuePair<string, RimWorldRule>>();
        foreach (var set in sets)
        {
            foreach (var pair in set._rules)
                rules.Add(new KeyValuePair<string, RimWorldRule>(pair.Key, pair.Value));
        }
        return new RimWorldRules(rules);
    }

    /// <summary>Reads every <c>*.json</c> under a directory, community before user. A malformed file
    /// becomes a warning instead of hiding the files that did parse.</summary>
    public static RimWorldRulesLoad LoadDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
            return new RimWorldRulesLoad(Empty, [], []);
        var sources = new List<string>();
        var warnings = new List<string>();
        var rules = new List<RimWorldRules>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                rules.Add(Parse(File.ReadAllText(path)));
                sources.Add(Path.GetFullPath(path));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException)
            {
                warnings.Add($"{path} was skipped: {exception.Message}");
            }
        }
        return new RimWorldRulesLoad(
            rules.Count == 0 ? Empty : Merge(rules),
            sources,
            warnings);
    }

    private static RimWorldRule ParseRule(JsonElement value)
    {
        var comment = Text(value, "comment")
            ?? NestedComment(value, "loadBottom")
            ?? NestedComment(value, "loadTop")
            ?? FirstTargetComment(value, "loadAfter")
            ?? FirstTargetComment(value, "loadBefore")
            ?? FirstTargetComment(value, "incompatibleWith");
        return new RimWorldRule(
            Targets(value, "loadAfter"),
            Targets(value, "loadBefore"),
            Targets(value, "incompatibleWith"),
            Flag(value, "loadTop"),
            Flag(value, "loadBottom"),
            Flag(value, "isFramework"),
            comment);
    }

    /// <summary>A target map is <c>{ "package.id": { "name": ..., "comment": ... } }</c>; an array
    /// of ids is accepted too because hand-written user rules often use the shorter form.</summary>
    private static IReadOnlyList<string> Targets(JsonElement rule, string name)
    {
        if (!rule.TryGetProperty(name, out var value))
            return [];
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()?.Trim())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        if (value.ValueKind != JsonValueKind.Object)
            return [];
        return value.EnumerateObject()
            .Select(property => property.Name.Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Flags are bare booleans in a hand-written file and <c>{ "value": true }</c> in the
    /// community database.</summary>
    private static bool Flag(JsonElement rule, string name)
    {
        if (!rule.TryGetProperty(name, out var value))
            return false;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Object when value.TryGetProperty("value", out var inner) =>
                inner.ValueKind == JsonValueKind.True,
            _ => false,
        };
    }

    /// <summary>The comment a tier action carries, e.g. <c>loadBottom: { comment: "..." }</c>.</summary>
    private static string? NestedComment(JsonElement rule, string name) =>
        rule.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? Text(value, "comment")
            : null;

    /// <summary>The first per-target comment, so a rule with only edge annotations still has a
    /// human explanation to show.</summary>
    private static string? FirstTargetComment(JsonElement rule, string name)
    {
        if (!rule.TryGetProperty(name, out var targets) || targets.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var target in targets.EnumerateObject())
        {
            if (target.Value.ValueKind == JsonValueKind.Object
                && Text(target.Value, "comment") is { } comment)
            {
                return comment;
            }
        }
        return null;
    }

    private static string? Text(JsonElement rule, string name)
    {
        if (!rule.TryGetProperty(name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.String)
            return value.GetString()?.Trim();
        if (value.ValueKind == JsonValueKind.Array)
        {
            var parts = value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()?.Trim())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .ToArray();
            return parts.Length == 0 ? null : string.Join("; ", parts);
        }
        return null;
    }
}

/// <summary>The parsed rules plus the files they came from and any file that could not be read.</summary>
public sealed record RimWorldRulesLoad(
    RimWorldRules Rules,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Warnings)
{
    /// <summary>An empty load.</summary>
    public static RimWorldRulesLoad Empty { get; } = new(RimWorldRules.Empty, [], []);
}
