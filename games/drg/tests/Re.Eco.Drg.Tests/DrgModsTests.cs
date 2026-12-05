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
            layout, profiles, new DrgIntegrator(layout), new HttpClient(), () => false);
        var pak = CreatePak(temp.Path, "Test.pak");
        var zip = Path.Combine(temp.Path, "Zipped.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(pak, "mods/Test.pak");

        profiles.EnsureDefaultActive();
        var added = await mods.AddAsync([new DrgModSource(pak)], false, CancellationToken.None);
        added.Added.Should().ContainSingle();
        var library = layout.LibraryFile(added.Added[0].Sha256);
        File.Exists(library).Should().BeTrue();

        var listing = mods.List();
        listing.Mods.Should().ContainSingle(mod => mod.Name == "Test" && mod.Enabled);
        mods.SetEnabled(["Test"], false).Mods.Should().ContainSingle(mod => !mod.Enabled);
        mods.SetEnabled(["Test"], true).Mods.Should().ContainSingle(mod => mod.Enabled);

        var zipped = await mods.AddAsync(
            [new DrgModSource(zip, "Zipped")], false, CancellationToken.None);
        zipped.Added.Should().ContainSingle(mod => mod.Name == "Zipped");
        mods.List().Mods.Should().HaveCount(2);
        Directory.EnumerateFileSystemEntries(layout.CacheRoot).Should().BeEmpty();

        mods.Remove(["Zipped"]).Mods.Should().ContainSingle();
        Func<Task> duplicate = () => mods.AddAsync(
            [new DrgModSource(pak, "Test")], false, CancellationToken.None);
        await duplicate.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ApplyRefusesWhenTheGameIsRunning()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout, profiles, new DrgIntegrator(layout), new HttpClient(), () => true);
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
            layout, profiles, new DrgIntegrator(layout), http, () => false);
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
        Directory.EnumerateFileSystemEntries(layout.CacheRoot).Should().BeEmpty();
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

    private static string CreatePak(string directory, string name)
    {
        var path = Path.Combine(directory, name);
        using var stream = File.Create(path);
        var writer = new PakBuilder()
            .Compression([PakCompression.Zlib])
            .Writer(stream, PakVersion.V11, "../../../");
        writer.WriteFile("FSD/Content/Test/Test.uasset", [1, 2, 3]);
        writer.WriteIndex();
        return path;
    }
}
