using System.Globalization;
using Re.Abi;
using Re.Application.Operations;
using Re.Vocab.Core;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Diagnostics;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;

namespace Re.Module.Minecraft;

/// <summary>Read-only instance diagnostics: the rotating <c>logs</c> files and Minecraft's own crash
/// reports. It never launches the game, writes a file or reaches the network, so a surface can show
/// "what happened last time" without side effects.</summary>
internal interface IDiagnosticOperations : IProductOperations;

/// <summary>Lists an instance's log files.</summary>
[Payload(typeof(MinecraftLogListView))]
[Command("re.product/minecraft.logs.list", Summary = "List Minecraft log files",
    Examples = new[] { "rl minecraft logs list", "rl minecraft logs list --instance MyPack" })]
internal sealed class LogsListCommand(IDiagnosticOperations service)
    : ProductCommand<IDiagnosticOperations, LogsListInput>(service, "logs.list");

/// <summary>Input for listing logs.</summary>
public sealed record LogsListInput(
    [property: Option("--instance", help: "Instance whose logs to list; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Shows the end of one log file.</summary>
[Payload(typeof(MinecraftLogTailView))]
[Command("re.product/minecraft.logs.show", Summary = "Show the end of a Minecraft log",
    Examples = new[] { "rl minecraft logs show", "rl minecraft logs show --file 2024-01-01-1.log.gz --tail 100" })]
internal sealed class LogsShowCommand(IDiagnosticOperations service)
    : ProductCommand<IDiagnosticOperations, LogsShowInput>(service, "logs.show");

/// <summary>Input for reading a log tail. The default file is <c>latest.log</c> (or the newest log
/// when the game has not written one); the default tail is the last 200 lines.</summary>
public sealed record LogsShowInput(
    [property: Option("--instance", help: "Instance whose log to read; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Option("--file", help: "Log file name inside the instance's logs directory.")]
    string? File = null,
    [property: Option("--tail", help: "Number of trailing lines to show (default 200, max 5000).")]
    int? Tail = null,
    [property: Option("--grep", help:
        "Only show tail lines containing this text (case-insensitive).")]
    string? Grep = null,
    [property: Option("--level", help:
        "Only show tail lines logged at this level: TRACE, DEBUG, INFO, WARN, ERROR or FATAL.")]
    string? Level = null,
    [property: Option("--cursor", help:
        "Read complete lines after this byte offset from a previous Next cursor value.")]
    string? Cursor = null);

/// <summary>Streams newly appended lines from one log until interrupted.</summary>
[Command("re.product/minecraft.logs.follow", Summary = "Follow a Minecraft log",
    Execution = CommandExecution.LongRunning,
    Description =
        "Streams new complete lines from one plain log, redacted and level-filtered, until Ctrl-C. "
        + "With no --cursor it starts at the current end. --background hosts the stream in the "
        + "daemon; take its operation id to 'rl attach', and Ctrl-C detaches without stopping it.",
    Examples = new[]
    {
        "rl minecraft logs follow --level error",
        "rl minecraft logs follow --background --instance MyPack",
        "rl --json attach logs:minecraft:MyPack:latest --follow",
    })]
internal sealed class LogsFollowCommand(IDiagnosticOperations service)
    : ProductCommand<IDiagnosticOperations, LogsFollowInput>(service, "logs.follow");

/// <summary>Input for following one log.</summary>
public sealed record LogsFollowInput(
    [property: Option("--instance", help: "Instance whose log to follow; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Option("--file", help: "Plain log file name inside the instance's logs directory.")]
    string? File = null,
    [property: Option("--grep", help:
        "Only stream lines containing this text (case-insensitive).")]
    string? Grep = null,
    [property: Option("--level", help:
        "Only stream lines logged at this level: TRACE, DEBUG, INFO, WARN, ERROR or FATAL.")]
    string? Level = null,
    [property: Option("--cursor", help:
        "Start after this byte offset from a previous Next cursor value instead of at the end.")]
    string? Cursor = null,
    [property: Option("--interval", help:
        "Poll interval in seconds, 1-60; defaults to 1.")]
    int Interval = 1,
    [property: Flag("--background", help:
        "Host the follow in the daemon and print its operation id so it survives the CLI.")]
    bool Background = false);

/// <summary>Lists crash reports.</summary>
[Payload(typeof(MinecraftCrashListView))]
[Command("re.product/minecraft.crash.list", Summary = "List Minecraft crash reports",
    Examples = new[] { "rl minecraft crash list" })]
internal sealed class CrashListCommand(IDiagnosticOperations service)
    : ProductCommand<IDiagnosticOperations, CrashListInput>(service, "crash.list");

/// <summary>Input for listing crash reports.</summary>
public sealed record CrashListInput(
    [property: Option("--instance", help: "Instance whose crashes to list; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Shows one crash report's header and a bounded excerpt.</summary>
[Payload(typeof(MinecraftCrashView))]
[Command("re.product/minecraft.crash.show", Summary = "Show a Minecraft crash report",
    Examples = new[] { "rl minecraft crash show crash-2024-01-01_12.00.00-client.txt" })]
internal sealed class CrashShowCommand(IDiagnosticOperations service)
    : ProductCommand<IDiagnosticOperations, CrashShowInput>(service, "crash.show");

/// <summary>Input for reading one crash report.</summary>
public sealed record CrashShowInput(
    [property: Argument("file", help: "Crash report file name (Tab-completes from the instance)."),
        Completer(typeof(CrashCompleter))]
    string File,
    [property: Option("--instance", help: "Instance that owns the report; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

internal sealed class DiagnosticProductPlugin(
    KernelWorkspace? workspace,
    DaemonGateway? daemon = null,
    bool machineReadable = false) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.diagnostics");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IDiagnosticOperations>(_ =>
            new DiagnosticOperationsAdapter(Store(), workspace, daemon, machineReadable));
        builder.Export<ICrashListing>(_ => new CrashListing(Store(), workspace));
        builder.AddCommandsFromAssembly(
            typeof(DiagnosticProductPlugin).Assembly, typeof(IDiagnosticOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft diagnostics store is not active.");
}

/// <summary>Crash report candidates for the <c>crash show</c> argument.</summary>
public interface ICrashListing
{
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(string? instance, CancellationToken ct);
}

/// <summary>Completes a crash report file name from the selected or sibling instance.</summary>
public sealed class CrashCompleter(ICrashListing listing) : ICompletionSource
{
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var instance = request.SiblingValues.GetValueOrDefault("instance") as string;
        var crashes = await listing.ListAsync(instance, ct).ConfigureAwait(false);
        return
        [
            .. crashes.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}

internal sealed class CrashListing(IStore store, KernelWorkspace? workspace) : ICrashListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(
        string? instance,
        CancellationToken ct)
    {
        if (workspace is null)
            return [];
        var registry = new MinecraftInstanceRegistry(store);
        var resolved = instance is null
            ? await registry.SelectedAsync(ct).ConfigureAwait(false)
            : await registry.GetAsync(instance, ct).ConfigureAwait(false);
        if (resolved is null)
            return [];
        var root = PathSafety.CombineWithin(workspace.World, resolved.StorageRoot);
        return MinecraftDiagnostics.ListCrashes(root)
            .Select(report => new CompletionCandidate(
                report.File,
                report.Description ?? report.Cause ?? "crash report"))
            .ToArray();
    }
}

internal sealed class DiagnosticOperationsAdapter(
    IStore store,
    KernelWorkspace? workspace,
    DaemonGateway? daemon = null,
    bool machineReadable = false) : IDiagnosticOperations
{
    private readonly MinecraftInstanceRegistry _instances = new(store);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("logs.list", LogsListInput value) => await ListLogsAsync(value, ct),
                ("logs.show", LogsShowInput value) => await ShowLogAsync(value, ct),
                ("logs.follow", LogsFollowInput value) => await FollowLogAsync(value, ct),
                ("crash.list", CrashListInput value) => await ListCrashesAsync(value, ct),
                ("crash.show", CrashShowInput value) => await ShowCrashAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Diagnostic operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListLogsAsync(
        LogsListInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var logs = MinecraftDiagnostics.ListLogs(root);
        if (logs.Count == 0)
            return ProductCommandResult.Success("Logs", "none")
                with { Payload = new MinecraftLogListView(instance.Id, []) };

        var fields = logs.Select(log => new ResultField(
            log.Name,
            $"{Human(log.SizeBytes)}; {log.ModifiedUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC")).ToArray();
        var view = ProductPresentation.Table(
            $"Logs of {instance.Id}",
            ["File", "Size", "Modified"],
            logs.Select(log => new[]
            {
                ProductPresentation.Cell(log.Name),
                ProductPresentation.Cell(Human(log.SizeBytes), Emphasis.Muted),
                ProductPresentation.Cell(
                    $"{log.ModifiedUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC", Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view,
            new MinecraftLogListView(
                instance.Id,
                logs.Select(log => new MinecraftLogFileView(
                    log.Name, log.SizeBytes, log.ModifiedUtc)).ToArray()));
    }

    private async Task<ProductCommandResult> FollowLogAsync(
        LogsFollowInput input,
        CancellationToken ct)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(input.Interval, 1, 60));
        if (input.Background)
        {
            if (await DaemonBackground.UnavailableAsync(daemon, ct).ConfigureAwait(false)
                is { } unavailable)
            {
                return unavailable;
            }

            var argv = new List<string> { "minecraft", "logs", "follow" };
            if (!string.IsNullOrWhiteSpace(input.Instance))
                argv.AddRange(["--instance", input.Instance]);
            if (!string.IsNullOrWhiteSpace(input.File))
                argv.AddRange(["--file", input.File]);
            if (!string.IsNullOrWhiteSpace(input.Grep))
                argv.AddRange(["--grep", input.Grep]);
            if (!string.IsNullOrWhiteSpace(input.Level))
                argv.AddRange(["--level", input.Level]);
            if (!string.IsNullOrWhiteSpace(input.Cursor))
                argv.AddRange(["--cursor", input.Cursor]);
            argv.AddRange(["--interval", interval.TotalSeconds.ToString(
                CultureInfo.InvariantCulture)]);
            var operationId = "logs:minecraft:"
                + OperationToken(input.Instance, "selected")
                + ":" + OperationToken(input.File, "latest");
            return await DaemonBackground.SubmitCommandAsync(
                daemon!,
                argv,
                operationId,
                TimeSpan.FromHours(24),
                ct).ConfigureAwait(false);
        }

        long? cursor = null;
        if (!string.IsNullOrWhiteSpace(input.Cursor))
        {
            if (!long.TryParse(
                    input.Cursor.Trim(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var offset))
            {
                return ProductCommandResult.Refusal(
                    "minecraft.logs.cursor",
                    "--cursor must be a non-negative byte offset from Next cursor.");
            }

            cursor = offset;
        }

        var (instance, root) = await ResolveAsync(input.Instance, ct);
        try
        {
            await foreach (var batch in MinecraftDiagnostics.FollowLogAsync(
                root,
                input.File,
                input.Grep,
                input.Level,
                cursor,
                interval,
                ct: ct).ConfigureAwait(false))
            {
                if (batch.Reset)
                {
                    LogStream.Write(
                        Console.Error,
                        new LogRecord(
                            $"Log '{batch.Name}' was truncated or rotated; continuing.",
                            LogLevel.Info),
                        machineReadable);
                }
                foreach (var record in batch.Entries)
                    LogStream.Write(Console.Error, record, machineReadable);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Ctrl-C closes the view; the log file and its cursor remain untouched.
        }

        return ProductCommandResult.Success("Log", $"follow stopped ({instance.Id})");
    }

    private async Task<ProductCommandResult> ShowLogAsync(
        LogsShowInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        if (input.Level is { } level && !LogLevelParser.TryParse(level, out _))
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "minecraft.logs.level"),
                new ResultField("Error",
                    "--level must be TRACE, DEBUG, INFO, WARN, ERROR or FATAL."),
            ]);
        }
        long? cursor = null;
        if (!string.IsNullOrWhiteSpace(input.Cursor))
        {
            if (!long.TryParse(
                    input.Cursor.Trim(),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var offset))
            {
                return ProductCommandResult.Refusal(
                    "minecraft.logs.cursor",
                    "--cursor must be a non-negative byte offset from Next cursor.");
            }

            cursor = offset;
        }

        var tail = await MinecraftDiagnostics.ReadLogAsync(
            root, input.File, input.Tail ?? 200, input.Grep, input.Level, cursor, ct);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("File", tail.Name),
            new ResultField("Lines", tail.Lines.ToString()),
            new ResultField("Truncated", tail.Truncated ? "yes" : "no"),
            new ResultField("Grep", input.Grep ?? "none"),
            new ResultField("Level", input.Level ?? "all"),
            new ResultField(
                "Levels",
                string.Join(
                    ", ",
                    tail.Levels.OrderByDescending(pair => pair.Key)
                        .Select(pair => $"{pair.Key.ToString().ToLowerInvariant()} {pair.Value}"))),
            new ResultField("Next cursor", tail.NextOffset.ToString()),
            new ResultField("Log", tail.Content),
        };
        return new RichProductResult(
            true, fields,
            ProductPresentation.Panel($"Log: {tail.Name}", fields),
            new MinecraftLogTailView(
                instance.Id,
                tail.Name,
                tail.Lines,
                tail.Truncated,
                tail.Entries.Select(entry => new MinecraftLogEntry(
                    entry.Text, entry.Level.ToString().ToLowerInvariant())).ToArray(),
                tail.Levels.OrderByDescending(pair => pair.Key)
                    .Select(pair => new MinecraftLogLevelCount(
                        pair.Key.ToString().ToLowerInvariant(), pair.Value)).ToArray(),
                tail.NextOffset));
    }

    private async Task<ProductCommandResult> ListCrashesAsync(
        CrashListInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var crashes = MinecraftDiagnostics.ListCrashes(root);
        if (crashes.Count == 0)
            return ProductCommandResult.Success("Crash reports", "none")
                with { Payload = new MinecraftCrashListView(instance.Id, []) };

        var fields = crashes.Select(report => new ResultField(
            report.File,
            $"{report.Description ?? "no description"}; {report.MinecraftVersion ?? "unknown version"}; "
            + $"{report.ModifiedUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC")).ToArray();
        var view = ProductPresentation.Table(
            $"Crash reports of {instance.Id}",
            ["File", "Description", "Minecraft", "Written"],
            crashes.Select(report => new[]
            {
                ProductPresentation.Cell(report.File),
                ProductPresentation.Cell(report.Description ?? "no description", Emphasis.Warning),
                ProductPresentation.Cell(report.MinecraftVersion ?? "unknown", Emphasis.Muted),
                ProductPresentation.Cell(
                    $"{report.ModifiedUtc.UtcDateTime:yyyy-MM-dd HH:mm} UTC", Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view,
            new MinecraftCrashListView(
                instance.Id,
                crashes.Select(report => View(instance.Id, report)).ToArray()));
    }

    private async Task<ProductCommandResult> ShowCrashAsync(
        CrashShowInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var report = MinecraftDiagnostics.FindCrash(root, input.File);
        if (report is null)
            return ProductCommandResult.Failure(
                $"Instance '{instance.Id}' has no crash report '{input.File}'.");
        var excerpt = MinecraftDiagnostics.ReadCrashExcerpt(root, input.File);
        var fields = new List<ResultField>
        {
            new("Instance", instance.Id),
            new("File", report.File),
            new("Description", report.Description ?? "unknown"),
            new("Time", report.Time ?? "unknown"),
            new("Minecraft", report.MinecraftVersion ?? "unknown"),
            new("Cause", report.Cause ?? "not detected"),
            new("Top frame", report.TopFrame ?? "not detected"),
            new("Size", Human(report.SizeBytes)),
            new("Report", excerpt),
        };
        return new RichProductResult(
            true, fields,
            ProductPresentation.Panel($"Crash: {report.File}", fields),
            new MinecraftCrashView(
                instance.Id, report.File, report.Description, report.Time,
                report.MinecraftVersion, report.Cause, report.TopFrame,
                report.SizeBytes, report.ModifiedUtc, excerpt));
    }

    private async Task<(MinecraftInstance Instance, string Root)> ResolveAsync(
        string? requested,
        CancellationToken ct)
    {
        if (workspace is null)
            throw new InvalidOperationException("Diagnostics need a kernel workspace.");
        var instance = requested is null
            ? await _instances.SelectedAsync(ct).ConfigureAwait(false)
            : await _instances.GetAsync(requested, ct).ConfigureAwait(false);
        if (instance is null)
        {
            throw new InvalidOperationException(
                requested is null
                    ? "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE."
                    : $"Minecraft instance '{requested}' does not exist.");
        }
        return (instance, PathSafety.CombineWithin(workspace.World, instance.StorageRoot));
    }

    private static MinecraftCrashView View(string instance, MinecraftCrashReport report) => new(
        instance, report.File, report.Description, report.Time, report.MinecraftVersion,
        report.Cause, report.TopFrame, report.SizeBytes, report.ModifiedUtc, null);

    private static string OperationToken(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var token = new string(value.Trim()
            .Select(character => char.IsAsciiLetterOrDigit(character)
                ? char.ToLowerInvariant(character)
                : '-')
            .ToArray())
            .Trim('-');
        return token.Length == 0 ? fallback : token;
    }

    private static string Human(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}

/// <summary>One log file in the typed listing.</summary>
public sealed record MinecraftLogFileView(string Name, long SizeBytes, DateTimeOffset ModifiedUtc);

/// <summary>The logs of one instance.</summary>
public sealed record MinecraftLogListView(
    string Instance,
    IReadOnlyList<MinecraftLogFileView> Files);

/// <summary>One parsed log line in a machine-readable tail.</summary>
public sealed record MinecraftLogEntry(string Text, string Level);

/// <summary>How many returned log lines carried one severity.</summary>
public sealed record MinecraftLogLevelCount(string Level, int Count);

/// <summary>The tail of one log.</summary>
public sealed record MinecraftLogTailView(
    string Instance,
    string File,
    int Lines,
    bool Truncated,
    IReadOnlyList<MinecraftLogEntry> Entries,
    IReadOnlyList<MinecraftLogLevelCount> Levels,
    long NextCursor);

/// <summary>One crash report summary.</summary>
public sealed record MinecraftCrashView(
    string Instance,
    string File,
    string? Description,
    string? Time,
    string? MinecraftVersion,
    string? Cause,
    string? TopFrame,
    long SizeBytes,
    DateTimeOffset ModifiedUtc,
    string? Report);

/// <summary>The crash reports of one instance.</summary>
public sealed record MinecraftCrashListView(
    string Instance,
    IReadOnlyList<MinecraftCrashView> Reports);
