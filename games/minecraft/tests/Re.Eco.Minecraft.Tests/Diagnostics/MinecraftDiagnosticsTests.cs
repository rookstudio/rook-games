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
