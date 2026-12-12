using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Diagnostics;
using Re.GameKit;

namespace Re.Eco.Minecraft.Tests.Diagnostics;

public sealed class MinecraftDiagnosticsTests
{
    [Fact]
    public async Task Reads_the_last_lines_of_latest_log_and_marks_truncation()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        await File.WriteAllTextAsync(Path.Combine(logs, "latest.log"), "a\nb\nc\n");

        var tail = await MinecraftDiagnostics.ReadLogAsync(temp.Path, name: null, lines: 2);

        tail.Name.Should().Be("latest.log");
        tail.Lines.Should().Be(2);
        tail.Truncated.Should().BeTrue();
        tail.Content.Should().Be("b\nc");
    }

    [Fact]
    public async Task Tail_filters_by_grep_and_log_level()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(logs, "latest.log"),
            "[10:00:00] [main/INFO]: starting\n"
            + "[10:00:01] [main/WARN]: a warning\n"
            + "[10:00:02] [Render thread/INFO]: sodium loaded\n"
            + "[10:00:03] [main/ERROR]: boom\n");

        var errors = await MinecraftDiagnostics.ReadLogAsync(
            temp.Path, name: null, lines: 10, grep: "BOOM", level: "error");
        errors.Content.Should().Be("[10:00:03] [main/ERROR]: boom");
        errors.Entries.Should().ContainSingle()
            .Which.Level.Should().Be(LogLevel.Error);
        errors.Levels[LogLevel.Error].Should().Be(1);

        var infos = await MinecraftDiagnostics.ReadLogAsync(
            temp.Path, name: null, lines: 10, level: "INFO");
        infos.Content.Should().Contain("starting").And.Contain("sodium loaded")
            .And.NotContain("warning").And.NotContain("boom");
    }

    [Fact]
    public async Task Cursor_reads_only_complete_new_lines()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        var path = Path.Combine(logs, "latest.log");
        await File.WriteAllTextAsync(path, "one\npart");

        var first = await MinecraftDiagnostics.ReadLogAsync(
            temp.Path, name: null, lines: 10, cursor: 0);
        first.Entries.Select(entry => entry.Text).Should().Equal("one");
        first.NextOffset.Should().Be(4);

        await File.AppendAllTextAsync(path, "ial\ntwo\n");
        var second = await MinecraftDiagnostics.ReadLogAsync(
            temp.Path, name: null, lines: 10, cursor: first.NextOffset);
        second.Entries.Select(entry => entry.Text).Should().Equal("partial", "two");
        second.NextOffset.Should().Be(new FileInfo(path).Length);
    }

    [Fact]
    public async Task Follow_yields_new_complete_batches_from_a_cursor()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        var path = Path.Combine(logs, "latest.log");
        await File.WriteAllTextAsync(path, "[INFO]: old\n");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var stream = MinecraftDiagnostics.FollowLogAsync(
            temp.Path,
            name: null,
            cursor: 0,
            interval: TimeSpan.FromMilliseconds(20),
            ct: cts.Token).GetAsyncEnumerator(cts.Token);

        (await stream.MoveNextAsync()).Should().BeTrue();
        stream.Current.Entries.Select(entry => entry.Text).Should().Equal("[INFO]: old");
        await File.AppendAllTextAsync(path, "[WARN]: new\n");

        (await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().BeTrue();
        stream.Current.Entries.Should().ContainSingle()
            .Which.Level.Should().Be(LogLevel.Warn);
        stream.Current.Entries[0].Text.Should().Be("[WARN]: new");
    }

    [Fact]
    public async Task Follow_switches_to_a_newer_log_when_no_file_is_named()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        var first = Path.Combine(logs, "2026-01-01-1.log");
        await File.WriteAllTextAsync(first, "[INFO]: old\n");
        File.SetLastWriteTimeUtc(first, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var stream = MinecraftDiagnostics.FollowLogAsync(
            temp.Path,
            name: null,
            cursor: 0,
            interval: TimeSpan.FromMilliseconds(20),
            ct: cts.Token).GetAsyncEnumerator(cts.Token);

        (await stream.MoveNextAsync()).Should().BeTrue();
        stream.Current.Name.Should().Be("2026-01-01-1.log");

        var second = Path.Combine(logs, "2026-01-02-1.log");
        await File.WriteAllTextAsync(second, "[WARN]: new\n");
        File.SetLastWriteTimeUtc(second, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        (await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().BeTrue();
        stream.Current.Reset.Should().BeTrue();
        stream.Current.Name.Should().Be("2026-01-02-1.log");

        (await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
            .Should().BeTrue();
        stream.Current.Entries.Should().ContainSingle()
            .Which.Text.Should().Be("[WARN]: new");
    }

    [Fact]
    public async Task Redacts_credentials_in_a_log_tail()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        await File.WriteAllTextAsync(
            Path.Combine(logs, "latest.log"),
            "[INFO]: identity-token=SECRET123\n[INFO]: plain\n");

        var tail = await MinecraftDiagnostics.ReadLogAsync(temp.Path, name: null, lines: 10);

        tail.Content.Should().NotContain("SECRET123");
        tail.Content.Should().Contain("identity-token=[redacted]");
        tail.Entries.Select(entry => entry.Level).Should().Equal(
            LogLevel.Info, LogLevel.Info);
    }

    [Fact]
    public async Task Reads_a_gzip_rotated_log()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        var path = Path.Combine(logs, "2024-01-01-1.log.gz");
        await using (var output = File.Create(path))
        await using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        await using (var writer = new StreamWriter(gzip, Encoding.UTF8))
            await writer.WriteAsync("one\ntwo\nthree\n");

        var tail = await MinecraftDiagnostics.ReadLogAsync(
            temp.Path, "2024-01-01-1.log.gz", lines: 2);

        tail.Content.Should().Be("two\nthree");
    }

    [Fact]
    public async Task Rejects_a_log_name_that_escapes_the_logs_directory()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "logs"));

        var act = () => MinecraftDiagnostics.ReadLogAsync(temp.Path, "../secret.log", 10);

        await act.Should().ThrowAsync<PathSafetyException>();
    }

    [Fact]
    public async Task Caps_a_gzip_bomb_and_a_single_huge_line()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        var path = Path.Combine(logs, "huge.log.gz");
        await using (var output = File.Create(path))
        await using (var gzip = new GZipStream(output, CompressionLevel.Fastest))
        {
            var chunk = Enumerable.Repeat((byte)'x', 64 * 1024).ToArray();
            // 65 MiB of one line: past the 64 MiB decompressed budget and far past the 64 KiB
            // line cap, but only a few dozen KiB on disk.
            for (var index = 0; index < 65 * 16; index++)
                await gzip.WriteAsync(chunk);
        }

        var tail = await MinecraftDiagnostics.ReadLogAsync(temp.Path, "huge.log.gz", 10);

        tail.Truncated.Should().BeTrue();
        tail.Lines.Should().Be(1);
        tail.Content.Length.Should().Be(64 * 1024);
        tail.Content.Should().StartWith(new string('x', 100));
        tail.Content.Should().EndWith("...");
    }

    [Fact]
    public async Task Reads_only_the_tail_window_of_a_large_plain_log()
    {
        using var temp = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        var path = Path.Combine(logs, "latest.log");
        await using (var output = File.Create(path))
        await using (var writer = new StreamWriter(output, Encoding.UTF8))
        {
            var filler = new string('a', 1024);
            for (var index = 0; index < 17 * 1024; index++)
                await writer.WriteLineAsync(filler);
            await writer.WriteLineAsync("last-one");
            await writer.WriteLineAsync("last-two");
            await writer.WriteLineAsync("last-three");
        }

        var tail = await MinecraftDiagnostics.ReadLogAsync(temp.Path, name: null, lines: 3);

        tail.Content.Should().Be("last-one\nlast-two\nlast-three");
        tail.Lines.Should().Be(3);
        tail.Truncated.Should().BeTrue();
    }

    [Fact]
    public void Skips_unreadable_log_entries_and_refuses_an_escaping_link()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var temp = new TempDirectory();
        using var other = new TempDirectory();
        var logs = Directory.CreateDirectory(Path.Combine(temp.Path, "logs")).FullName;
        File.WriteAllText(Path.Combine(logs, "latest.log"), "ok\n");
        File.CreateSymbolicLink(
            Path.Combine(logs, "dangling.log"), Path.Combine(logs, "missing.log"));
        var outside = other.Combine("outside.txt");
        File.WriteAllText(outside, "secret\n");
        File.CreateSymbolicLink(Path.Combine(logs, "escape.log"), outside);

        var listed = MinecraftDiagnostics.ListLogs(temp.Path);

        listed.Select(file => file.Name).Should().BeEquivalentTo("latest.log");
        var act = () => MinecraftDiagnostics.ReadLogAsync(temp.Path, "escape.log", 10);
        act.Should().ThrowAsync<PathSafetyException>();
    }

    [Fact]
    public void Lists_crash_reports_despite_unreadable_entries_and_refuses_escaping_links()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var temp = new TempDirectory();
        using var other = new TempDirectory();
        var crashes = Directory.CreateDirectory(
            Path.Combine(temp.Path, "crash-reports")).FullName;
        File.WriteAllText(
            Path.Combine(crashes, "crash-ok.txt"),
            "Description: kept\nTime: 2024-01-01\n");
        File.CreateSymbolicLink(
            Path.Combine(crashes, "dangling.txt"), Path.Combine(crashes, "missing.txt"));
        var outside = other.Combine("outside.txt");
        File.WriteAllText(outside, "Description: secret\n");
        File.CreateSymbolicLink(Path.Combine(crashes, "crash-escape.txt"), outside);

        var reports = MinecraftDiagnostics.ListCrashes(temp.Path);

        reports.Select(report => report.File).Should().BeEquivalentTo("crash-ok.txt");
        var act = () => MinecraftDiagnostics.FindCrash(temp.Path, "crash-escape.txt");
        act.Should().Throw<PathSafetyException>();
        var excerpt = () => MinecraftDiagnostics.ReadCrashExcerpt(temp.Path, "crash-escape.txt");
        excerpt.Should().Throw<PathSafetyException>();
    }

    [Fact]
    public void Lists_and_reads_crash_reports()
    {
        using var temp = new TempDirectory();
        var crashes = Directory.CreateDirectory(
            Path.Combine(temp.Path, "crash-reports")).FullName;
        File.WriteAllText(
            Path.Combine(crashes, "crash-2024-01-01_12.00.00-client.txt"),
            """
            ---- Minecraft Crash Report ----
            // Why did you do that?

            Time: 2024-01-01 12:00:00
            Description: Rendering overlay

            java.lang.NullPointerException: Cannot invoke method
            	at net.minecraft.client.Foo.bar(Foo.java:42)

            -- System Details --
            Minecraft Version: 1.20.1
            """);

        var reports = MinecraftDiagnostics.ListCrashes(temp.Path);
        var report = MinecraftDiagnostics.FindCrash(
            temp.Path, "crash-2024-01-01_12.00.00-client.txt");

        reports.Should().ContainSingle();
        report.Should().NotBeNull();
        report!.Description.Should().Be("Rendering overlay");
        report.Time.Should().Be("2024-01-01 12:00:00");
        report.MinecraftVersion.Should().Be("1.20.1");
        report.Cause.Should().Contain("NullPointerException");
        report.TopFrame.Should().Contain("net.minecraft.client.Foo.bar");
        MinecraftDiagnostics.ReadCrashExcerpt(temp.Path, report.File)
            .Should().Contain("Rendering overlay");
    }

    [Fact]
    public void Refuses_a_crash_file_outside_the_crash_directory()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "crash-reports"));

        var act = () => MinecraftDiagnostics.FindCrash(temp.Path, "../secret.txt");

        act.Should().Throw<PathSafetyException>();
    }
}
