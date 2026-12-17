using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace WashGo.Application.Features.FileApplication.Services;

/// <summary>
/// Cloudinary adapter behind <see cref="ObjectStorage"/> (Storage:Provider = Cloudinary). Every asset is uploaded with
/// delivery type "private": nothing is reachable through a public Cloudinary URL and the API secret never leaves the backend.
/// The /uploads route redirects browsers to a short-lived signed download link (<see cref="MediaLink"/>), so media bytes
/// do not pass through the API host; document routes still proxy signed API reads. Images and videos keep
/// their Cloudinary resource type (size limits of the plan apply per type); private documents are raw assets in a
/// separate folder. Object keys stay the same as for Local/Supabase, so stored URLs do not change.
/// </summary>
internal sealed class CloudinaryStorage(IConfiguration configuration, IHttpClientFactory clients)
{
    public const string DeliveryType = "private";
    private const string ApiBase = "https://api.cloudinary.com/v1_1/";
    private static readonly Regex Name = new(@"^[a-z0-9][a-z0-9_-]{0,62}$");

    private (string Cloud, string Key, string Secret, string Folder, bool Sha256) Settings()
    {
        var cloud = configuration["Storage:Cloudinary:CloudName"]?.Trim().ToLowerInvariant() ?? string.Empty;
        var key = configuration["Storage:Cloudinary:ApiKey"]?.Trim() ?? string.Empty;
        var secret = configuration["Storage:Cloudinary:ApiSecret"]?.Trim() ?? string.Empty;
        var folder = (configuration["Storage:Cloudinary:Folder"] ?? "washgo").Trim().ToLowerInvariant();
        var algorithm = (configuration["Storage:Cloudinary:SignatureAlgorithm"] ?? "sha1").Trim().ToLowerInvariant();
        if (!Name.IsMatch(cloud) || key.Length == 0 || secret.Length == 0 || !Name.IsMatch(folder) || algorithm is not ("sha1" or "sha256"))
            throw new StorageUnavailableException("Configure Storage:Cloudinary:CloudName, ApiKey, ApiSecret (and optional Folder, SignatureAlgorithm sha1|sha256).");
        return (cloud, key, secret, folder, algorithm == "sha256");
    }

    /// <summary>Resource type, public id and format of a validated object key.</summary>
    public static (string ResourceType, string PublicId, string? Format) Asset(string folder, string key, bool documents)
    {
        if (documents)
            return ("raw", $"{folder}/documents/{key}", null);
        var extension = Path.GetExtension(key).TrimStart('.');
        var resourceType = extension is "mp4" or "webm" or "mov" ? "video" : "image";
        return (resourceType, $"{folder}/uploads/{key[..^(extension.Length + 1)]}", extension);
    }

    /// <summary>Cloudinary request signature: sorted non-empty "key=value" pairs joined by '&amp;', then the API secret, hashed.</summary>
    public static string Sign(IEnumerable<KeyValuePair<string, string>> parameters, string secret, bool sha256 = false)
    {
        var payload = string.Join("&", parameters.Where(p => !string.IsNullOrEmpty(p.Value))
            .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")) + secret;
        var bytes = Encoding.UTF8.GetBytes(payload);
        return Convert.ToHexString(sha256 ? SHA256.HashData(bytes) : SHA1.HashData(bytes)).ToLowerInvariant();
    }

    private static string Timestamp() => DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

    private Dictionary<string, string> Signed(Dictionary<string, string> parameters)
    {
        var s = Settings();
        parameters["timestamp"] = Timestamp();
        parameters["signature"] = Sign(parameters, s.Secret, s.Sha256);
        parameters["api_key"] = s.Key;
        if (s.Sha256) parameters["signature_algorithm"] = "sha256";
        return parameters;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        try { return await clients.CreateClient(ObjectStorage.HttpClientName).SendAsync(request, completion, cancellationToken); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { throw new StorageUnavailableException("Storage provider is unavailable."); }
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new StorageUnavailableException($"Storage request failed (HTTP {(int)response.StatusCode}).");
    }

    private static string EscapePath(string publicId) => string.Join('/', publicId.Split('/').Select(Uri.EscapeDataString));

    // Admin API: metadata of one private asset (404 when it does not exist).
    private async Task<HttpResponseMessage> InfoAsync(string key, bool documents, CancellationToken cancellationToken)
    {
        var s = Settings();
        var (resourceType, publicId, _) = Asset(s.Folder, key, documents);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{ApiBase}{s.Cloud}/resources/{resourceType}/{DeliveryType}/{EscapePath(publicId)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Key}:{s.Secret}")));
        return await SendAsync(request, cancellationToken);
    }

    public async Task<bool> ExistsAsync(string key, bool documents, CancellationToken cancellationToken)
    {
        using var response = await InfoAsync(key, documents, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        EnsureSuccess(response);
        return true;
    }

    public async Task<bool> IsVideoAvailableAsync(string key, CancellationToken cancellationToken)
    {
        using var response = await InfoAsync(key, documents: false, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        EnsureSuccess(response);
        var info = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        var extension = Path.GetExtension(key).TrimStart('.');
        return info.ValueKind == JsonValueKind.Object &&
            info.TryGetProperty("resource_type", out var type) && type.GetString() == "video" &&
            info.TryGetProperty("format", out var format) && string.Equals(format.GetString(), extension, StringComparison.OrdinalIgnoreCase) &&
            info.TryGetProperty("bytes", out var bytes) && bytes.ValueKind == JsonValueKind.Number && bytes.TryGetInt64(out var length) &&
            length > 0 && length <= UploadStorage.MaxVideoBytes;
    }

    public async Task PutAsync(string key, Stream content, string contentType, bool documents, CancellationToken cancellationToken)
    {
        var s = Settings();
        var (resourceType, publicId, _) = Asset(s.Folder, key, documents);
        var fields = Signed(new Dictionary<string, string> { ["public_id"] = publicId, ["type"] = DeliveryType, ["overwrite"] = "false" });
        using var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
            form.Add(new StringContent(value), name);
        // The caller owns the stream; this content does not dispose it.
        var file = new BorrowedStreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", Path.GetFileName(key));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}{s.Cloud}/{resourceType}/upload") { Content = form };
        using var response = await SendAsync(request, cancellationToken);
        EnsureSuccess(response);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        // overwrite=false answers an existing asset instead of failing: keys are new GUIDs, so that means a collision.
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("existing", out var existing) && existing.ValueKind == JsonValueKind.True)
            throw new IOException("Storage object already exists.");
    }

    // Signed "private download" API: returns the original bytes of a private asset (404 when missing).
    private string DownloadUrl(string key, bool documents, DateTimeOffset? expiresAt)
    {
        var s = Settings();
        var (resourceType, publicId, format) = Asset(s.Folder, key, documents);
        var parameters = new Dictionary<string, string> { ["public_id"] = publicId, ["type"] = DeliveryType };
        if (format != null) parameters["format"] = format;
        if (expiresAt != null) parameters["expires_at"] = expiresAt.Value.ToUnixTimeSeconds().ToString();
        var query = string.Join("&", Signed(parameters).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        return $"{ApiBase}{s.Cloud}/{resourceType}/download?{query}";
    }

    private async Task<HttpResponseMessage> DownloadAsync(string key, bool documents, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl(key, documents, null));
        return await SendAsync(request, cancellationToken, HttpCompletionOption.ResponseHeadersRead);
    }

    /// <summary>
    /// Time-limited signed link to an uploaded image or video that the browser opens itself, so the media bytes go from
    /// Cloudinary to the viewer instead of through the API host. It carries the API key and a signature, never the secret,
    /// and stops working at <paramref name="expiresAt"/>. Private documents never get such a link.
    /// </summary>
    public string MediaLink(string key, DateTimeOffset expiresAt) => DownloadUrl(key, documents: false, expiresAt);

    public async Task<byte[]?> ReadAsync(string key, long maxBytes, bool documents, CancellationToken cancellationToken)
    {
        using var response = await DownloadAsync(key, documents, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(response);
        if (response.Content.Headers.ContentLength > maxBytes) throw new IOException("Stored object exceeds the size limit.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await ObjectStorage.ReadLimitedAsync(stream, maxBytes, cancellationToken);
    }

    public async Task<bool> CopyUploadToAsync(string key, Stream destination, long maxBytes, CancellationToken cancellationToken)
    {
        using var response = await DownloadAsync(key, documents: false, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        EnsureSuccess(response);
        if (response.Content.Headers.ContentLength > maxBytes) throw new IOException("Stored object exceeds the size limit.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await ObjectStorage.CopyLimitedAsync(source, destination, maxBytes, cancellationToken);
        return true;
    }

    public async Task DeleteAsync(string key, bool documents, CancellationToken cancellationToken)
    {
        var s = Settings();
        var (resourceType, publicId, _) = Asset(s.Folder, key, documents);
        var fields = Signed(new Dictionary<string, string> { ["public_id"] = publicId, ["type"] = DeliveryType, ["invalidate"] = "true" });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ApiBase}{s.Cloud}/{resourceType}/destroy")
        {
            Content = new FormUrlEncodedContent(fields)
        };
        using var response = await SendAsync(request, cancellationToken);
        EnsureSuccess(response);
        // "not found" is fine: the object is absent either way.
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
        var outcome = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("result", out var value) ? value.GetString() : null;
        if (outcome is not ("ok" or "not found"))
            throw new StorageUnavailableException("Storage provider did not confirm the deletion.");
    }

    private sealed class BorrowedStreamContent(Stream source) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => source.CopyToAsync(stream);
        protected override bool TryComputeLength(out long length)
        { length = source.CanSeek ? source.Length - source.Position : 0; return source.CanSeek; }
    }
}
