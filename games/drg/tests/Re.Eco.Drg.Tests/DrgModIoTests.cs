using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

public sealed class DrgModIoTests
{
    private const string MainUrl = "https://mod.io/g/drg/m/russian-dub-for-mcdwarves";
    private const string MainName = "Russian Dub for MC Dwarves";
    private const string DependencyUrl = "https://cdn.test/modhub.zip";

    [Theory]
    [InlineData("https://mod.io/g/drg/m/mod-hub", "mod-hub", null, null,
        "https://mod.io/g/drg/m/mod-hub")]
    [InlineData("https://mod.io/g/drg/m/mod-hub/", "mod-hub", null, null,
        "https://mod.io/g/drg/m/mod-hub")]
    [InlineData("mod.io/g/drg/m/mod-hub", "mod-hub", null, null,
        "https://mod.io/g/drg/m/mod-hub")]
    [InlineData("https://mod.io/g/drg/m/some-mod#description", "some-mod", null, null,
        "https://mod.io/g/drg/m/some-mod")]
    [InlineData("https://mod.io/g/drg/m/some-mod#2500275", "some-mod", 2500275L, null,
        "https://mod.io/g/drg/m/some-mod")]
    [InlineData("https://mod.io/g/drg/m/some-mod#2500275/5435864", "some-mod", 2500275L,
        5435864L, "https://mod.io/g/drg/m/some-mod#2500275/5435864")]
    public void ParsesDrgCatalogueLinks(
        string value,
        string nameId,
        long? modId,
        long? fileId,
        string pageUrl)
    {
        DrgModIoLink.TryParse(value, out var link).Should().BeTrue();
        link.NameId.Should().Be(nameId);
        link.ModId.Should().Be(modId);
        link.FileId.Should().Be(fileId);
        link.PageUrl.Should().Be(pageUrl);
    }

    [Theory]
    [InlineData("https://mod.io/g/valheim/m/mod-hub")]
    [InlineData("https://example.com/g/drg/m/mod-hub")]
    [InlineData("https://mod.io/g/drg/")]
    [InlineData("ftp://mod.io/g/drg/m/mod-hub")]
    public void RejectsForeignOrMalformedLinks(string value) =>
        DrgModIoLink.TryParse(value, out _).Should().BeFalse();

    [Fact]
    public async Task LinkAddsTheModAndItsDependencies()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub) { MainMd5 = Md5(dub) });
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Select(mod => mod.Name).Should().Equal(MainName, "Mod Hub");
        var mainEntry = added.Added[0];
        mainEntry.Url.Should().Be(MainUrl);
        mainEntry.ModIoModId.Should().Be(2500275);
        mainEntry.ModIoFileId.Should().Be(5435864);
        mainEntry.ModIoVersion.Should().Be("1.0");
        mainEntry.Dependencies.Should().Equal(1792770);
        var dependency = added.Added[1];
        dependency.ModIoModId.Should().Be(1792770);
        dependency.Dependencies.Should().BeEmpty();
        dependency.Source.Should().Be("https://mod.io/g/drg/m/mod-hub");
        added.Added.Should().OnlyContain(mod => mod.Enabled);
        mods.List().Mods.Should().HaveCount(2);
        var cache = DrgModIoCache.Load(Path.Combine(layout.CacheRoot, "modio-files.json"));
        cache.Find(2500275, 5435864)!.Sha256.Should().Be(mainEntry.Sha256);
    }

    [Fact]
    public async Task ReaddingUsesTheCachedLibraryFile()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(dub, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
            mods.Remove([MainName]);
        }

        var handler = new ModIoHandler(dub, hub) { FailDownloads = true };
        using var http2 = new HttpClient(handler);
        var reAdder = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);

        var added = await reAdder.AddAsync(
            [new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Should().ContainSingle(mod => mod.Name == MainName);
        handler.Requests.Should().NotContain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task ExistingLinkBackedDependencyIsSkippedWithAWarning()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        mods.Remove([MainName]);

        var added = await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Should().ContainSingle(mod => mod.Name == MainName);
        added.Warnings.Should().Contain(warning =>
            warning.Contains("Dependency 'Mod Hub' is already in profile", StringComparison.Ordinal));
        mods.List().Mods.Should().HaveCount(2);
    }

    [Fact]
    public async Task PinnedFileFragmentSelectsThatFile()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var pinned = ZipOfPak(temp.Path, "Pinned.pak", "pinned.zip");
        var handler = new ModIoHandler(dub, hub, pinned);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync(
            [new DrgModSource($"{MainUrl}#2500275/999")],
            true,
            CancellationToken.None);

        var entry = added.Added[0];
        entry.Url.Should().Be($"{MainUrl}#2500275/999");
        entry.ModIoFileId.Should().Be(999);
        entry.ModIoVersion.Should().Be("0.9");
        entry.Sha256.Should().Be(DrgPak.Inspect(Path.Combine(temp.Path, "Pinned.pak")).Sha256);
        handler.Requests.Should().Contain("https://mod.io/v1/games/@drg/mods/2500275/files/999");
        handler.Requests.Should().NotContain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task UpdateDownloadsANewerCatalogueFile()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var first = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(first, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        }

        var replacement = ZipOfPak(temp.Path, "DubV2.pak", "dubv2.zip");
        var handler = new ModIoHandler(replacement, hub)
        {
            MainFileId = 6000000,
            MainVersion = "1.1",
        };
        using var http2 = new HttpClient(handler);
        var updating = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        var refreshed = await updating.RefreshAsync([MainName], true, CancellationToken.None);

        var entry = refreshed.Added.Should().ContainSingle().Subject;
        entry.ModIoFileId.Should().Be(6000000);
        entry.ModIoVersion.Should().Be("1.1");
        entry.Sha256.Should().Be(DrgPak.Inspect(Path.Combine(temp.Path, "DubV2.pak")).Sha256);
        handler.Requests.Should().Contain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task UpdateSkipsTheDownloadWhenTheFileIdIsCurrent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(dub, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        }

        var handler = new ModIoHandler(dub, hub) { FailDownloads = true };
        using var http2 = new HttpClient(handler);
        var updating = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        var refreshed = await updating.RefreshAsync([MainName], true, CancellationToken.None);

        refreshed.Added.Should().BeEmpty();
        refreshed.Unchanged.Should().Contain(MainName);
        handler.Requests.Should().NotContain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task UpdateReinstallsAMissingDependency()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(dub, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
            mods.Remove(["Mod Hub"]);
        }

        var handler = new ModIoHandler(dub, hub);
        using var http2 = new HttpClient(handler);
        var updating = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        var refreshed = await updating.RefreshAsync([MainName], true, CancellationToken.None);

        refreshed.Added.Should().ContainSingle(mod => mod.Name == "Mod Hub");
        refreshed.Unchanged.Should().Contain(MainName);
        profiles.Read("default").Mods.Should().HaveCount(2);
    }

    [Fact]
    public async Task RepairedDependencyInheritsTheParentEnabledState()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(dub, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
            mods.SetEnabled([MainName], false);
            mods.Remove(["Mod Hub"]);
        }

        var handler = new ModIoHandler(dub, hub);
        using var http2 = new HttpClient(handler);
        var updating = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        await updating.RefreshAsync([MainName], true, CancellationToken.None);

        updating.List().Mods.Should().ContainSingle(mod =>
            mod.Name == "Mod Hub" && !mod.Enabled);
        updating.List().Mods.Should().ContainSingle(mod =>
            mod.Name == MainName && !mod.Enabled);
    }

    [Fact]
    public async Task OutdatedReportsANewerFileWithoutDownloading()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(dub, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        }

        var handler = new ModIoHandler(dub, hub)
        {
            MainFileId = 6000000,
            MainVersion = "1.1",
            FailDownloads = true,
        };
        using var http2 = new HttpClient(handler);
        var checking = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        var listing = await checking.CheckUpdatesAsync(true, CancellationToken.None);

        listing.Updates.Should().NotBeNull();
        var report = listing.Updates!;
        report.Checked.Should().Be(1);
        report.Updates.Should().Be(1);
        report.Entries.Should().ContainSingle();
        report.Entries[0].Name.Should().Be(MainName);
        report.Entries[0].InstalledFileId.Should().Be(5435864);
        report.Entries[0].LatestFileId.Should().Be(6000000);
        report.Entries[0].LatestVersion.Should().Be("1.1");
        handler.Requests.Should().NotContain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task OutdatedNeedsNetworkConsent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        Func<Task> check = () => mods.CheckUpdatesAsync(false, CancellationToken.None);

        await check.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--allow-network*");
    }

    [Fact]
    public async Task Md5MismatchIsRejected()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub)
        {
            MainMd5 = new string('0', 32),
        });
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        Func<Task> add = () => mods.AddAsync([new DrgModSource(MainUrl)], true,
            CancellationToken.None);

        await add.Should().ThrowAsync<InvalidDataException>().WithMessage("*MD5*");
        mods.List().Mods.Should().BeEmpty();
        Directory.EnumerateFileSystemEntries(layout.CacheRoot)
            .Where(entry => Path.GetFileName(entry) != ".transfer-locks")
            .Should().BeEmpty();
    }

    [Fact]
    public async Task DuplicateModIoModIsRefusedBeforeDownloading()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var handler = new ModIoHandler(dub, hub);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        Func<Task> duplicate = () => mods.AddAsync(
            [new DrgModSource(MainUrl, "Dub Copy")],
            true,
            CancellationToken.None);

        await duplicate.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already in profile*");
        handler.Requests.Count(url => url == "https://cdn.test/dub.zip").Should().Be(1);
    }

    [Fact]
    public async Task EnableCascadesToDependenciesAndAuditReportsDisabled()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        mods.SetEnabled(["Mod Hub"], false);

        mods.Audit().Issues.Should().Contain(issue =>
            issue.Code == "drg-modio-dependency-disabled"
            && issue.Mods.Contains(MainName));

        var enabled = mods.SetEnabled([MainName], true);

        enabled.Mods.Should().OnlyContain(mod => mod.Enabled);
        mods.Audit().Issues.Should().NotContain(issue =>
            issue.Code == "drg-modio-dependency-disabled"
            || issue.Code == "drg-modio-dependency-missing");
    }

    [Fact]
    public async Task EnablingAnUnrelatedModLeavesADisabledDependencyOff()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var other = ZipOfPak(temp.Path, "Other.pak", "other.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync(
            [new DrgModSource(Path.Combine(temp.Path, "Other.pak"), "Other")],
            false,
            CancellationToken.None);
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        mods.SetEnabled(["Mod Hub", "Other"], false);

        var enabled = mods.SetEnabled(["Other"], true);

        enabled.Mods.Should().ContainSingle(mod => mod.Name == "Mod Hub" && !mod.Enabled);
        enabled.Mods.Should().ContainSingle(mod => mod.Name == "Other" && mod.Enabled);
    }

    [Fact]
    public async Task AuditReportsAMissingDependency()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        mods.Remove(["Mod Hub"]);

        var issue = mods.Audit().Issues.Single(issue =>
            issue.Code == "drg-modio-dependency-missing");

        issue.Mods.Should().Contain(MainName);
        issue.Fix.Should().Contain("mods update");
    }

    [Fact]
    public async Task MalformedCacheEntryIsTreatedAsAMiss()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        Directory.CreateDirectory(layout.CacheRoot);
        File.WriteAllText(
            Path.Combine(layout.CacheRoot, "modio-files.json"),
            """{"2500275/5435864":{"sha256":"deadbeef","size":1}}""");
        var handler = new ModIoHandler(dub, hub);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Should().HaveCount(2);
        handler.Requests.Should().Contain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task SharedDependencyIsEnabledForAnEnabledParent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(dub, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        }
        var document = profiles.Read("default");
        var main = document.Mods.Single(mod => mod.Name == MainName);
        profiles.Save(document with
        {
            Mods =
            [
                main with { Name = "A", Enabled = false },
                main with { Name = "B", Enabled = true },
            ],
        });

        var handler = new ModIoHandler(dub, hub);
        using var http2 = new HttpClient(handler);
        var updating = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        await updating.RefreshAsync(["A", "B"], true, CancellationToken.None);

        profiles.Read("default").Mods.Should().ContainSingle(mod =>
            mod.Name == "Mod Hub" && mod.Enabled);
    }

    [Fact]
    public async Task ContentIdenticalLocalDependencyIsAdopted()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync(
            [new DrgModSource(Path.Combine(temp.Path, "ModHub.pak"), "Mod Hub")],
            false,
            CancellationToken.None);

        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        var document = profiles.Read("default");
        document.Mods.Should().HaveCount(2);
        var dependency = document.Mods.Single(mod => mod.Name == "Mod Hub");
        dependency.ModIoModId.Should().Be(1792770);
        dependency.ModIoFileId.Should().Be(4904179);
        mods.Audit().Issues.Should().NotContain(issue =>
            issue.Code == "drg-modio-dependency-missing");
    }

    [Fact]
    public async Task DependencyNameCollisionGetsADisambiguatedEntry()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        ZipOfPak(temp.Path, "OtherHub.pak", "otherhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync(
            [new DrgModSource(Path.Combine(temp.Path, "OtherHub.pak"), "Mod Hub")],
            false,
            CancellationToken.None);

        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        var document = profiles.Read("default");
        document.Mods.Should().ContainSingle(mod => mod.Name == "Mod Hub (mod.io)")
            .Which.ModIoModId.Should().Be(1792770);
        mods.Audit().Issues.Should().NotContain(issue =>
            issue.Code == "drg-modio-dependency-missing");
    }

    [Fact]
    public async Task MetadataRetriesAfterRateLimit()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var handler = new ModIoHandler(dub, hub, metadataFailures: 1);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Should().HaveCount(2);
        handler.Requests.Count(url =>
            url == "https://mod.io/v1/games/@drg/mods/@russian-dub-for-mcdwarves").Should().Be(2);
    }

    [Fact]
    public async Task NestedDependenciesKeepTheirOwnGraphAndCascade()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var shout = ZipOfPak(temp.Path, "Shout.pak", "shout.zip");
        var voice = ZipOfPak(temp.Path, "Voice.pak", "voice.zip");
        var handler = new ModIoHandler(dub, hub, shout: shout, voice: voice) { Nested = true };
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Should().HaveCount(3);
        added.Added[0].Dependencies.Should().Equal(300);
        added.Added[1].Dependencies.Should().Equal(301);
        added.Added[2].Dependencies.Should().BeEmpty();
        mods.SetEnabled(["Voice Pack"], false);
        mods.Audit().Issues.Should().Contain(issue =>
            issue.Code == "drg-modio-dependency-disabled"
            && issue.Mods.Contains("Shout Framework"));
        mods.SetEnabled([MainName], true).Mods.Should().OnlyContain(mod => mod.Enabled);
    }

    [Fact]
    public async Task DownloadRetriesAfterServerError()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var handler = new ModIoHandler(dub, hub, downloadFailures: 1)
        {
            MainMd5 = Md5(dub),
        };
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        added.Added.Should().HaveCount(2);
        handler.Requests.Count(url => url == "https://cdn.test/dub.zip").Should().Be(2);
    }

    [Fact]
    public async Task TokenModeUsesTheOfficialApiAndBearer()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var handler = new TokenHandler(hub);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(
            layout,
            profiles,
            new DrgIntegrator(layout),
            http,
            () => false,
            modIoToken: "secret");
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync(
            [new DrgModSource("https://mod.io/g/drg/m/mod-hub")],
            true,
            CancellationToken.None);

        added.Added.Should().ContainSingle(mod => mod.Name == "Mod Hub");
        var apiRequests = handler.Requests
            .Where(request => request.Url.StartsWith("https://api.mod.io", StringComparison.Ordinal))
            .ToArray();
        apiRequests.Should().HaveCount(2);
        apiRequests.Should().OnlyContain(request =>
            request.Authorization != null
            && request.Authorization.Scheme == "Bearer"
            && request.Authorization.Parameter == "secret");
        apiRequests.Should().OnlyContain(request => request.ModioKey == null);
        handler.Requests.Should().Contain(request =>
            request.Url.StartsWith(
                "https://api.mod.io/v1/games/2475/mods?name_id=mod-hub",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task ObservedDownloadCacheIsReusedWithoutANetworkRequest()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var handler = new ModIoHandler(dub, hub);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);
        mods.Remove([MainName, "Mod Hub"]);
        Directory.Delete(layout.LibraryRoot, recursive: true);
        File.Delete(Path.Combine(layout.CacheRoot, "modio-files.json"));
        var downloads = handler.Requests.Count(url => url == "https://cdn.test/dub.zip");

        var added = await mods.AddAsync(
            [new DrgModSource(MainUrl, "Main Again")],
            true,
            CancellationToken.None);

        added.Added.Should().ContainSingle(mod => mod.Name == "Main Again");
        handler.Requests.Count(url => url == "https://cdn.test/dub.zip")
            .Should().Be(downloads, "the observed cache holds the exact URL bytes");
    }

    [Fact]
    public async Task DirectUrlDownloadRetriesAfterTransientServerError()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var pak = CreateLocalPak(temp.Path);
        var handler = new FlakyHandler(File.ReadAllBytes(pak));
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync(
            [new DrgModSource("https://example.test/Retry.pak")], true, CancellationToken.None);

        added.Added.Should().ContainSingle();
        handler.Requests.Should().Be(2);
    }

    [Fact]
    public async Task DownloadReportsByteProgress()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var progress = new RecordingProgress<DrgTransferProgress>();
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(
            layout,
            profiles,
            new DrgIntegrator(layout),
            http,
            () => false,
            progress: progress);
        profiles.EnsureDefaultActive();

        await mods.AddAsync([new DrgModSource(MainUrl)], true, CancellationToken.None);

        progress.Reports.Should().NotBeEmpty();
        progress.Reports.Should().Contain(report =>
            report.Item == MainName
            && report.CompletedBytes == dub.Length
            && report.TotalBytes == dub.Length);
    }

    [Fact]
    public async Task LiveModIoContract()
    {
        if (Environment.GetEnvironmentVariable("RL_DRG_LIVE") != "1")
            return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var client = new DrgModIoClient(http);
        var resolved = await client.ResolveAsync(
            new DrgModIoLink("mod-hub", null, null), CancellationToken.None);

        resolved.Main.ModId.Should().Be(1792770);
        resolved.Main.NameId.Should().Be("mod-hub");
        resolved.Main.FileId.Should().BeGreaterThan(0);
        resolved.Main.DownloadUrl.Should().StartWith("https://");
        resolved.Main.Version.Should().NotBeNullOrWhiteSpace();
        using var request = new HttpRequestMessage(HttpMethod.Head, resolved.Main.DownloadUrl);
        using var response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead);
        response.IsSuccessStatusCode.Should().BeTrue();
    }

    [Fact]
    public async Task LinkNeedsNetworkConsent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        using var http = new HttpClient(new ModIoHandler([], []));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        Func<Task> add = () => mods.AddAsync(
            [new DrgModSource("https://mod.io/g/drg/m/mod-hub")],
            false,
            CancellationToken.None);

        await add.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--allow-network*");
    }

    [Fact]
    public async Task OtherModIoGamesAreRejected()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        using var http = new HttpClient(new ModIoHandler([], []));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        Func<Task> add = () => mods.AddAsync(
            [new DrgModSource("https://mod.io/g/valheim/m/mods")],
            true,
            CancellationToken.None);

        await add.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Deep Rock*");
    }

    private static string CreateLocalPak(string directory)
    {
        var path = Path.Combine(directory, "LocalRetry.pak");
        using var stream = File.Create(path);
        var writer = new PakBuilder()
            .Compression([PakCompression.Zlib])
            .Writer(stream, PakVersion.V11, "../../../");
        writer.WriteFile("FSD/Content/Test/LocalRetry.uasset", [1, 2, 3]);
        writer.WriteIndex();
        return path;
    }

    private sealed class FlakyHandler(byte[] content) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(Requests == 1
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(content),
                });
        }
    }

    private static string Md5(byte[] content) =>
        Convert.ToHexString(MD5.HashData(content)).ToLowerInvariant();

    private static byte[] ZipOfPak(string directory, string pakName, string zipName)
    {
        var path = Path.Combine(directory, pakName);
        using (var stream = File.Create(path))
        {
            var writer = new PakBuilder()
                .Compression([PakCompression.Zlib])
                .Writer(stream, PakVersion.V11, "../../../");
            writer.WriteFile(
                "FSD/Content/Test/" + Path.GetFileNameWithoutExtension(pakName) + ".uasset",
                [1, 2, 3]);
            writer.WriteIndex();
        }
        var zip = Path.Combine(directory, zipName);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(path, pakName);
        return File.ReadAllBytes(zip);
    }

    private sealed class ModIoHandler : HttpMessageHandler
    {
        private readonly byte[] _dub;
        private readonly byte[] _hub;
        private readonly byte[]? _pinned;
        private readonly byte[]? _shout;
        private readonly byte[]? _voice;
        private int _metadataFailures;
        private int _downloadFailures;

        public ModIoHandler(
            byte[] dub,
            byte[] hub,
            byte[]? pinned = null,
            int metadataFailures = 0,
            int downloadFailures = 0,
            byte[]? shout = null,
            byte[]? voice = null)
        {
            _dub = dub;
            _hub = hub;
            _pinned = pinned;
            _metadataFailures = metadataFailures;
            _downloadFailures = downloadFailures;
            _shout = shout;
            _voice = voice;
        }

        public bool Nested { get; init; }

        public long MainFileId { get; init; } = 5435864;

        public string MainVersion { get; init; } = "1.0";

        public string? MainMd5 { get; init; }

        public bool FailDownloads { get; init; }

        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            switch (url)
            {
                case "https://mod.io/v1/games/@drg/mods/@russian-dub-for-mcdwarves":
                    if (_metadataFailures > 0)
                    {
                        _metadataFailures--;
                        var retry = new HttpResponseMessage((HttpStatusCode)429);
                        retry.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                        return Task.FromResult(retry);
                    }
                    return Task.FromResult(Json(MainJson));
                case "https://mod.io/v1/games/@drg/mods/2500275/dependencies?_limit=100":
                    return Task.FromResult(Json(Nested ? NestedRootJson : DependenciesJson));
                case "https://mod.io/v1/games/@drg/mods/300/dependencies?_limit=100":
                    return Task.FromResult(Json(NestedLeafJson));
                case "https://mod.io/v1/games/@drg/mods/2500275/files/999":
                    return Task.FromResult(Json(PinnedJson));
                case "https://cdn.test/dub.zip":
                    if (FailDownloads)
                        return Task.FromResult(Error());
                    if (_downloadFailures > 0)
                    {
                        _downloadFailures--;
                        return Task.FromResult(Error());
                    }
                    return Task.FromResult(Bytes(_dub));
                case "https://cdn.test/modhub.zip":
                    return Task.FromResult(Bytes(_hub));
                case "https://cdn.test/shout.zip" when _shout is not null:
                    return Task.FromResult(Bytes(_shout));
                case "https://cdn.test/voice.zip" when _voice is not null:
                    return Task.FromResult(Bytes(_voice));
                case "https://cdn.test/pinned.zip" when _pinned is not null:
                    return Task.FromResult(Bytes(_pinned));
                default:
                    return Task.FromResult(NotFound());
            }
        }

        private string MainJson => JsonSerializer.Serialize(new
        {
            id = 2500275,
            name = "Russian Dub for MC/Dwarves",
            name_id = "russian-dub-for-mcdwarves",
            dependencies = true,
            modfile = new
            {
                id = MainFileId,
                filename = "sf_rudub.zip",
                filesize = _dub.Length,
                version = MainVersion,
                filehash = MainMd5 is null ? null : new { md5 = MainMd5 },
                download = new { binary_url = "https://cdn.test/dub.zip" },
            },
        });

        private string DependenciesJson => JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new
                {
                    id = 1792770,
                    name = "Mod Hub",
                    name_id = "mod-hub",
                    dependencies = false,
                    modfile = new
                    {
                        id = 4904179,
                        filename = "modhub.zip",
                        filesize = _hub.Length,
                        version = "2.0",
                        download = new { binary_url = DependencyUrl },
                    },
                },
            },
        });

        private string NestedRootJson => JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new
                {
                    id = 300,
                    name = "Shout Framework",
                    name_id = "shout-framework",
                    dependencies = true,
                    modfile = new
                    {
                        id = 500,
                        filename = "shout.zip",
                        filesize = _shout?.Length ?? 0,
                        version = "3.6.3",
                        download = new { binary_url = "https://cdn.test/shout.zip" },
                    },
                },
            },
        });

        private string NestedLeafJson => JsonSerializer.Serialize(new
        {
            data = new[]
            {
                new
                {
                    id = 301,
                    name = "Voice Pack",
                    name_id = "voice-pack",
                    dependencies = false,
                    modfile = new
                    {
                        id = 600,
                        filename = "voice.zip",
                        filesize = _voice?.Length ?? 0,
                        version = "1.0",
                        download = new { binary_url = "https://cdn.test/voice.zip" },
                    },
                },
            },
        });

        private string PinnedJson => JsonSerializer.Serialize(new
        {
            id = 999,
            filename = "pinned.zip",
            filesize = _pinned?.Length ?? 0,
            version = "0.9",
            download = new { binary_url = "https://cdn.test/pinned.zip" },
        });

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        private static HttpResponseMessage Bytes(byte[] content) => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        };

        private static HttpResponseMessage Error() =>
            new(HttpStatusCode.InternalServerError);

        private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
    }

    private sealed class RecordingProgress<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];

        public void Report(T value) => Reports.Add(value);
    }

    private sealed class TokenHandler(byte[] hub) : HttpMessageHandler
    {
        public List<(string Url, AuthenticationHeaderValue? Authorization, string? ModioKey)>
            Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            var modioKey = request.Headers.TryGetValues("X-Modio-Key", out var values)
                ? values.FirstOrDefault()
                : null;
            Requests.Add((url, request.Headers.Authorization, modioKey));
            switch (url)
            {
                case "https://api.mod.io/v1/games/2475/mods?name_id=mod-hub&_limit=10":
                    return Task.FromResult(Json(
                        """{"data":[{"id":1792770,"name":"Mod Hub","name_id":"mod-hub","dependencies":false}]}"""));
                case "https://api.mod.io/v1/games/2475/mods/1792770":
                    return Task.FromResult(Json(
                        $$"""
                        {
                          "id": 1792770,
                          "name": "Mod Hub",
                          "name_id": "mod-hub",
                          "dependencies": false,
                          "modfile": {
                            "id": 4904179,
                            "filename": "modhub.zip",
                            "filesize": {{hub.Length}},
                            "version": "1.2.5",
                            "download": { "binary_url": "https://cdn.test/modhub.zip" }
                          }
                        }
                        """));
                case "https://cdn.test/modhub.zip":
                    return Task.FromResult(Bytes(hub));
                default:
                    return Task.FromResult(NotFound());
            }
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        private static HttpResponseMessage Bytes(byte[] content) => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        };

        private static HttpResponseMessage NotFound() =>
            new(HttpStatusCode.NotFound);
    }
}
