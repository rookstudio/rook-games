using System.Text.Json;
using Re.GameKit.Installs;

namespace Re.Eco.Hytale;

/// <summary>Reads HyPrism profiles without modifying the HyPrism tree. Official profiles are
/// reported as evidence and skipped by the importer because their tokens are not available.</summary>
internal sealed class HytaleHyprismImportSource : ILauncherImportSource
{
    public string Id => "hytale-hyprism";

    public string DisplayName => "HyPrism";

    public LauncherImportResult Read(
        LauncherImportContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(context.Root))
            roots.Add(Path.GetFullPath(context.Root.Trim()));
        else
        {
            roots.Add(Path.Combine(context.DataHome, "Hyprism"));
            if (OperatingSystem.IsWindows() && context.LocalAppData is { } local)
                roots.Add(Path.Combine(local, "Hyprism"));
        }

        var profiles = new List<LauncherImportCandidate>();
        var searched = new List<string>();
        foreach (var root in roots.Distinct(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            searched.Add(root);
            foreach (var (name, uuid, official) in ReadProfiles(root))
            {
                profiles.Add(new LauncherImportCandidate(
                    Id,
                    DisplayName,
                    context.GameId,
                    uuid,
                    name,
                    IsOfficial: official,
                    Facts: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["uuid"] = uuid,
                    }));
            }
        }

        return new LauncherImportResult(profiles, searched);
    }

    private static IEnumerable<(string Name, string Uuid, bool IsOfficial)> ReadProfiles(
        string root)
    {
        var path = new[] { "Profiles.json", "profiles.json" }
            .Select(name => Path.Combine(root, "Profiles", name))
            .FirstOrDefault(File.Exists);
        if (path is null)
            yield break;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            yield break;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                yield break;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !TryString(element, "Name", out var name)
                    || !TryString(element, "UUID", out var uuid)
                    || string.IsNullOrWhiteSpace(name)
                    || string.IsNullOrWhiteSpace(uuid))
                {
                    continue;
                }
                string cleanName;
                string cleanUuid;
                try
                {
                    cleanName = HytaleNames.Profile(name);
                    cleanUuid = HytaleNames.Uuid(uuid);
                }
                catch (HytaleException)
                {
                    continue;
                }
                yield return (cleanName, cleanUuid, TryBool(element, "IsOfficial", out var official)
                    && official);
            }
        }
    }

    private static bool TryString(JsonElement element, string name, out string? value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                value = property.Value.GetString();
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryBool(JsonElement element, string name, out bool value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = property.Value.GetBoolean();
                return true;
            }
        }

        value = false;
        return false;
    }
}
