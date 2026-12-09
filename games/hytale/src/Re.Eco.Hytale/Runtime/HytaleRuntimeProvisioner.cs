using Re.GameKit;
using Re.Vocab.Core;

namespace Re.Eco.Hytale;

/// <summary>One step of a managed Java runtime install. A stage without a byte meaning leaves
/// <see cref="Done"/>/<see cref="Total"/> null, and <see cref="Fraction"/> is null while the total
/// size is unknown.</summary>
public sealed record HytaleRuntimeProgress(
    string Stage,
    double? Fraction = null,
    long? Done = null,
    long? Total = null);

/// <summary>One installed Java runtime this launcher owns: the Temurin version, the launcher it
/// starts, and the host tuple Adoptium served it for.</summary>
public sealed record HytaleRuntimeInfo(
    string Version,
    string JavaExecutable,
    string Os,
    string Arch,
    bool Installed);

/// <summary>Hytale's policy over <see cref="JavaRuntimeProvisioner"/>: Eclipse Temurin 25 JRE from
/// Adoptium, installed under the launcher-owned runtime root and, when an instance is selected,
/// persisted as that instance's Java override.</summary>
public sealed class HytaleRuntimeProvisioner
{
    /// <summary>The Java major Hytale requires; the same value the launch path inspects.</summary>
    public const int RequiredMajor = HytaleJava.RequiredMajor;

    /// <summary>Adoptium's release query host. A host declaration includes this prefix.</summary>
    public const string AdoptiumApiPrefix = JavaRuntimeProvisioner.AdoptiumApiPrefix;

    /// <summary>Adoptium's binary host. A host declaration includes this prefix.</summary>
    public const string AdoptiumBinariesPrefix = JavaRuntimeProvisioner.AdoptiumBinariesPrefix;

    private readonly HytaleGame _game;
    private readonly JavaRuntimeProvisioner _runtime;
    private readonly string _runtimeRoot;

    /// <summary>Creates the provisioner over the launcher's HTTP client and one launcher-owned
    /// runtime root (<c>&lt;ProductPaths.Data&gt;/hytale/runtime</c> at wiring time).</summary>
    public HytaleRuntimeProvisioner(HytaleGame game, HttpClient http, string runtimeRoot)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeRoot);
        _runtimeRoot = Path.GetFullPath(runtimeRoot);
        _runtime = new JavaRuntimeProvisioner(http, game.Java);
    }

    /// <summary>The network prefixes a host declaration must allow for a managed Java install.</summary>
    public static IReadOnlyList<SourceDeclaration> Sources { get; } =
    [
        new(
            "net",
            AdoptiumApiPrefix,
            "Adoptium's catalog of Temurin Java 25 runtimes, when Hytale installs a managed runtime"),
        new(
            "net",
            AdoptiumBinariesPrefix,
            "the Temurin Java runtime archive Adoptium publishes"),
    ];

    /// <summary>The launcher-owned root every managed runtime lives under.</summary>
    public string RuntimeRoot => _runtimeRoot;

    /// <summary>Finds an installed runtime whose launcher reports Java 25 or newer, or null.</summary>
    public async Task<HytaleRuntimeInfo?> FindAsync(CancellationToken ct = default)
    {
        var result = await _runtime.FindAsync(Request(allowDownload: false), ct)
            .ConfigureAwait(false);
        return result is null ? null : Map(result);
    }

    /// <summary>Reuses a compatible runtime or downloads Eclipse Temurin 25 from Adoptium into the
    /// launcher-owned runtime root. An instance reference (or the selected instance) receives the
    /// resolved launcher as its durable Java override.</summary>
    public async Task<HytaleRuntimeInfo> InstallAsync(
        string? instanceReference,
        bool allowDownload,
        IProgress<HytaleRuntimeProgress>? progress = null,
        CancellationToken ct = default)
    {
        var instance = string.IsNullOrWhiteSpace(instanceReference)
            ? null
            : await _game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        JavaRuntimeResult result;
        try
        {
            result = await _runtime.InstallAsync(
                Request(allowDownload),
                progress is null ? null : new RuntimeProgress(progress),
                ct).ConfigureAwait(false);
        }
        catch (JavaRuntimeException exception)
        {
            throw new HytaleException(exception.Message, exception);
        }

        var mapped = Map(result);
        await PersistAsync(instance, mapped, ct).ConfigureAwait(false);
        return mapped;
    }

    private JavaRuntimeRequest Request(bool allowDownload) => new(
        RequiredMajor,
        "eclipse",
        "jre",
        _runtimeRoot,
        allowDownload,
        Sources);

    private static HytaleRuntimeInfo Map(JavaRuntimeResult result) => new(
        result.Version,
        result.JavaExecutable,
        result.Os,
        result.Arch,
        result.Installed);

    private async Task PersistAsync(
        HytaleInstance? instance,
        HytaleRuntimeInfo runtime,
        CancellationToken ct)
    {
        instance ??= Selected(await _game.State.ReadAsync(ct).ConfigureAwait(false));
        if (instance is null)
            return;
        await _game.State.SetInstanceJavaAsync(instance.Id, runtime.JavaExecutable, ct)
            .ConfigureAwait(false);
    }

    private static HytaleInstance? Selected(HytaleStateDocument document) =>
        document.Instances.FirstOrDefault(item => string.Equals(
            item.Id, document.SelectedInstanceId, StringComparison.Ordinal))
        ?? (document.Instances.Count == 1 ? document.Instances[0] : null);

    private sealed class RuntimeProgress(IProgress<HytaleRuntimeProgress> progress)
        : IProgress<JavaRuntimeProgress>
    {
        public void Report(JavaRuntimeProgress value) =>
            progress.Report(new HytaleRuntimeProgress(
                value.Stage,
                value.Fraction,
                value.Done,
                value.Total));
    }
}
