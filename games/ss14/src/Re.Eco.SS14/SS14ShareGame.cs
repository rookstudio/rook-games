using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Product.Sharing;

namespace Re.Eco.SS14;

/// <summary>Shares the portable part of SS14's server surface: favorites and user hubs. The
/// account selection, accepted privacy policies, history and auth tokens are deliberately
/// excluded, because they are local decisions and consent, not profile content.</summary>
public sealed class SS14ShareGame(SS14State state) : IShareGame, IShareGamePayloadContract
{
    /// <summary>The payload schema name.</summary>
    public const string PayloadKind = "ss14.servers.v1";

    /// <summary>The one local target this adapter exposes.</summary>
    public const string TargetId = "servers";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SS14State _state = state ?? throw new ArgumentNullException(nameof(state));

    /// <inheritdoc />
    public string GameId => "eco:ss14";

    /// <inheritdoc />
    public string DisplayName => "Space Station 14";

    /// <inheritdoc />
    /// <remarks>The payload is SS14 server state (favorites and hubs), not mod or file content;
    /// it has no normalized content references to emit, so the gap is declared explicitly.</remarks>
    public SharePayloadContract PayloadContract =>
        SharePayloadContract.GameOwned("SS14 share payload is game-owned server state");

    /// <inheritdoc />
    public async Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        var document = await _state.ReadAsync(ct).ConfigureAwait(false);
        var count = document.Favorites.Count + document.Hubs.Count;
        return
        [
            new ShareLocalTarget(
                GameId,
                DisplayName,
                TargetId,
                "Favorite servers and hubs",
                null,
                $"{document.Favorites.Count} favorites, {document.Hubs.Count} user hubs",
                count),
        ];
    }

    /// <inheritdoc />
    public async Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var document = await _state.ReadAsync(ct).ConfigureAwait(false);
        var payload = new SS14SharePayload(
            document.Favorites
                .OrderBy(favorite => favorite.Address, StringComparer.Ordinal)
                .Select(favorite => new SS14ShareFavorite(favorite.Address, favorite.Name))
                .ToArray(),
            document.Hubs
                .OrderBy(hub => hub.Id, StringComparer.Ordinal)
                .Select(hub => new SS14ShareHub(hub.Id, hub.Name, hub.Url))
                .ToArray());
        var text = JsonSerializer.Serialize(payload, Json);
        return new ShareCapture(
            new ShareGamePayload(PayloadKind, text),
            [],
            [
                new ShareSource(
                    "ss14",
                    "ss14://",
                    "Server addresses the profile lists; opening them contacts those servers."),
            ],
            Encoding.UTF8.GetByteCount(text),
            null);
    }

    /// <inheritdoc />
    public async Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payload = Read(request.Profile);
        var local = await _state.ReadAsync(ct).ConfigureAwait(false);
        var known = local.Favorites
            .Select(favorite => favorite.Address)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = payload.Favorites.Count(favorite => !known.Contains(favorite.Address));
        var conflicts = payload.Favorites
            .Where(favorite => known.Contains(favorite.Address))
            .Select(favorite => favorite.Address)
            .ToArray();
        return new SharePreview(
            CanApply: true,
            Summary: $"{payload.Favorites.Count} favorites and {payload.Hubs.Count} hubs",
            Steps:
            [
                $"{added} new favorite servers",
                $"{payload.Hubs.Count} user hubs will be added or updated",
                request.Replace ? "local favorites and hubs will be replaced" : "existing entries are kept",
            ],
            Sources:
            [
                new ShareSource("ss14", "ss14://", "Server addresses the profile lists."),
            ],
            DownloadBytes: 0,
            Conflicts: conflicts,
            Warnings: payload.Invalid.Count == 0
                ? []
                : [$"{payload.Invalid.Count} entries were skipped as invalid."]);
    }

    /// <inheritdoc />
    public async Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.AllowWrite)
            throw new ShareException(ShareCodes.WriteNotAllowed, "Importing favorites writes local state.");
        var payload = Read(request.Profile);
        var local = await _state.ReadAsync(ct).ConfigureAwait(false);
        var favorites = request.Replace
            ? payload.Favorites.Select(ToFavorite).ToArray()
            : MergeFavorites(local.Favorites, payload.Favorites);
        var hubs = request.Replace
            ? ReplaceHubs(local.Hubs, payload.Hubs)
            : MergeHubs(local.Hubs, payload.Hubs);
        await _state.ReplaceServerProfileAsync(favorites, hubs, ct).ConfigureAwait(false);
        return new ShareApplyResult(
            true,
            TargetId,
            $"Imported {payload.Favorites.Count} favorites and {payload.Hubs.Count} hubs.",
            [
                $"{favorites.Length} favorites",
                $"{hubs.Length} user hubs",
            ],
            payload.Invalid.Count == 0
                ? []
                : [$"{payload.Invalid.Count} entries were skipped as invalid."]);
    }

    /// <inheritdoc />
    public async Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default)
    {
        if (!string.Equals(localTargetId, TargetId, StringComparison.OrdinalIgnoreCase))
            return null;
        var document = await _state.ReadAsync(ct).ConfigureAwait(false);
        var canonical = string.Join(
            '\n',
            document.Favorites.OrderBy(item => item.Address, StringComparer.Ordinal)
                .Select(item => "f\t" + item.Address + "\t" + item.Name)
                .Concat(document.Hubs.OrderBy(item => item.Id, StringComparer.Ordinal)
                    .Select(item => "h\t" + item.Id + "\t" + item.Name + "\t" + item.Url)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private static SS14SharePayload Read(ShareProfileDocument profile)
    {
        if (!string.Equals(profile.GameId, "eco:ss14", StringComparison.Ordinal)
            || !string.Equals(profile.Payload.Kind, PayloadKind, StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "The profile is not an SS14 server profile.");
        }
        SS14SharePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<SS14SharePayload>(profile.Payload.Json, Json);
        }
        catch (JsonException)
        {
            throw new ShareException(ShareCodes.InvalidProfile, "The SS14 profile payload is invalid.");
        }
        if (payload is null)
            throw new ShareException(ShareCodes.InvalidProfile, "The SS14 profile payload is empty.");

        var invalid = new List<string>();
        var favorites = payload.Favorites
            .Where(favorite => SS14Uris.TryParse(favorite.Address, out _))
            .Select(favorite => favorite with
            {
                Address = SS14Uris.Parse(favorite.Address).Value,
            })
            .DistinctBy(favorite => favorite.Address, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var hubs = payload.Hubs
            .Where(hub => Uri.TryCreate(hub.Url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                && !string.IsNullOrWhiteSpace(uri.Host)
                && !string.IsNullOrWhiteSpace(hub.Name))
            .DistinctBy(hub => hub.Url, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        invalid.AddRange(payload.Favorites
            .Where(favorite => !SS14Uris.TryParse(favorite.Address, out _))
            .Select(favorite => favorite.Address));
        invalid.AddRange(payload.Hubs
            .Where(hub => !hubs.Any(valid => string.Equals(valid.Url, hub.Url, StringComparison.OrdinalIgnoreCase)))
            .Select(hub => hub.Url));
        return payload with { Favorites = favorites, Hubs = hubs, Invalid = invalid };
    }

    private static SS14Favorite ToFavorite(SS14ShareFavorite favorite) => new()
    {
        Address = SS14Uris.Parse(favorite.Address).Value,
        Name = string.IsNullOrWhiteSpace(favorite.Name) ? null : favorite.Name.Trim(),
    };

    private static SS14Hub ToHub(SS14ShareHub hub)
    {
        var uri = new UriBuilder(hub.Url.Trim());
        if (!uri.Path.EndsWith('/'))
            uri.Path += "/";
        return new SS14Hub
        {
            Id = Slug(hub.Name),
            Name = hub.Name.Trim(),
            Url = uri.Uri.ToString(),
            Official = false,
        };
    }

    private static SS14Favorite[] MergeFavorites(
        IReadOnlyList<SS14Favorite> local,
        IReadOnlyList<SS14ShareFavorite> incoming)
    {
        var byAddress = local.ToDictionary(
            favorite => favorite.Address,
            favorite => favorite,
            StringComparer.OrdinalIgnoreCase);
        foreach (var favorite in incoming)
        {
            var value = ToFavorite(favorite);
            byAddress[value.Address] = byAddress.TryGetValue(value.Address, out var existing)
                ? existing with { Name = value.Name ?? existing.Name }
                : value;
        }
        return [.. byAddress.Values.OrderBy(favorite => favorite.Address, StringComparer.Ordinal)];
    }

    /// <summary>A replacement keeps the local official hubs and replaces only the user/managed
    /// hubs with the shared set.</summary>
    private static SS14Hub[] ReplaceHubs(
        IReadOnlyList<SS14Hub> local,
        IReadOnlyList<SS14ShareHub> incoming)
    {
        var preserved = local.Where(hub => hub.Official).ToArray();
        var normalized = incoming.Select(ToHub).ToArray();
        var assigned = AssignHubIds(normalized, preserved);
        return [.. preserved, .. assigned.OrderBy(hub => hub.Name, StringComparer.Ordinal)];
    }

    private static SS14Hub[] MergeHubs(
        IReadOnlyList<SS14Hub> local,
        IReadOnlyList<SS14ShareHub> incoming)
    {
        var normalized = incoming.Select(ToHub).ToArray();
        var incomingUrls = normalized
            .Select(hub => hub.Url)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var official = local.Where(hub => hub.Official).ToArray();
        var surviving = local
            .Where(hub => !hub.Official && !incomingUrls.Contains(hub.Url))
            .ToArray();
        var assigned = AssignHubIds(normalized, official.Concat(surviving));
        return official.Concat(surviving).Concat(assigned)
            .OrderBy(hub => hub.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Assigns each incoming hub a deterministic id derived from its name, disambiguating
    /// collisions across different names or URLs and reserving the official hub id.</summary>
    private static SS14Hub[] AssignHubIds(
        IReadOnlyList<SS14Hub> incoming,
        IEnumerable<SS14Hub> reserved)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "official" };
        foreach (var hub in reserved)
            used.Add(hub.Id);
        var ordered = incoming
            .OrderBy(hub => hub.Url, StringComparer.OrdinalIgnoreCase)
            .ThenBy(hub => hub.Name, StringComparer.Ordinal)
            .ToArray();
        var assigned = new List<SS14Hub>(ordered.Length);
        foreach (var hub in ordered)
        {
            var baseId = Slug(hub.Name);
            var id = baseId;
            for (var suffix = 2; used.Contains(id); suffix++)
                id = $"{baseId}-{suffix}";
            used.Add(id);
            assigned.Add(hub with { Id = id });
        }
        return assigned.ToArray();
    }

    private static string Slug(string value)
    {
        var clean = new string(value.Trim().ToLowerInvariant()
            .Select(character => char.IsLetterOrDigit(character) ? character : '-')
            .ToArray());
        while (clean.Contains("--", StringComparison.Ordinal))
            clean = clean.Replace("--", "-", StringComparison.Ordinal);
        return clean.Trim('-') is { Length: > 0 } slug ? slug : "hub";
    }
}

/// <summary>The portable SS14 server profile payload.</summary>
public sealed record SS14SharePayload(
    IReadOnlyList<SS14ShareFavorite> Favorites,
    IReadOnlyList<SS14ShareHub> Hubs)
{
    /// <summary>Entries skipped while decoding, never serialized.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> Invalid { get; init; } = [];
}

/// <summary>One favorite address in a shared profile.</summary>
public sealed record SS14ShareFavorite(string Address, string? Name);

/// <summary>One user hub in a shared profile.</summary>
public sealed record SS14ShareHub(string Id, string Name, string Url);
