using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>A read-only listing of the mods already requested on one instance, described by their
/// enabled state. The surface layer implements it over the instance's durable mod desired-state; no
/// network — completing which mod to enable, disable, or remove reads only what is already there.</summary>
public interface IInstalledModListing
{
    /// <summary>Every requested mod on <paramref name="instanceId"/> as a candidate: its
    /// <c>provider:id</c> reference, and whether it is enabled. Empty when the instance is unknown
    /// or has no mods.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(string instanceId, CancellationToken ct);
}

/// <summary>Completes a mod reference for the commands that act on an already-installed mod
/// (enable, disable, remove, update) from that instance's own mod set — never a provider search, so
/// a keypress stays offline. The instance arrives as the sibling <c>instance</c> value.</summary>
public sealed class InstalledModCompleter(IInstalledModListing listing) : ICompletionSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        if (request.SiblingValues.GetValueOrDefault("instance") is not string instance
            || string.IsNullOrWhiteSpace(instance))
        {
            return [];
        }

        var mods = await listing.ListAsync(instance, ct).ConfigureAwait(false);
        return
        [
            .. mods.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}
