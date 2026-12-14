using Re.GameKit;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Re.Module.Sunrise.Tests")]

namespace Re.Eco.Sunrise;

/// <summary>One published Sunrise build the installer can fetch.</summary>
public sealed record SunriseRelease(
    string Tag,
    string Name,
    bool Prerelease,
    string? AssetName,
    string? AssetUrl,
    long AssetSize,
    string? SumsUrl,
    string? Published = null);

/// <summary>A download or extraction step for the terminal/JSON surface.</summary>
public sealed record SunriseInstallProgress(string Message, double Fraction);

/// <summary>Downloads Sunrise's published game archive directly, authenticates its published
/// SHA-256 sums with Sunrise's pinned Ed25519 release key and installs the archive's version folder.
/// Sunrise's launcher is not involved.</summary>
public sealed class SunriseInstaller
{
    private readonly SunriseLayout _layout;
    private readonly HttpClient _http;
    private readonly ContentFetcher _content;
    private readonly SignedManifestVerifier _signatures;

    /// <summary>Sunrise's official release signing key(s), from upstream
    /// <c>crates/sunrise-release-sign/release-keys.txt</c> (docs/security.md, "Signed updates").
    /// The installer trusts only these pinned keys; no key is fetched from the channel beside the
    /// checksums.</summary>
    internal static readonly IReadOnlyList<string> OfficialReleaseKeys =
    [
        "r53xb3cuafGxZSicLz06KC+xXp9NJdPH8snNmXo5pAc=",
    ];

    /// <summary>Pinned keys for this process. Tests replace this with a throwaway key so the
    /// module fixture can sign its canned release without holding Sunrise's private key.</summary>
    internal static IReadOnlyList<string> ReleaseKeys { get; set; } = OfficialReleaseKeys;

    private const string ReleasesFeed =
        "https://github.com/sunrise-org/sunrise/releases.atom";
    private const string DownloadBase =
        "https://github.com/sunrise-org/sunrise/releases/download";
    private const string SignatureDomain = "horizon release";
    private const string ChannelSignature = "SHA256SUMS.sig";
    private const string BuildSignature = "SHA256SUMS.v2.sig";
    private static readonly XNamespace Feed = "http://www.w3.org/2005/Atom";

    /// <summary>Creates an installer that verifies Sunrise's checksums with the official pinned
    /// release key(s).</summary>
    public SunriseInstaller(SunriseLayout layout, HttpClient http)
        : this(layout, http, null)
    {
    }

    internal SunriseInstaller(
        SunriseLayout layout,
        HttpClient http,
        IReadOnlyList<string>? trustedKeys)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _content = new ContentFetcher(_http);
        _signatures = new SignedManifestVerifier(trustedKeys ?? ReleaseKeys);
    }

    /// <summary>Every published game build, newest first. The public Atom feed is used instead of
    /// GitHub's rate-limited API, so a first install does not fail because an IP shared its quota.</summary>
    public async Task<IReadOnlyList<SunriseRelease>> ReleasesAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesFeed);
        request.Headers.UserAgent.ParseAdd("rl/1.0 (Sunrise installer)");
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new SunriseGameException(
                $"GitHub's Sunrise release feed failed with HTTP {(int)response.StatusCode}. "
                + "Try again later, or pass an explicit build: rl sunrise install --build TAG "
                + "--allow-network --allow-write");
        }

        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        XDocument document;
        try
        {
            document = XDocument.Parse(text);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new SunriseGameException(
                "GitHub's Sunrise release feed was not valid XML: " + exception.Message);
        }

        var asset = GameAsset();
        var releases = new List<SunriseRelease>();
        foreach (var entry in document.Root?.Elements(Feed + "entry") ?? [])
        {
            var id = entry.Element(Feed + "id")?.Value;
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var slash = id.LastIndexOf('/');
            if (slash < 0 || slash == id.Length - 1)
                continue;
            var tag = id[(slash + 1)..];
            if (!IsGameTag(tag))
                continue;
            var title = entry.Element(Feed + "title")?.Value ?? tag;
            var updated = entry.Element(Feed + "updated")?.Value;
            var published = DateTimeOffset.TryParse(updated, out var moment)
                ? moment.UtcDateTime.ToString("yyyy-MM-dd")
                : null;
            var baseUrl = $"{DownloadBase}/{Uri.EscapeDataString(tag)}";
            releases.Add(new SunriseRelease(
                tag,
                title,
                IsPrerelease(tag),
                asset,
                $"{baseUrl}/{asset}",
                0,
                $"{baseUrl}/SHA256SUMS",
                published));
        }

        if (releases.Count == 0)
            throw new SunriseGameException(
                "Sunrise's release feed names no game build. Try again later, or pass an "
                + "explicit build: rl sunrise install --build TAG --allow-network --allow-write");
        return releases;
    }

    // The feed mixes game builds with the launcher, SDK and mod-tool releases. A game build is one
    // of the three documented identities: the moving `nightly` tag, `nightly-<date>[-<commit>]`,
    // `dev-<date>-<short sha>`, or a stable `<minecraft>-<semver>` tag such as `26.3-0.1.0`.
    // `launcher@1.4.1`, `launcher-v0.16.0`, `sdk-…`, `mod-tool`, `nightly-source/…` and a bare
    // `v1.4.1` are not game builds.
    private static readonly System.Text.RegularExpressions.Regex NightlyTag = new(
        @"^nightly-\d{4}-\d{2}-\d{2}(?:-[0-9a-f]{7,40})?$",
        System.Text.RegularExpressions.RegexOptions.Compiled
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex DevTag = new(
        @"^dev-\d{4}-\d{2}-\d{2}-[0-9a-f]{7,40}$",
        System.Text.RegularExpressions.RegexOptions.Compiled
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex NightlyDateTag = new(
        @"^nightly-\d{4}-\d{2}-\d{2}$",
        System.Text.RegularExpressions.RegexOptions.Compiled
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex StableTag = new(
        @"^\d+(?:\.\d+)+-\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
        System.Text.RegularExpressions.RegexOptions.Compiled
        | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool IsGameTag(string tag) =>
        string.Equals(tag, "nightly", StringComparison.Ordinal)
        || NightlyTag.IsMatch(tag)
        || DevTag.IsMatch(tag)
        || StableTag.IsMatch(tag);

    /// <summary>A stable tag is a published release; the moving Nightly tag and a dated Nightly or
    /// Dev build are pre-releases. The tag alone carries no channel field, so this is the whole
    /// classification a feed row can honestly make.</summary>
    private static bool IsPrerelease(string tag) => !StableTag.IsMatch(tag);

    /// <summary>A release tag becomes one folder under <c>versions</c>; it may not be a path.</summary>
    private static string ValidateTag(string tag)
    {
        var trimmed = (tag ?? string.Empty).Trim();
        if (!PathSafety.TryRelative(trimmed, out var normalized)
            || normalized.Contains('/')
            || normalized is "." or "..")
        {
            throw new SunriseGameException($"'{tag}' is not a usable Sunrise release tag.");
        }
        return normalized;
    }

    /// <summary>Installs the newest published build (or the requested tag) and returns its local
    /// layout facts. An existing folder is replaced only after the new archive is verified.</summary>
    public async Task<SunriseInstallResult> InstallAsync(
        string? requested,
        IProgress<SunriseInstallProgress>? progress,
        CancellationToken ct)
    {
        SunriseRelease release;
        if (string.IsNullOrWhiteSpace(requested))
        {
            var releases = await ReleasesAsync(ct).ConfigureAwait(false);
            release = releases.FirstOrDefault(item => item.AssetUrl is not null)
                ?? throw new SunriseGameException(
                    "Sunrise has no published game build for this platform right now.");
        }
        else
        {
            // A direct tag is public and avoids trusting the API's ordering. The repository moved
            // from its old project path to sunrise-org/sunrise; the old path is a hard 404.
            var tag = ValidateTag(requested);
            var asset = GameAsset();
            var baseUrl = "https://github.com/sunrise-org/sunrise/releases/download/"
                + Uri.EscapeDataString(tag);
            release = new SunriseRelease(
                tag, tag, true, asset, $"{baseUrl}/{asset}", 0,
                $"{baseUrl}/SHA256SUMS");
        }

        // A feed-supplied tag is remote input too; it names the folder the build lands in.
        release = release with { Tag = ValidateTag(release.Tag) };

        Directory.CreateDirectory(_layout.Root);
        var archive = Path.Combine(_layout.Root, $".download-{Guid.NewGuid():n}");
        var unpacked = Path.Combine(_layout.Root, $".unpack-{Guid.NewGuid():n}");
        try
        {
            progress?.Report(new("Fetching published checksums", 0.01));
            var expected = await ReadVerifiedDigestAsync(release, ct).ConfigureAwait(false);
            progress?.Report(new($"Downloading {release.AssetName}", 0.03));
            await _content.DownloadToAsync(
                new ContentRequest(
                    new Uri(release.AssetUrl!),
                    _layout.Root,
                    expected,
                    "sha256",
                    release.AssetSize > 0 ? release.AssetSize : null),
                archive,
                new InstallProgress(progress, release.AssetName ?? "Sunrise archive"),
                ct).ConfigureAwait(false);

            progress?.Report(new("Unpacking Sunrise", 0.94));
            Directory.CreateDirectory(unpacked);
            Extract(archive, release.AssetName!, unpacked);
            var top = FindTop(unpacked);
            var client = Path.Combine(top, OperatingSystem.IsWindows()
                ? "sunrise-client.exe"
                : "sunrise-client");
            if (!File.Exists(client))
                throw new SunriseGameException("Sunrise's archive has no sunrise-client binary.");
            var prepareName = OperatingSystem.IsWindows()
                ? "sunrise-prepare.exe"
                : "sunrise-prepare";
            if (!File.Exists(Path.Combine(top, prepareName)))
                throw new SunriseGameException("Sunrise's archive has no sunrise-prepare tool.");
            if (!File.Exists(Path.Combine(top, "research-lock.json")))
                throw new SunriseGameException("Sunrise's archive has no research-lock.json.");

            var target = Path.Combine(_layout.Versions, release.Tag);
            Directory.CreateDirectory(_layout.Versions);
            var previous = target + $".old-{Guid.NewGuid():n}";
            if (Directory.Exists(target))
                Directory.Move(target, previous);
            try
            {
                Directory.Move(top, target);
                File.WriteAllText(Path.Combine(target, ".installed"), string.Empty);
                if (!OperatingSystem.IsWindows())
                {
                    foreach (var name in new[]
                    {
                        "sunrise-client", "sunrise-prepare", "sunrise-ctl", "sunrise-server",
                        "sunrise-perf", "sunrise-port-pack",
                    })
                    {
                        var path = Path.Combine(target, name);
                        if (File.Exists(path))
                        {
                            File.SetUnixFileMode(
                                path,
                                UnixFileMode.UserRead | UnixFileMode.UserWrite
                                | UnixFileMode.UserExecute | UnixFileMode.GroupRead
                                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead
                                | UnixFileMode.OtherExecute);
                        }
                    }
                }
            }
            catch
            {
                if (Directory.Exists(target))
                    Directory.Delete(target, recursive: true);
                if (Directory.Exists(previous))
                    Directory.Move(previous, target);
                throw;
            }
            if (Directory.Exists(previous))
                Directory.Delete(previous, recursive: true);

            var lockFile = ReadLock(target);
            await AtomicFile.WriteAsync(
                Path.Combine(_layout.Versions, "selected"),
                Encoding.UTF8.GetBytes(release.Tag),
                ct: ct).ConfigureAwait(false);
            progress?.Report(new($"Installed Sunrise {release.Tag}", 1.0));
            return new SunriseInstallResult(
                release.Tag, target, lockFile.Minecraft, lockFile.JavaMajor);
        }
        finally
        {
            File.Delete(archive);
            if (Directory.Exists(unpacked))
                Directory.Delete(unpacked, recursive: true);
        }
    }

    /// <summary>The game asset this platform's Sunrise builds are published as.</summary>
    public static string GameAsset()
    {
        if (OperatingSystem.IsWindows())
            return "sunrise-windows-x64.zip";
        if (OperatingSystem.IsMacOS())
        {
            return System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
                == System.Runtime.InteropServices.Architecture.Arm64
                ? "sunrise-macos-arm64.zip"
                : throw new SunriseGameException(
                    "Sunrise publishes no macOS x64 game build. Use an Apple-silicon Mac.");
        }
        return System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture
            == System.Runtime.InteropServices.Architecture.X64
            ? "sunrise-linux-x86_64.tar.gz"
            : throw new SunriseGameException(
                "Sunrise publishes no Linux build for this CPU architecture.");
    }

    internal static (string Minecraft, int JavaMajor) ReadLock(string versionDir)
    {
        var path = Path.Combine(versionDir, "research-lock.json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var minecraft = document.RootElement.GetProperty("minecraft");
        return (
            minecraft.GetProperty("version").GetString()
                ?? throw new SunriseGameException("Sunrise's research-lock has no Minecraft version."),
            minecraft.TryGetProperty("java_major", out var java) ? java.GetInt32() : 0);
    }

    private async Task<string> ReadVerifiedDigestAsync(
        SunriseRelease release,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(release.SumsUrl))
            throw new SunriseGameException(
                $"Sunrise {release.Tag} publishes no SHA256SUMS, so its archive cannot be verified.");
        var target = await ResolveSignatureAsync(release, ct).ConfigureAwait(false);
        using var sumsResponse = await _http.GetAsync(release.SumsUrl, ct).ConfigureAwait(false);
        if (!sumsResponse.IsSuccessStatusCode)
        {
            throw new SunriseGameException(
                $"Sunrise {release.Tag} has no published SHA256SUMS (HTTP "
                + $"{(int)sumsResponse.StatusCode}). Check the tag with: "
                + "rl sunrise versions --available --allow-network");
        }
        var sums = await sumsResponse.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var signatureUrl = BesideSums(release.SumsUrl, target.FileName);
        using var signatureResponse = await _http.GetAsync(signatureUrl, ct).ConfigureAwait(false);
        if (!signatureResponse.IsSuccessStatusCode)
        {
            throw new SunriseGameException(
                $"Sunrise {release.Tag} has no published {target.FileName} (HTTP "
                + $"{(int)signatureResponse.StatusCode}); refusing to install a checksum list "
                + "that is not signed by Sunrise's release key.");
        }
        var signature = await signatureResponse.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!_signatures.Verify(sums, SignatureDomain, target.Identity, signature))
        {
            throw new SunriseGameException(
                $"Sunrise {release.Tag}'s {target.FileName} is malformed or does not match "
                + $"Sunrise's pinned release key for '{target.Identity}'; refusing to install.");
        }
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(sums);
        }
        catch (DecoderFallbackException exception)
        {
            throw new SunriseGameException(
                "Sunrise's signed SHA256SUMS is not valid UTF-8: " + exception.Message);
        }
        return ParseSums(text, release.AssetName!);
    }

    /// <summary>Picks the signature file and the identity its message names. Stable releases sign
    /// <c>SHA256SUMS.sig</c> for their tag; Dev builds and full Nightly tags sign
    /// <c>SHA256SUMS.v2.sig</c> for their exact build version; the moving <c>nightly</c> tag and a
    /// dated Nightly resolve their exact version from the release title. No key comes from the feed.</summary>
    private async Task<SignatureTarget> ResolveSignatureAsync(
        SunriseRelease release,
        CancellationToken ct)
    {
        var tag = release.Tag;
        if (DevTag.IsMatch(tag) || IsFullNightlyTag(tag))
            return new(BuildSignature, tag);
        if (!string.Equals(tag, "nightly", StringComparison.Ordinal) && !NightlyDateTag.IsMatch(tag))
            return new(ChannelSignature, tag);
        var title = release.Name;
        if (string.Equals(title, tag, StringComparison.Ordinal))
        {
            var releases = await ReleasesAsync(ct).ConfigureAwait(false);
            title = releases.FirstOrDefault(item =>
                string.Equals(item.Tag, tag, StringComparison.Ordinal))?.Name ?? tag;
        }
        var version = NightlyBuildVersion(title);
        if (version is null
            || (!string.Equals(tag, "nightly", StringComparison.Ordinal)
                && !version.StartsWith(tag + "-", StringComparison.Ordinal)))
        {
            throw new SunriseGameException(
                $"Sunrise {tag}'s release title does not name its exact Nightly build, so its "
                + "signed checksums cannot be verified; refusing to install.");
        }
        return new(BuildSignature, version);
    }

    private static bool IsFullNightlyTag(string tag) =>
        NightlyTag.IsMatch(tag) && tag.Length > "nightly-0000-00-00".Length;

    private static string? NightlyBuildVersion(string? title)
    {
        const string prefix = "Nightly ";
        if (title is null || !title.StartsWith(prefix, StringComparison.Ordinal))
            return null;
        var rest = title[prefix.Length..];
        var separator = rest.IndexOf(" · ", StringComparison.Ordinal);
        if (separator < 0)
            return null;
        var date = rest[..separator];
        var commit = rest[(separator + 3)..];
        if (!DateOnly.TryParseExact(
                date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return null;
        if (commit.Length is < 7 or > 40
            || !commit.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            return null;
        return $"nightly-{date}-{commit}";
    }

    private static string BesideSums(string sumsUrl, string fileName)
    {
        var slash = sumsUrl.LastIndexOf('/');
        return slash < 0 ? fileName : sumsUrl[..(slash + 1)] + fileName;
    }

    private static void Extract(string archive, string name, string directory)
    {
        if (!name.EndsWith(".tar.gz", StringComparison.Ordinal)
            && !name.EndsWith(".zip", StringComparison.Ordinal))
        {
            throw new SunriseGameException($"Unsupported Sunrise archive '{name}'.");
        }
        try
        {
            Archives.Extract(archive, directory);
        }
        catch (Exception exception) when (exception is PathSafetyException
            or ArchiveLimitException)
        {
            throw new SunriseGameException(
                $"Sunrise's archive contains an unsafe path or invalid entry: {exception.Message}");
        }
    }

    private static string FindTop(string directory)
    {
        var entries = Directory.EnumerateFileSystemEntries(directory).ToArray();
        return entries.Length == 1 && Directory.Exists(entries[0]) ? entries[0] : directory;
    }

    private static string ParseSums(string sums, string asset)
    {
        foreach (var line in sums.Split('\n'))
        {
            var trimmed = line.Trim();
            var split = trimmed.IndexOfAny([' ', '\t']);
            if (split <= 0)
                continue;
            var hash = trimmed[..split];
            var name = trimmed[(split + 1)..].TrimStart('*', ' ');
            if (string.Equals(name, asset, StringComparison.Ordinal))
            {
                if (hash.Length != 64 || !hash.All(Uri.IsHexDigit))
                    throw new SunriseGameException("Sunrise published a malformed SHA-256 sum.");
                return hash;
            }
        }
        throw new SunriseGameException(
            $"Sunrise's SHA256SUMS does not name {asset}; refusing to install an unverified archive.");
    }


    private readonly record struct SignatureTarget(string FileName, string Identity);

    private sealed class InstallProgress(
        IProgress<SunriseInstallProgress>? progress,
        string label) : IProgress<ContentProgress>
    {
        public void Report(ContentProgress value)
        {
            if (value.Total is not > 0)
                return;
            progress?.Report(new(
                $"Downloading {label}",
                0.03 + (0.9 * value.Bytes / value.Total.Value)));
        }
    }
}

/// <summary>What one installed Sunrise build produced.</summary>
public sealed record SunriseInstallResult(
    string Tag,
    string Directory,
    string Minecraft,
    int JavaMajor);
