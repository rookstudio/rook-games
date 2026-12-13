using System.Net.Http;
using System.Text.Json;
using Re.GameKit;
using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>One game's launch configuration from HYP <c>getGameConfigs</c>. It is descriptive
/// evidence (executable, install, screenshot, log and crash folders), not a second source of truth:
/// the descriptor already owns them.</summary>
public sealed record HoYoLaunchConfig(
    string GameId,
    string Biz,
    string? Executable,
    string? InstallationDirectory,
    string? ScreenshotDirectory = null,
    string? LogDirectory = null,
    string? CrashDirectory = null);

/// <summary>The public HYP client for one game. <c>getGameBranches</c> supplies the supported
/// <c>main.tag</c>; <c>getGameConfigs</c> answers the launcher's launch metadata. The branch is
/// selected by the descriptor's <c>game.id</c>; a response that omits it is a refusal, because
/// guessing a regional branch would compare the client with the wrong server. <c>getBuild</c> is
/// not used: Rook never downloads or patches a Sophon build.</summary>
public sealed class HoYoVersionSource(HttpClient http, HoYoGameDescriptor game, Uri? endpoint = null)
    : IArtifactSource
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly HoYoGameDescriptor _game = game ?? throw new ArgumentNullException(nameof(game));
    private readonly Uri _endpoint = endpoint ?? new Uri(game.GameBranchesUrl);

    /// <inheritdoc />
    public string Id => "hoyo.hyp";

    /// <inheritdoc />
    public int Priority => 0;

    /// <inheritdoc />
    public bool Enabled => true;

    /// <summary>Fetches the supported branch tag exactly as HYP writes it.</summary>
    /// <exception cref="GameUpdateException">The endpoint failed or did not contain the branch.</exception>
    public async Task<string> LatestAsync(CancellationToken ct = default)
    {
        var body = await FetchAsync(_endpoint, ct).ConfigureAwait(false);
        return ParseLatestVersion(body, _game);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ArtifactBuild>> ListAsync(
        CancellationToken ct = default) =>
        [Build(await LatestAsync(ct).ConfigureAwait(false))];

    /// <inheritdoc />
    public async Task<ArtifactBuild> ResolveAsync(
        string? version = null,
        CancellationToken ct = default)
    {
        var latest = await LatestAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(version)
            && !string.Equals(version.Trim(), latest, StringComparison.OrdinalIgnoreCase))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.CheckFailed,
                $"The supported HYP branch offers '{latest}', not '{version.Trim()}'; Rook will "
                + "not install a version the branch does not publish.");
        }

        return Build(latest);
    }

    private static ArtifactBuild Build(string version) =>
        new(version, null, null, null);

    /// <summary>Fetches every game launch configuration the public endpoint describes.</summary>
    /// <exception cref="GameUpdateException">The endpoint failed or the document was malformed.</exception>
    public async Task<IReadOnlyList<HoYoLaunchConfig>> GetGameConfigsAsync(
        CancellationToken ct = default)
    {
        var body = await FetchAsync(new Uri(_game.GameConfigsUrl), ct).ConfigureAwait(false);
        return ParseGameConfigs(body);
    }

    /// <summary>Selects the descriptor's branch from one HYP response body.</summary>
    /// <exception cref="GameUpdateException">The document is malformed or lacks the branch.</exception>
    public static string ParseLatestVersion(string json, HoYoGameDescriptor game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.IsNullOrWhiteSpace(json))
            throw MissingBranch(game, "The HYP response was empty.");

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("game_branches", out var branches)
                || branches.ValueKind != JsonValueKind.Array)
            {
                throw MissingBranch(game, "The HYP response has no data.game_branches array.");
            }

            foreach (var branch in branches.EnumerateArray())
            {
                if (!branch.TryGetProperty("game", out var gameElement)
                    || gameElement.ValueKind != JsonValueKind.Object
                    || !gameElement.TryGetProperty("id", out var id)
                    || id.ValueKind != JsonValueKind.String
                    || !string.Equals(id.GetString(), game.BranchGameId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!branch.TryGetProperty("main", out var main)
                    || main.ValueKind != JsonValueKind.Object
                    || !main.TryGetProperty("tag", out var tag)
                    || tag.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(tag.GetString()))
                {
                    throw MissingBranch(
                        game, $"The supported branch '{game.BranchGameId}' has no main.tag.");
                }

                return tag.GetString()!.Trim();
            }

            throw MissingBranch(
                game,
                $"The response listed no entry with game.id '{game.BranchGameId}'.");
        }
        catch (JsonException exception)
        {
            throw MissingBranch(
                game, $"The HYP response was not valid JSON: {exception.Message}");
        }
    }

    /// <summary>Parses the launch configurations from one HYP <c>getGameConfigs</c> body.</summary>
    /// <exception cref="GameUpdateException">The document is malformed.</exception>
    public static IReadOnlyList<HoYoLaunchConfig> ParseGameConfigs(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw InvalidConfigs("The HYP game-config response was empty.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("launch_configs", out var configs)
                || configs.ValueKind != JsonValueKind.Array)
            {
                throw InvalidConfigs(
                    "The HYP game-config response has no data.launch_configs array.");
            }

            var parsed = new List<HoYoLaunchConfig>();
            foreach (var config in configs.EnumerateArray())
            {
                if (!config.TryGetProperty("game", out var gameElement)
                    || gameElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = gameElement.TryGetProperty("id", out var idElement)
                    && idElement.ValueKind == JsonValueKind.String
                        ? idElement.GetString()
                        : null;
                var biz = gameElement.TryGetProperty("biz", out var bizElement)
                    && bizElement.ValueKind == JsonValueKind.String
                        ? bizElement.GetString()
                        : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(biz))
                    continue;

                parsed.Add(new HoYoLaunchConfig(
                    id,
                    biz,
                    OptionalString(config, "exe_file_name"),
                    OptionalString(config, "installation_dir"),
                    OptionalString(config, "game_screenshot_dir"),
                    OptionalString(config, "game_log_gen_dir"),
                    OptionalString(config, "game_crash_file_gen_dir")));
            }

            return parsed;
        }
        catch (JsonException exception)
        {
            throw InvalidConfigs(
                $"The HYP game-config response was not valid JSON: {exception.Message}");
        }
    }

    /// <summary>Selects the descriptor's launch configuration, or null when the response omits it.</summary>
    public static HoYoLaunchConfig? Select(HoYoGameDescriptor game, IEnumerable<HoYoLaunchConfig> configs)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(configs);
        return configs.FirstOrDefault(config =>
            string.Equals(config.GameId, game.BranchGameId, StringComparison.Ordinal)
            && string.Equals(config.Biz, game.BranchBiz, StringComparison.Ordinal));
    }

    private async Task<string> FetchAsync(Uri endpoint, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.CheckFailed,
                    $"The HYP endpoint answered {(int)response.StatusCode} "
                    + $"({response.ReasonPhrase}); the supported branch "
                    + $"'{_game.BranchGameId}' ({_game.BranchBiz}) could not be read.");
            }

            return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.CheckFailed,
                $"The HYP endpoint was unreachable: {exception.Message}. The supported branch is "
                + $"'{_game.BranchGameId}' ({_game.BranchBiz}); no version was guessed.");
        }
    }

    private static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static GameUpdateException MissingBranch(HoYoGameDescriptor game, string detail) =>
        new(
            GameUpdateErrorCodes.CheckFailed,
            $"{detail} Rook supports only the global {game.DisplayName} branch "
            + $"game.id '{game.BranchGameId}' ({game.BranchBiz}) and will not guess a regional or "
            + "channel variant.");

    private static GameUpdateException InvalidConfigs(string detail) =>
        new(GameUpdateErrorCodes.CheckFailed, detail);
}
