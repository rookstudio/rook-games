using FluentAssertions;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineMacSignatureTests
{
    [Fact]
    public void FindsTheAppBundleAboveTheClientExecutable()
    {
        var root = TestTree.Root();
        try
        {
            var app = Directory.CreateDirectory(
                Path.Combine(root, "Hytale.app")).FullName;
            var client = Path.Combine(app, "Contents", "MacOS", "HytaleClient");
            Directory.CreateDirectory(Path.GetDirectoryName(client)!);
            File.WriteAllText(client, "client");

            HytaleOfflineMacSignature.Target(client).Should().Be(app);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SignsTheBundleAsAnAdHocIdentity()
    {
        var root = TestTree.Root();
        try
        {
            var app = Directory.CreateDirectory(
                Path.Combine(root, "Hytale.app")).FullName;
            var client = Path.Combine(app, "Contents", "MacOS", "HytaleClient");
            Directory.CreateDirectory(Path.GetDirectoryName(client)!);
            File.WriteAllText(client, "client");
            Call? call = null;

            await HytaleOfflineMacSignature.SignAsync(
                client,
                (file, arguments, _) =>
                {
                    call = new Call(file, arguments.ToArray());
                    return Task.FromResult(new HytaleOfflineProcessResult(0, string.Empty));
                },
                isMacOs: true);

            call.Should().NotBeNull();
            call!.File.Should().Be("codesign");
            call.Arguments.Should().ContainInOrder("--force", "--sign", "-", app);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SkipsOnOtherPlatforms()
    {
        await HytaleOfflineMacSignature.SignAsync(
            "/tmp/HytaleClient",
            (_, _, _) => throw new InvalidOperationException("must not run a command"),
            isMacOs: false);
    }

    [Fact]
    public async Task ReportsARejectedSignatureCommand()
    {
        var act = () => HytaleOfflineMacSignature.SignAsync(
            "/tmp/HytaleClient",
            (_, _, _) => Task.FromResult(
                new HytaleOfflineProcessResult(1, "invalid signature")),
            isMacOs: true);

        await act.Should().ThrowAsync<HytaleOfflineException>()
            .WithMessage("*invalid signature*");
    }

    private sealed record Call(string File, IReadOnlyList<string> Arguments);
}
