using System.Text;
using System.Text.Json;
using Re.Abi;

namespace Re.Eco.Drg;

/// <summary>The result of inspecting one DRG pak through the pak codec contract.</summary>
public sealed record DrgPakListing(
    string Sha256,
    long Size,
    string PakVersion,
    string MountPoint,
    IReadOnlyList<string> Files);

/// <summary>The size and digest of one pak written through the pak codec contract.</summary>
public sealed record DrgPakPackResult(long Size, string Sha256);

/// <summary>One entry requested from a pak. <see cref="RawPath"/> is the exact entry name in the
/// pak index; <see cref="RelativePath"/> is the safe destination path under the output root.</summary>
public sealed record DrgPakExtractEntry(string RawPath, string RelativePath);

/// <summary>A typed DRG pak codec failure with a stable machine code.</summary>
public sealed class DrgPakCodecException(string code, string message)
    : InvalidOperationException(message)
{
    /// <summary>The stable refusal or operation failure code.</summary>
    public string Code { get; } = code;
}

/// <summary>The bounded contract point between DRG and the pak codec provider. The provider
/// inspects, extracts and packs paks; every request and reply is strict bounded JSON, while large
/// listings and extract manifests cross as bounded on-disk files under a caller work directory.</summary>
public static class DrgPakCodecContract
{
    /// <summary>Stable point id; the version suffix is part of the contract.</summary>
    public static readonly ExtensionPointId Id = new("drg/pak-codec@1");

    /// <summary>The versioned contract this point serves.</summary>
    public static readonly ExtensionPointContract Contract = new(
        Id,
        "drg/pak-codec-contract@1",
        Version: 1,
        Digest: null);

    /// <summary>The operation that inspects one pak into an on-disk listing.</summary>
    public const string InspectOperation = "inspect";

    /// <summary>The operation that extracts manifest entries from one pak into a directory.</summary>
    public const string ExtractOperation = "extract";

    /// <summary>The operation that packs one directory tree into a pak.</summary>
    public const string PackOperation = "pack";

    /// <summary>The bounded operation set the point exposes.</summary>
    public static readonly IReadOnlyList<string> Operations =
        [InspectOperation, ExtractOperation, PackOperation];

    /// <summary>The declaration the owner plugin registers for the point.</summary>
    public static ExtensionPointContractDeclaration Declaration => new(Contract, Operations);

    /// <summary>One provider, explicit conflict, unsigned so the official codec package can
    /// contribute before it has a signing key. Every operation crosses as bounded strict JSON.</summary>
    public static readonly ExtensionPointPolicy Policy = new(
        Cardinality.One,
        Ordering.Priority,
        OnConflict.Fail,
        TrustLevel.Unsigned,
        WireMode.Serializable);

    /// <summary>Stable refusal code for an absent or undeclared codec point.</summary>
    public const string UnavailableCode = "drg.codec-unavailable";

    /// <summary>Stable refusal code for several competing codec providers.</summary>
    public const string ConflictedCode = "drg.codec-conflict";

    /// <summary>Stable refusal code for a provider below the point's trust minimum.</summary>
    public const string DeniedCode = "drg.codec-denied";

    /// <summary>Stable refusal code for a mismatched or broken point declaration.</summary>
    public const string MisconfiguredCode = "drg.codec-misconfigured";

    /// <summary>Stable failure code for a malformed operation request.</summary>
    public const string RequestInvalidCode = "drg.request-invalid";

    /// <summary>Stable failure code for an invalid inspect operation.</summary>
    public const string InspectInvalidCode = "drg.inspect-invalid";

    /// <summary>Stable failure code for an invalid extract operation.</summary>
    public const string ExtractInvalidCode = "drg.extract-invalid";

    /// <summary>Stable failure code for an invalid pack operation.</summary>
    public const string PackInvalidCode = "drg.pack-invalid";

    /// <summary>Stable refusal message for a point that has no provider.</summary>
    public const string MissingMessage = "The DRG pak codec point has no provider.";

    /// <summary>Stable refusal message for an undeclared point.</summary>
    public const string UndeclaredMessage = "The DRG pak codec point is not declared.";

    /// <summary>Stable refusal message for a conflicted point.</summary>
    public const string ConflictMessage =
        "Two DRG pak codecs are installed; the single slot refuses both. Remove one provider, "
        + "then retry.";

    /// <summary>Stable refusal message for a denied provider.</summary>
    public const string DeniedMessage =
        "The DRG pak codec provider is below the point's trust minimum. Update or sign the "
        + "provider, then retry.";

    /// <summary>Stable refusal message for a misconfigured point.</summary>
    public const string MisconfiguredMessage =
        "The DRG pak codec point is misconfigured. Reinstall the provider with a matching "
        + "contract version.";

    /// <summary>Stable refusal message for an unavailable point.</summary>
    public const string UnavailableMessage = "The DRG pak codec point is unavailable.";

    /// <summary>Maximum length of one absolute filesystem path.</summary>
    public const int MaxPath = 4096;

    /// <summary>Maximum length of a pak mount point.</summary>
    public const int MaxMountPoint = 256;

    /// <summary>Maximum length of a descriptive reply string such as the pak version.</summary>
    public const int MaxText = 256;

    /// <summary>Maximum entries in one listing, manifest or input tree.</summary>
    public const int MaxEntries = 200_000;

    /// <summary>Maximum bytes of one on-disk pak listing JSON document.</summary>
    public const int MaxListingBytes = 32 * 1024 * 1024;

    /// <summary>Maximum bytes of one on-disk extract manifest JSON document.</summary>
    public const int MaxManifestBytes = 32 * 1024 * 1024;

    /// <summary>Maximum bytes of one operation request.</summary>
    public const int MaxRequestBytes = ExtensionContractRules.MaxRequestBytes;

    /// <summary>Maximum bytes of one operation reply.</summary>
    public const int MaxReplyBytes = ExtensionContractRules.MaxReplyBytes;

    /// <summary>Maximum bytes of one contribution descriptor.</summary>
    public const int MaxDescriptorBytes = ExtensionContractRules.MaxDescriptorBytes;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 32,
    };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>A stable refusal message for a point that is not ready. Returns null when the
    /// point is ready, including the valid zero-provider state.</summary>
    public static string? Refusal(ExtensionPointStatus status) => status switch
    {
        ExtensionPointStatus.Ready => null,
        ExtensionPointStatus.Conflicted => ConflictMessage,
        ExtensionPointStatus.DeniedByTrust => DeniedMessage,
        ExtensionPointStatus.Misconfigured => MisconfiguredMessage,
        _ => UnavailableMessage,
    };

    /// <summary>The stable machine code for a refused point.</summary>
    public static string Code(ExtensionPointStatus status) => status switch
    {
        ExtensionPointStatus.Conflicted => ConflictedCode,
        ExtensionPointStatus.DeniedByTrust => DeniedCode,
        ExtensionPointStatus.Misconfigured => MisconfiguredCode,
        _ => UnavailableCode,
    };

    /// <summary>Serializes an <c>inspect</c> request.</summary>
    public static byte[] SerializeInspectRequest(string pakPath, string workDirectory)
    {
        ValidatePathArgument(pakPath, "pakPath");
        ValidatePathArgument(workDirectory, "workDir");
        return SerializeObject(
            writer =>
            {
                writer.WriteString("pakPath", pakPath);
                writer.WriteString("workDir", workDirectory);
            },
            MaxRequestBytes,
            "The DRG pak codec inspect request");
    }

    /// <summary>Parses an <c>inspect</c> request.</summary>
    public static (string PakPath, string WorkDirectory) ParseInspectRequest(
        ReadOnlyMemory<byte> request)
    {
        using var document = ParseObject(
            request, MaxRequestBytes, "The DRG pak codec inspect request");
        var root = document.RootElement;
        RequireExactProperties(root, "The DRG pak codec inspect request", "pakPath", "workDir");
        var pakPath = ReadRequiredString(
            root, "pakPath", MaxPath, "The DRG pak codec inspect request");
        var workDir = ReadRequiredString(
            root, "workDir", MaxPath, "The DRG pak codec inspect request");
        return (pakPath, workDir);
    }

    /// <summary>Serializes an <c>inspect</c> reply.</summary>
    public static byte[] SerializeInspectReply(
        string listingPath,
        string version,
        string mountPoint,
        string sha256,
        long size,
        int count)
    {
        ValidatePathArgument(listingPath, "listingPath");
        ValidateNonEmptyText(version, "version", MaxText);
        ValidateMountPoint(mountPoint);
        ValidateSha256(sha256, "sha256");
        ValidateSize(size, "size");
        ValidateCount(count, "count");
        return SerializeObject(
            writer =>
            {
                writer.WriteString("listingPath", listingPath);
                writer.WriteString("version", version);
                writer.WriteString("mountPoint", mountPoint);
                writer.WriteString("sha256", sha256);
                writer.WriteNumber("size", size);
                writer.WriteNumber("count", count);
            },
            MaxReplyBytes,
            "The DRG pak codec inspect reply");
    }

    /// <summary>Parses an <c>inspect</c> reply.</summary>
    public static (
        string ListingPath,
        string Version,
        string MountPoint,
        string Sha256,
        long Size,
        int Count) ParseInspectReply(ReadOnlyMemory<byte> reply)
    {
        using var document = ParseObject(
            reply, MaxReplyBytes, "The DRG pak codec inspect reply");
        var root = document.RootElement;
        RequireExactProperties(
            root,
            "The DRG pak codec inspect reply",
            "listingPath",
            "version",
            "mountPoint",
            "sha256",
            "size",
            "count");
        var subject = "The DRG pak codec inspect reply";
        var listingPath = ReadRequiredString(root, "listingPath", MaxPath, subject);
        var version = ReadRequiredString(root, "version", MaxText, subject);
        var mountPoint = ReadRequiredString(root, "mountPoint", MaxMountPoint, subject,
            allowEmpty: true);
        var sha256 = ReadSha256(root, "sha256", subject);
        var size = ReadNonNegativeInt64(root, "size", subject);
        var count = ReadNonNegativeInt32(root, "count", subject, MaxEntries);
        return (listingPath, version, mountPoint, sha256, size, count);
    }

    /// <summary>Serializes an <c>extract</c> request.</summary>
    public static byte[] SerializeExtractRequest(
        string pakPath,
        string manifestPath,
        string outputRoot)
    {
        ValidatePathArgument(pakPath, "pakPath");
        ValidatePathArgument(manifestPath, "manifestPath");
        ValidatePathArgument(outputRoot, "outputRoot");
        return SerializeObject(
            writer =>
            {
                writer.WriteString("pakPath", pakPath);
                writer.WriteString("manifestPath", manifestPath);
                writer.WriteString("outputRoot", outputRoot);
            },
            MaxRequestBytes,
            "The DRG pak codec extract request");
    }

    /// <summary>Parses an <c>extract</c> request.</summary>
    public static (string PakPath, string ManifestPath, string OutputRoot) ParseExtractRequest(
        ReadOnlyMemory<byte> request)
    {
        using var document = ParseObject(
            request, MaxRequestBytes, "The DRG pak codec extract request");
        var root = document.RootElement;
        RequireExactProperties(
            root,
            "The DRG pak codec extract request",
            "pakPath",
            "manifestPath",
            "outputRoot");
        var subject = "The DRG pak codec extract request";
        var pakPath = ReadRequiredString(root, "pakPath", MaxPath, subject);
        var manifestPath = ReadRequiredString(root, "manifestPath", MaxPath, subject);
        var outputRoot = ReadRequiredString(root, "outputRoot", MaxPath, subject);
        return (pakPath, manifestPath, outputRoot);
    }

    /// <summary>Serializes an <c>extract</c> reply.</summary>
    public static byte[] SerializeExtractReply(int count)
    {
        ValidateCount(count, "count");
        return SerializeObject(
            writer => writer.WriteNumber("count", count),
            MaxReplyBytes,
            "The DRG pak codec extract reply");
    }

    /// <summary>Parses an <c>extract</c> reply.</summary>
    public static int ParseExtractReply(ReadOnlyMemory<byte> reply)
    {
        using var document = ParseObject(
            reply, MaxReplyBytes, "The DRG pak codec extract reply");
        var root = document.RootElement;
        RequireExactProperties(root, "The DRG pak codec extract reply", "count");
        return ReadNonNegativeInt32(root, "count", "The DRG pak codec extract reply", MaxEntries);
    }

    /// <summary>Serializes a <c>pack</c> request.</summary>
    public static byte[] SerializePackRequest(
        string inputRoot,
        string outputPath,
        string mountPoint)
    {
        ValidatePathArgument(inputRoot, "inputRoot");
        ValidatePathArgument(outputPath, "outputPath");
        ValidateMountPoint(mountPoint);
        return SerializeObject(
            writer =>
            {
                writer.WriteString("inputRoot", inputRoot);
                writer.WriteString("outputPath", outputPath);
                writer.WriteString("mountPoint", mountPoint);
            },
            MaxRequestBytes,
            "The DRG pak codec pack request");
    }

    /// <summary>Parses a <c>pack</c> request.</summary>
    public static (string InputRoot, string OutputPath, string MountPoint) ParsePackRequest(
        ReadOnlyMemory<byte> request)
    {
        using var document = ParseObject(
            request, MaxRequestBytes, "The DRG pak codec pack request");
        var root = document.RootElement;
        RequireExactProperties(
            root,
            "The DRG pak codec pack request",
            "inputRoot",
            "outputPath",
            "mountPoint");
        var subject = "The DRG pak codec pack request";
        var inputRoot = ReadRequiredString(root, "inputRoot", MaxPath, subject);
        var outputPath = ReadRequiredString(root, "outputPath", MaxPath, subject);
        var mountPoint = ReadRequiredString(
            root, "mountPoint", MaxMountPoint, subject, allowEmpty: true);
        return (inputRoot, outputPath, mountPoint);
    }

    /// <summary>Serializes a <c>pack</c> reply.</summary>
    public static byte[] SerializePackReply(long size, string sha256)
    {
        ValidateSize(size, "size");
        ValidateSha256(sha256, "sha256");
        return SerializeObject(
            writer =>
            {
                writer.WriteNumber("size", size);
                writer.WriteString("sha256", sha256);
            },
            MaxReplyBytes,
            "The DRG pak codec pack reply");
    }

    /// <summary>Parses a <c>pack</c> reply.</summary>
    public static DrgPakPackResult ParsePackReply(ReadOnlyMemory<byte> reply)
    {
        using var document = ParseObject(reply, MaxReplyBytes, "The DRG pak codec pack reply");
        var root = document.RootElement;
        RequireExactProperties(root, "The DRG pak codec pack reply", "size", "sha256");
        var subject = "The DRG pak codec pack reply";
        var size = ReadNonNegativeInt64(root, "size", subject);
        var sha256 = ReadSha256(root, "sha256", subject);
        return new DrgPakPackResult(size, sha256);
    }

    /// <summary>Serializes the on-disk listing document: a JSON array of raw pak entry names.</summary>
    public static byte[] SerializeListing(IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count > MaxEntries)
            throw new InvalidDataException(
                $"The DRG pak listing exceeds {MaxEntries} entries.");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var file in files)
            {
                ValidateListingEntry(file);
                writer.WriteStringValue(file);
            }
            writer.WriteEndArray();
        }
        if (stream.Length > MaxListingBytes)
            throw new InvalidDataException(
                $"The DRG pak listing exceeds {MaxListingBytes} bytes.");
        return stream.ToArray();
    }

    /// <summary>Parses the bounded on-disk listing document.</summary>
    public static IReadOnlyList<string> ParseListing(ReadOnlyMemory<byte> listing)
    {
        using var document = ParseArray(listing, MaxListingBytes, "The DRG pak listing");
        var root = document.RootElement;
        if (root.GetArrayLength() > MaxEntries)
            throw new InvalidDataException($"The DRG pak listing exceeds {MaxEntries} entries.");
        var files = new List<string>(root.GetArrayLength());
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("The DRG pak listing contains a non-string entry.");
            var value = item.GetString();
            ValidateListingEntry(value);
            files.Add(value!);
        }
        return files;
    }

    /// <summary>Serializes the bounded on-disk extract manifest.</summary>
    public static byte[] SerializeManifest(IReadOnlyList<DrgPakExtractEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count > MaxEntries)
            throw new InvalidDataException(
                $"The DRG pak extract manifest exceeds {MaxEntries} entries.");
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var entry in entries)
            {
                if (entry is null)
                    throw new InvalidDataException("A DRG pak extract manifest entry is missing.");
                ValidateListingEntry(entry.RawPath);
                var relative = NormalizeRelativePath(entry.RelativePath);
                writer.WriteStartObject();
                writer.WriteString("raw", entry.RawPath);
                writer.WriteString("relative", relative);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        if (stream.Length > MaxManifestBytes)
            throw new InvalidDataException(
                $"The DRG pak extract manifest exceeds {MaxManifestBytes} bytes.");
        return stream.ToArray();
    }

    /// <summary>Parses the bounded on-disk extract manifest.</summary>
    public static IReadOnlyList<DrgPakExtractEntry> ParseManifest(ReadOnlyMemory<byte> manifest)
    {
        using var document = ParseArray(
            manifest, MaxManifestBytes, "The DRG pak extract manifest");
        var root = document.RootElement;
        if (root.GetArrayLength() > MaxEntries)
            throw new InvalidDataException(
                $"The DRG pak extract manifest exceeds {MaxEntries} entries.");
        var entries = new List<DrgPakExtractEntry>(root.GetArrayLength());
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    "A DRG pak extract manifest entry is not an object.");
            const string subject = "A DRG pak extract manifest entry";
            RequireExactProperties(item, subject, "raw", "relative");
            var raw = ReadRequiredString(item, "raw", MaxPath, subject);
            var relative = NormalizeRelativePath(
                ReadRequiredString(item, "relative", MaxPath, subject));
            entries.Add(new DrgPakExtractEntry(raw, relative));
        }
        return entries;
    }

    /// <summary>Normalizes a slash-separated relative path and rejects rooted, traversing or
    /// control-bearing paths.</summary>
    public static string NormalizeRelativePath(
        string? path,
        int maxLength = MaxPath,
        string subject = "A path")
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > maxLength || HasControl(path))
            throw new InvalidDataException($"{subject} is missing or invalid.");
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/')
            || Path.IsPathRooted(normalized)
            || (normalized.Length >= 2
                && char.IsAsciiLetter(normalized[0])
                && normalized[1] == ':'))
        {
            throw new InvalidDataException($"{subject} is absolute.");
        }
        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (segment is "" or "." or "..")
                throw new InvalidDataException($"{subject} contains an unsafe segment.");
        }
        return string.Join('/', segments);
    }

    /// <summary>True when <paramref name="value"/> is exactly 64 lower-case hexadecimal
    /// characters.</summary>
    public static bool IsLowerHex64(string? value)
    {
        if (value is null || value.Length != 64)
            return false;
        foreach (var character in value)
        {
            if (character is >= '0' and <= '9' or >= 'a' and <= 'f')
                continue;
            return false;
        }
        return true;
    }

    internal static void ValidatePathArgument(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxPath || HasControl(value))
            throw new ArgumentException($"The {name} path is invalid.", name);
    }

    private static void ValidateListingEntry(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxPath || HasControl(value))
            throw new InvalidDataException("A DRG pak entry name is invalid.");
    }

    private static void ValidateNonEmptyText(string? value, string name, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength || HasControl(value))
            throw new ArgumentException($"The {name} value is invalid.", name);
    }

    private static void ValidateMountPoint(string? value)
    {
        if (value is null || value.Length > MaxMountPoint || HasControl(value))
            throw new ArgumentException("The mountPoint value is invalid.", nameof(value));
    }

    private static void ValidateSha256(string? value, string name)
    {
        if (!IsLowerHex64(value))
            throw new ArgumentException($"The {name} value is not a lower-case SHA-256 digest.", name);
    }

    private static void ValidateSize(long size, string name)
    {
        if (size < 0)
            throw new ArgumentException($"The {name} value must be non-negative.", name);
    }

    private static void ValidateCount(int count, string name)
    {
        if (count < 0 || count > MaxEntries)
            throw new ArgumentException(
                $"The {name} value must be between 0 and {MaxEntries}.", name);
    }

    private static byte[] SerializeObject(
        Action<Utf8JsonWriter> writeProperties,
        int maxBytes,
        string subject)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writeProperties(writer);
            writer.WriteEndObject();
        }
        if (stream.Length > maxBytes)
            throw new InvalidDataException($"{subject} exceeds {maxBytes} bytes.");
        return stream.ToArray();
    }

    private static JsonDocument ParseObject(ReadOnlyMemory<byte> json, int maxBytes, string subject)
    {
        var document = Parse(json, maxBytes, subject);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            document.Dispose();
            throw new InvalidDataException($"{subject} JSON must be an object.");
        }
        return document;
    }

    private static JsonDocument ParseArray(ReadOnlyMemory<byte> json, int maxBytes, string subject)
    {
        var document = Parse(json, maxBytes, subject);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            document.Dispose();
            throw new InvalidDataException($"{subject} JSON must be an array.");
        }
        return document;
    }

    private static JsonDocument Parse(ReadOnlyMemory<byte> json, int maxBytes, string subject)
    {
        if (json.IsEmpty)
            throw new InvalidDataException($"{subject} JSON is empty.");
        if (json.Length > maxBytes)
            throw new InvalidDataException($"{subject} JSON exceeds {maxBytes} bytes.");
        try
        {
            _ = StrictUtf8.GetCharCount(json.Span);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"{subject} JSON is not valid UTF-8.", exception);
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"{subject} JSON is invalid: {exception.Message}", exception);
        }
        try
        {
            if (HasDuplicateProperty(document.RootElement))
                throw new InvalidDataException($"{subject} JSON contains a duplicate property.");
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static void RequireExactProperties(
        JsonElement element,
        string subject,
        params string[] required)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{subject} is not an object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!required.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"{subject} contains unknown field '{property.Name}'.");
            seen.Add(property.Name);
        }
        foreach (var name in required)
        {
            if (!seen.Contains(name))
                throw new InvalidDataException($"{subject} is missing field '{name}'.");
        }
    }

    private static string ReadRequiredString(
        JsonElement element,
        string name,
        int maxLength,
        string subject,
        bool allowEmpty = false)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{subject} is missing string '{name}'.");
        var text = value.GetString();
        if (text is null
            || (!allowEmpty && text.Length == 0)
            || text.Length > maxLength
            || HasControl(text))
            throw new InvalidDataException($"{subject} field '{name}' is invalid.");
        return text;
    }

    private static string ReadSha256(JsonElement element, string name, string subject)
    {
        var value = ReadRequiredString(element, name, 64, subject);
        if (!IsLowerHex64(value))
            throw new InvalidDataException(
                $"{subject} field '{name}' is not a lower-case SHA-256 digest.");
        return value;
    }

    private static long ReadNonNegativeInt64(JsonElement element, string name, string subject)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var number)
            || number < 0)
            throw new InvalidDataException(
                $"{subject} field '{name}' must be a non-negative integer.");
        return number;
    }

    private static int ReadNonNegativeInt32(
        JsonElement element,
        string name,
        string subject,
        int max)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number)
            || number < 0
            || number > max)
            throw new InvalidDataException(
                $"{subject} field '{name}' must be an integer between 0 and {max}.");
        return number;
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
            if (char.IsControl(character))
                return true;
        return false;
    }

    private static bool HasDuplicateProperty(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!seen.Add(property.Name) || HasDuplicateProperty(property.Value))
                    return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (HasDuplicateProperty(item))
                    return true;
        }
        return false;
    }
}
