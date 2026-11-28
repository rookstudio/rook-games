namespace Re.Eco.Minecraft.Packs.CurseForge;

/// <summary>Resolves one CurseForge pack file — a <c>projectID</c>/<c>fileID</c> pair the manifest
/// names but does not describe — into the governed download the planner needs: its address, its
/// published digests, its exact size and the file name that decides where it lands. This is the one
/// point a CurseForge pack import reaches the network, so it is behind an interface a test substitutes
/// with a canned answer and a deployment backs with the keyed CurseForge API.</summary>
internal interface ICurseForgePackResolver
{
    /// <summary>Resolves one file. Returns null when the file's author opted out of third-party
    /// distribution (the API withholds its download URL), so the caller records a conflict rather than
    /// installing it on trust. Throws <see cref="PackResolutionException"/> when the API cannot be
    /// reached or answers something unusable.</summary>
    Task<CurseForgePackFile?> ResolveAsync(int projectId, int fileId, CancellationToken ct);
}

/// <summary>A CurseForge pack file resolved to everything the planner needs to fetch it under a
/// promise. The class id says what kind of content it is, which is how a mod, a resource pack and a
/// shader pack each land in the directory the loader reads them from.</summary>
/// <param name="FileName">The published file name, used both as the download's leaf and to decide the
/// target directory.</param>
/// <param name="DownloadUrl">The credential-free HTTPS address the file is fetched from.</param>
/// <param name="Hashes">Published digests keyed by algorithm (<c>sha1</c>/<c>sha256</c>).</param>
/// <param name="ExactSize">The exact byte length the download is bounded to.</param>
/// <param name="ClassId">The CurseForge class id of the owning project, or null when unknown; it
/// decides the install directory (mods, resourcepacks, shaderpacks).</param>
internal sealed record CurseForgePackFile(
    string FileName,
    Uri DownloadUrl,
    IReadOnlyDictionary<string, string> Hashes,
    long ExactSize,
    int? ClassId);
