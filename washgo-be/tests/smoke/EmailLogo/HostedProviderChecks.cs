using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WashGo.Application.Features.AuthApplication.Services;
using WashGo.Application.Features.AuthApplication.Templates;
using WashGo.Application.Features.CustomerApplication.Services;
using WashGo.Application.Features.FileApplication.Services;
using WashGo.Domain.Shared.Enums;

internal static class HostedProviderChecks
{
    public static async Task RunAsync()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Email:Brevo:ApiKey"] = "fake-test-key", ["Email:SenderAddress"] = "sender@example.test",
            ["App:PublicBaseUrl"] = "https://washgo.example.test", ["Storage:Provider"] = "Supabase",
            ["Storage:Supabase:Url"] = "https://fixture.supabase.co",
            ["Storage:Supabase:ServiceRoleKey"] = "fake-storage-key"
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var handler = new StubHandler();
        var factory = new StubFactory(handler);
        var mail = new BrevoEmailClient(factory, config, NullLogger<BrevoEmailClient>.Instance);
        var html = AuthEmailTemplates.RenderOtpEmail("OTP", "Fixture", "654321");
        var requests = 0;
        handler.Handle = async request =>
        {
            requests++;
            Check(request.Method == HttpMethod.Post && request.RequestUri!.AbsoluteUri == "https://api.brevo.com/v3/smtp/email", "Brevo API route");
            Check(request.Headers.GetValues("api-key").Single() == "fake-test-key", "Brevo auth header");
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()).RootElement;
            var content = body.GetProperty("htmlContent").GetString()!;
            Check(content.Contains("654321") && content.Contains("https://washgo.example.test/branding/email-logo.png") && !content.Contains("cid:"), "Template and HTTPS PNG preserved");
            Check(body.GetProperty("to")[0].GetProperty("email").GetString() == "recipient@example.test", "Email recipient");
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(new { messageId = "fixture-id" }) };
        };
        Check(await mail.SendAsync("recipient@example.test", "Fixture", html, true) == CredentialDeliveryStatus.Sent, "Provider acceptance");
        handler.Handle = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        Check(await mail.SendAsync("recipient@example.test", "Fixture", html, true) == CredentialDeliveryStatus.Failed, "Rejected key");
        handler.Handle = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        Check(await mail.SendAsync("recipient@example.test", "Fixture", html, true) == CredentialDeliveryStatus.Unknown, "Provider 5xx is ambiguous");
        handler.Handle = _ => throw new HttpRequestException("Fixture network error");
        Check(await mail.SendAsync("recipient@example.test", "Fixture", html, true) == CredentialDeliveryStatus.Unknown, "Ambiguous delivery must not retry");
        var before = requests;
        config["Email:Brevo:ApiKey"] = "";
        Check(await mail.SendAsync("recipient@example.test", "Fixture", html, true) == CredentialDeliveryStatus.Failed && requests == before, "Missing key fails without SMTP fallback");
        config["Email:Provider"] = "Brevo";
        var sender = new AuthEmailSender(config, NullLogger<AuthEmailSender>.Instance, mail);
        Check(await sender.SendMerchantCredentialsAsync("recipient@example.test", "Fixture", "fixture-password") == CredentialDeliveryStatus.Failed,
            "Selected Brevo must not fall back to SMTP");

        var storage = new ObjectStorage(config, factory);
        var owner = Guid.NewGuid();
        var uploadKey = $"{owner:N}/{Guid.NewGuid():N}.png";
        var documentKey = $"{Guid.NewGuid():N}.pdf";
        var payload = Encoding.UTF8.GetBytes("bounded fixture bytes");
        var objects = new Dictionary<string, byte[]>();
        var publicBucket = false;
        handler.Handle = async request =>
        {
            requests++;
            Check(request.Headers.Authorization?.Parameter == "fake-storage-key" && request.Headers.GetValues("apikey").Single() == "fake-storage-key", "Storage server auth");
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/storage/v1/bucket/"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { @public = publicBucket }) };
            if (request.Method == HttpMethod.Delete)
            {
                var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync()).RootElement;
                Check(body.GetProperty("prefixes")[0].GetString() == uploadKey, "Exact object deletion");
                objects.Remove("washgo-uploads/" + uploadKey);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { }) };
            }
            var key = path.Replace("/storage/v1/object/info/authenticated/", "").Replace("/storage/v1/object/authenticated/", "").Replace("/storage/v1/object/", "");
            if (request.Method == HttpMethod.Post)
            {
                Check(request.Headers.GetValues("x-upsert").Single() == "false", "Never overwrite an existing object");
                Check(request.Content!.Headers.ContentType?.MediaType == (key.EndsWith(".pdf") ? "application/pdf" : "image/png"), "Stored MIME type");
                objects.Add(key, await request.Content.ReadAsByteArrayAsync());
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { Key = key }) };
            }
            Check(path.Contains("/authenticated/"), "Downloads must not use the public object route");
            return objects.TryGetValue(key, out var value)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(value) }
                : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { statusCode = "404", code = "NoSuchKey", error = "not_found" }) };
        };
        using var upload = new MemoryStream(payload);
        await storage.PutAsync(uploadKey, upload, "image/png");
        Check(upload.CanRead && await storage.ExistsAsync(uploadKey), "Upload stream ownership and existence");
        using var mediaCache = new ReviewMediaAvailabilityCache();
        var releaseCheck = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        before = requests;
        var concurrentChecks = Enumerable.Range(0, 5).Select(_ => mediaCache.GetAsync(uploadKey, async () =>
        {
            await releaseCheck.Task;
            return await storage.ExistsAsync(uploadKey);
        })).ToArray();
        releaseCheck.SetResult();
        Check((await Task.WhenAll(concurrentChecks)).All(available => available) && requests == before + 2,
            "Concurrent review lists share one bucket check and one object metadata request");
        Check(await mediaCache.GetAsync(uploadKey, () => storage.ExistsAsync(uploadKey)) && requests == before + 2,
            "A warm review list reads availability without calling Storage");
        Check((await storage.ReadAsync(uploadKey, 1024))!.SequenceEqual(payload), "Authenticated media download");
        using var document = new MemoryStream(payload);
        await storage.PutAsync(documentKey, document, "application/pdf", documents: true);
        Check(objects.ContainsKey("washgo-documents/" + documentKey), "Private documents use their own bucket");
        Check((await storage.ReadAsync(documentKey, 1024, documents: true))!.SequenceEqual(payload), "Private document download");
        await ExpectAsync<IOException>(async () => { await storage.ReadAsync(documentKey, 1, documents: true); });
        publicBucket = true;
        await ExpectAsync<IOException>(async () => { await storage.ReadAsync(documentKey, 1024, documents: true); });
        publicBucket = false;
        before = requests;
        await ExpectAsync<ArgumentException>(() => storage.DeleteAsync("../" + documentKey, documents: true));
        Check(requests == before, "Traversal rejected before network access");
        var (error, _) = await UploadStorage.ValidateOwnedImagesAsync(storage, ["/uploads/" + uploadKey], Guid.NewGuid(), 1);
        Check(error != null && requests == before, "Cross-owner evidence rejected before storage access");
        await storage.DeleteAsync(uploadKey);
        Check(!await storage.ExistsAsync(uploadKey), "Deleted media is absent");
        Check(await storage.ReadAsync(uploadKey, 1024) == null, "Cached review availability cannot serve a deleted file");
        var videoKey = $"{owner:N}/{Guid.NewGuid():N}.mp4";
        var videoMime = "video/mp4";
        var videoSize = UploadStorage.MaxVideoBytes;
        var videoMissing = false;
        var legacyInfo = false;
        handler.Handle = request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/storage/v1/bucket/"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { @public = false }) });
            Check(path.EndsWith("/object/info/authenticated/washgo-uploads/" + videoKey), "Video list uses metadata, not a media download");
            return Task.FromResult(videoMissing
                ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { statusCode = "404", code = "NoSuchKey" }) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = legacyInfo
                    ? JsonContent.Create(new { metadata = new { size = videoSize, mimetype = videoMime } })
                    : JsonContent.Create(new { size = videoSize, content_type = videoMime }) });
        };
        Check(await storage.IsVideoAvailableAsync(videoKey), "Supabase video at upload limit");
        legacyInfo = true;
        Check(await storage.IsVideoAvailableAsync(videoKey), "Supabase legacy video metadata");
        videoSize++;
        Check(!await storage.IsVideoAvailableAsync(videoKey), "Oversized video excluded");
        videoSize = 12;
        videoMime = "text/html";
        Check(!await storage.IsVideoAvailableAsync(videoKey), "Wrong MIME excluded");
        videoMissing = true;
        Check(!await storage.IsVideoAvailableAsync(videoKey), "Deleted video excluded");
        handler.Handle = request => Task.FromResult(request.RequestUri!.AbsolutePath.StartsWith("/storage/v1/bucket/")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { @public = false }) }
            : new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { statusCode = "400", code = "InvalidRequest" }) });
        await ExpectAsync<StorageUnavailableException>(async () => { await storage.ReadAsync(uploadKey, 1024); });
        Console.WriteLine("PASS: Brevo template/logo/auth/error contracts; Supabase private buckets, upload/read/delete, byte limit, traversal and owner checks (fake HTTP only).");
    }

    /// <summary>Cloudinary adapter contract with fake HTTP: private uploads, signed reads/deletes, folders, metadata, errors.</summary>
    public static async Task RunCloudinaryAsync()
    {
        const string secret = "fake-cloudinary-secret";
        var settings = new Dictionary<string, string?>
        {
            ["Storage:Provider"] = "Cloudinary", ["Storage:Cloudinary:CloudName"] = "fixture-cloud",
            ["Storage:Cloudinary:ApiKey"] = "123456789", ["Storage:Cloudinary:ApiSecret"] = secret, ["Storage:Cloudinary:Folder"] = "washgo"
        };
        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var handler = new StubHandler();
        var storage = new ObjectStorage(config, new StubFactory(handler));
        Check(storage.IsCloud && ObjectStorage.Provider(config) == "Cloudinary", "Cloudinary is a cloud provider");
        // Independent implementation of the documented signing rule, checked against Cloudinary's published example.
        static string Sign(IEnumerable<KeyValuePair<string, string>> values, string key) =>
            Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(
                string.Join("&", values.Where(p => p.Key is not ("api_key" or "signature" or "file" or "signature_algorithm") && p.Value.Length > 0)
                    .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")) + key))).ToLowerInvariant();
        Check(Sign([new("eager", "w_400,h_300,c_pad|w_260,h_200,c_crop"), new("public_id", "sample_image"), new("timestamp", "1315060510")], "abcd")
              == "bfd09f95f331f558cbd1320e67aa8d488770583e", "Signing rule matches the Cloudinary documentation example");

        var owner = Guid.NewGuid().ToString("N");
        var file = Guid.NewGuid().ToString("N");
        var uploadKey = $"{owner}/{file}.png";
        var documentKey = $"{Guid.NewGuid():N}.pdf";
        var payload = Encoding.UTF8.GetBytes("bounded fixture bytes");
        var assets = new Dictionary<string, byte[]>();
        var requests = 0;
        void Signed(Dictionary<string, string> values, string what)
        {
            Check(values.GetValueOrDefault("api_key") == "123456789", what + ": api key");
            Check(values.GetValueOrDefault("type") == "private", what + ": private delivery type");
            Check(values.TryGetValue("timestamp", out var ts) && long.TryParse(ts, out _), what + ": timestamp");
            Check(values.GetValueOrDefault("signature") == Sign(values, secret), what + ": signature");
        }
        handler.Handle = async request =>
        {
            requests++;
            var uri = request.RequestUri!;
            Check(uri.Scheme == "https" && uri.Host == "api.cloudinary.com" && uri.AbsolutePath.StartsWith("/v1_1/fixture-cloud/"), "Cloudinary API host and cloud");
            var path = uri.AbsolutePath["/v1_1/fixture-cloud/".Length..];
            if (path.StartsWith("resources/"))
            {
                var auth = Encoding.UTF8.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!));
                Check(request.Headers.Authorization.Scheme == "Basic" && auth == "123456789:" + secret, "Admin API basic auth");
                var parts = path.Split('/', 4);
                var id = Uri.UnescapeDataString(parts[3]);
                Check(parts[2] == "private", "Metadata of private assets only");
                return assets.TryGetValue($"{parts[1]}:{id}", out var stored)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { resource_type = parts[1], format = parts[1] == "video" ? "mp4" : "png", bytes = stored.Length }) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = new { message = "Resource not found" } }) };
            }
            var resourceType = path.Split('/')[0];
            var action = path.Split('/')[1];
            if (action == "upload")
            {
                var form = (MultipartFormDataContent)request.Content!;
                var values = new Dictionary<string, string>();
                byte[]? bytes = null;
                foreach (var part in form)
                {
                    var name = part.Headers.ContentDisposition!.Name!.Trim('"');
                    if (name == "file") { bytes = await part.ReadAsByteArrayAsync(); Check(part.Headers.ContentType?.MediaType is "image/png" or "application/pdf", "Upload MIME type"); }
                    else values[name] = await part.ReadAsStringAsync();
                }
                Signed(values, "Upload");
                Check(values["overwrite"] == "false" && bytes != null, "Uploads never overwrite and carry the file");
                Check(resourceType == (values["public_id"].StartsWith("washgo/documents/") ? "raw" : "image"), "Documents are raw, images are image assets");
                assets[$"{resourceType}:{values["public_id"]}"] = bytes!;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { public_id = values["public_id"], existing = false }) };
            }
            if (action == "download")
            {
                var values = uri.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
                Signed(values, "Download");
                Check(resourceType == "raw" ? !values.ContainsKey("format") : values.GetValueOrDefault("format") == "png", "Download format");
                return assets.TryGetValue($"{resourceType}:{values["public_id"]}", out var stored)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(stored) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            Check(action == "destroy" && request.Method == HttpMethod.Post, "Known Cloudinary action");
            var form2 = (await request.Content!.ReadAsStringAsync()).Split('&').Select(x => x.Split('=', 2))
                .ToDictionary(x => Uri.UnescapeDataString(x[0]), x => Uri.UnescapeDataString(x[1].Replace('+', ' ')));
            Signed(form2, "Destroy");
            var removed = assets.Remove($"{resourceType}:{form2["public_id"]}");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { result = removed ? "ok" : "not found" }) };
        };

        using (var upload = new MemoryStream(payload))
        {
            await storage.PutAsync(uploadKey, upload, "image/png");
            Check(upload.CanRead, "Upload stream stays owned by the caller");
        }
        Check(assets.ContainsKey($"image:washgo/uploads/{owner}/{file}"), "Media public id keeps the object key under the uploads folder");
        Check(await storage.ExistsAsync(uploadKey), "Uploaded media exists");
        Check((await storage.ReadAsync(uploadKey, 1024))!.SequenceEqual(payload), "Signed private media download");
        using (var proxy = new MemoryStream())
            Check(await storage.CopyUploadToAsync(uploadKey, proxy, 1024, CancellationToken.None) && proxy.ToArray().SequenceEqual(payload), "Media proxy stream");
        await ExpectAsync<IOException>(async () => { await storage.ReadAsync(uploadKey, 1); });
        var beforeLink = requests;
        var link = new Uri(storage.DirectUploadLink(uploadKey, TimeSpan.FromHours(1))!);
        var linkValues = link.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => Uri.UnescapeDataString(x[1]));
        Check(requests == beforeLink, "Direct media link is built without network access");
        Check(link.Scheme == "https" && link.Host == "api.cloudinary.com" && link.AbsolutePath == "/v1_1/fixture-cloud/image/download", "Direct media link uses the signed download API");
        Signed(linkValues, "Direct media link");
        Check(linkValues["public_id"] == $"washgo/uploads/{owner}/{file}" && linkValues["format"] == "png", "Direct media link targets the upload");
        Check(long.TryParse(linkValues["expires_at"], out var expires) &&
              Math.Abs(expires - DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()) <= 5, "Direct media link expires after the requested lifetime");
        Check(!link.OriginalString.Contains(secret), "Direct media link never carries the API secret");
        await ExpectAsync<ArgumentException>(() => Task.FromResult(storage.DirectUploadLink(documentKey, TimeSpan.FromHours(1))));
        var local = new ObjectStorage(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "Local" }).Build(), new StubFactory(handler));
        Check(local.DirectUploadLink(uploadKey, TimeSpan.FromHours(1)) == null, "Local uploads keep streaming through the API host");
        using (var document = new MemoryStream(payload))
            await storage.PutAsync(documentKey, document, "application/pdf", documents: true);
        Check(assets.ContainsKey($"raw:washgo/documents/{documentKey}"), "Private documents are raw assets in their own folder");
        Check((await storage.ReadAsync(documentKey, 1024, documents: true))!.SequenceEqual(payload), "Private document download");
        var before = requests;
        await ExpectAsync<ArgumentException>(() => storage.DeleteAsync("../" + documentKey, documents: true));
        Check(requests == before, "Traversal rejected before network access");
        await storage.DeleteAsync(uploadKey);
        Check(!await storage.ExistsAsync(uploadKey) && await storage.ReadAsync(uploadKey, 1024) == null, "Deleted media is absent");
        await storage.DeleteAsync(uploadKey);

        var videoKey = $"{owner}/{Guid.NewGuid():N}.mp4";
        Check(!await storage.IsVideoAvailableAsync(videoKey), "Missing video excluded");
        assets[$"video:washgo/uploads/{videoKey[..^4]}"] = new byte[12];
        Check(await storage.IsVideoAvailableAsync(videoKey), "Stored video is available from metadata");

        handler.Handle = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await ExpectAsync<StorageUnavailableException>(async () => { await storage.ExistsAsync(documentKey, documents: true); });
        handler.Handle = _ => throw new HttpRequestException("Fixture network error");
        await ExpectAsync<StorageUnavailableException>(async () => { await storage.ReadAsync(documentKey, 1024, documents: true); });
        config["Storage:Cloudinary:ApiSecret"] = "";
        before = requests;
        await ExpectAsync<StorageUnavailableException>(async () => { await storage.ExistsAsync(documentKey, documents: true); });
        Check(requests == before, "Missing secret fails before network access");
        Console.WriteLine("PASS: Cloudinary private uploads (image/video/raw), signed downloads/deletes, direct media links, folders, metadata, byte limit, traversal and error mapping (fake HTTP only).");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task ExpectAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private sealed class StubHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Handle { get; set; } = _ => throw new Exception("Unexpected HTTP request");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Handle(request);
    }
    private sealed class StubFactory(StubHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
