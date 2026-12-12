using System.Globalization;
using Re.Abi;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>Raw Hytale log use cases exposed to the <c>rl hytale logs</c> surface.</summary>
public interface IHytaleLogOperations : IProductOperations;

/// <summary>The log and crash sources one instance owns.</summary>
public sealed record HytaleLogList(
    string InstanceId,
    IReadOnlyList<HytaleLogSource> Sources);

/// <summary>Adapts the raw log reads to the shared product result shape. It never tails without
/// the ecosystem's byte cap and redaction.</summary>
internal sealed class HytaleLogOperations(
    HytaleGame game,
    DaemonGateway? daemon = null,
    bool machineReadable = false) : IHytaleLogOperations
{
    private readonly HytaleLogs _logs = new(game);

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
                ("hytale.logs.list", HytaleLogsListInput value) =>
                    await ListAsync(value.Instance, ct),
                ("hytale.logs.tail", HytaleLogsTailInput value) =>
                    await TailAsync(value, ct),
                ("hytale.logs.follow", HytaleLogsFollowInput value) =>
                    await FollowAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Hytale log operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> ListAsync(string? instance, CancellationToken ct)
    {
        var resolved = await game.ResolveInstanceAsync(instance, ct).ConfigureAwait(false);
        var sources = _logs.List(resolved, ct);
        var fields = sources
            .Select(source => new ResultField(
                source.Id,
                $"{source.Kind}; {Stamp(source.LastWrite)}; {Size(source.Bytes)}; "
                + $"{DisplayText.Home(source.Path)}"))
            .ToList();
        if (fields.Count == 0)
        {
            fields.Add(new ResultField(
                "Logs",
                "none; play once so Hytale writes its log, then retry"));
        }

        var table = ProductPresentation.Table(
            "Hytale logs",
            ["Source", "Kind", "Last write", "Size"],
            sources.Select(source => new[]
            {
                ProductPresentation.Cell(source.Id, Emphasis.Muted),
                ProductPresentation.Cell(source.Kind),
                ProductPresentation.Cell(Stamp(source.LastWrite), Emphasis.Muted),
                ProductPresentation.Cell(Size(source.Bytes), Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            table,
            new HytaleLogList(resolved.Id, sources));
    }

    private async Task<ProductCommandResult> FollowAsync(
        HytaleLogsFollowInput input,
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

            var argv = new List<string> { "hytale", "logs", "follow" };
            if (!string.IsNullOrWhiteSpace(input.Instance))
                argv.AddRange(["--instance", input.Instance]);
            if (!string.IsNullOrWhiteSpace(input.Source))
                argv.AddRange(["--source", input.Source]);
            if (!string.IsNullOrWhiteSpace(input.Filter))
                argv.AddRange(["--filter", input.Filter]);
            if (!string.IsNullOrWhiteSpace(input.Level))
                argv.AddRange(["--level", input.Level]);
            if (!string.IsNullOrWhiteSpace(input.Cursor))
                argv.AddRange(["--cursor", input.Cursor]);
            argv.AddRange(["--interval", interval.TotalSeconds.ToString(
                CultureInfo.InvariantCulture)]);
            var operationId = "logs:hytale:"
                + HytaleIds.Slug(input.Instance ?? "selected")
                + ":" + HytaleIds.Slug(input.Source ?? "newest");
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
                    "hytale.logs.cursor",
                    "--cursor must be a non-negative byte offset from Next cursor.");
            }

            cursor = offset;
        }

        try
        {
            await foreach (var batch in _logs.FollowAsync(
                input.Instance,
                input.Source,
                input.Filter,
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
                            $"Log '{batch.SourceId}' was truncated or rotated; continuing.",
                            LogLevel.Info),
                        machineReadable);
                }
                foreach (var entry in batch.Entries)
                {
                    var level = LogLevelParser.TryParse(entry.Level, out var parsed)
                        ? parsed
                        : LogLevel.Unknown;
                    LogStream.Write(
                        Console.Error,
                        new LogRecord(entry.Text, level),
                        machineReadable);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Ctrl-C closes the view; the source and its cursor remain untouched.
        }

        return ProductCommandResult.Success("Log", "follow stopped");
    }

    private async Task<ProductCommandResult> TailAsync(
        HytaleLogsTailInput input,
        CancellationToken ct)
    {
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
                    "hytale.logs.cursor",
                    "--cursor must be a non-negative byte offset from Next cursor.");
            }

            cursor = offset;
        }

        var tail = await _logs.TailAsync(
            input.Instance,
            input.Source,
            input.Lines,
            input.Filter,
            input.Skip,
            input.Level,
            cursor,
            ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Source", tail.SourceId),
            new("Kind", tail.Kind),
            new("Path", DisplayText.Home(tail.Path)),
            new("Summary",
                $"{tail.Entries.Count.ToString(CultureInfo.InvariantCulture)} of "
                + $"{tail.TotalLines.ToString(CultureInfo.InvariantCulture)} matching line(s) "
                + $"from {tail.StartLine.ToString(CultureInfo.InvariantCulture)}; "
                + (tail.Truncated ? "truncated" : "complete")),
            new("Levels", Levels(tail.Levels)),
            new("Next cursor",
                tail.NextCursor.ToString(CultureInfo.InvariantCulture)
                + (tail.Reset ? " (reset)" : string.Empty)),
        };
        if (!string.IsNullOrWhiteSpace(tail.Warning))
            fields.Add(new ResultField("Warning", tail.Warning));
        fields.Add(new ResultField(
            "Log",
            string.Join('\n', tail.Entries.Select(entry => entry.Text))));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale log tail", fields),
            new HytaleLogTail(
                tail.SourceId,
                tail.Kind,
                tail.Path,
                tail.Entries,
                tail.Levels,
                tail.Truncated,
                tail.Warning,
                tail.TotalLines,
                tail.StartLine,
                tail.NextCursor,
                tail.Reset));
    }

    private static string Levels(IReadOnlyList<HytaleLogLevelCount> levels) =>
        levels.Count == 0
            ? "none"
            : string.Join(
                ", ",
                levels.Select(level => $"{level.Level} {level.Count.ToString(CultureInfo.InvariantCulture)}"));

    private static string Stamp(DateTimeOffset value) =>
        value.ToString("u", CultureInfo.InvariantCulture);

    private static string Size(long bytes) =>
        bytes < 1024
            ? $"{bytes.ToString(CultureInfo.InvariantCulture)} B"
            : bytes < 1024 * 1024
                ? $"{(bytes / 1024d).ToString("0.0", CultureInfo.InvariantCulture)} KiB"
                : $"{(bytes / (1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture)} MiB";
}

/// <summary>Lists the raw logs and crash reports an instance owns.</summary>
[Payload(typeof(HytaleLogList))]
[Command("re.product/hytale.logs.list", Summary = "List Hytale logs", Execution = CommandExecution.ReadOnly,
    Description =
        "Lists UserData/Logs, UserData/CrashReports, UserData/Crashes and the JVM crash files "
        + "beside the client. It never follows links, writes or starts the game.",
    Examples = new[] { "rl hytale logs list" })]
public sealed class HytaleLogsListCommand(IHytaleLogOperations service)
    : ProductCommand<IHytaleLogOperations, HytaleLogsListInput>(service, "hytale.logs.list");

/// <summary>Input for the log listing.</summary>
public sealed record HytaleLogsListInput(
    [property: Argument("instance", required: false, help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Tails one raw log, the newest by default.</summary>
[Payload(typeof(HytaleLogTail))]
[Command("re.product/hytale.logs.tail", Summary = "Tail a Hytale log", Execution = CommandExecution.ReadOnly,
    Description =
        "Reads at most the last 256 KiB of one source, returns parsed level/text entries and "
        + "redacts session tokens. --level filters by minimum severity and --filter matches the "
        + "line text. It never follows links, writes or starts the game.",
    Examples = new[]
    {
        "rl hytale logs list",
        "rl hytale logs tail --lines 200 --source game-2026-12-12.log",
    })]
public sealed class HytaleLogsTailCommand(IHytaleLogOperations service)
    : ProductCommand<IHytaleLogOperations, HytaleLogsTailInput>(service, "hytale.logs.tail");

/// <summary>Streams newly appended lines from one log until interrupted.</summary>
[Command("re.product/hytale.logs.follow", Summary = "Follow a Hytale log",
    Execution = CommandExecution.LongRunning,
    Description =
        "Streams new complete lines from one source, redacted and level-filtered, until Ctrl-C. "
        + "With no --cursor it starts at the current end. --background hosts the stream in the "
        + "daemon; take its operation id to 'rl attach', and Ctrl-C detaches without stopping it.",
    Examples = new[]
    {
        "rl hytale logs follow --level warn",
        "rl hytale logs follow --background --instance MyPack",
        "rl --json attach logs:hytale:mypack:newest --follow",
    })]
public sealed class HytaleLogsFollowCommand(IHytaleLogOperations service)
    : ProductCommand<IHytaleLogOperations, HytaleLogsFollowInput>(service, "hytale.logs.follow");

/// <summary>Input for following one raw log.</summary>
public sealed record HytaleLogsFollowInput(
    [property: Argument("instance", required: false, help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Option("--source", help:
        "A source id from 'rl hytale logs list'; absent follows the newest source.")]
    string? Source = null,
    [property: Option("--filter", help:
        "Return only lines containing this literal text, case-insensitively.")]
    string? Filter = null,
    [property: Option("--level", help:
        "Minimum level to keep: trace, debug, info, warn, error or fatal.")]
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

/// <summary>Input for the bounded tail.</summary>
public sealed record HytaleLogsTailInput(
    [property: Argument("instance", required: false, help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Option("--source", help:
        "A source id from 'rl hytale logs list'; absent tails the newest source.")]
    string? Source = null,
    [property: Option("--lines", help:
        "Trailing lines to return, 1-2000; defaults to 100.")]
    int Lines = 100,
    [property: Option("--filter", help:
        "Return only lines containing this literal text, case-insensitively.")]
    string? Filter = null,
    [property: Option("--skip", help:
        "Skip this many matching lines from the end before taking --lines; 0-200000.")]
    int Skip = 0,
    [property: Option("--level", help:
        "Minimum level to keep: trace, debug, info, warn, error or fatal.")]
    string? Level = null,
    [property: Option("--cursor", help:
        "Read complete lines after this byte offset from a previous Next cursor value.")]
    string? Cursor = null);
