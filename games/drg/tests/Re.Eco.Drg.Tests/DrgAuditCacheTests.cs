using FluentAssertions;

namespace Re.Eco.Drg.Tests;

public sealed class DrgAuditCacheTests
{
    [Fact]
    public async Task ShallowReportIsCachedAndInvalidatedByALibraryChange()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        Directory.CreateDirectory(layout.LibraryRoot);
        var sha = new string('a', 64);
        var document = new DrgProfileDocument(
            "default",
            1,
            DateTimeOffset.UtcNow,
            [
                new DrgProfileMod(
                    "Test", true, sha, 3, "local", null, "V11", "", [], [],
                    DateTimeOffset.UtcNow),
            ]);

        var first = await DrgAudit.AnalyzeAsync(layout, TestPakCodec.Instance, document);
        var cache = Path.Combine(layout.LauncherRoot, ".audit");
        Directory.GetFiles(cache, "default-*.json").Should().ContainSingle();

        var second = await DrgAudit.AnalyzeAsync(layout, TestPakCodec.Instance, document);
        second.Issues.Should().BeEquivalentTo(first.Issues);
        Directory.GetFiles(cache, "default-*.json")
            .Should().ContainSingle("an unchanged profile reuses its shallow report");

        var path = layout.LibraryFile(sha);
        File.WriteAllBytes(path, [1, 2, 3]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        var third = await DrgAudit.AnalyzeAsync(layout, TestPakCodec.Instance, document);
        Directory.GetFiles(cache, "default-*.json")
            .Should().HaveCount(2, "a new library stamp is a different report");
        third.Issues.Should().NotBeEquivalentTo(
            first.Issues,
            "the second report reads the changed library instead of the cached missing-file finding");
    }
}
