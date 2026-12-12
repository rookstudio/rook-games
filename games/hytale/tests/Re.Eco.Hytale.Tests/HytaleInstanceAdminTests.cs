using FluentAssertions;
using Re.Eco.Hytale;
using Re.Module.Hytale;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleInstanceAdminTests
{
    [Fact]
    public void KnownFailuresCarryStableProductCodes()
    {
        HytaleProductError.Map(new HytaleInstanceNotFoundException("missing"))
            .Code.Should().Be("hytale.instance.not-found");
        HytaleProductError.Map(new HytaleInstanceNameConflictException("taken"))
            .Code.Should().Be("hytale.instance.name-conflict");
        HytaleProductError.Map(new HytaleInstallException("install failed"))
            .Code.Should().Be("hytale.install.failed");
        HytaleProductError.Map(new HytalePatchException("patch failed"))
            .Code.Should().Be("hytale.patch.failed");
        HytaleProductError.Map(new Re.GameKit.ContentException("content.timeout", "slow"))
            .Code.Should().Be("content.timeout");
    }

    [Fact]
    public async Task RenameChangesTheDisplayNameAndPreservesEverythingElse()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = await PrepareAsync(root);

            var result = await new HytaleInstanceAdminOperations(game).ExecuteAsync(
                "hytale.instance.rename",
                new HytaleInstanceRenameInput("play", "Renamed"),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var payload = result.Payload.Should().BeOfType<HytaleInstanceEditView>().Subject;
            payload.Id.Should().Be("play");
            payload.Name.Should().Be("Renamed");

            var stored = (await state.ReadAsync()).Instances.Should().ContainSingle().Subject;
            stored.Id.Should().Be("play");
            stored.Name.Should().Be("Renamed");
            stored.PlayedSeconds.Should().Be(120);
            stored.LastPlayed.Should().Be(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RenameRefusesADuplicateNameCaseInsensitively()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = await PrepareAsync(root);
            await state.AddInstanceAsync(
                new HytaleInstance(
                    "other",
                    "Other",
                    "custom",
                    Path.Combine(root, "other-game"),
                    state.OwnedUserData("other"),
                    true,
                    null,
                    "release",
                    null,
                    null,
                    "test"),
                select: false);

            var result = await new HytaleInstanceAdminOperations(game).ExecuteAsync(
                "hytale.instance.rename",
                new HytaleInstanceRenameInput("play", "other"),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Should().Be("hytale.instance.name-conflict");
            result.Error.Message.Should().Contain("named 'other'");
            (await state.ReadAsync()).Instances
                .Single(item => item.Id == "play").Name.Should().Be("Play");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NotesAreTrimmedCappedAndCleared()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = await PrepareAsync(root);
            var operations = new HytaleInstanceAdminOperations(game);

            var set = await operations.ExecuteAsync(
                "hytale.instance.note.set",
                new HytaleInstanceNoteSetInput("play", "  keep this offline  "),
                new HytaleProductTestContext(),
                CancellationToken.None);
            set.Succeeded.Should().BeTrue(set.Error?.Message);
            set.Payload.Should().BeOfType<HytaleInstanceEditView>()
                .Which.Notes.Should().Be("keep this offline");
            (await state.ReadAsync()).Instances.Single().Notes.Should().Be("keep this offline");

            var capped = await operations.ExecuteAsync(
                "hytale.instance.note.set",
                new HytaleInstanceNoteSetInput("play", new string('x', 600)),
                new HytaleProductTestContext(),
                CancellationToken.None);
            capped.Payload.Should().BeOfType<HytaleInstanceEditView>()
                .Which.Notes.Should().HaveLength(512);

            var clear = await operations.ExecuteAsync(
                "hytale.instance.note.clear",
                new HytaleInstanceNoteClearInput("play"),
                new HytaleProductTestContext(),
                CancellationToken.None);
            clear.Succeeded.Should().BeTrue(clear.Error?.Message);
            clear.Payload.Should().BeOfType<HytaleInstanceEditView>()
                .Which.Notes.Should().BeNull();
            (await state.ReadAsync()).Instances.Single().Notes.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task NotesUseTheSelectedInstanceWhenNoneIsNamed()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = await PrepareAsync(root);

            var result = await new HytaleInstanceAdminOperations(game).ExecuteAsync(
                "hytale.instance.note.set",
                new HytaleInstanceNoteSetInput(null, "selected note"),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            result.Payload.Should().BeOfType<HytaleInstanceEditView>()
                .Which.Id.Should().Be("play");
            (await state.ReadAsync()).Instances.Single().Notes.Should().Be("selected note");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemovalRefusesWhileTheClientIsRunning()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = await PrepareAsync(root, running: true);

            var act = () => game.RemoveInstanceAsync("Play", deleteUserData: false);

            await act.Should().ThrowAsync<HytaleException>().WithMessage("*running*");
            (await state.ReadAsync()).Instances.Should().ContainSingle();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemovingOwnedDataAlsoDeletesTheCopiedGameTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
            var instanceRoot = Path.Combine(state.InstancesRoot, "owned");
            var gameDirectory = Path.Combine(instanceRoot, "game");
            var userData = state.OwnedUserData("owned");
            Directory.CreateDirectory(gameDirectory);
            File.WriteAllText(Path.Combine(gameDirectory, "HytaleClient"), "client");
            Directory.CreateDirectory(userData);
            File.WriteAllText(Path.Combine(userData, "world.dat"), "data");
            await state.AddInstanceAsync(
                new HytaleInstance(
                    "owned",
                    "Owned",
                    "imported",
                    gameDirectory,
                    userData,
                    true,
                    null,
                    "release",
                    null,
                    null,
                    "package"),
                select: true);

            await state.RemoveInstanceAsync("owned", deleteUserData: true);

            Directory.Exists(gameDirectory).Should().BeFalse();
            Directory.Exists(userData).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemovingOwnedDataNeverDeletesABorrowedGameTree()
    {
        var root = TestTree.NewRoot();
        try
        {
            var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
            var borrowedGame = Path.Combine(root, "borrowed-game");
            Directory.CreateDirectory(borrowedGame);
            File.WriteAllText(Path.Combine(borrowedGame, "HytaleClient"), "client");
            var userData = state.OwnedUserData("borrowed");
            Directory.CreateDirectory(userData);
            await state.AddInstanceAsync(
                new HytaleInstance(
                    "borrowed",
                    "Borrowed",
                    "custom",
                    borrowedGame,
                    userData,
                    true,
                    null,
                    "release",
                    null,
                    null,
                    "test"),
                select: true);

            await state.RemoveInstanceAsync("borrowed", deleteUserData: true);

            Directory.Exists(borrowedGame).Should().BeTrue();
            Directory.Exists(userData).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DescriptionIconAndOrderRoundTripThroughDurableState()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, _) = await PrepareAsync(root);
            var otherGame = Path.Combine(root, "other-game");
            TestTree.Client(otherGame);
            await state.AddInstanceAsync(
                new HytaleInstance(
                    "other",
                    "Other",
                    "custom",
                    otherGame,
                    state.OwnedUserData("other"),
                    true,
                    null,
                    "release",
                    null,
                    null,
                    "test"),
                select: false);
            var operations = new HytaleInstanceAdminOperations(game);
            var context = new HytaleProductTestContext();

            var description = await operations.ExecuteAsync(
                "hytale.instance.description.set",
                new HytaleInstanceDescriptionSetInput("play", "  modded test world  "),
                context,
                CancellationToken.None);
            description.Succeeded.Should().BeTrue(description.Error?.Message);
            description.Payload.Should().BeOfType<HytaleInstanceEditView>()
                .Which.Description.Should().Be("modded test world");

            var iconFile = Path.Combine(root, "icon.png");
            await File.WriteAllBytesAsync(iconFile, [0x89, 0x50, 0x4e, 0x47]);
            var icon = await operations.ExecuteAsync(
                "hytale.instance.icon.set",
                new HytaleInstanceIconSetInput("play", iconFile),
                context,
                CancellationToken.None);
            icon.Succeeded.Should().BeTrue(icon.Error?.Message);
            var iconView = icon.Payload.Should().BeOfType<HytaleInstanceEditView>().Subject;
            iconView.IconPath.Should().NotBeNull();
            File.Exists(iconView.IconPath).Should().BeTrue();
            iconView.IconPath.Should().Contain(Path.Combine("instances", "play"));

            var env = await operations.ExecuteAsync(
                "hytale.instance.env.set",
                new HytaleInstanceEnvironmentSetInput("play", "DRI_PRIME", "1"),
                context,
                CancellationToken.None);
            env.Succeeded.Should().BeTrue(env.Error?.Message);
            env.Payload.Should().BeOfType<HytaleInstanceEditView>()
                .Which.Environment.Should().ContainKey("DRI_PRIME").WhoseValue.Should().Be("1");

            var moved = await operations.ExecuteAsync(
                "hytale.instance.move",
                new HytaleInstanceMoveInput("play", 2),
                context,
                CancellationToken.None);
            moved.Succeeded.Should().BeTrue(moved.Error?.Message);
            (await state.ReadAsync()).Instances.Select(item => item.Id)
                .Should().Equal("other", "play");

            var cleared = await operations.ExecuteAsync(
                "hytale.instance.icon.clear",
                new HytaleInstanceIconClearInput("play"),
                context,
                CancellationToken.None);
            cleared.Succeeded.Should().BeTrue(cleared.Error?.Message);
            File.Exists(iconView.IconPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(HytaleState State, HytaleGame Game, HytaleInstance Instance)>
        PrepareAsync(string root, bool running = false)
    {
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var gameDirectory = Path.Combine(root, "game");
        TestTree.Client(gameDirectory);
        var lastPlayed = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var instance = await state.AddInstanceAsync(
            new HytaleInstance(
                "play",
                "Play",
                "custom",
                gameDirectory,
                state.OwnedUserData("play"),
                true,
                null,
                "release",
                "72",
                null,
                "test",
                PlayedSeconds: 120,
                LastPlayed: lastPlayed),
            select: true);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            isRunning: () => running);
        return (state, game, instance);
    }
}
