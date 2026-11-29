using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Terraria;

/// <summary>Writes the launcher-owned mod files the way the selected build can: through the kernel
/// plan/apply when one is wired, directly otherwise. The launcher's mod commands depend on this
/// seam rather than on the kernel, so the ecosystem itself stays a contracts-only plugin.</summary>
public interface ITerrariaModFileApply
{
    /// <summary>Makes <c>enabled.json</c> contain exactly <paramref name="names"/>, replacing any
    /// previous file, and removes a stale staging file an older writer may have left.</summary>
    Task WriteEnabledAsync(IReadOnlyList<string> names, CancellationToken ct);
}

/// <summary>States the mod files a Terraria profile converges to, as steps the platform schedules,
/// journals and recovers. The enabled set is the durable desired state a mod command recorded; the
/// plan names the data root as its realm and keeps every effect relative to it, so the same plan is
/// re-derived after an interruption rather than remembered from a prior attempt.</summary>
internal sealed class TerrariaPlan(TerrariaLayout layout, TerrariaModSetStore modSet) : IReconcilable
{
    /// <summary>The payload schema for the enabled file's exact bytes.</summary>
    internal const string EnabledSchema = "eco.terraria/enabled@1";

    /// <summary>The payload schema for a delete, which carries no bytes.</summary>
    internal const string DeleteSchema = "eco.terraria/delete@1";

    /// <summary>The stable id of the enabled-file write.</summary>
    internal const string EnabledStep = "mods/enabled";

    /// <summary>The stable id of the stale staging-file delete.</summary>
    internal const string StagingStep = "mods/enabled-staging";

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlannedStep>> PlanAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, TerrariaPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Terraria profile.", nameof(subject));

        ct.ThrowIfCancellationRequested();

        // A pending set recorded by a mod command is authoritative while that apply is in flight.
        // Otherwise the file tModLoader maintains is the desired state: planning would otherwise
        // propose wiping mods the user enabled in game, the one thing a reconcile must never do.
        var pending = await modSet.TryGetPendingAsync(ct).ConfigureAwait(false);
        var enabled = pending
            ?? [.. await TerrariaEnabledFile.ReadAsync(layout.EnabledFile, ct).ConfigureAwait(false)];
        var bytes = TerrariaEnabledFile.Render(enabled);
        var enabledTarget = Relative(layout.EnabledFile);
        var stagingTarget = Relative(layout.EnabledFile + ".tmp");

        return
        [
            new PlannedStep(
                new StepEnvelope(
                    new StepId(EnabledStep),
                    // A write replaces an existing file; the kernel's placement is overwrite-capable,
                    // which is what makes re-planning the same set idempotent.
                    [new Effect(EffectKinds.FileSystem, enabledTarget, Write: true)],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload(EnabledSchema, bytes))
                {
                    // The data root is the realm id: the boundary provider declared exactly this
                    // absolute target, so the step routes there without the kernel parsing a path.
                    Root = layout.DataRoot,
                },
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [enabledTarget] = Promise.Of(bytes),
                }),
            new PlannedStep(
                new StepEnvelope(
                    new StepId(StagingStep),
                    // An older writer staged enabled.json.tmp before renaming it. A crash could leave
                    // one behind; the kernel delete is idempotent when it is already absent.
                    [new Effect(EffectKinds.FileDelete, stagingTarget, Write: true)],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload(DeleteSchema, default))
                {
                    Root = layout.DataRoot,
                },
                new Dictionary<string, string>(StringComparer.Ordinal)),
        ];
    }

    private string Relative(string path) =>
        Path.GetRelativePath(layout.DataRoot, path).Replace('\\', '/');
}
