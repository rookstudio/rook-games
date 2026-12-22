using System.IO.Compression;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

public sealed class DrgModsTests
{
    [Fact]
    public async Task AddEnableDisableRemoveKeepsOneLibraryCopy()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        var pak = CreatePak(temp.Path, "Test.pak");
        var zip = Path.Combine(temp.Path, "Zipped.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(pak, "mods/Test.pak");

        profiles.EnsureDefaultActive();
        var added = await mods.AddAsync([new DrgModSource(pak)], false, CancellationToken.None);
        added.Added.Should().ContainSingle();
        var library = layout.LibraryFile(added.Added[0].Sha256);
        File.Exists(library).Should().BeTrue();

        var listing = await mods.ListAsync();
        listing.Mods.Should().ContainSingle(mod => mod.Name == "Test" && mod.Enabled);
        (await mods.SetEnabledAsync(["Test"], false)).Mods.Should().ContainSingle(mod => !mod.Enabled);
        (await mods.SetEnabledAsync(["Test"], true)).Mods.Should().ContainSingle(mod => mod.Enabled);

        var zipped = await mods.AddAsync(
            [new DrgModSource(zip, "Zipped")], false, CancellationToken.None);
        zipped.Added.Should().ContainSingle(mod => mod.Name == "Zipped");
        (await mods.ListAsync()).Mods.Should().HaveCount(2);
        Directory.EnumerateFileSystemEntries(layout.CacheRoot).Should().BeEmpty();

        (await mods.RemoveAsync(["Zipped"])).Mods.Should().ContainSingle();
        Func<Task> duplicate = () => mods.AddAsync(
            [new DrgModSource(pak, "Test")], false, CancellationToken.None);
        await duplicate.Should().ThrowAsync<InvalidOperationException>();
    }


    [Fact]
    public async Task OrderAllIsRefusedWithoutChangingTheProfile()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(CreatePak(temp.Path, "Test.pak"))], false,
            CancellationToken.None);

        Func<Task> order = () => mods.MoveToFrontAsync(["all"]);
        await order.Should().ThrowAsync<InvalidOperationException>().WithMessage("*all*");
        (await mods.ListAsync()).Mods.Should().ContainSingle(mod => mod.Name == "Test");
    }

    [Fact]
    public async Task AddValidatesEverySourceBeforeStoringAny()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var first = CreatePak(temp.Path, "First.pak");
        var second = CreatePak(temp.Path, "Second.pak");
        Func<Task> add = () => mods.AddAsync(
            [new DrgModSource(first), new DrgModSource(second, "First")], false,
            CancellationToken.None);

        await add.Should().ThrowAsync<InvalidOperationException>();
        (await mods.ListAsync()).Mods.Should().BeEmpty();
        Directory.Exists(layout.LibraryRoot).Should().BeFalse();
    }

    [Fact]
    public async Task AuditReportsConflictsAndUnsafeFiles()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var first = CreatePak(temp.Path, "First.pak", "FSD/Content/Shared/Base.uasset");
        var second = CreatePak(temp.Path, "Second.pak", "FSD/Content/Shared/Base.uasset");
        await mods.AddAsync([new DrgModSource(first, "First")], false, CancellationToken.None);
        await mods.AddAsync([new DrgModSource(second, "Second")], false, CancellationToken.None);

        var audit = await mods.AuditAsync();
        audit.Conflicts.Should().Contain(conflict =>
            conflict.Path == "FSD/Content/Shared/Base.uasset" && conflict.Winner == "First");
        audit.Issues.Should().Contain(issue => issue.Code == "drg-path-conflict");
    }


    [Fact]
    public async Task AuditCoversTheExternalLintSet()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var path = Path.Combine(temp.Path, "Unsafe.pak");
        using (var stream = File.Create(path))
        {
            var writer = new PakBuilder()
                .Compression([PakCompression.Zlib])
                .Writer(stream, PakVersion.V11, "../../../");
            writer.WriteFile("FSD/Content/Test/Only.uasset", [1]);
            writer.WriteFile("FSD/Content/Test/Effect.ushaderbytecode", [2]);
            writer.WriteFile("FSD/Content/Test/readme.txt", [3]);
            writer.WriteFile("FSD/Content/Test/AssetRegistry.bin", [4]);
            writer.WriteIndex();
        }
        await mods.AddAsync([new DrgModSource(path, "Unsafe")], false, CancellationToken.None);

        var codes = (await mods.AuditAsync()).Issues.Select(issue => issue.Code).ToArray();
        codes.Should().Contain("drg-split-asset-pair");
        codes.Should().Contain("drg-shader-file");
        codes.Should().Contain("drg-non-asset-file");
        (await mods.AuditAsync()).Issues.Should().Contain(issue =>
            issue.Code == "drg-non-asset-file" && issue.Severity == DrgIssueSeverity.Info);
    }

    [Fact]
    public async Task VerifyDetectsMissingAndCorruptLibraryFiles()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        profiles.EnsureDefaultActive();
        var added = await mods.AddAsync(
            [new DrgModSource(CreatePak(temp.Path, "Test.pak"))], false, CancellationToken.None);
        var sha = added.Added[0].Sha256;

        mods.Verify().Failed.Should().Be(0);
        File.WriteAllBytes(layout.LibraryFile(sha), [1, 2, 3]);
        var report = mods.Verify();
        report.Failed.Should().Be(1);
        report.Entries.Single().Ok.Should().BeFalse();
    }


    [Fact]
    public async Task ConcurrentAddsDoNotLoseProfileEntries()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        profiles.EnsureDefaultActive();
        var first = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        var second = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => false);
        var a = CreatePak(temp.Path, "A.pak");
        var b = CreatePak(temp.Path, "B.pak");

        await Task.WhenAll(
            first.AddAsync([new DrgModSource(a, "A")], false, CancellationToken.None),
            second.AddAsync([new DrgModSource(b, "B")], false, CancellationToken.None));

        (await first.ListAsync()).Mods.Select(mod => mod.Name).Should().BeEquivalentTo(["A", "B"]);
    }

    [Fact]
    public async Task ApplyRefusesWhenTheGameIsRunning()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), new HttpClient(), () => true);
        Func<Task> apply = () => mods.ApplyAsync(false, CancellationToken.None);
        var exception = await apply.Should().ThrowAsync<InvalidOperationException>();
        exception.WithMessage("*running*");
    }


    [Fact]
    public async Task UrlAddNeedsConsentAndCleansCache()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var source = CreatePak(temp.Path, "Remote.pak");
        var bytes = await File.ReadAllBytesAsync(source);
        using var http = new HttpClient(new StubHandler(bytes));
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        profiles.EnsureDefaultActive();

        Func<Task> noConsent = () => mods.AddAsync(
            [new DrgModSource("https://example.test/Remote.pak")], false, CancellationToken.None);
        await noConsent.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--allow-network*");

        var added = await mods.AddAsync(
            [new DrgModSource("https://example.test/Remote.pak")], true, CancellationToken.None);
        var entry = added.Added.Should().ContainSingle().Subject;
        entry.Url.Should().Be("https://example.test/Remote.pak");
        File.Exists(layout.LibraryFile(entry.Sha256)).Should().BeTrue();
        Directory.EnumerateFiles(layout.CacheRoot)
            .Select(Path.GetFileName)
            .Should().OnlyContain(name => name!.StartsWith("observed-", StringComparison.Ordinal));
    }

    private sealed class StubHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content),
            });
    }

    private static string CreatePak(string directory, string name, string entry =
        "FSD/Content/Test/Test.uasset")
    {
        var path = Path.Combine(directory, name);
        using var stream = File.Create(path);
        var writer = new PakBuilder()
            .Compression([PakCompression.Zlib])
            .Writer(stream, PakVersion.V11, "../../../");
        writer.WriteFile(entry, [1, 2, 3]);
        writer.WriteFile(entry[..^7] + ".uexp", [4, 5]);
        writer.WriteIndex();
        return path;
    }
}
