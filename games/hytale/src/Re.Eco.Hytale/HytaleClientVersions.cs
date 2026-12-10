using System.Globalization;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>What Hytale's own sources expose as installable builds. The list is deliberately not a
/// fabricated history: the official manifest publishes only its latest build, a stored mirror
/// publishes only what its descriptor discovers, and the marker records the installed one. Each
/// row names its source so a surface never has to infer one.</summary>
public sealed class HytaleClientVersions(
    HytaleGame game,
    HytaleInstaller installer,
    HytaleMirrors mirrors) : IGameVersions
{
    private const string InstalledSource = "installed";
    private const string OfficialSource = "official";
    private const string MirrorSource = "mirror";

    /// <inheritdoc />
    public string GameId => HytaleClientLocation.GameId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<GameVersionInfo>> ListAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var install = await HytaleClientLocation.FindAsync(game, installer, instanceId, ct)
            .ConfigureAwait(false);
        var installed = install is null ? null : HytaleClientLocation.InstalledVersion(install);
        var patchline = install?.Patchline ?? "release";
        var rows = new Dictionary<string, Row>(StringComparer.Ordinal);

        if (installed is not null)
            Add(rows, installed, InstalledSource, patchline, null, installed: true);
        if (install is not null)
        {
            try
            {
                var official = await installer.ResolveLatestAsync(patchline, ct)
                    .ConfigureAwait(false);
                Add(rows, official.Version, OfficialSource, patchline, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HytaleException or HttpRequestException or IOException)
            {
                // The official source is one possible row; a mirror or the marker may still
                // describe this install. CheckAsync carries the signed-in-source refusal.
            }
        }

        try
        {
            foreach (var mirror in await mirrors.ListAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var versions = await installer.ListMirrorVersionsAsync(
                        mirror, patchline, ct).ConfigureAwait(false);
                    foreach (var version in versions)
                        Add(rows, version, MirrorSource, patchline, mirror.Name);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception) when (
                    exception is HytaleException or HttpRequestException or IOException)
                {
                    // An unreachable mirror contributes no rows rather than failing the list.
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // The marker row remains; mirror storage that cannot be read adds nothing.
        }

        return rows.Values
            .OrderBy(row => row.Info.Installed ? 0 : 1)
            .ThenBy(row => Numeric(row.Info.Version) is null ? 1 : 0)
            .ThenByDescending(row => Numeric(row.Info.Version) ?? 0)
            .ThenByDescending(row => row.Info.Version, StringComparer.Ordinal)
            .Select(row => row.Info)
            .ToArray();
    }

    private static void Add(
        Dictionary<string, Row> rows,
        string version,
        string source,
        string patchline,
        string? mirror,
        bool installed = false)
    {
        if (string.IsNullOrWhiteSpace(version))
            return;
        var key = version.Trim();
        var note = mirror is null ? null : $"from mirror '{mirror}'";
        if (!rows.TryGetValue(key, out var existing))
        {
            rows[key] = new Row(
                key,
                source,
                patchline,
                note is null ? [] : [note],
                installed);
            return;
        }

        var notes = new List<string>(existing.Notes);
        if (note is not null && !notes.Contains(note))
            notes.Add(note);
        rows[key] = existing with
        {
            Source = Preferred(existing.Source, source),
            Notes = notes,
            IsInstalled = existing.IsInstalled || installed,
        };
    }

    private static string Preferred(string current, string candidate)
    {
        static int Rank(string source) => source switch
        {
            OfficialSource => 2,
            MirrorSource => 1,
            _ => 0,
        };
        return Rank(candidate) > Rank(current) ? candidate : current;
    }

    private static int? Numeric(string version) =>
        int.TryParse(version, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private sealed record Row(
        string Version,
        string Source,
        string Channel,
        List<string> Notes,
        bool IsInstalled)
    {
        public GameVersionInfo Info => new(
            Version,
            Channel,
            Label: null,
            Installed: IsInstalled,
            SizeBytes: null,
            Source: Source)
        {
            Notes = Notes,
        };
    }
}
