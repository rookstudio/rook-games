using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>The Minecraft game settings surface: one form per real instance with the safe subset
/// of the ecosystem's existing <see cref="IPresentable"/> fields, the launch knobs and group the
/// configure writer validates, and a revision that pins the exact targeted instance and its
/// current values. Submitting never changes the active selection.</summary>
internal sealed partial class MinecraftSurfaceProvider(
    MinecraftPlugin plugin,
    MinecraftProductPlugin product,
    InstanceFileEditor files,
    MinecraftPackExchange? packs = null) : ISurfaceFormProvider, ISurfaceExchangeProvider
{
    internal const string SurfaceId = "minecraft.game";
    internal const string SectionId = "minecraft.settings";
    internal const string ItemId = "minecraft.instance-settings";

    /// <summary>The group value the form uses to clear an instance's group. Surface form values
    /// must be non-blank, so a blank group needs a closed, visible token.</summary>
    internal const string NoGroupValue = "(none)";

    private const string GameId = MinecraftPlugin.EcosystemId;
    private const string ItemIdPrefix = ItemId + ":";

    private static readonly SurfaceGlyph SettingsGlyph = new("Layers");

    private static readonly IReadOnlyList<SurfaceMount> SurfaceMounts =
    [
        new(EditorWire.Tab, SurfaceSlots.GameTab)
        {
            Title = "Edit instance",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
        new("minecraft.settings.menu", SurfaceSlots.GameMenu)
        {
            Title = "Edit instance",
            SectionId = SectionId,
            Glyph = SettingsGlyph,
        },
    ];

    private static readonly string[] SafeFieldOrder =
    [
        "group",
        "gameVersion",
        "loader",
        "minMemoryMiB",
        "maxMemoryMiB",
        "width",
        "height",
        "fullscreen",
        "modRevision",
    ];

    private static readonly HashSet<string> SafeFields = new(SafeFieldOrder, StringComparer.Ordinal);

    private static readonly string[] EditableFieldNames =
    [
        "group",
        "minMemoryMiB",
        "maxMemoryMiB",
        "width",
        "height",
        "fullscreen",
    ];

    private static readonly HashSet<string> EditableFields =
        new(EditableFieldNames, StringComparer.Ordinal);

    /// <inheritdoc />
    public async Task<ModuleSurface> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var registry = new MinecraftInstanceRegistry(plugin.ActiveStore);
        var instances = await registry.ListAsync(ct).ConfigureAwait(false);
        var items = new List<SurfaceItem>(instances.Count);
        foreach (var instance in instances)
        {
            var fields = Safe(MinecraftSettings.Project(instance));
            items.Add(new SurfaceItem(
                ItemIdFor(instance.Id),
                "Instance settings",
                instance.DisplayName,
                GameId)
            {
                TargetId = instance.Id,
                Form = new SurfaceForm(
                    fields,
                    Submit: "Save settings",
                    Revision: Revision(instance.Id, fields),
                    Effects: [SurfaceFormEffects.Write]),
            });
        }

        return new ModuleSurface(
            SurfaceId,
            "Minecraft settings",
            [new SurfaceSection(SectionId, "Settings", items)])
        {
            // Game tab/menu mounts require an addressable item. The exchange is useful
            // before then: Add uses it to discover packs and versions for the first instance.
            Mounts = items.Count == 0 ? [] : SurfaceMounts,
        };
    }

    /// <inheritdoc />
    public Task<ModuleSurface> EditAsync(SurfaceEdit edit, CancellationToken ct = default) =>
        throw new NotSupportedException(
            "The Minecraft settings surface accepts reviewed form submissions, not catalog edits.");

    /// <inheritdoc />
    public async Task SubmitAsync(SurfaceFormRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(request.SurfaceId, SurfaceId, StringComparison.Ordinal)
            || !TryInstanceId(request.ItemId, out var instanceId))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceNotFound,
                "The requested Minecraft settings form is unknown.");
        }

        var registry = new MinecraftInstanceRegistry(plugin.ActiveStore);
        var instances = await registry.ListAsync(ct).ConfigureAwait(false);
        var instance = instances.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, instanceId, StringComparison.Ordinal))
            ?? throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The requested Minecraft instance no longer exists; review the settings again.");
        var fields = Safe(MinecraftSettings.Project(instance));
        if (!string.Equals(Revision(instance.Id, fields), request.Revision, StringComparison.Ordinal))
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The instance or its settings changed; review the settings again.");
        }

        var input = Parse(instance.Id, request.Values);
        ProductCommandResult result;
        try
        {
            result = await product.ConfigureInstanceAsync(input, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                exception.Message);
        }

        if (!result.Succeeded)
        {
            throw new SurfaceEditException(
                SurfaceErrorCodes.SurfaceEditRejected,
                result.Error?.Message ?? "The Minecraft instance settings could not be saved.");
        }
    }

    private static IReadOnlyList<SettingField> Safe(IReadOnlyList<SettingField> fields)
    {
        var result = new List<SettingField>(SafeFieldOrder.Length);
        foreach (var field in fields)
        {
            if (!SafeFields.Contains(field.Name))
                continue;
            var label = CleanText(field.Label) ?? field.Name;
            var defaultValue = CleanDefault(field);
            if (string.Equals(field.Name, "group", StringComparison.Ordinal))
            {
                // A fresh form is always submittable through the non-blank surface value rule;
                // the visible token is what clears the group.
                label = $"Instance group · use {NoGroupValue} to clear";
                defaultValue ??= NoGroupValue;
            }

            result.Add(new SettingField(
                field.Name,
                field.Type,
                label,
                defaultValue,
                field.Choices,
                ReadOnly: !EditableFields.Contains(field.Name)));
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

    private static string Revision(string instanceId, IReadOnlyList<SettingField> fields)
    {
        var canonical = new StringBuilder();
        canonical.Append("minecraft.instance-settings.v1\n").Append(instanceId);
        foreach (var field in fields)
        {
            canonical.Append('\n')
                .Append(field.Name)
                .Append('=')
                .Append(field.Default ?? "\u0000");
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return "v1:" + Convert.ToHexStringLower(hash);
    }

    internal static string ItemIdFor(string instanceId) => ItemIdPrefix + instanceId;

    private static bool TryInstanceId(string? itemId, out string instanceId)
    {
        instanceId = string.Empty;
        if (itemId is null
            || !itemId.StartsWith(ItemIdPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = itemId[ItemIdPrefix.Length..];
        if (!MinecraftInstanceRules.IsSlug(candidate)
            || !string.Equals(itemId, ItemIdFor(candidate), StringComparison.Ordinal))
        {
            return false;
        }

        instanceId = candidate;
        return true;
    }

    private static InstanceConfigureInput Parse(
        string instanceId,
        IReadOnlyDictionary<string, string>? values)
    {
        if (values is null
            || values.Count != EditableFieldNames.Length
            || EditableFieldNames.Any(name => !values.ContainsKey(name)))
        {
            throw Refusal("The form values must name exactly the editable instance settings.");
        }

        var group = ParseGroup(values["group"]);
        if (!TryInt(values["minMemoryMiB"], out var minimum) || minimum <= 0)
            throw Refusal("Minimum JVM heap must be a positive whole number of MiB.");
        if (!TryInt(values["maxMemoryMiB"], out var maximum) || maximum <= 0)
            throw Refusal("Maximum JVM heap must be a positive whole number of MiB.");
        if (maximum < minimum)
            throw Refusal("Maximum JVM heap must be at least the minimum JVM heap.");
        if (!TryInt(values["width"], out var width) || width <= 0)
            throw Refusal("Game window width must be a positive whole number of pixels.");
        if (!TryInt(values["height"], out var height) || height <= 0)
            throw Refusal("Game window height must be a positive whole number of pixels.");
        if (!TryBool(values["fullscreen"], out var fullscreen))
            throw Refusal("Fullscreen must be true or false.");

        return new InstanceConfigureInput(
            instanceId,
            MinMemoryMiB: minimum,
            MaxMemoryMiB: maximum,
            Width: width,
            Height: height,
            Fullscreen: fullscreen,
            Windowed: !fullscreen,
            Group: group);
    }

    private static string ParseGroup(string? value)
    {
        if (value is null)
            throw Refusal("Instance group must be a single line of text.");
        var trimmed = value.Trim();
        if (trimmed.Length == 0
            || string.Equals(trimmed, NoGroupValue, StringComparison.Ordinal))
        {
            // A blank submitted value is impossible through the host form API, so the visible
            // no-group token is the portable clear; both clear the stored label.
            return string.Empty;
        }

        try
        {
            return MinecraftInstanceRules.Group(trimmed, "group") ?? string.Empty;
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }
    }

    private static bool TryInt(string? value, out int result) =>
        int.TryParse(
            value,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out result);

    private static bool TryBool(string? value, out bool result)
    {
        if (string.Equals(value, "true", StringComparison.Ordinal))
        {
            result = true;
            return true;
        }

        if (string.Equals(value, "false", StringComparison.Ordinal))
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }

    private static SurfaceEditException Refusal(string message) =>
        new(SurfaceErrorCodes.SurfaceEditRejected, message);
}
