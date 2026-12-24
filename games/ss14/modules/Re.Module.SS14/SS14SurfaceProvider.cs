using System.Globalization;
using System.Text;
using Re.Eco.SS14;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.SS14;

/// <summary>The SS14 game settings surface: the safe read-only subset of the ecosystem's
/// <see cref="IPresentable"/> fields, exposed as data for the game tab and menu.</summary>
internal sealed class SS14SurfaceProvider(SS14Game game) : IModuleSurfaceProvider
{
    internal const string SurfaceId = "ss14.game";
    internal const string SectionId = "ss14.settings";
    internal const string ItemId = "ss14.settings";

    private const string GameId = SS14GameStatus.EcosystemId;

    private static readonly SurfaceGlyph SettingsGlyph = new("Layers");

    private static readonly IReadOnlyList<SurfaceMount> SurfaceMounts =
    [
        new("ss14.settings.tab", SurfaceSlots.GameTab)
        {
            Title = "Settings",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
        new("ss14.settings.menu", SurfaceSlots.GameMenu)
        {
            Title = "SS14 settings",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
    ];

    private static readonly string[] SafeFieldOrder =
    [
        "engines",
        "content",
    ];

    private static readonly HashSet<string> SafeFields =
        new(SafeFieldOrder, StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<ModuleSurface> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var engines = game.Engines.ListInstalled().Count;
        var content = (await game.Content.ListVersionsAsync(ct).ConfigureAwait(false)).Count;
        var fields = Safe(SS14Settings.ProjectCounts(engines, content));
        var item = new SurfaceItem(
            ItemId,
            "SS14 settings",
            "Read-only local settings",
            GameId)
        {
            Form = new SurfaceForm(fields),
        };
        return new ModuleSurface(
            SurfaceId,
            "SS14 settings",
            [new SurfaceSection(SectionId, "Settings", [item])])
        {
            Mounts = SurfaceMounts,
        };
    }

    /// <inheritdoc />
    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct = default) =>
        throw new NotSupportedException("The SS14 settings surface is read-only.");

    private static IReadOnlyList<SettingField> Safe(IReadOnlyList<SettingField> fields)
    {
        var result = new List<SettingField>(SafeFieldOrder.Length);
        foreach (var field in fields)
        {
            if (!SafeFields.Contains(field.Name))
                continue;
            result.Add(new SettingField(
                field.Name,
                field.Type,
                CleanText(field.Label) ?? field.Name,
                CleanDefault(field),
                field.Choices,
                ReadOnly: true));
        }

        return result;
    }

    private static string? CleanDefault(SettingField field)
    {
        var value = field.Default;
        if (value is null)
            return null;
        return field.Type switch
        {
            "int" => int.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var number)
                ? number.ToString(CultureInfo.InvariantCulture)
                : null,
            "bool" => value is "true" or "false" ? value : null,
            "enum" => field.Choices?.Contains(value, StringComparer.Ordinal) == true ? value : null,
            _ => CleanText(value),
        };
    }

    private static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var cleaned = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is '\r' or '\n' or '\t')
                cleaned.Append(' ');
            else if (!char.IsControl(character))
                cleaned.Append(character);
        }

        var text = cleaned.ToString().Trim();
        if (text.Length > 512)
            text = text[..512].TrimEnd();
        return text.Length == 0 ? null : text;
    }
}
