using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Valheim;

/// <summary>One file a profile operation places, as the exact bytes it was resolved to.</summary>
/// <param name="RelativePath">Forward-slash path relative to the launcher data root.</param>
/// <param name="Content">The file's complete bytes.</param>
public sealed record ValheimFileWrite(string RelativePath, byte[] Content);

/// <summary>The complete file effect of one profile operation: everything it places and everything
/// it removes. It is a statement about content, not about scheduling; the kernel decides order,
/// interruption and refusal.</summary>
/// <param name="ProfileName">The profile the operation belongs to; targets outside it are refused.</param>
/// <param name="Writes">Files to place, overwriting whatever is already there.</param>
/// <param name="Deletes">Files this operation owns and removes.</param>
public sealed record ValheimProfileChange(
    string ProfileName,
    IReadOnlyList<ValheimFileWrite> Writes,
    IReadOnlyList<string> Deletes)
{
    /// <summary>The launcher file naming the active profile; the only target allowed outside the
    /// profile directory itself.</summary>
    public const string ActiveProfileTarget = "active-profile";

    /// <summary>An operation that changes no file.</summary>
    public static ValheimProfileChange Empty(string profileName) =>
        new(profileName, [], []);
}

/// <summary>Applies one resolved profile change. Production implements this over the kernel
/// session, so every placed or removed file is journalled and capability-checked; the profile
/// store never writes a mod file itself.</summary>
public interface IValheimProfileWriter
{
    /// <summary>Applies the change completely or throws naming the step that did not settle.</summary>
    Task ApplyAsync(ValheimProfileChange change, CancellationToken ct);
}

/// <summary>Builds the steps for a profile change. Every target is relative to the launcher data
/// root, the root a step names, so the kernel never parses a path and the ecosystem never names an
/// absolute file. A write can overwrite: the realm publishes it by rename, and the promise is the
/// digest of the bytes it places.</summary>
public static class ValheimSteps
{
    /// <summary>The payload schema a profile file's bytes are carried under.</summary>
    public const string FilePayload = "eco.valheim/profile-file@1";

    /// <summary>The absolute root id every profile step routes to, equal to the declared root.</summary>
    public static string RootOf(ValheimLayout layout) =>
        Path.GetFullPath(layout.LauncherRoot);

    /// <summary>Describes one change as planned steps, refusing anything that is not a safe path
    /// inside the declared launcher root.</summary>
    /// <param name="layout">The layout whose launcher root is the declared absolute root.</param>
    /// <param name="change">The files to place and remove.</param>
    public static IReadOnlyList<PlannedStep> Build(
        ValheimLayout layout,
        ValheimProfileChange change)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(change);
        ValheimProfiles.ValidateName(change.ProfileName);
        var root = RootOf(layout);
        var prefix = $"profiles/{change.ProfileName}/";
        var steps = new List<PlannedStep>(change.Writes.Count + change.Deletes.Count);
        var written = new HashSet<string>(StringComparer.Ordinal);

        foreach (var write in change.Writes)
        {
            ArgumentNullException.ThrowIfNull(write);
            var target = Target(write.RelativePath, prefix);
            if (!written.Add(target))
            {
                throw new InvalidOperationException(
                    $"The profile change names '{target}' more than once; one step, one target.");
            }
            var content = write.Content ?? [];
            steps.Add(new PlannedStep(
                new StepEnvelope(
                    new StepId($"valheim/{change.ProfileName}/write:{target}"),
                    [new Effect(EffectKinds.FileSystem, target, Write: true)],
                    Reversibility.Compensable,
                    Interruptible: true,
                    new Payload(FilePayload, content))
                {
                    Root = root,
                },
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [target] = Promise.Of(content),
                }));
        }

        var deleted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var deletion in change.Deletes)
        {
            var target = Target(deletion, prefix);
            // A target both placed and removed in one change would journal two intents for one
            // outcome; the write wins because it is the content the caller asked for.
            if (written.Contains(target) || !deleted.Add(target))
                continue;
            steps.Add(new PlannedStep(
                new StepEnvelope(
                    new StepId($"valheim/{change.ProfileName}/delete:{target}"),
                    [new Effect(EffectKinds.FileDelete, target, Write: true)],
                    // Removing a file this launcher owns cannot be undone at a stage boundary.
                    Reversibility.Irreversible,
                    Interruptible: true,
                    new Payload("eco.valheim/profile-delete@1", default))
                {
                    Root = root,
                },
                new Dictionary<string, string>(StringComparer.Ordinal)));
        }

        return steps;
    }

    private static string Target(string relative, string profilePrefix)
    {
        if (string.IsNullOrWhiteSpace(relative)
            || relative.Contains('\\', StringComparison.Ordinal)
            || !ValheimFiles.IsSafeRelative(relative))
        {
            throw new InvalidOperationException(
                $"'{relative}' is not a forward-slash path inside the launcher root.");
        }
        if (!relative.StartsWith(profilePrefix, StringComparison.Ordinal)
            && !string.Equals(relative, ValheimProfileChange.ActiveProfileTarget, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"'{relative}' is outside profile '{profilePrefix[..^1]}'; a profile change may "
                + "only touch its own directory or the active-profile marker.");
        }
        return relative;
    }
}
