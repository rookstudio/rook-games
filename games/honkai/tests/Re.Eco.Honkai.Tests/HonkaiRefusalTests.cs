using FluentAssertions;
using Re.Eco.Honkai;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Honkai.Tests;

public sealed class HonkaiRefusalTests
{
    [Fact]
    public async Task ApplyRefusesWithoutConfirmation()
    {
        using var tree = new TempTree();
        var update = await NonSteamUpdateAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: false,
                AllowDownload: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.ConfirmationRequired);
    }

    [Fact]
    public async Task ApplyRefusesWithoutTheDownloadGrant()
    {
        using var tree = new TempTree();
        var update = await NonSteamUpdateAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: true,
                AllowDownload: false)));

        exception.Code.Should().Be(GameUpdateErrorCodes.DownloadNotAllowed);
    }

    [Fact]
    public async Task ApplyNeverWritesAnOwnedInstallAndNamesTheOfficialLauncher()
    {
        using var tree = new TempTree();
        var update = await NonSteamUpdateAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: true,
                AllowDownload: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl honkai update open");
        exception.Message.Should().Contain("Sophon");
    }

    [Fact]
    public async Task ApplyRefusesASteamInstallAsNotOwned()
    {
        using var tree = new TempTree();
        var update = await SteamUpdateAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: true,
                AllowDownload: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("Steam");
        exception.Message.Should().Contain("rl honkai update open");
    }

    [Fact]
    public async Task RepairRefusesAnOwnedInstallAndNamesTheOfficialLauncher()
    {
        using var tree = new TempTree();
        var (_, verify, _, _) = await VerifyForAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("rl honkai update open");
    }

    [Fact]
    public async Task RepairRefusesASteamInstallAndNamesSteamVerification()
    {
        using var tree = new TempTree();
        var (_, verify, _, _) = await VerifyForAsync(tree, steam: true);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: true)));

        exception.Code.Should().Be(GameUpdateErrorCodes.NotOwned);
        exception.Message.Should().Contain("Verify integrity of game files");
        exception.Message.Should().Contain("rl honkai update open");
    }

    [Fact]
    public async Task RepairRequiresConfirmationBeforeItsNotOwnedRefusal()
    {
        using var tree = new TempTree();
        var (_, verify, _, _) = await VerifyForAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            verify.RepairAsync(new GameRepairRequest(
                GameId: HonkaiIdentity.EcosystemId,
                Confirmed: false)));

        exception.Code.Should().Be(GameUpdateErrorCodes.ConfirmationRequired);
    }

    private static async Task<HonkaiClientUpdate> NonSteamUpdateAsync(TempTree tree)
    {
        var settings = new HonkaiSettingsStore(new InMemoryStore());
        await settings.SetGameDirectoryAsync(tree.Install());
        var update = new HonkaiClientUpdate(
            new HonkaiDiscovery(new TestHonkaiPlatform { IsWindows = false }, settings),
            settings,
            new HonkaiVersionSource(new HttpClient()));
        return update;
    }

    private static async Task<HonkaiClientUpdate> SteamUpdateAsync(TempTree tree)
    {
        var root = tree.Install();
        var settings = new HonkaiSettingsStore(new InMemoryStore());
        var platform = new TestHonkaiPlatform { IsWindows = true }
            .SetRegistry(HonkaiIdentity.SteamRegistryKey, root);
        return new HonkaiClientUpdate(
            new HonkaiDiscovery(platform, settings),
            settings,
            new HonkaiVersionSource(new HttpClient()));
    }

    private static async Task<(HonkaiDiscovery Discovery, HonkaiClientVerify Verify,
        HonkaiClientUpdate Update, IHonkaiPlatform Platform)> VerifyForAsync(
        TempTree tree,
        bool steam = false)
    {
        var store = new InMemoryStore();
        var settings = new HonkaiSettingsStore(store);
        TestHonkaiPlatform platform;
        if (steam)
        {
            var root = tree.Install();
            platform = new TestHonkaiPlatform { IsWindows = true }
                .SetRegistry(HonkaiIdentity.SteamRegistryKey, root);
        }
        else
        {
            await settings.SetGameDirectoryAsync(tree.Install());
            platform = new TestHonkaiPlatform { IsWindows = false };
        }

        var discovery = new HonkaiDiscovery(platform, settings);
        return (
            discovery,
            new HonkaiClientVerify(discovery, platform),
            new HonkaiClientUpdate(discovery, settings, new HonkaiVersionSource(new HttpClient())),
            platform);
    }
}
