using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Re.Eco.Minecraft.Servers;

/// <summary>A parsed server address. <see cref="Host"/> is an IPv6 literal without brackets or a
/// hostname/IPv4 literal; <see cref="Format"/> emits the shape the game stores.</summary>
internal sealed record MinecraftServerAddress(string Host, ushort Port)
{
    public bool IsIpv6 => Host.Contains(':');

    /// <summary>The canonical stored form: no port when it is the default, brackets around IPv6.</summary>
    public string Format()
    {
        var host = IsIpv6 ? $"[{Host}]" : Host;
        return Port == MinecraftServers.DefaultPort
            ? host
            : string.Create(CultureInfo.InvariantCulture, $"{host}:{Port}");
    }
}

/// <summary>One server-list row: the display name, the address the game joins, and the two flags
/// <c>servers.dat</c> carries.</summary>
internal sealed record MinecraftServer(
    string Name,
    string Host,
    ushort Port,
    bool Hidden,
    bool AcceptTextures,
    bool HasIcon)
{
    public string Address => new MinecraftServerAddress(Host, Port).Format();
}

/// <summary>One successful server-list mutation and the entry it added or removed.</summary>
internal sealed record MinecraftServerChange(MinecraftServer Server, int Count);

/// <summary>A server-list refusal with a stable code the command surface can branch on.</summary>
internal sealed class MinecraftServerException(
    string code, string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    public string Code { get; } = code;
}

/// <summary>The local <c>servers.dat</c> editor. It reads Minecraft's gzip NBT, preserves every tag
/// it does not understand (including the base64 icon), and publishes an edit through a sibling
/// temporary file and a rename. A parse or validation failure happens before the temporary is
/// staged, so an unreadable file is left exactly as it was.</summary>
internal static class MinecraftServers
{
    internal const string FileName = "servers.dat";
    internal const ushort DefaultPort = 25565;

    internal const string AddressErrorCode = "minecraft.server.address";
    internal const string NameErrorCode = "minecraft.server.name";
    internal const string FileErrorCode = "minecraft.server.file";
    internal const string NotFoundErrorCode = "minecraft.server.not-found";
    internal const string AmbiguousErrorCode = "minecraft.server.ambiguous";
    internal const string InstanceErrorCode = "minecraft.server.instance";
    internal const string ConfirmationErrorCode = "minecraft.server.confirm";

    private const int MaxNameLength = 256;

    /// <summary>Lists the servers of one instance. A missing file is an empty list, not an error.</summary>
    public static IReadOnlyList<MinecraftServer> List(string instanceRoot)
    {
        var path = FilePath(instanceRoot);
        return File.Exists(path) ? Load(path).Servers : [];
    }

    /// <summary>Adds one server and returns it with the new count. Names are unique ignoring case;
    /// an address that already names a port cannot also be given <paramref name="port"/>.</summary>
    public static MinecraftServerChange Add(
        string instanceRoot,
        string name,
        string address,
        int? port = null,
        bool hidden = false,
        bool acceptTextures = false)
    {
        var path = FilePath(instanceRoot);
        var parsedName = ParseName(name);
        var parsedAddress = ParseAddress(address, port);
        var document = File.Exists(path) ? Load(path) : null;
        if (document is not null
            && document.Servers.Any(server =>
                string.Equals(server.Name, parsedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new MinecraftServerException(
                NameErrorCode,
                $"A server named '{parsedName}' already exists in '{path}'.");
        }

        var entries = document?.Raw.ToList() ?? [];
        var added = new MinecraftServer(
            parsedName,
            parsedAddress.Host,
            parsedAddress.Port,
            hidden,
            acceptTextures,
            HasIcon: false);
        entries.Add(NbtCompound.Of(
            ("name", new NbtString(added.Name)),
            ("ip", new NbtString(added.Address)),
            ("acceptTextures", new NbtByte(acceptTextures ? (sbyte)1 : (sbyte)0)),
            ("hidden", new NbtByte(hidden ? (sbyte)1 : (sbyte)0))));
        var root = (document?.Root ?? EmptyDocument())
            .Set("servers", new NbtList(NbtTag.Compound, entries.Cast<NbtValue>().ToArray()));
        Save(path, root);
        return new MinecraftServerChange(added, entries.Count);
    }

    /// <summary>Finds one entry by exact name (ignoring case) or by canonical address. A name wins
    /// over an address so a name that looks like a host remains removable.</summary>
    public static MinecraftServer Find(string instanceRoot, string target)
    {
        var path = FilePath(instanceRoot);
        if (!File.Exists(path))
        {
            throw new MinecraftServerException(
                NotFoundErrorCode,
                $"Minecraft instance has no '{FileName}' at '{path}'.");
        }
        var document = Load(path);
        return document.Servers[Resolve(document, target, path)];
    }

    /// <summary>Removes one entry by exact name or canonical address. Refuses an ambiguous match
    /// rather than deleting more than the caller asked for.</summary>
    public static MinecraftServerChange Remove(string instanceRoot, string target)
    {
        var path = FilePath(instanceRoot);
        if (!File.Exists(path))
        {
            throw new MinecraftServerException(
                NotFoundErrorCode,
                $"Minecraft instance has no '{FileName}' at '{path}'.");
        }
        var document = Load(path);
        var index = Resolve(document, target, path);
        var removed = document.Servers[index];
        var entries = document.Raw.ToList();
        entries.RemoveAt(index);
        var root = document.Root.Set(
            "servers", new NbtList(NbtTag.Compound, entries.Cast<NbtValue>().ToArray()));
        Save(path, root);
        return new MinecraftServerChange(removed, entries.Count);
    }

    /// <summary>Parses one user address: <c>host</c>, <c>host:port</c>, <c>[v6]</c> or
    /// <c>[v6]:port</c>. A bare IPv6 literal (more than one colon) is accepted with the default
    /// port. Schemes, paths and whitespace are refused.</summary>
    public static MinecraftServerAddress ParseAddress(string address, int? port = null)
    {
        if (string.IsNullOrEmpty(address)
            || address.Any(char.IsWhiteSpace))
        {
            throw Address("A server address cannot be empty or contain whitespace.");
        }
        if (address.Contains("://", StringComparison.Ordinal)
            || address.IndexOfAny(['/', '\\', '?', '#', '@']) >= 0)
        {
            throw Address(
                $"'{address}' is not a server address; use host, host:port or [v6]:port.");
        }

        string host;
        ushort parsedPort = DefaultPort;
        var explicitPort = false;
        if (address[0] == '[')
        {
            var close = address.IndexOf(']');
            if (close < 0)
                throw Address($"'{address}' is missing the closing bracket of its IPv6 address.");
            host = address[1..close];
            var rest = address[(close + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':')
                    throw Address($"'{address}' has trailing text after its IPv6 address.");
                parsedPort = ParsePort(rest[1..]);
                explicitPort = true;
            }
            host = NormalizeIpv6(host);
        }
        else if (address.Count(character => character == ':') > 1)
        {
            host = NormalizeIpv6(address);
        }
        else
        {
            var colon = address.IndexOf(':');
            if (colon >= 0)
            {
                host = address[..colon];
                parsedPort = ParsePort(address[(colon + 1)..]);
                explicitPort = true;
            }
            else
            {
                host = address;
            }
            ValidateHost(host);
        }

        if (port is { } requested)
        {
            if (explicitPort)
            {
                throw Address(
                    $"The address '{address}' already names a port; omit --port or remove it "
                    + "from the address.");
            }
            if (requested is < 1 or > ushort.MaxValue)
                throw Address("The port must be between 1 and 65535.");
            parsedPort = (ushort)requested;
        }

        return new MinecraftServerAddress(host, parsedPort);
    }

    /// <summary>Validates a display name: non-blank, bounded, and free of control characters.
    /// Spaces inside a name are normal.</summary>
    public static string ParseName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            throw Name("A server name cannot be empty.");
        if (trimmed.Length > MaxNameLength)
            throw Name($"A server name cannot be longer than {MaxNameLength} characters.");
        if (trimmed.Any(char.IsControl))
            throw Name("A server name cannot contain control characters.");
        return trimmed;
    }

    private static int Resolve(Loaded document, string target, string path)
    {
        var byName = Indexes(document.Servers, server =>
            string.Equals(server.Name, target, StringComparison.OrdinalIgnoreCase));
        if (byName.Count == 1)
            return byName[0];
        if (byName.Count > 1)
        {
            throw new MinecraftServerException(
                AmbiguousErrorCode,
                $"'{target}' names {byName.Count} servers in '{path}'; remove by a unique name.");
        }

        MinecraftServerAddress? address = null;
        try
        {
            address = ParseAddress(target);
        }
        catch (MinecraftServerException)
        {
        }

        if (address is not null)
        {
            var canonical = address.Format();
            var byAddress = Indexes(document.Servers, server =>
                string.Equals(server.Address, canonical, StringComparison.OrdinalIgnoreCase));
            if (byAddress.Count == 1)
                return byAddress[0];
            if (byAddress.Count > 1)
            {
                throw new MinecraftServerException(
                    AmbiguousErrorCode,
                    $"'{canonical}' is used by {byAddress.Count} servers in '{path}'; "
                    + "remove one by name.");
            }
        }

        throw new MinecraftServerException(
            NotFoundErrorCode,
            $"No server named or addressed '{target}' exists in '{path}'.");
    }

    private static List<int> Indexes<T>(
        IReadOnlyList<T> values, Func<T, bool> predicate)
    {
        var indexes = new List<int>();
        for (var index = 0; index < values.Count; index++)
        {
            if (predicate(values[index]))
                indexes.Add(index);
        }
        return indexes;
    }

    private static Loaded Load(string path)
    {
        if (!ServerNbt.TryReadFile(path, out var root, out var error) || root is null)
        {
            throw new MinecraftServerException(
                FileErrorCode, $"The server list '{path}' is unreadable: {error}");
        }

        var raw = ServersOf(root, path);
        var servers = new MinecraftServer[raw.Count];
        for (var index = 0; index < raw.Count; index++)
            servers[index] = Project(raw[index], path);
        return new Loaded(root, raw, servers);
    }

    private static List<NbtCompound> ServersOf(NbtCompound root, string path)
    {
        if (!root.TryGet("servers", out var value))
        {
            throw new MinecraftServerException(
                FileErrorCode, $"The server list '{path}' has no servers compound.");
        }
        if (value is not NbtList list)
        {
            throw new MinecraftServerException(
                FileErrorCode, $"The server list '{path}' has no servers list.");
        }
        if (list.ElementType is not (NbtTag.Compound or NbtTag.End) && list.Items.Count > 0)
        {
            throw new MinecraftServerException(
                FileErrorCode, $"The server list '{path}' does not hold server compounds.");
        }
        if (list.Items.Count > ServerNbt.MaxServers)
        {
            throw new MinecraftServerException(
                FileErrorCode,
                $"The server list '{path}' declares more than {ServerNbt.MaxServers} servers.");
        }

        var entries = new List<NbtCompound>(list.Items.Count);
        foreach (var item in list.Items)
        {
            if (item is not NbtCompound entry)
            {
                throw new MinecraftServerException(
                    FileErrorCode, $"The server list '{path}' contains a non-compound entry.");
            }
            entries.Add(entry);
        }
        return entries;
    }

    private static MinecraftServer Project(NbtCompound entry, string path)
    {
        var name = StringField(entry, "name", path);
        var ip = StringField(entry, "ip", path);
        if (name.Length == 0)
            throw Malformed(path, "a server entry has an empty name");
        if (ip.Length == 0)
            throw Malformed(path, $"server '{name}' has an empty address");
        var icon = entry.Get("icon") switch
        {
            null => null,
            NbtString text => text.Value,
            _ => throw Malformed(path, $"server '{name}' has a non-string icon"),
        };

        MinecraftServerAddress address;
        try
        {
            address = ParseAddress(ip);
        }
        catch (MinecraftServerException exception)
        {
            throw Malformed(
                path, $"server '{name}' has an unreadable address '{ip}'", exception);
        }

        return new MinecraftServer(
            name,
            address.Host,
            address.Port,
            BooleanField(entry, "hidden", path),
            BooleanField(entry, "acceptTextures", path),
            HasIcon: !string.IsNullOrEmpty(icon));
    }

    private static string StringField(NbtCompound entry, string name, string path) =>
        entry.Get(name) switch
        {
            NbtString text => text.Value,
            null => throw Malformed(path, $"a server entry has no '{name}' field"),
            _ => throw Malformed(path, $"a server entry has a non-string '{name}' field"),
        };

    private static bool BooleanField(NbtCompound entry, string name, string path)
    {
        switch (entry.Get(name))
        {
            case null:
                return false;
            case NbtByte value:
                return value.Value != 0;
            case NbtShort value:
                return value.Value != 0;
            case NbtInt value:
                return value.Value != 0;
            case NbtLong value:
                return value.Value != 0;
            default:
                throw Malformed(path, $"a server entry has a non-integer '{name}' field");
        }
    }

    private static void Save(string path, NbtCompound root)
    {
        byte[] bytes;
        try
        {
            using var buffer = new MemoryStream();
            ServerNbt.Write(buffer, root);
            bytes = buffer.ToArray();
        }
        catch (Exception exception) when (exception is ServerNbtException or IOException)
        {
            throw new MinecraftServerException(
                FileErrorCode,
                $"Could not serialize the server list '{path}': {exception.Message}",
                exception);
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            using (var file = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(path))
                File.Copy(path, path + ".bak", overwrite: true);
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new MinecraftServerException(
                FileErrorCode,
                $"Could not write the server list '{path}': {exception.Message}",
                exception);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static NbtCompound EmptyDocument() =>
        NbtCompound.Empty.Set(
            "servers", new NbtList(NbtTag.Compound, Array.Empty<NbtValue>()));

    private static string FilePath(string instanceRoot) =>
        Path.Combine(instanceRoot, FileName);

    private static string NormalizeIpv6(string host)
    {
        if (host.Length == 0 || host.Contains('%'))
            throw Address($"'{host}' is not a valid IPv6 address.");
        if (!IPAddress.TryParse(host, out var address)
            || address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            throw Address($"'{host}' is not a valid IPv6 address.");
        }
        return address.ToString();
    }

    private static void ValidateHost(string host)
    {
        if (host.Length == 0)
            throw Address("A server address needs a host.");
        if (host.Length > 253)
            throw Address("A server host cannot be longer than 253 characters.");
        foreach (var character in host)
        {
            if (char.IsControl(character)
                || char.IsWhiteSpace(character)
                || character is '/' or '\\' or '?' or '#' or '@' or '[' or ']' or ':' or '%')
            {
                throw Address($"'{host}' is not a valid server host.");
            }
        }
    }

    private static ushort ParsePort(string text)
    {
        if (!ushort.TryParse(
                text, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            || port == 0)
        {
            throw Address($"'{text}' is not a port between 1 and 65535.");
        }
        return port;
    }

    private static MinecraftServerException Address(string message) =>
        new(AddressErrorCode, message);

    private static MinecraftServerException Name(string message) =>
        new(NameErrorCode, message);

    private static MinecraftServerException Malformed(
        string path, string detail, Exception? inner = null) =>
        new(FileErrorCode, $"The server list '{path}' is malformed: {detail}.", inner);

    private sealed record Loaded(
        NbtCompound Root,
        IReadOnlyList<NbtCompound> Raw,
        IReadOnlyList<MinecraftServer> Servers);
}
