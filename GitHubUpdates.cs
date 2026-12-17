using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WalkingPad;

internal sealed record WalkingPadRelease(string Repository, Version Version, long AssetId, long Size, string Digest);

internal static class GitHubUpdates
{
    internal const string AssetName = "WalkingPad-win-x64.msi";
    private const long MaximumBytes = 256 * 1024 * 1024;
    private static readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(25) };

    internal static string? NormalizeRepository(string? input)
    {
        string candidate = input?.Trim() ?? "";
        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme != "https" || uri.Host != "github.com" || !uri.IsDefaultPort ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
            candidate = uri.AbsolutePath.Trim('/');
        }
        return Regex.IsMatch(candidate, @"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}\z")
            ? candidate : null;
    }

    internal static async Task<WalkingPadRelease?> CheckAsync(string repository, Version current, string? token, CancellationToken ct)
    {
        using var request = Request(repository, "latest", token, "application/vnd.github+json");
        using var response = await http.SendAsync(request, ct);
        EnsureSuccess(response);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        return ReadRelease(json.RootElement, repository, current);
    }

    internal static WalkingPadRelease? ReadRelease(JsonElement release, string repository, Version current)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        string? tag = release.GetProperty("tag_name").GetString();
        if (tag is null || !Regex.IsMatch(tag, @"\Av?[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}\z") ||
            !Version.TryParse(tag.TrimStart('v'), out var version) ||
            version.Major > 255 || version.Minor > 255 || version.Build > 65535 ||
            version <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;

        var assets = release.GetProperty("assets").EnumerateArray()
            .Where(a => a.GetProperty("name").GetString() == AssetName).ToArray();
        if (assets.Length != 1 || assets[0].GetProperty("state").GetString() != "uploaded")
            throw new InvalidDataException($"La release {tag} doit inclure un seul {AssetName}.");

        var asset = assets[0];
        long id = asset.GetProperty("id").GetInt64(), size = asset.GetProperty("size").GetInt64();
        string? digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
        if (id <= 0 || size is <= 0 or > MaximumBytes || digest is null ||
            !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("La release ne fournit pas une empreinte et une taille d’installateur valides.");
        return new(repository, version, id, size, digest[7..]);
    }

    internal static async Task<string> DownloadAsync(WalkingPadRelease release, string? token, string root, CancellationToken ct)
    {
        Directory.CreateDirectory(root);
        string path = Path.Combine(root, $"{Guid.NewGuid():N}.msi");
        string temporary = path + ".tmp";
        try
        {
            using var request = Request(release.Repository, $"assets/{release.AssetId}", token, "application/octet-stream");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect)
            {
                var location = response.Headers.Location;
                if (!IsAssetRedirect(location))
                    throw new InvalidDataException("GitHub a renvoyé une destination de téléchargement inattendue.");
                // Release CDN links are pre-authorized; never send the repository token to them.
                using var redirected = await http.GetAsync(location!, HttpCompletionOption.ResponseHeadersRead, ct);
                await WriteVerifiedAsync(redirected, release, temporary, ct);
            }
            else
                await WriteVerifiedAsync(response, release, temporary, ct);
            MsiPackage.Validate(temporary, release.Version);
            File.Move(temporary, path);
            return path;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static bool IsAssetRedirect(Uri? uri) => uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } &&
        uri.UserInfo.Length == 0 && uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    internal static async Task CopyVerifiedAsync(Stream source, Stream destination, long length, string digest, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        long readTotal = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, token)) > 0)
        {
            readTotal += read;
            if (readTotal > length) throw new InvalidDataException("L’installateur dépasse la taille annoncée par GitHub.");
            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read), token);
        }
        if (readTotal != length || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), Convert.FromHexString(digest)))
            throw new InvalidDataException("L’empreinte ou la taille de l’installateur ne correspond pas à la release.");
    }

    private static async Task WriteVerifiedAsync(HttpResponseMessage response, WalkingPadRelease release, string path, CancellationToken token)
    {
        EnsureSuccess(response);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("La taille reçue diffère de celle publiée sur GitHub.");
        await using var source = await response.Content.ReadAsStreamAsync(token);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await CopyVerifiedAsync(source, target, release.Size, release.Digest, token);
    }

    private static HttpRequestMessage Request(string repository, string releasePath, string? token, string accept)
    {
        if (NormalizeRepository(repository) != repository)
            throw new ArgumentException("Indique un dépôt GitHub au format propriétaire/dépôt.", nameof(repository));
        var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/{releasePath}");
        request.Headers.UserAgent.ParseAdd("WalkingPad-Windows");
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
        if (!string.IsNullOrEmpty(token)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        throw new HttpRequestException(response.StatusCode switch
        {
            HttpStatusCode.NotFound => "Dépôt privé inaccessible ou aucune release publiée. Vérifie le dépôt et le jeton.",
            HttpStatusCode.Unauthorized => "GitHub a refusé le jeton. Vérifie son accès au dépôt.",
            HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests => "GitHub a refusé la requête. Vérifie les accès ou réessaie plus tard.",
            _ => $"GitHub a renvoyé une erreur ({(int)response.StatusCode})."
        });
    }
}
