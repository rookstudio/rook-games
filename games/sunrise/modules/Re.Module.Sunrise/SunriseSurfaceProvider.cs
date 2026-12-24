using System.Globalization;
using System.Text;
using Re.Eco.Sunrise;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Sunrise;

/// <summary>The Sunrise game settings surface: the safe read-only subset of the ecosystem's
/// <see cref="IPresentable"/> fields, exposed as data for the game tab and menu.</summary>
internal sealed class SunriseSurfaceProvider(
    ISunriseLauncher launcher,
    SunriseState? state = null) : IModuleSurfaceProvider
{
    internal const string SurfaceId = "sunrise.game";
    internal const string SectionId = "sunrise.settings";
    internal const string ItemId = "sunrise.instance-settings";

    private const string GameId = SunriseIds.Ecosystem;

    private static readonly SurfaceGlyph SettingsGlyph = new("Layers");

    private static readonly IReadOnlyList<SurfaceMount> SurfaceMounts =
    [
        new("sunrise.settings.tab", SurfaceSlots.GameTab)
        {
            Title = "Settings",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
        new("sunrise.settings.menu", SurfaceSlots.GameMenu)
        {
            Title = "Sunrise settings",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
    ];

    private static readonly string[] SafeFieldOrder =
    [
        "name",
        "kind",
        "sunriseVersion",
        "group",
        "selected",
        "playedSeconds",
        "lastPlayed",
        "minecraft",
        "loader",
        "memoryMiB",
        "window",
    ];

    private static readonly HashSet<string> SafeFields =
        new(SafeFieldOrder, StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<ModuleSurface> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<SunriseInstance> instances;
        if (state is not null)
        {
            var local = await state.ReadAsync(ct).ConfigureAwait(false);
            instances = local.Select(SunriseLocalLauncher.ToInstance).ToArray();
        }
        else
        {
            instances = await launcher.InstancesAsync(ct).ConfigureAwait(false);
        }
        var instance = instances.FirstOrDefault(item => item.Selected)
            ?? instances.FirstOrDefault();
        SurfaceItem item;
        if (instance is null)
        {
            item = new SurfaceItem(
                ItemId,
                "Instance settings",
                "No instance registered",
                GameId);
        }
        else
        {
            var fields = Safe(SunriseSettings.Project(instance));
            item = new SurfaceItem(
                ItemId,
                "Instance settings",
                CleanText(instance.Name) ?? "Sunrise instance",
                GameId)
            {
                Form = new SurfaceForm(fields),
            };
        }

        return new ModuleSurface(
            SurfaceId,
            "Sunrise settings",
            [new SurfaceSection(SectionId, "Settings", [item])])
        {
            Mounts = SurfaceMounts,
        };
    }

    /// <inheritdoc />
    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct = default) =>
        throw new NotSupportedException("The Sunrise settings surface is read-only.");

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
