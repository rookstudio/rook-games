using System.IO.Compression;
using System.Net;
using System.Text;

namespace Re.Eco.Hytale.Tests.Catalog;

/// <summary>One in-memory HTTP response plan for the catalog tests. Every request is recorded so
/// a test can assert that consent stopped the client before any network call.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
    : HttpMessageHandler
{
    public List<string> Urls { get; } = [];

    public List<string?> Keys { get; } = [];

    public int Calls => Urls.Count;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Urls.Add(request.RequestUri!.ToString());
        Keys.Add(request.Headers.TryGetValues("x-api-key", out var values)
            ? values.FirstOrDefault()
            : null);
        return Task.FromResult(respond(request));
    }
}

/// <summary>Small JSON and archive builders shared by the catalog tests.</summary>
internal static class CatalogFixtures
{
    public const string Modifold = "https://api.modifold.com";
    public const string CurseForge = "https://api.curseforge.com";

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    public static HttpResponseMessage File(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    public static HttpResponseMessage Missing() =>
        new(HttpStatusCode.NotFound) { Content = new StringContent("{}") };

    public static string Project(
        string id,
        string title,
        string files,
        string summary = "summary",
        string gameVersions = "[\"0.7.3\"]")
    {
        return $$"""
        {
          "id": "{{id}}",
          "slug": "{{id}}",
          "title": "{{title}}",
          "summary": "{{summary}}",
          "icon_url": "https://cdn.modifold.com/{{id}}.png",
          "downloads": 12,
          "updated_at": "2026-02-01T10:00:00Z",
          "tags": ["utility"],
          "game_versions": {{gameVersions}},
          "owner": {"username": "maker", "avatar": "https://cdn.modifold.com/owner.png"},
          "gallery": [{"url": "https://cdn.modifold.com/{{id}}-1.png"}],
          "versions": [{{files}}]
        }
        """;
    }

    public static string File(
        string id,
        string version,
        string fileName,
        long size,
        string? createdAt = "2026-02-01T00:00:00Z",
        string gameVersions = "[\"0.7.3\"]",
        string dependencies = "[]",
        string? sha256 = null,
        string? downloadUrl = null)
    {
        var url = downloadUrl ?? $"https://cdn.modifold.com/{fileName}";
        var hash = sha256 is null ? "[]" : $"[{{\"algo\":\"sha256\",\"value\":\"{sha256}\"}}]";
        return $$"""
        {
          "id": "{{id}}",
          "version_number": "{{version}}",
          "download_url": "{{url}}",
          "file_name": "{{fileName}}",
          "file_size": {{size}},
          "created_at": {{(createdAt is null ? "null" : $"\"{createdAt}\"")}},
          "release_channel": "release",
          "game_versions": {{gameVersions}},
          "downloads": 4,
          "hashes": {{hash}},
          "dependencies": {{dependencies}}
        }
        """;
    }

    public static string Dependency(string projectId, string kind = "required", string? versionId = null)
    {
        var version = versionId is null ? "null" : $"\"{versionId}\"";
        return $$"""
        {
          "project_id": "{{projectId}}",
          "version_id": {{version}},
          "dependency_type": "{{kind}}",
          "project_slug": "{{projectId}}",
          "project_title": "{{projectId}}",
          "project_icon_url": null,
          "version_number": null
        }
        """;
    }

    public static byte[] Archive(
        string group,
        string name,
        string version,
        params (string Id, string Range)[] dependencies)
    {
        var map = string.Join(
            ", ",
            dependencies.Select(item => $"\"{item.Id}\": \"{item.Range}\""));
        var manifest = $$"""
        {
          "Group": "{{group}}",
          "Name": "{{name}}",
          "Version": "{{version}}",
          "Dependencies": { {{map}} },
          "OptionalDependencies": {}
        }
        """;
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(archive.CreateEntry("manifest.json").Open());
            writer.Write(manifest);
        }

        return stream.ToArray();
    }


    public static FakeHandler HandlerWithProject(
        string id,
        string title,
        (string Id, string Version, string FileName, byte[] Bytes, string Sha256) file,
        string dependencies = "[]")
    {
        var project = Project(
            id,
            title,
            File(
                file.Id,
                file.Version,
                file.FileName,
                file.Bytes.Length,
                dependencies: dependencies,
                sha256: file.Sha256,
                downloadUrl: $"https://cdn.modifold.com/{file.FileName}"));
        return new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == $"/projects/{id}")
                return Json(project);
            if (request.RequestUri.Host == "cdn.modifold.com"
                && path == "/" + file.FileName)
            {
                return File(file.Bytes);
            }

            return Missing();
        });
    }

    public static string Sha256(byte[] bytes) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
}
