using System.Globalization;
using System.Text;
using Re.Eco.Hytale;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>The Hytale game settings surface: the safe read-only subset of the ecosystem's
/// <see cref="IPresentable"/> fields, exposed as data for the game tab and menu.</summary>
internal sealed class HytaleSurfaceProvider(HytaleGame game) : IModuleSurfaceProvider
{
    internal const string SurfaceId = "hytale.game";
    internal const string SectionId = "hytale.settings";
    internal const string ItemId = "hytale.instance-settings";

    private const string GameId = HytaleGameStatus.EcosystemId;

    private static readonly SurfaceGlyph SettingsGlyph = new("Layers");

    private static readonly IReadOnlyList<SurfaceMount> SurfaceMounts =
    [
        new("hytale.settings.tab", SurfaceSlots.GameTab)
        {
            Title = "Settings",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
        new("hytale.settings.menu", SurfaceSlots.GameMenu)
        {
            Title = "Hytale settings",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
    ];

    private static readonly string[] SafeFieldOrder =
    [
        "name",
        "source",
        "ownedUserData",
        "branch",
        "build",
        "versionName",
        "playedSeconds",
        "lastPlayed",
    ];

    private static readonly HashSet<string> SafeFields =
        new(SafeFieldOrder, StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<ModuleSurface> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var instance = document.Instances.FirstOrDefault(item => string.Equals(
                item.Id, document.SelectedInstanceId, StringComparison.Ordinal))
            ?? (document.Instances.Count == 1 ? document.Instances[0] : null);
        SurfaceItem item;
        if (instance is null)
        {
            item = new SurfaceItem(
                ItemId,
                "Instance settings",
                "No instance selected",
                GameId);
        }
        else
        {
            var profile = document.Profiles.FirstOrDefault(item => string.Equals(
                item.Id, document.SelectedProfileId, StringComparison.Ordinal));
            var fields = Safe(HytaleSettings.Project(instance, profile));
            item = new SurfaceItem(
                ItemId,
                "Instance settings",
                CleanText(instance.Name) ?? "Hytale instance",
                GameId)
            {
                Form = new SurfaceForm(fields),
            };
        }

        return new ModuleSurface(
            SurfaceId,
            "Hytale settings",
            [new SurfaceSection(SectionId, "Settings", [item])])
        {
            Mounts = SurfaceMounts,
        };
    }

    /// <inheritdoc />
    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct = default) =>
        throw new NotSupportedException("The Hytale settings surface is read-only.");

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
