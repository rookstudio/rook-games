using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Re.Eco.Minecraft;

/// <summary>Reads Minecraft's LAN announcement: <c>[MOTD]…[/MOTD][AD]port[/AD]</c> sent to
/// <c>224.0.2.60:4445</c> every ~1.5 seconds. A candidate is accepted only after a loopback TCP
/// probe, so a stale or unrelated multicast packet cannot become a tunnel to nothing.</summary>
internal static class MinecraftLanBeacon
{
    internal const string GroupAddress = "224.0.2.60";
    internal const int Port = 4445;
    internal static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(8);

    internal static async Task<int?> FindLocalWorldAsync(CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            EnableBroadcast = true,
        };
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, Port));
            var group = IPAddress.Parse(GroupAddress);
            // A VPN or virtual adapter often owns the default multicast route. Join on every
            // multicast-capable IPv4 interface, then fall back to the default interface.
            var joined = false;
            // A game running on the same machine may emit the beacon through loopback. Join it
            // explicitly; some VPN/virtual adapters leave the default multicast route unusable.
            try
            {
                socket.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.AddMembership,
                    new MulticastOption(group, IPAddress.Loopback));
                joined = true;
            }
            catch (SocketException)
            {
                // The loopback interface is not multicast-capable on every platform.
            }
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (network.OperationalStatus != OperationalStatus.Up
                    || !network.SupportsMulticast)
                    continue;
                try
                {
                    foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily != AddressFamily.InterNetwork
                            || IPAddress.IsLoopback(unicast.Address))
                            continue;
                        try
                        {
                            socket.SetSocketOption(
                                SocketOptionLevel.IP,
                                SocketOptionName.AddMembership,
                                new MulticastOption(group, unicast.Address));
                            joined = true;
                        }
                        catch (SocketException)
                        {
                            // Another interface may already own this membership.
                        }
                    }
                }
                catch (NetworkInformationException)
                {
                    // An adapter disappeared while its memberships were being added.
                }
            }
            if (!joined)
            {
                socket.SetSocketOption(
                    SocketOptionLevel.IP,
                    SocketOptionName.AddMembership,
                    new MulticastOption(group, IPAddress.Any));
            }
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        }
        catch (SocketException exception)
        {
            throw new InvalidOperationException(
                $"Cannot listen for Minecraft's LAN beacon on UDP {GroupAddress}:{Port}: "
                + exception.Message,
                exception);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DiscoveryTimeout);
        var buffer = new byte[1024];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        try
        {
            while (true)
            {
                var received = await socket.ReceiveFromAsync(
                    buffer.AsMemory(), SocketFlags.None, remote, timeout.Token).ConfigureAwait(false);
                if (!TryParse(buffer.AsSpan(0, received.ReceivedBytes), out var port))
                    continue;
                if (await IsLocalGameAsync(port, timeout.Token).ConfigureAwait(false))
                    return port;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static bool TryParse(ReadOnlySpan<byte> payload, out int port)
    {
        port = 0;
        var text = Encoding.UTF8.GetString(payload);
        var motdEnd = text.IndexOf("[/MOTD]", StringComparison.Ordinal);
        var adStart = text.IndexOf("[AD]", StringComparison.Ordinal);
        var adEnd = text.IndexOf("[/AD]", StringComparison.Ordinal);
        if (motdEnd < 0 || adStart < motdEnd || adEnd < adStart
            || text.IndexOf("[AD]", adStart + 4, StringComparison.Ordinal) >= 0)
            return false;
        return int.TryParse(
            text.AsSpan(adStart + 4, adEnd - adStart - 4).Trim(),
            System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,
            out port) && port is >= 1 and <= 65535;
    }

    private static async Task<bool> IsLocalGameAsync(int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (
            exception is SocketException or OperationCanceledException)
        {
            return false;
        }
    }
}
