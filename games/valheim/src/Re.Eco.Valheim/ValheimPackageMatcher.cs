namespace Re.Eco.Valheim;

/// <summary>Package token matching and dependency direction over a profile document.</summary>
internal static class ValheimPackageMatcher
{
    /// <summary>The package a person's token names; accepts key, full name, full version or a
    /// unique bare package name.</summary>
    internal static ValheimInstalledPackage Match(
        ValheimProfileDocument document,
        string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException("Name at least one package.", nameof(token));
        var text = token.Trim();
        var byKey = document.Packages.FirstOrDefault(package =>
            string.Equals(package.Key, text, StringComparison.OrdinalIgnoreCase));
        if (byKey is not null)
            return byKey;
        var byFull = document.Packages.FirstOrDefault(package =>
            string.Equals(package.FullName, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(package.FullVersion, text, StringComparison.OrdinalIgnoreCase));
        if (byFull is not null)
            return byFull;
        var byName = document.Packages
            .Where(package => string.Equals(
                package.Name, text, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (byName.Length == 1)
            return byName[0];
        if (byName.Length > 1)
        {
            throw new InvalidOperationException(
                $"'{token}' matches more than one installed package ("
                + string.Join(", ", byName.Select(package => package.Key))
                + "); use Namespace/Name.");
        }
        throw new InvalidOperationException(
            $"No installed package is named '{token}'. Run: rl valheim mods list --all");
    }

    /// <summary>The package key a Thunderstore dependency string points at, or null.</summary>
    internal static string? DependencyKey(string dependency)
    {
        if (ThunderstorePackageSpec.TryParse(dependency, out var spec))
            return spec.Key;
        return null;
    }

    /// <summary>Every package that directly or transitively depends on <paramref name="target"/>.</summary>
    internal static IReadOnlyList<ValheimInstalledPackage> Dependents(
        ValheimProfileDocument document,
        ValheimInstalledPackage target,
        bool onlyEnabled)
    {
        var found = new Dictionary<string, ValheimInstalledPackage>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        pending.Enqueue(target.Key);
        while (pending.Count > 0)
        {
            var key = pending.Dequeue();
            foreach (var package in document.Packages)
            {
                if (found.ContainsKey(package.Key)
                    || string.Equals(package.Key, target.Key, StringComparison.OrdinalIgnoreCase)
                    || (onlyEnabled && !package.Enabled))
                {
                    continue;
                }
                var depends = package.Dependencies
                    .Select(DependencyKey)
                    .Any(dependency => string.Equals(
                        dependency, key, StringComparison.OrdinalIgnoreCase));
                if (!depends)
                    continue;
                found[package.Key] = package;
                pending.Enqueue(package.Key);
            }
        }
        return found.Values.ToArray();
    }
}
