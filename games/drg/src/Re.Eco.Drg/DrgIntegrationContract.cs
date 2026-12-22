using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Strict bounded JSON wire format and digests shared by the DRG integration provider and
/// consumer. Every parse rejects invalid UTF-8, duplicate properties, unknown fields and values
/// outside the bounded shape.</summary>
public static class DrgIntegrationJson
{
    /// <summary>Maximum provider extra files accepted from one export.</summary>
    public const int MaxFiles = 512;

    /// <summary>Maximum bytes of one exported provider file.</summary>
    public const int MaxFileBytes = 8 * 1024 * 1024;

    /// <summary>Maximum total bytes of all exported provider files.</summary>
    public const long MaxTotalBytes = 64L * 1024 * 1024;

    /// <summary>Maximum bytes of one exported runtime file.</summary>
    public const long MaxRuntimeBytes = 32L * 1024 * 1024;

    /// <summary>Maximum bytes of one descriptor reply.</summary>
    public const int MaxDescriptorBytes = ExtensionContractRules.MaxDescriptorBytes;

    /// <summary>Maximum bytes of one operation request.</summary>
    public const int MaxRequestBytes = ExtensionContractRules.MaxRequestBytes;

    /// <summary>Maximum bytes of one operation reply.</summary>
    public const int MaxReplyBytes = ExtensionContractRules.MaxReplyBytes;

    /// <summary>Canonical empty request used by <c>describe</c>.</summary>
    public static readonly ReadOnlyMemory<byte> DescribeRequest = "{}"u8.ToArray();

    private const int MaxText = 256;
    private const int MaxPath = 4096;
    private const int MaxEditPath = 1024;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 32,
    };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Parses and validates one descriptor JSON reply.</summary>
    public static DrgIntegrationDescriptor ParseDescriptor(ReadOnlyMemory<byte> json)
    {
        using var document = ParseObject(json, MaxDescriptorBytes, "The DRG integration descriptor");
        var root = document.RootElement;
        RequireProperties(
            root,
            "The DRG integration descriptor",
            "id",
            "version",
            "launchArguments",
            "runtimeFileName",
            "runtimeSha256",
            "runtimeSize",
            "filesDigest",
            "filesCount",
            "edits");
        var id = ReadRequiredString(root, "id", MaxText, "The DRG integration descriptor");
        var version = ReadRequiredString(root, "version", MaxText, "The DRG integration descriptor");
        var launchArguments = ReadStringArray(
            root,
            "launchArguments",
            MaxText,
            maxItems: 32,
            "The DRG integration descriptor");
        var runtimeFileName = ReadNullableString(
            root,
            "runtimeFileName",
            MaxText,
            "The DRG integration descriptor");
        var runtimeSha256 = ReadNullableString(
            root,
            "runtimeSha256",
            MaxText,
            "The DRG integration descriptor");
        var runtimeSize = ReadOptionalNonNegativeInt64(
            root,
            "runtimeSize",
            "The DRG integration descriptor");
        if (runtimeSha256 is not null)
        {
            if (!IsHex64(runtimeSha256))
                throw new InvalidDataException(
                    "The DRG integration descriptor runtimeSha256 is not a SHA-256 digest.");
            if (runtimeFileName is null)
                throw new InvalidDataException(
                    "The DRG integration descriptor declares a runtime hash without a file name.");
            if (runtimeSize <= 0 || runtimeSize > MaxRuntimeBytes)
                throw new InvalidDataException(
                    $"The DRG integration descriptor runtimeSize must be between 1 and "
                    + $"{MaxRuntimeBytes} bytes.");
        }
        else
        {
            if (runtimeFileName is not null)
                throw new InvalidDataException(
                    "The DRG integration descriptor declares a runtime file without a hash.");
            if (runtimeSize != 0)
                throw new InvalidDataException(
                    "The DRG integration descriptor declares a runtime size without a runtime file.");
        }
        var filesDigest = ReadRequiredString(
            root,
            "filesDigest",
            MaxText,
            "The DRG integration descriptor");
        if (!IsHex64(filesDigest))
            throw new InvalidDataException(
                "The DRG integration descriptor filesDigest is not a SHA-256 digest.");
        var filesCount = ReadOptionalInt32(
            root,
            "filesCount",
            "The DRG integration descriptor",
            required: true);
        if (filesCount < 0 || filesCount > MaxFiles)
            throw new InvalidDataException(
                $"The DRG integration descriptor filesCount is outside 0..{MaxFiles}.");

        if (!root.TryGetProperty("edits", out var editsElement)
            || editsElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException(
                "The DRG integration descriptor is missing an edits array.");
        if (editsElement.GetArrayLength() > 256)
            throw new InvalidDataException("The DRG integration descriptor has too many edits.");
        var edits = new List<DrgAssetEdit>(editsElement.GetArrayLength());
        foreach (var item in editsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException(
                    "The DRG integration descriptor edit entry is not an object.");
            RequireProperties(item, "A DRG integration descriptor edit", "path", "edit", "required");
            var path = ReadRequiredString(item, "path", MaxEditPath, "A DRG integration descriptor edit");
            path = NormalizeRelativePath(path, MaxEditPath, "A DRG integration descriptor edit path");
            var edit = ReadRequiredString(item, "edit", MaxText, "A DRG integration descriptor edit");
            if (!ExtensionContractRules.IsValidName(edit))
                throw new InvalidDataException(
                    "A DRG integration descriptor edit id is not a stable name.");
            var required = false;
            if (item.TryGetProperty("required", out var requiredElement))
            {
                if (requiredElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidDataException(
                        "A DRG integration descriptor edit required flag is not a boolean.");
                required = requiredElement.GetBoolean();
            }
            edits.Add(new DrgAssetEdit(path, edit, required));
        }

        return new DrgIntegrationDescriptor(
            id,
            version,
            launchArguments,
            runtimeFileName,
            runtimeSha256,
            runtimeSize,
            filesDigest,
            filesCount,
            edits);
    }

    /// <summary>Serializes a descriptor in the canonical bounded shape.</summary>
    public static byte[] SerializeDescriptor(DrgIntegrationDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("id", descriptor.Id);
            writer.WriteString("version", descriptor.Version);
            writer.WriteStartArray("launchArguments");
            foreach (var argument in descriptor.LaunchArguments)
                writer.WriteStringValue(argument);
            writer.WriteEndArray();
            if (descriptor.RuntimeFileName is null)
                writer.WriteNull("runtimeFileName");
            else
                writer.WriteString("runtimeFileName", descriptor.RuntimeFileName);
            if (descriptor.RuntimeSha256 is null)
                writer.WriteNull("runtimeSha256");
            else
                writer.WriteString("runtimeSha256", descriptor.RuntimeSha256);
            writer.WriteNumber("runtimeSize", descriptor.RuntimeSize);
            writer.WriteString("filesDigest", descriptor.FilesDigest);
            writer.WriteNumber("filesCount", descriptor.FilesCount);
            writer.WriteStartArray("edits");
            foreach (var edit in descriptor.Edits)
            {
                writer.WriteStartObject();
                writer.WriteString("path", edit.Path);
                writer.WriteString("edit", edit.Edit);
                writer.WriteBoolean("required", edit.Required);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        if (stream.Length > MaxDescriptorBytes)
            throw new InvalidDataException(
                $"The DRG integration descriptor exceeds {MaxDescriptorBytes} bytes.");
        return stream.ToArray();
    }

    /// <summary>The stable cache identity of one canonical descriptor.</summary>
    public static string CacheKey(DrgIntegrationDescriptor descriptor) =>
        AtomicFile.Sha256(SerializeDescriptor(descriptor));

    /// <summary>SHA-256 over the sorted normalized path, a zero byte, the little-endian content
    /// length and the content bytes of every file.</summary>
    public static string ComputeFilesDigest(IReadOnlyDictionary<string, byte[]> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return ComputeFilesDigest(files.Select(pair => (pair.Key, pair.Value)));
    }

    /// <summary>SHA-256 over the sorted normalized path, a zero byte, the little-endian content
    /// length and the content bytes of every file.</summary>
    public static string ComputeFilesDigest(IEnumerable<(string Path, byte[] Bytes)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var entries = new List<(string Normalized, byte[] Bytes)>();
        foreach (var (path, bytes) in files)
        {
            if (bytes is null)
                throw new InvalidDataException("A provider file has no content.");
            entries.Add((NormalizeRelativePath(path, MaxEditPath, "A provider file path"), bytes));
        }
        entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Normalized, right.Normalized));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[8];
        foreach (var (path, bytes) in entries)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path));
            hash.AppendData([0]);
            BinaryPrimitives.WriteInt64LittleEndian(length, bytes.LongLength);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>Validates one <c>describe</c> request: a strict object with no fields.</summary>
    public static void ParseDescribeRequest(ReadOnlyMemory<byte> request)
    {
        using var document = ParseObject(request, MaxRequestBytes, "The describe request");
        RequireProperties(document.RootElement, "The describe request");
    }

    /// <summary>Serializes an <c>export</c> request.</summary>
    public static byte[] SerializeExportRequest(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory)
            || targetDirectory.Length > MaxPath
            || HasControl(targetDirectory))
            throw new ArgumentException("The export target directory is invalid.", nameof(targetDirectory));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("targetDir", targetDirectory);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Parses an <c>export</c> request.</summary>
    public static string ParseExportRequest(ReadOnlyMemory<byte> request)
    {
        using var document = ParseObject(request, MaxRequestBytes, "The export request");
        RequireProperties(document.RootElement, "The export request", "targetDir");
        return ReadRequiredString(document.RootElement, "targetDir", MaxPath, "The export request");
    }

    /// <summary>Serializes an <c>apply-edit</c> request.</summary>
    public static byte[] SerializeApplyEditRequest(string edit, string assetPath)
    {
        if (string.IsNullOrWhiteSpace(edit) || !ExtensionContractRules.IsValidName(edit))
            throw new ArgumentException("The edit id is invalid.", nameof(edit));
        if (string.IsNullOrWhiteSpace(assetPath)
            || assetPath.Length > MaxPath
            || HasControl(assetPath))
            throw new ArgumentException("The asset path is invalid.", nameof(assetPath));
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("edit", edit);
            writer.WriteString("assetPath", assetPath);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Parses an <c>apply-edit</c> request.</summary>
    public static (string Edit, string AssetPath) ParseApplyEditRequest(ReadOnlyMemory<byte> request)
    {
        using var document = ParseObject(request, MaxRequestBytes, "The apply-edit request");
        RequireProperties(document.RootElement, "The apply-edit request", "edit", "assetPath");
        var edit = ReadRequiredString(
            document.RootElement,
            "edit",
            MaxText,
            "The apply-edit request");
        if (!ExtensionContractRules.IsValidName(edit))
            throw new InvalidDataException("The apply-edit request edit id is not a stable name.");
        var assetPath = ReadRequiredString(
            document.RootElement,
            "assetPath",
            MaxPath,
            "The apply-edit request");
        return (edit, assetPath);
    }

    /// <summary>Serializes an <c>export</c> reply.</summary>
    public static byte[] SerializeExportReply(string? runtimePath, string filesRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filesRoot);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (runtimePath is null)
                writer.WriteNull("runtimePath");
            else
                writer.WriteString("runtimePath", runtimePath);
            writer.WriteString("filesRoot", filesRoot);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>Parses an <c>export</c> reply.</summary>
    public static DrgIntegrationExport ParseExportReply(ReadOnlyMemory<byte> reply)
    {
        using var document = ParseObject(reply, MaxReplyBytes, "The export reply");
        RequireProperties(document.RootElement, "The export reply", "runtimePath", "filesRoot");
        var runtimePath = ReadNullableString(
            document.RootElement,
            "runtimePath",
            MaxPath,
            "The export reply");
        var filesRoot = ReadRequiredString(
            document.RootElement,
            "filesRoot",
            MaxPath,
            "The export reply");
        return new DrgIntegrationExport(runtimePath, filesRoot);
    }

    /// <summary>The canonical successful <c>apply-edit</c> reply.</summary>
    public static byte[] SerializeAppliedReply() => "{\"applied\":true}"u8.ToArray();

    /// <summary>Validates the successful <c>apply-edit</c> reply.</summary>
    public static void ParseAppliedReply(ReadOnlyMemory<byte> reply)
    {
        using var document = ParseObject(reply, MaxReplyBytes, "The apply-edit reply");
        RequireProperties(document.RootElement, "The apply-edit reply", "applied");
        if (!document.RootElement.TryGetProperty("applied", out var applied)
            || applied.ValueKind != JsonValueKind.True)
            throw new InvalidDataException("The apply-edit reply did not report applied=true.");
    }

    /// <summary>Normalizes a slash-separated relative path and rejects rooted or traversing paths.</summary>
    public static string NormalizeRelativePath(string? path, int maxLength = MaxEditPath, string subject = "A path")
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > maxLength || HasControl(path))
            throw new InvalidDataException($"{subject} is missing or invalid.");
        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith('/') || Path.IsPathRooted(normalized))
            throw new InvalidDataException($"{subject} is rooted.");
        var segments = normalized.Split('/');
        foreach (var segment in segments)
        {
            if (segment is "" or "." or "..")
                throw new InvalidDataException($"{subject} contains an unsafe segment.");
        }
        return string.Join('/', segments);
    }

    private static JsonDocument ParseObject(
        ReadOnlyMemory<byte> json,
        int maxBytes,
        string subject)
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
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{subject} JSON must be an object.");
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private static void RequireProperties(JsonElement element, string subject, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{subject} is not an object.");
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"{subject} contains unknown field '{property.Name}'.");
        }
    }

    private static string ReadRequiredString(
        JsonElement element,
        string name,
        int maxLength,
        string subject)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{subject} is missing string '{name}'.");
        var text = value.GetString();
        if (string.IsNullOrEmpty(text) || text.Length > maxLength || HasControl(text))
            throw new InvalidDataException($"{subject} field '{name}' is invalid.");
        return text;
    }

    private static string? ReadNullableString(
        JsonElement element,
        string name,
        int maxLength,
        string subject)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{subject} field '{name}' must be a string or null.");
        var text = value.GetString();
        if (string.IsNullOrEmpty(text))
            return null;
        if (text.Length > maxLength || HasControl(text))
            throw new InvalidDataException($"{subject} field '{name}' is invalid.");
        return text;
    }

    private static IReadOnlyList<string> ReadStringArray(
        JsonElement element,
        string name,
        int maxLength,
        int maxItems,
        string subject)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{subject} is missing array '{name}'.");
        if (value.GetArrayLength() > maxItems)
            throw new InvalidDataException($"{subject} array '{name}' has too many entries.");
        var result = new List<string>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
                throw new InvalidDataException($"{subject} array '{name}' has a non-string entry.");
            var text = item.GetString();
            if (string.IsNullOrEmpty(text) || text.Length > maxLength || HasControl(text))
                throw new InvalidDataException($"{subject} array '{name}' has an invalid entry.");
            result.Add(text);
        }
        return result;
    }

    private static int ReadOptionalInt32(
        JsonElement element,
        string name,
        string subject,
        bool required)
    {
        if (!element.TryGetProperty(name, out var value))
        {
            if (required)
                throw new InvalidDataException($"{subject} is missing number '{name}'.");
            return 0;
        }
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
            throw new InvalidDataException($"{subject} field '{name}' must be an integer.");
        return number;
    }

    private static long ReadOptionalNonNegativeInt64(
        JsonElement element,
        string name,
        string subject)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
            return 0;
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt64(out var number)
            || number < 0)
            throw new InvalidDataException(
                $"{subject} field '{name}' must be a non-negative integer.");
        return number;
    }

    private static bool IsHex64(string value)
    {
        if (value.Length != 64)
            return false;
        foreach (var character in value)
            if (!char.IsAsciiHexDigit(character))
                return false;
        return true;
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

/// <summary>Consumer-side adapter over the generic contract runtime for the DRG integration
/// point. It resolves the point fresh, invokes the bounded operations and validates every reply
/// before handing typed data to the integrator.</summary>
public sealed class DrgIntegrationContractClient
{
    private readonly IExtensionContractRuntime _runtime;

    public DrgIntegrationContractClient(IExtensionContractRuntime runtime) =>
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

    /// <summary>Resolves the point fresh and builds one operation's immutable snapshot.</summary>
    public async ValueTask<DrgIntegrationSnapshot> SnapshotAsync(
        CancellationToken ct = default)
    {
        IExtensionContractPoint point;
        try
        {
            if (!_runtime.TryResolve(DrgIntegrationPoint.Id, out var resolved)
                || resolved is null)
                return DrgIntegrationSnapshot.NoProvider;
            point = resolved;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Misconfigured(
                "The DRG integration provider failed to supply its plan: " + exception.Message);
        }
        if (point.Status != ExtensionPointStatus.Ready)
        {
            return new DrgIntegrationSnapshot(
                point.Status,
                null,
                string.Empty,
                string.Empty,
                string.Empty,
                DrgIntegrationPoint.Refusal(point.Status));
        }
        if (!point.TryGetSingle(out var contribution) || contribution is null)
        {
            if (point.Contributions.Count == 0)
                return DrgIntegrationSnapshot.NoProvider;
            return Misconfigured(
                "The DRG integration provider failed to supply its plan: the point did not "
                + "resolve a single provider.");
        }
        ExtensionOperationReply reply;
        try
        {
            reply = await _runtime.InvokeAsync(
                DrgIntegrationPoint.Id,
                contribution.ContributionId,
                DrgIntegrationPoint.DescribeOperation,
                DrgIntegrationJson.DescribeRequest,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return Misconfigured(
                "The DRG integration provider failed to supply its plan: " + exception.Message);
        }
        if (!reply.Ok)
        {
            return Misconfigured(
                "The DRG integration provider failed to supply its plan: "
                + (reply.ErrorMessage ?? reply.ErrorCode ?? "describe failed"));
        }
        try
        {
            var descriptor = DrgIntegrationJson.ParseDescriptor(reply.Value);
            return new DrgIntegrationSnapshot(
                ExtensionPointStatus.Ready,
                descriptor,
                descriptor.Id,
                descriptor.Version,
                DrgIntegrationJson.CacheKey(descriptor));
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return Misconfigured(
                "The DRG integration provider failed to supply its plan: " + exception.Message);
        }
    }

    /// <summary>Invokes the provider's <c>export</c> operation.</summary>
    public async ValueTask<DrgIntegrationExport> ExportAsync(
        string targetDirectory,
        CancellationToken ct = default)
    {
        var contribution = ResolveContribution();
        byte[] request;
        try
        {
            request = DrgIntegrationJson.SerializeExportRequest(targetDirectory);
        }
        catch (ArgumentException exception)
        {
            throw new DrgIntegrationException("drg.export-invalid", exception.Message);
        }
        ExtensionOperationReply reply;
        try
        {
            reply = await _runtime.InvokeAsync(
                DrgIntegrationPoint.Id,
                contribution.ContributionId,
                DrgIntegrationPoint.ExportOperation,
                request,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DrgIntegrationException(
                "drg.export-invalid", BoundMessage(exception.Message));
        }
        if (!reply.Ok)
            throw ContractFailure(reply, "The DRG integration provider export failed.", "drg.export-invalid");
        try
        {
            return DrgIntegrationJson.ParseExportReply(reply.Value);
        }
        catch (InvalidDataException exception)
        {
            throw new DrgIntegrationException("drg.export-invalid", exception.Message);
        }
    }

    /// <summary>Invokes the provider's <c>apply-edit</c> operation.</summary>
    public async ValueTask ApplyEditAsync(
        string edit,
        string assetPath,
        CancellationToken ct = default)
    {
        var contribution = ResolveContribution();
        byte[] request;
        try
        {
            request = DrgIntegrationJson.SerializeApplyEditRequest(edit, assetPath);
        }
        catch (ArgumentException exception)
        {
            throw new DrgIntegrationException("drg.asset-invalid", exception.Message);
        }
        ExtensionOperationReply reply;
        try
        {
            reply = await _runtime.InvokeAsync(
                DrgIntegrationPoint.Id,
                contribution.ContributionId,
                DrgIntegrationPoint.ApplyEditOperation,
                request,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DrgIntegrationException(
                "drg.asset-invalid", BoundMessage(exception.Message));
        }
        if (!reply.Ok)
            throw ContractFailure(reply, "The DRG integration provider edit failed.", "drg.asset-invalid");
        try
        {
            DrgIntegrationJson.ParseAppliedReply(reply.Value);
        }
        catch (InvalidDataException exception)
        {
            throw new DrgIntegrationException("drg.asset-invalid", exception.Message);
        }
    }

    private ExtensionContractContributionView ResolveContribution()
    {
        IExtensionContractPoint point;
        try
        {
            if (!_runtime.TryResolve(DrgIntegrationPoint.Id, out var resolved)
                || resolved is null)
                throw new DrgIntegrationException(
                    "drg.provider-unavailable",
                    "The DRG integration point is not declared.");
            point = resolved;
        }
        catch (DrgIntegrationException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DrgIntegrationException(
                "drg.provider-unavailable", BoundMessage(exception.Message));
        }
        if (point.Status != ExtensionPointStatus.Ready)
        {
            throw new DrgIntegrationException(
                DrgIntegrationPoint.Code(point.Status),
                DrgIntegrationPoint.Refusal(point.Status)
                ?? "The DRG integration point is unavailable.");
        }
        if (!point.TryGetSingle(out var contribution) || contribution is null)
            throw new DrgIntegrationException(
                "drg.provider-unavailable",
                "The DRG integration point has no provider.");
        return contribution;
    }

    private static DrgIntegrationSnapshot Misconfigured(string message) =>
        new(
            ExtensionPointStatus.Misconfigured,
            null,
            string.Empty,
            string.Empty,
            string.Empty,
            BoundMessage(message));

    private static DrgIntegrationException ContractFailure(
        ExtensionOperationReply reply,
        string fallbackMessage,
        string fallbackCode)
    {
        var code = reply.ErrorCode is { } errorCode
            && errorCode.StartsWith("drg.", StringComparison.Ordinal)
            && ExtensionContractRules.IsValidName(errorCode)
                ? errorCode
                : fallbackCode;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? fallbackMessage
            : BoundMessage(reply.ErrorMessage);
        return new DrgIntegrationException(code, message);
    }

    private static string BoundMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
            return "The DRG integration operation failed.";
        return message.Length <= 1024 ? message : message[..1024];
    }
}
