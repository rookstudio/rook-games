using FluentAssertions;
using Re.Eco.HoYo;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoRefusalTests
{
    [Fact]
    public async Task ApplyRefusesWithoutConfirmation()
    {
        using var tree = new TempTree();
        var update = await NonSteamUpdateAsync(tree);

        var exception = await Assert.ThrowsAsync<GameUpdateException>(() =>
            update.ApplyAsync(new GameUpdateRequest(
                GameId: Game.Descriptor.EcosystemId,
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
                GameId: Game.Descriptor.EcosystemId,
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
                GameId: Game.Descriptor.EcosystemId,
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
                GameId: Game.Descriptor.EcosystemId,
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
                GameId: Game.Descriptor.EcosystemId,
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
                GameId: Game.Descriptor.EcosystemId,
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
                GameId: Game.Descriptor.EcosystemId,
                Confirmed: false)));

        exception.Code.Should().Be(GameUpdateErrorCodes.ConfirmationRequired);
    }

    private static async Task<HoYoClientUpdate> NonSteamUpdateAsync(TempTree tree)
    {
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(tree.Install());
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings),
            settings,
            new HoYoVersionSource(new HttpClient(), Game.Descriptor));
        return update;
    }

    private static async Task<HoYoClientUpdate> SteamUpdateAsync(TempTree tree)
    {
        var root = tree.Install();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        var platform = new TestHoYoPlatform { IsWindows = true }
            .SetRegistry(Game.Descriptor.SteamRegistryKey!, root);
        return new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, platform, settings),
            settings,
            new HoYoVersionSource(new HttpClient(), Game.Descriptor));
    }

    private static async Task<(HoYoDiscovery Discovery, HoYoClientVerify Verify,
        HoYoClientUpdate Update, IHoYoPlatform Platform)> VerifyForAsync(
        TempTree tree,
        bool steam = false)
    {
        var store = new InMemoryStore();
        var settings = new HoYoSettingsStore(store, Game.Descriptor);
        TestHoYoPlatform platform;
        if (steam)
        {
            var root = tree.Install();
            platform = new TestHoYoPlatform { IsWindows = true }
                .SetRegistry(Game.Descriptor.SteamRegistryKey!, root);
        }
        else
        {
            await settings.SetGameDirectoryAsync(tree.Install());
            platform = new TestHoYoPlatform { IsWindows = false };
        }

        var discovery = new HoYoDiscovery(Game.Descriptor, platform, settings);
        return (
            discovery,
            new HoYoClientVerify(Game.Descriptor, discovery, platform),
            new HoYoClientUpdate(Game.Descriptor, discovery, settings, new HoYoVersionSource(new HttpClient(), Game.Descriptor)),
            platform);
    }
}
