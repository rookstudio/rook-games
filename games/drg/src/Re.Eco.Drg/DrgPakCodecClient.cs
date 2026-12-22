using Re.Abi;

namespace Re.Eco.Drg;

/// <summary>Consumer-side client over the generic contract runtime for the DRG pak codec point.
/// It resolves the point fresh, sends bounded strict JSON requests, maps provider failures to
/// <see cref="DrgPakCodecException"/> and validates every reply and on-disk document before
/// returning typed data.</summary>
public sealed class DrgPakCodecClient : IDrgPakCodec
{
    private readonly IExtensionContractRuntime _contracts;

    /// <summary>Creates a client over an extension contract runtime.</summary>
    public DrgPakCodecClient(IExtensionContractRuntime contracts)
    {
        _contracts = contracts ?? throw new ArgumentNullException(nameof(contracts));
    }

    /// <summary>Inspects one pak and reads the bounded listing file the provider wrote under the
    /// work directory.</summary>
    public async Task<DrgPakListing> InspectAsync(
        string pakPath,
        string workDirectory,
        CancellationToken ct = default)
    {
        var contribution = ResolveContribution();
        byte[] request;
        try
        {
            request = DrgPakCodecContract.SerializeInspectRequest(pakPath, workDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.InspectInvalidCode, Bound(exception.Message));
        }
        var reply = await InvokeAsync(
            contribution,
            DrgPakCodecContract.InspectOperation,
            request,
            DrgPakCodecContract.InspectInvalidCode,
            ct).ConfigureAwait(false);
        (string ListingPath, string Version, string MountPoint, string Sha256, long Size, int Count)
            parsed;
        try
        {
            parsed = DrgPakCodecContract.ParseInspectReply(reply.Value);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.InspectInvalidCode, Bound(exception.Message));
        }
        try
        {
            var workFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workDirectory));
            if (!Path.IsPathFullyQualified(parsed.ListingPath))
                throw new InvalidDataException("The listing path is not absolute.");
            var listingFull = Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(parsed.ListingPath));
            if (!IsWithin(workFull, listingFull))
                throw new InvalidDataException(
                    "The listing path is outside the caller's work directory.");
            var files = DrgPakCodecContract.ParseListing(
                ReadBoundedFile(listingFull, DrgPakCodecContract.MaxListingBytes));
            if (files.Count != parsed.Count)
                throw new InvalidDataException(
                    "The pak listing count does not match the inspect reply.");
            return new DrgPakListing(
                parsed.Sha256,
                parsed.Size,
                parsed.Version,
                parsed.MountPoint,
                files);
        }
        catch (Exception exception) when (exception is
            InvalidDataException or ArgumentException or IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.InspectInvalidCode, Bound(exception.Message));
        }
    }

    /// <summary>Extracts selected pak entries into a directory. The entry manifest is written as
    /// a bounded on-disk JSON file under the work directory; the contract request carries only
    /// its path.</summary>
    public async Task ExtractAsync(
        string pakPath,
        IReadOnlyList<DrgPakExtractEntry> entries,
        string outputDirectory,
        string workDirectory,
        CancellationToken ct = default)
    {
        var contribution = ResolveContribution();
        if (entries is null)
            throw new DrgPakCodecException(
                DrgPakCodecContract.ExtractInvalidCode, "The extract entries are required.");
        string manifestPath;
        try
        {
            DrgPakCodecContract.ValidatePathArgument(pakPath, "pakPath");
            DrgPakCodecContract.ValidatePathArgument(outputDirectory, "outputRoot");
            DrgPakCodecContract.ValidatePathArgument(workDirectory, "workDirectory");
            var manifestBytes = DrgPakCodecContract.SerializeManifest(entries);
            var workFull = Path.GetFullPath(workDirectory);
            Directory.CreateDirectory(workFull);
            if (!Directory.Exists(workFull))
                throw new InvalidDataException("The work directory is not a directory.");
            manifestPath = Path.GetFullPath(
                Path.Combine(workFull, "extract-" + Guid.NewGuid().ToString("n") + ".json"));
            if (!IsWithin(Path.TrimEndingDirectorySeparator(workFull), manifestPath))
                throw new InvalidDataException("The manifest path escapes the work directory.");
            WriteAtomic(manifestPath, manifestBytes);
        }
        catch (Exception exception) when (exception is
            ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.ExtractInvalidCode, Bound(exception.Message));
        }
        byte[] request;
        try
        {
            request = DrgPakCodecContract.SerializeExtractRequest(
                pakPath, manifestPath, outputDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.ExtractInvalidCode, Bound(exception.Message));
        }
        var reply = await InvokeAsync(
            contribution,
            DrgPakCodecContract.ExtractOperation,
            request,
            DrgPakCodecContract.ExtractInvalidCode,
            ct).ConfigureAwait(false);
        int count;
        try
        {
            count = DrgPakCodecContract.ParseExtractReply(reply.Value);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.ExtractInvalidCode, Bound(exception.Message));
        }
        if (count != entries.Count)
            throw new DrgPakCodecException(
                DrgPakCodecContract.ExtractInvalidCode,
                "The DRG pak codec extract reply count does not match the manifest.");
    }

    /// <summary>Packs one directory tree into a pak at the requested output path.</summary>
    public async Task<DrgPakPackResult> PackAsync(
        string inputDirectory,
        string outputPath,
        string mountPoint,
        CancellationToken ct = default)
    {
        var contribution = ResolveContribution();
        byte[] request;
        try
        {
            request = DrgPakCodecContract.SerializePackRequest(
                inputDirectory, outputPath, mountPoint);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidDataException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.PackInvalidCode, Bound(exception.Message));
        }
        var reply = await InvokeAsync(
            contribution,
            DrgPakCodecContract.PackOperation,
            request,
            DrgPakCodecContract.PackInvalidCode,
            ct).ConfigureAwait(false);
        try
        {
            return DrgPakCodecContract.ParsePackReply(reply.Value);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.PackInvalidCode, Bound(exception.Message));
        }
    }

    private ExtensionContractContributionView ResolveContribution()
    {
        IExtensionContractPoint point;
        try
        {
            point = _contracts.Resolve(DrgPakCodecContract.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not OutOfMemoryException)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.UnavailableCode, DrgPakCodecContract.UndeclaredMessage);
        }
        if (point is null)
            throw new DrgPakCodecException(
                DrgPakCodecContract.UnavailableCode, DrgPakCodecContract.UndeclaredMessage);
        if (point.Status != ExtensionPointStatus.Ready)
        {
            throw new DrgPakCodecException(
                DrgPakCodecContract.Code(point.Status),
                DrgPakCodecContract.Refusal(point.Status)
                    ?? DrgPakCodecContract.UnavailableMessage);
        }
        if (!point.TryGetSingle(out var contribution) || contribution is null)
        {
            if (point.Contributions.Count == 0)
                throw new DrgPakCodecException(
                    DrgPakCodecContract.UnavailableCode, DrgPakCodecContract.MissingMessage);
            throw new DrgPakCodecException(
                DrgPakCodecContract.MisconfiguredCode, DrgPakCodecContract.MisconfiguredMessage);
        }
        return contribution;
    }

    private async ValueTask<ExtensionOperationReply> InvokeAsync(
        ExtensionContractContributionView contribution,
        string operation,
        byte[] request,
        string fallbackCode,
        CancellationToken ct)
    {
        ExtensionOperationReply reply;
        try
        {
            reply = await _contracts.InvokeAsync(
                DrgPakCodecContract.Id,
                contribution.ContributionId,
                operation,
                request,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new DrgPakCodecException(fallbackCode, Bound(exception.Message));
        }
        if (!reply.Ok)
        {
            var code = reply.ErrorCode is { } errorCode
                && errorCode.StartsWith("drg.", StringComparison.Ordinal)
                && ExtensionContractRules.IsValidName(errorCode)
                    ? errorCode
                    : fallbackCode;
            var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
                ? "The DRG pak codec operation failed."
                : Bound(reply.ErrorMessage);
            throw new DrgPakCodecException(code, message);
        }
        if (reply.Value.Length > DrgPakCodecContract.MaxReplyBytes)
        {
            throw new DrgPakCodecException(
                fallbackCode,
                $"The DRG pak codec reply exceeds {DrgPakCodecContract.MaxReplyBytes} bytes.");
        }
        return reply;
    }

    private static byte[] ReadBoundedFile(string path, int maxBytes)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw new InvalidDataException("The pak listing file is a symbolic link.");
        if (!File.Exists(path))
            throw new InvalidDataException("The pak listing file does not exist.");
        if (new FileInfo(path).Length > maxBytes)
            throw new InvalidDataException($"The pak listing file exceeds {maxBytes} bytes.");
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (memory.Length + read > maxBytes)
                throw new InvalidDataException($"The pak listing file exceeds {maxBytes} bytes.");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidDataException("The manifest path has no parent directory.");
        var temporary = Path.Combine(
            directory, "." + Path.GetFileName(path) + ".tmp-" + Guid.NewGuid().ToString("n"));
        try
        {
            using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup of a failed temporary file.
        }
    }

    private static bool IsWithin(string root, string path)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(rootFull, full, StringComparison.Ordinal))
            return true;
        var relative = Path.GetRelativePath(rootFull, full);
        return relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            && !Path.IsPathRooted(relative);
    }

    private static string Bound(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return "The DRG pak codec operation failed.";
        return message.Length <= 1024 ? message : message[..1024];
    }
}
