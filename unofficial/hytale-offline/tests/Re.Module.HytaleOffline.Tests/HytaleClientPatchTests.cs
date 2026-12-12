using System.Text;
using FluentAssertions;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleClientPatchTests
{
    [Fact]
    public void RewritesAndRestoresALengthPrefixedClient()
    {
        var root = TestTree.Root();
        try
        {
            var game = Path.Combine(root, "game");
            var client = TestTree.Client(game);
            var original = File.ReadAllBytes(client);

            var result = HytaleClientPatch.Patch(client);

            result.AlreadyPatched.Should().BeFalse();
            result.Replacements.Should().BeGreaterThan(0);
            File.Exists(result.BackupPath).Should().BeTrue();
            File.Exists(result.FlagPath).Should().BeTrue();
            HytaleClientPatch.Inspect(client).Patched.Should().BeTrue();
            HytaleClientPatch.ContainsTarget(File.ReadAllBytes(client)).Should().BeTrue();

            var patched = File.ReadAllBytes(client);
            Contains(patched, TestTree.LengthPrefixed("0.0.1:8443")).Should().BeTrue();
            Contains(patched, TestTree.LengthPrefixed("https://127.")).Should().BeTrue();
            Contains(patched, TestTree.LengthPrefixed("https://127.0.0.1:8443")).Should().BeTrue();

            HytaleClientPatch.Restore(client).Should().BeTrue();
            File.ReadAllBytes(client).Should().Equal(original);
            HytaleClientPatch.Inspect(client).Patched.Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PatchesAConfiguredPortAndRefusesAMismatchedMarker()
    {
        var root = TestTree.Root();
        try
        {
            var game = Path.Combine(root, "game");
            var client = TestTree.Client(game);

            var result = HytaleClientPatch.Patch(client, 9443);

            result.AlreadyPatched.Should().BeFalse();
            var patched = File.ReadAllBytes(client);
            Contains(patched, TestTree.LengthPrefixed("0.0.1:9443")).Should().BeTrue();
            Contains(patched, TestTree.LengthPrefixed("https://127.0.0.1:9443")).Should().BeTrue();
            HytaleClientPatch.Inspect(client, 9443).Patched.Should().BeTrue();
            HytaleClientPatch.Inspect(client, 8443).Patched.Should().BeFalse();

            var mismatch = () => HytaleClientPatch.Patch(client, 8443);
            mismatch.Should().Throw<HytaleOfflineException>()
                .WithMessage("*patched for loopback port 9443*");

            HytaleClientPatch.Restore(client).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RefusesAClientWithoutTheExpectedStrings()
    {
        var root = TestTree.Root();
        try
        {
            var game = Path.Combine(root, "game");
            var client = TestTree.Client(game, patchable: false);
            var original = File.ReadAllBytes(client);

            var patch = () => HytaleClientPatch.Patch(client);

            patch.Should().Throw<HytaleOfflineException>()
                .WithMessage("*does not expose*");
            File.ReadAllBytes(client).Should().Equal(original);
            File.Exists(HytaleClientPatch.FlagPath(client)).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RefusesToOverwriteAnUnrelatedLoopbackPatch()
    {
        var root = TestTree.Root();
        try
        {
            var client = Path.Combine(root, "client");
            File.WriteAllBytes(client, TestTree.LengthPrefixed("0.0.1:8443"));

            var patch = () => HytaleClientPatch.Patch(client);

            patch.Should().Throw<HytaleOfflineException>()
                .WithMessage("*no original backup*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static bool Contains(byte[] data, byte[] pattern)
    {
        for (var index = 0; index <= data.Length - pattern.Length; index++)
        {
            if (data.AsSpan(index, pattern.Length).SequenceEqual(pattern))
                return true;
        }
        return false;
    }
}
