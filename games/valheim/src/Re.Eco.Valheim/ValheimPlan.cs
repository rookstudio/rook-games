using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Valheim;

/// <summary>States the files a Valheim profile operation wants, as steps the platform may schedule,
/// interrupt, resume and refuse. The operation resolves exactly what it will write before any file
/// is touched; this planner turns that resolved content into a plan and keeps no other state.</summary>
public sealed class ValheimPlan : IReconcilable
{
    private readonly ValheimLayout _layout;
    private readonly Dictionary<string, ValheimProfileChange> _pending =
        new(StringComparer.Ordinal);

    /// <summary>Creates a planner over the layout whose launcher root is the declared root.</summary>
    public ValheimPlan(ValheimLayout layout) =>
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    /// <summary>Names the change the next plan for <paramref name="change"/>'s profile should
    /// describe. A command that resolved content calls this immediately before applying, so the
    /// plan is a pure function of the content it just decided on rather than of a re-download.</summary>
    public void Prepare(ValheimProfileChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        // Build now so an unsafe path is refused before the operation records anything.
        _ = ValheimSteps.Build(_layout, change);
        lock (_pending)
            _pending[change.ProfileName] = change;
    }

    /// <summary>Forgets a prepared change once an apply has settled.</summary>
    public void Clear(string profileName)
    {
        lock (_pending)
            _pending.Remove(profileName);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(subject.Kind, ValheimPlugin.Kind, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{subject.Kind}' is not a Valheim profile subject.", nameof(subject));
        }
        ValheimProfileChange? change;
        lock (_pending)
            _pending.TryGetValue(subject.Id, out change);
        return Task.FromResult(
            change is null ? [] : ValheimSteps.Build(_layout, change));
    }
}
