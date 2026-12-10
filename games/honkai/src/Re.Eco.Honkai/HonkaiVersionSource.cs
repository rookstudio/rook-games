using System.Net.Http;
using System.Text.Json;
using Re.Product;

namespace Re.Eco.Honkai;

/// <summary>Reads the newest global HI3 branch from the public HYP endpoint. The branch is selected
/// by <c>game.id == 5TIVvvcwtM</c>; a response that omits it is a refusal, because guessing a
/// regional branch would compare the client with the wrong server.</summary>
public sealed class HonkaiVersionSource(HttpClient http, Uri? endpoint = null)
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly Uri _endpoint = endpoint ?? new Uri(HonkaiIdentity.GameBranchesUrl);

    /// <summary>Fetches the branch tag exactly as HYP writes it.</summary>
    /// <exception cref="GameUpdateException">The endpoint failed or did not contain the branch.</exception>
    public async Task<string> LatestAsync(CancellationToken ct = default)
    {
        string body;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _endpoint);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.CheckFailed,
                    $"The HYP branch endpoint answered {(int)response.StatusCode} "
                    + $"({response.ReasonPhrase}); the supported branch "
                    + $"'{HonkaiIdentity.SupportedBranchId}' "
                    + $"({HonkaiIdentity.SupportedBranchBiz}) could not be read.");
            }

            body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.CheckFailed,
                $"The HYP branch endpoint was unreachable: {exception.Message}. The supported "
                + $"branch is '{HonkaiIdentity.SupportedBranchId}' "
                + $"({HonkaiIdentity.SupportedBranchBiz}); no version was guessed.");
        }

        return ParseLatestVersion(body);
    }

    /// <summary>Selects the supported branch from one HYP response body.</summary>
    /// <exception cref="GameUpdateException">The document is malformed or lacks the branch.</exception>
    public static string ParseLatestVersion(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw MissingBranch("The HYP response was empty.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("game_branches", out var branches)
                || branches.ValueKind != JsonValueKind.Array)
            {
                throw MissingBranch(
                    "The HYP response has no data.game_branches array.");
            }

            foreach (var branch in branches.EnumerateArray())
            {
                if (!branch.TryGetProperty("game", out var game)
                    || game.ValueKind != JsonValueKind.Object
                    || !game.TryGetProperty("id", out var id)
                    || id.ValueKind != JsonValueKind.String
                    || !string.Equals(
                        id.GetString(),
                        HonkaiIdentity.SupportedBranchId,
                        StringComparison.Ordinal))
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
                        $"The supported branch '{HonkaiIdentity.SupportedBranchId}' has no "
                        + "main.tag.");
                }

                return tag.GetString()!.Trim();
            }

            throw MissingBranch(
                "The response listed no entry with game.id "
                + $"'{HonkaiIdentity.SupportedBranchId}'.");
        }
        catch (JsonException exception)
        {
            throw MissingBranch($"The HYP response was not valid JSON: {exception.Message}");
        }
    }

    private static GameUpdateException MissingBranch(string detail) =>
        new(
            GameUpdateErrorCodes.CheckFailed,
            $"{detail} Rook supports only the global HI3 branch "
            + $"game.id '{HonkaiIdentity.SupportedBranchId}' "
            + $"({HonkaiIdentity.SupportedBranchBiz}) and will not guess a regional or channel "
            + "variant.");
}
