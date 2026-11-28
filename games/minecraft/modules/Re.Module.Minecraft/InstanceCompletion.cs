using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>A read-only listing of the instances a completer offers, each already described the way
/// a person should read it in a menu. The surface layer implements it over live durable state; the
/// completer stays a thin, surface-agnostic filter so a GUI could reuse the same listing.</summary>
public interface IInstanceListing
{
    /// <summary>Every instance as a completion candidate: its id, and a description a person reads
    /// (its name, version, loader, and whether it is the selected one).</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes an instance argument from the live instance listing, narrowed by the typed
/// prefix and matched on the id. Each candidate keeps its description, so a shell that shows one
/// turns completing an instance argument into a labelled menu instead of a column of bare ids.</summary>
public sealed class InstanceCompleter(IInstanceListing listing) : ICompletionSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var all = await listing.ListAsync(ct).ConfigureAwait(false);
        return
        [
            .. all.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}
