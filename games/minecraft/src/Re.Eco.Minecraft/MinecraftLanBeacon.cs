using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Re.Eco.Minecraft;

/// <summary>Finds the integrated server Minecraft opens for a LAN world. It first reads the
/// game's own <c>224.0.2.60:4445</c> announcement, then falls back to a bounded local-server-list
/// ping over the host's TCP listeners. The fallback matters because a VPN or virtual adapter can
/// make the default multicast route unable to loop a same-machine announcement back to us.</summary>
internal static class MinecraftLanBeacon
{
    internal const string GroupAddress = "224.0.2.60";
    internal const int Port = 4445;
    internal static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan BeaconWindow = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(750);
    private const int MaxProbePorts = 1024;
    private const int MaxStatusPacketBytes = 64 * 1024;

    internal static async Task<int?> FindLocalWorldAsync(CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(DiscoveryTimeout);
        try
        {
            var port = await FindByBeaconAsync(BeaconWindow, deadline.Token).ConfigureAwait(false);
            if (port is { } announced)
                return announced;

            // The beacon is the game's own answer, but it is multicast and can be lost on hosts
            // with several virtual adapters. A status ping sees the integrated server directly.
            return await FindByListeningPortsAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<int?> FindByBeaconAsync(TimeSpan window, CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp)
        {
            EnableBroadcast = true,
        };
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Any, Port));
            JoinMulticast(socket, IPAddress.Parse(GroupAddress));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        }
        catch (Exception exception) when (
            exception is SocketException
                or NetworkInformationException
                or PlatformNotSupportedException
                or ArgumentException)
        {
            // Another listener can own the port, or this host may have no usable multicast
            // interface. The TCP status probe below is the fallback, not a fatal error.
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(window);
        var buffer = new byte[1024];
        EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
        var localAddresses = LocalIPv4Addresses();
        try
        {
            while (true)
            {
                var received = await socket.ReceiveFromAsync(
                    buffer.AsMemory(), SocketFlags.None, remote, timeout.Token).ConfigureAwait(false);
                var port = 0;
                if (!IsLocalSource(received.RemoteEndPoint, localAddresses)
                    || !TryParse(buffer.AsSpan(0, received.ReceivedBytes), out port))
                    continue;
                if (await ProbeListeningPortAsync(port, timeout.Token).ConfigureAwait(false)
                    is not null)
                    return port;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException)
        {
            // An adapter can disappear or reset the multicast socket; the TCP status probe
            // below is still a valid path to the integrated server.
            return null;
        }
    }

    private static HashSet<IPAddress> LocalIPv4Addresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Loopback };
        try
        {
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var unicast in network.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                        addresses.Add(unicast.Address);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // A disappearing adapter must not defeat the loopback source filter.
        }
        return addresses;
    }

    private static bool IsLocalSource(EndPoint endpoint, HashSet<IPAddress> localAddresses) =>
        endpoint is IPEndPoint address
        && (IPAddress.IsLoopback(address.Address) || localAddresses.Contains(address.Address));

    private static void JoinMulticast(Socket socket, IPAddress group)
    {
        var joined = false;
        // A game running on the same machine can emit the beacon through loopback. Join it
        // explicitly; some VPN/virtual adapters leave the default multicast route unusable.
        joined |= TryJoin(socket, group, IPAddress.Loopback);

        try
        {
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
                        joined |= TryJoin(socket, group, unicast.Address);
                    }
                }
                catch (NetworkInformationException)
                {
                    // An adapter disappeared while its memberships were being added.
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Interface enumeration is best-effort; the loopback membership may still work.
        }

        if (!joined)
            TryJoin(socket, group, IPAddress.Any);
    }

    private static bool TryJoin(Socket socket, IPAddress group, IPAddress? @interface)
    {
        try
        {
            socket.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.AddMembership,
                @interface is null ? new MulticastOption(group) : new MulticastOption(group, @interface));
            return true;
        }
        catch (SocketException)
        {
            // Another interface may already own this membership, or the adapter cannot multicast.
            return false;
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
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out port) && port is >= 1 and <= 65535;
    }

    private static async Task<int?> FindByListeningPortsAsync(CancellationToken ct)
    {
        int[] ports;
        try
        {
            ports = IPGlobalProperties.GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Select(endpoint => endpoint.Port)
                .Where(port => port is >= 1 and <= 65535)
                .Distinct()
                .OrderBy(port => port == 25565 ? 0 : 1)
                .ThenByDescending(port => port)
                .Take(MaxProbePorts)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }

        var probes = ports.Select(port => ProbeListeningPortAsync(port, ct)).ToList();
        while (probes.Count > 0)
        {
            var completed = await Task.WhenAny(probes).ConfigureAwait(false);
            probes.Remove(completed);
            if (await completed.ConfigureAwait(false) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Status-pings one local TCP listener. A Minecraft server answers with its version
    /// and description; any other listener either refuses or returns an unrelated protocol.</summary>
    internal static async Task<int?> ProbeListeningPortAsync(int port, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token).ConfigureAwait(false);
            await using var stream = client.GetStream();
            await stream.WriteAsync(StatusRequest(port), timeout.Token).ConfigureAwait(false);
            return await IsMinecraftStatusAsync(stream, timeout.Token).ConfigureAwait(false)
                ? port
                : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is SocketException or IOException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    private static byte[] StatusRequest(int port)
    {
        using var payload = new MemoryStream();
        WriteVarInt(payload, 0); // handshake
        WriteVarInt(payload, -1); // ask for status regardless of our protocol level
        var address = Encoding.UTF8.GetBytes("127.0.0.1");
        WriteVarInt(payload, address.Length);
        payload.Write(address);
        Span<byte> portBytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(portBytes, (ushort)port);
        payload.Write(portBytes);
        WriteVarInt(payload, 1); // next state: status

        using var packet = new MemoryStream();
        WriteVarInt(packet, checked((int)payload.Length));
        payload.Position = 0;
        payload.CopyTo(packet);
        packet.Write([0x01, 0x00]); // status request: length 1, packet id 0
        return packet.ToArray();
    }

    private static async Task<bool> IsMinecraftStatusAsync(NetworkStream stream, CancellationToken ct)
    {
        var length = await ReadVarIntAsync(stream, ct).ConfigureAwait(false);
        if (length is <= 0 or > MaxStatusPacketBytes)
            return false;

        var packet = new byte[length];
        await stream.ReadExactlyAsync(packet, ct).ConfigureAwait(false);
        var offset = 0;
        if (!TryReadVarInt(packet, ref offset, out var packetId) || packetId != 0)
            return false;
        if (!TryReadVarInt(packet, ref offset, out var jsonLength)
            || jsonLength <= 0
            || jsonLength > packet.Length - offset)
            return false;

        using var document = JsonDocument.Parse(packet.AsMemory(offset, jsonLength));
        var root = document.RootElement;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("version", out var version)
            && version.ValueKind == JsonValueKind.Object
            && version.TryGetProperty("name", out var name)
            && name.ValueKind == JsonValueKind.String
            && root.TryGetProperty("description", out _);
    }

    private static async Task<int> ReadVarIntAsync(NetworkStream stream, CancellationToken ct)
    {
        var value = 0;
        var buffer = new byte[1];
        for (var shift = 0; shift < 35; shift += 7)
        {
            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException();
            var current = buffer[0];
            value |= (current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return value;
        }
        throw new InvalidDataException("The status packet has an overlong VarInt.");
    }

    private static bool TryReadVarInt(ReadOnlySpan<byte> data, ref int offset, out int value)
    {
        value = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            if ((uint)offset >= (uint)data.Length)
                return false;
            var current = data[offset++];
            value |= (current & 0x7F) << shift;
            if ((current & 0x80) == 0)
                return true;
        }
        return false;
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
