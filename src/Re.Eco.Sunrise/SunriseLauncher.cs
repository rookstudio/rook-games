namespace Re.Eco.Sunrise;

/// <summary>The local Sunrise state the product commands and the launch path share: instances,
/// installed builds and the selected build. No Sunrise launcher process backs it.</summary>
public interface ISunriseLauncher
{
    /// <summary>The installation root this state belongs to.</summary>
    string Executable { get; }

    /// <summary>Reads the complete status a person needs before starting Sunrise.</summary>
    Task<SunriseStatus> StatusAsync(CancellationToken ct);

    /// <summary>Reads every local instance.</summary>
    Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct);

    /// <summary>Reads installed releases, or every published release when asked.</summary>
    Task<SunriseVersions> VersionsAsync(bool includeAvailable, CancellationToken ct);

    /// <summary>Reads the accounts this launcher can use; the product's own account state is
    /// projected separately.</summary>
    Task<SunriseAccounts> AccountsAsync(CancellationToken ct);

    /// <summary>Reads local content installed in one instance.</summary>
    Task<IReadOnlyList<SunriseMod>> ModsAsync(string instanceId, CancellationToken ct);
}

/// <summary>A Sunrise operation could not be completed as its contract says.</summary>
public class SunriseLauncherException : InvalidOperationException
{
    /// <summary>Creates a failure with one actionable message.</summary>
    public SunriseLauncherException(string message) : base(message)
    {
    }

    /// <summary>Creates a failure with an inner cause.</summary>
    public SunriseLauncherException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>No Sunrise instance has the requested id or name.</summary>
public sealed class SunriseInstanceNotFoundException : InvalidOperationException
{
    /// <summary>Creates the missing-instance failure.</summary>
    public SunriseInstanceNotFoundException(string idOrName)
        : base($"No Sunrise instance '{idOrName}'. Run: rl sunrise instances")
    {
    }
}

/// <summary>Several Sunrise instances share the requested display name.</summary>
public sealed class SunriseInstanceAmbiguousException : InvalidOperationException
{
    /// <summary>Creates the ambiguity failure, naming every candidate id so the caller can choose.</summary>
    public SunriseInstanceAmbiguousException(string name, IReadOnlyList<string> ids)
        : base($"Sunrise instance name '{name}' is ambiguous; use one of: {string.Join(", ", ids)}")
    {
    }
}

/// <summary>Resolves an instance reference against a launcher's local state.</summary>
public static class SunriseResolver
{
    /// <summary>Resolves an id first, then a unique display name.</summary>
    public static async Task<SunriseInstance> ResolveAsync(
        ISunriseLauncher launcher,
        string? idOrName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        var instances = await launcher.InstancesAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return instances.FirstOrDefault(item => item.Selected)
                ?? instances.FirstOrDefault()
                ?? throw new SunriseInstanceNotFoundException("(selected)");
        }

        var reference = idOrName.Trim();
        var byId = instances.FirstOrDefault(item =>
            string.Equals(item.Id, reference, StringComparison.Ordinal));
        if (byId is not null)
            return byId;
        var byName = instances.Where(item =>
            string.Equals(item.Name, reference, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byName.Length switch
        {
            1 => byName[0],
            0 => throw new SunriseInstanceNotFoundException(reference),
            _ => throw new SunriseInstanceAmbiguousException(
                reference, byName.Select(item => item.Id).ToArray()),
        };
    }
}
