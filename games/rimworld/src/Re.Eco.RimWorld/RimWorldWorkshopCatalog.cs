using System.Globalization;
using System.Text.Json;

namespace Re.Eco.RimWorld;

/// <summary>One published Workshop item RimWorld can install. <see cref="TimeUpdated"/> is Steam's
/// publication stamp, so a later stamp is a newer build of the same item.</summary>
public sealed record RimWorldWorkshopEntry(
    ulong Id,
    string Title,
    long TimeUpdated,
    long FileSize,
    string? PreviewUrl);

/// <summary>What one catalogue lookup produced. An id Steam does not publish for RimWorld is a
/// warning, never a fabricated entry.</summary>
public sealed record RimWorldWorkshopResolution(
    IReadOnlyList<RimWorldWorkshopEntry> Entries,
    IReadOnlyList<string> Warnings)
{
    /// <summary>An empty answer at the current shape.</summary>
    public static RimWorldWorkshopResolution Empty { get; } = new([], []);
}

/// <summary>Resolves Workshop item metadata through Valve's public published-file endpoint. That
/// endpoint needs no account or API key and returns the title, the owning app and the publication
/// stamp, which is exactly the comparison the manager needs. Searching by text is deliberately not
/// here: it needs a Steam Web API key, so the manager takes an id or a link.</summary>
public sealed class RimWorldWorkshopCatalog(HttpClient? http = null)
{
    /// <summary>RimWorld's Steam application id.</summary>
    public const uint AppId = 294100;

    /// <summary>The public metadata endpoint; no key, no login.</summary>
    public const string DetailsEndpoint =
        "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";

    /// <summary>One request may name at most this many items.</summary>
    public const int MaxIdsPerRequest = 100;

    private readonly HttpClient? _http = http;

    /// <summary>Reads an item id from a bare number, a Steam Community file page (with or without
    /// extra query parameters) or a <c>steam://url/CommunityFilePage/</c> link.</summary>
    public static bool TryParseId(string? value, out ulong id)
    {
        id = 0;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        if (ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out id))
            return id > 0;

        var query = trimmed.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0)
        {
            foreach (var pair in trimmed[(query + 1)..]
                .Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = pair.IndexOf('=', StringComparison.Ordinal);
                var key = separator < 0 ? pair : pair[..separator];
                var candidate = separator < 0 ? string.Empty : pair[(separator + 1)..];
                if (key.Equals("id", StringComparison.OrdinalIgnoreCase)
                    && ulong.TryParse(
                        candidate, NumberStyles.None, CultureInfo.InvariantCulture, out id)
                    && id > 0)
                {
                    return true;
                }
            }
            id = 0;
            return false;
        }

        var last = trimmed
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault();
        return !string.IsNullOrWhiteSpace(last)
            && ulong.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out id)
            && id > 0;
    }

    /// <summary>Resolves every id in one request. The caller sees a warning per missing or
    /// foreign-app item instead of an entry it cannot install.</summary>
    public async Task<RimWorldWorkshopResolution> ResolveAsync(
        IReadOnlyList<ulong> ids,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return RimWorldWorkshopResolution.Empty;
        if (_http is null)
        {
            throw new InvalidOperationException(
                "Resolving Workshop metadata needs an HTTP client.");
        }

        var wanted = ids.Where(id => id > 0).Distinct().Take(MaxIdsPerRequest).ToArray();
        var warnings = new List<string>();
        if (ids.Count > MaxIdsPerRequest)
        {
            warnings.Add(
                $"Only the first {MaxIdsPerRequest} Workshop ids in one request are resolved.");
        }

        using var content = new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>(
                "itemcount", wanted.Length.ToString(CultureInfo.InvariantCulture)),
            .. wanted.Select((id, index) => new KeyValuePair<string, string>(
                $"publishedfileids[{index.ToString(CultureInfo.InvariantCulture)}]",
                id.ToString(CultureInfo.InvariantCulture))),
        ]);
        using var response = await _http.PostAsync(DetailsEndpoint, content, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                "Steam's published-file endpoint answered "
                + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)
                + ". Retry later, or install the item from the Steam client and let "
                + "'rl rimworld mods list' pick it up.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, default, ct).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("response", out var body)
            || !body.TryGetProperty("publishedfiledetails", out var details)
            || details.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                "Steam's published-file endpoint returned no publishedfiledetails array.");
        }

        var byId = new Dictionary<ulong, RimWorldWorkshopEntry>();
        foreach (var detail in details.EnumerateArray())
        {
            if (!TryReadId(detail, out var id))
                continue;
            if (!wanted.Contains(id))
                continue;
            var result = Int(detail, "result");
            if (result is not null && result != 1)
            {
                warnings.Add($"Workshop item {id} is not available from Steam.");
                continue;
            }
            var appId = Int(detail, "consumer_app_id");
            if (appId is not null && appId != AppId)
            {
                warnings.Add(
                    $"Workshop item {id} belongs to app {appId}, not RimWorld ({AppId}).");
                continue;
            }

            var title = String(detail, "title") ?? $"Workshop {id}";
            byId[id] = new RimWorldWorkshopEntry(
                id,
                title,
                Int(detail, "time_updated") ?? 0,
                Int(detail, "file_size") ?? 0,
                String(detail, "preview_url"));
        }

        foreach (var missing in wanted.Where(id => !byId.ContainsKey(id)))
        {
            if (!warnings.Any(warning => warning.Contains(missing.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
                warnings.Add($"Steam published no details for Workshop item {missing}.");
        }

        return new RimWorldWorkshopResolution(
            [.. byId.Values.OrderBy(entry => entry.Id)], warnings);
    }

    private static bool TryReadId(JsonElement detail, out ulong id)
    {
        id = 0;
        var raw = String(detail, "publishedfileid");
        return !string.IsNullOrWhiteSpace(raw)
            && ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out id);
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? Int(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(
                value.GetString(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed) => parsed,
            _ => null,
        };
    }
}
