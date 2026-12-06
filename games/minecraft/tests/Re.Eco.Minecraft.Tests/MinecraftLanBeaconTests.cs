using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Minecraft.Tests;

/// <summary>The beacon is the only automatic host discovery Minecraft offers. Parsing must accept
/// the exact MOTD/AD envelope and reject anything that could point at a closed or arbitrary port;
/// the local status probe must recognize the integrated server when multicast cannot loop back.</summary>
public sealed class MinecraftLanBeaconTests
{
    private static bool Parse(string payload, out int port) =>
        MinecraftLanBeacon.TryParse(Encoding.UTF8.GetBytes(payload), out port);

    [Theory]
    [InlineData("[MOTD]A Minecraft Server[/MOTD][AD]25565[/AD]", 25565)]
    [InlineData("[MOTD]My world[/MOTD][AD]54321[/AD]", 54321)]
    [InlineData("[MOTD]Spaces[/MOTD][AD] 25566 [/AD]", 25566)]
    public void TryParse_ReadsTheLanEnvelope(string payload, int expected)
    {
        Parse(payload, out var port).Should().BeTrue();
        port.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[MOTD]no port[/MOTD]")]
    [InlineData("[AD]25565[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]0[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]65536[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]not-a-port[/AD]")]
    [InlineData("[MOTD]x[/MOTD][AD]25565[/AD][AD]25566[/AD]")]
    public void TryParse_RejectsMalformedOrOutOfRange(string payload) =>
        Parse(payload, out _).Should().BeFalse();

    [Fact]
    public async Task Probe_RecognizesALocalMinecraftStatus()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var response = StatusResponse(
            """{"version":{"name":"1.21.11","protocol":774},"players":{"max":8,"online":1},"description":{"text":"world"}}""");
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            var stream = client.GetStream();
            // Read the handshake/status request before answering. Windows resets a socket that
            // closes with unread input, which can discard the response before the client reads it.
            _ = await stream.ReadAsync(new byte[1024], cts.Token);
            await stream.WriteAsync(response, cts.Token);
        }, cts.Token);

        try
        {
            var found = await MinecraftLanBeacon.ProbeListeningPortAsync(port, cts.Token);

            found.Should().Be(port);
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Probe_RejectsANonMinecraftListener()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await client.GetStream().WriteAsync(
                Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\n\r\n"), cts.Token);
        }, cts.Token);

        try
        {
            var found = await MinecraftLanBeacon.ProbeListeningPortAsync(port, cts.Token);

            found.Should().BeNull();
            await server;
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Probe_PropagatesCallerCancellation()
    {
        using var cts = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            await Task.Delay(TimeSpan.FromSeconds(2), cts.Token);
        }, cts.Token);

        try
        {
            var probe = MinecraftLanBeacon.ProbeListeningPortAsync(port, cts.Token);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static byte[] StatusResponse(string json)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        using var payload = new MemoryStream();
        WriteVarInt(payload, 0);
        WriteVarInt(payload, jsonBytes.Length);
        payload.Write(jsonBytes);

        using var packet = new MemoryStream();
        WriteVarInt(packet, checked((int)payload.Length));
        payload.Position = 0;
        payload.CopyTo(packet);
        return packet.ToArray();
    }

    private static void WriteVarInt(Stream stream, int value)
    {
        var remaining = (uint)value;
        do
        {
            var current = (byte)(remaining & 0x7F);
            remaining >>= 7;
            if (remaining != 0)
                current |= 0x80;
            stream.WriteByte(current);
        }
        while (remaining != 0);
    }
}
