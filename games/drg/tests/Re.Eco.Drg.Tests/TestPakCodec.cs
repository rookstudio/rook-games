using Re.Eco.Drg;
using Re.GameKit;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

/// <summary>In-process pak codec for low-level Eco tests. Production code only reaches the pak
/// codec through the bounded contract point; this test seam uses UAssetAPI directly so unit
/// tests do not need to boot a host module.</summary>
internal sealed class TestPakCodec : IDrgPakCodec
{
    public static readonly TestPakCodec Instance = new();

    public Task<DrgPakListing> InspectAsync(
        string pakPath,
        string workDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            Directory.CreateDirectory(workDirectory);
            var info = new FileInfo(pakPath);
            if (!info.Exists)
                throw new FileNotFoundException("The pak does not exist.", pakPath);
            using var stream = File.OpenRead(pakPath);
            var reader = new PakBuilder().Reader(stream);
            try
            {
                return Task.FromResult(new DrgPakListing(
                    Re.GameKit.AtomicFile.Sha256File(pakPath),
                    info.Length,
                    reader.GetVersion().ToString(),
                    reader.GetMountPoint(),
                    reader.Files()));
            }
            finally
            {
                reader.Dispose();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not DrgPakCodecException)
        {
            throw new DrgPakCodecException("drg.inspect-invalid", exception.Message);
        }
    }

    public Task ExtractAsync(
        string pakPath,
        IReadOnlyList<DrgPakExtractEntry> entries,
        string outputDirectory,
        string workDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            Directory.CreateDirectory(outputDirectory);
            Directory.CreateDirectory(workDirectory);
            using var stream = File.OpenRead(pakPath);
            var reader = new PakBuilder().Reader(stream);
            try
            {
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var relative = DrgPakCodecContract.NormalizeRelativePath(
                        entry.RelativePath);
                    var target = Path.GetFullPath(Path.Combine(
                        outputDirectory,
                        relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!PathSafety.IsWithin(outputDirectory, target))
                        throw new InvalidDataException("The extract target escapes the output root.");
                    var bytes = reader.Get(stream, entry.RawPath)
                        ?? throw new InvalidDataException(
                            $"The pak does not contain entry '{entry.RawPath}'.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllBytes(target, bytes);
                }
            }
            finally
            {
                reader.Dispose();
            }
            return Task.CompletedTask;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not DrgPakCodecException)
        {
            throw new DrgPakCodecException("drg.extract-invalid", exception.Message);
        }
    }

    public Task<DrgPakPackResult> PackAsync(
        string inputDirectory,
        string outputPath,
        string mountPoint,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(
                outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var writer = new PakBuilder()
                    .Compression([PakCompression.Zlib])
                    .Writer(stream, PakVersion.V11, mountPoint);
                var files = Directory.EnumerateFiles(
                        inputDirectory, "*", SearchOption.AllDirectories)
                    .Select(file => (
                        File: file,
                        Relative: Path.GetRelativePath(inputDirectory, file).Replace('\\', '/')))
                    .OrderBy(pair => pair.Relative, StringComparer.Ordinal);
                foreach (var (file, relative) in files)
                {
                    ct.ThrowIfCancellationRequested();
                    writer.WriteFile(relative, File.ReadAllBytes(file));
                }
                writer.WriteIndex();
            }
            return Task.FromResult(new DrgPakPackResult(
                new FileInfo(outputPath).Length,
                Re.GameKit.AtomicFile.Sha256File(outputPath)));
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not DrgPakCodecException)
        {
            throw new DrgPakCodecException("drg.pack-invalid", exception.Message);
        }
    }
}
