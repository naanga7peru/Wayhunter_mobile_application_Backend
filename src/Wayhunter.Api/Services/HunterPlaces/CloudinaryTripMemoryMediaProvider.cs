using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SkiaSharp;
using Wayhunter.Application.Modules.TripSafety.Memories;

namespace Wayhunter.Api.Services.HunterPlaces;

/// <summary>Server-mediated private Cloudinary storage for trip memories.</summary>
public sealed class CloudinaryTripMemoryMediaProvider(
    HttpClient http, IOptions<CloudinaryHunterMediaOptions> options, TimeProvider clock) : ITripMemoryMediaProvider
{
    private readonly CloudinaryHunterMediaOptions _options = options.Value;

    public async Task<VerifiedMemoryAsset> UploadDirectAsync(TripMemoryMedia operation, Stream content, CancellationToken ct)
    {
        if (!_options.Enabled || !_options.IsValid || !content.CanRead) throw new TripMemoryUnavailableException();
        var video = operation.ContentType == "video/mp4";
        var resource = video ? "video" : "image";
        var maximum = video ? 16L * 1024 * 1024 : 5L * 1024 * 1024;
        if ((!video && operation.ContentType is not ("image/jpeg" or "image/png")) || operation.ContentLength <= 0 || operation.ContentLength > maximum)
            throw new ArgumentException("Unsupported media type or size.");

        await using var buffer = new MemoryStream((int)operation.ContentLength);
        await content.CopyToAsync(buffer, ct);
        if (buffer.Length != operation.ContentLength) throw new ArgumentException("Media length did not match the uploaded file.");
        var bytes = buffer.ToArray();
        var decoded = video ? IsMp4(bytes) : DecodeImage(bytes, operation.ContentType);
        if (!decoded) throw new ArgumentException("Uploaded media is corrupt or does not match its type.");

        var folder = $"wayhunter/trip-memories/{operation.MemoryId:D}";
        var publicId = operation.OperationId.ToString("D");
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["folder"] = folder, ["overwrite"] = "false", ["public_id"] = publicId,
            ["timestamp"] = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["type"] = "authenticated"
        };
        var signature = Sign(fields, _options.ApiSecret!);
        using var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        form.Add(new StringContent(_options.ApiKey!), "api_key");
        form.Add(new StringContent(signature), "signature");
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(operation.ContentType);
        form.Add(file, "file", video ? "trip-memory.mp4" : "trip-memory.jpg");
        using var response = await http.PostAsync($"https://api.cloudinary.com/v1_1/{_options.CloudName}/{resource}/upload", form, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Private trip media upload failed.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        var root = json.RootElement;
        var expectedId = $"{folder}/{publicId}";
        if (Text(root, "type") != "authenticated" || Text(root, "resource_type") != resource ||
            Text(root, "public_id") != expectedId || Bytes(root) != operation.ContentLength ||
            string.IsNullOrWhiteSpace(Text(root, "asset_id")) || !root.TryGetProperty("version", out var version))
            throw new InvalidOperationException("Cloudinary did not return the expected private media receipt.");
        return new(operation.OperationId, operation.MemoryId, operation.OwnerUserId,
            $"cloudinary:authenticated:{resource}:{expectedId}", version.ToString(), operation.ContentType,
            operation.ContentLength, true, true);
    }

    public Task<MemoryUploadGrant> IssueAsync(TripMemoryMedia operation, CancellationToken ct) =>
        throw new TripMemoryUnavailableException();

    public async Task<VerifiedMemoryAsset?> InspectAsync(TripMemoryMedia operation, CancellationToken ct)
    {
        if (!_options.Enabled || !_options.IsValid) throw new TripMemoryUnavailableException();
        var video = operation.ContentType == "video/mp4";
        var resource = video ? "video" : "image";
        var publicId = $"wayhunter/trip-memories/{operation.MemoryId:D}/{operation.OperationId:D}";
        using var request = Authorized(HttpMethod.Get,
            $"https://api.cloudinary.com/v1_1/{_options.CloudName}/resources/{resource}/authenticated/{Uri.EscapeDataString(publicId)}");
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Could not inspect private trip media.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
        var root = json.RootElement;
        if (Text(root, "type") != "authenticated" || Text(root, "public_id") != publicId || Bytes(root) != operation.ContentLength ||
            !root.TryGetProperty("version", out var version)) return null;
        return new(operation.OperationId, operation.MemoryId, operation.OwnerUserId,
            $"cloudinary:authenticated:{resource}:{publicId}", version.ToString(), operation.ContentType,
            operation.ContentLength, true, true);
    }

    public async Task<Stream> OpenVerifiedContentAsync(
        VerifiedMemoryAsset asset,
        CancellationToken ct)
    {
        if (!_options.Enabled ||
            !_options.IsValid ||
            !asset.IsPrivate ||
            !asset.ContentDecoded ||
            !TryObject(asset.ObjectKey, out var resource, out var publicId))
            throw new TripMemoryUnavailableException();

        var expectedId =
            $"wayhunter/trip-memories/{asset.MemoryId:D}/{asset.OperationId:D}";

        var format = asset.ContentType switch
        {
            "image/jpeg" => "jpg",
            "image/png" => "png",
            "video/mp4" => "mp4",
            _ => string.Empty
        };

        var expectedResource =
            asset.ContentType == "video/mp4" ? "video" : "image";

        var maximum = expectedResource == "video"
            ? 16L * 1024 * 1024
            : 5L * 1024 * 1024;

        if (asset.OperationId == Guid.Empty ||
            asset.MemoryId == Guid.Empty ||
            string.IsNullOrWhiteSpace(asset.OwnerUserId) ||
            !string.Equals(publicId, expectedId, StringComparison.Ordinal) ||
            resource != expectedResource ||
            string.IsNullOrEmpty(format) ||
            asset.ContentLength <= 0 ||
            asset.ContentLength > maximum ||
            !long.TryParse(
                asset.ObjectVersion,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var version) ||
            version <= 0)
            throw new TripMemoryUnavailableException();

        var operation = new TripMemoryMedia(
            asset.OperationId,
            asset.MemoryId,
            asset.OwnerUserId,
            asset.ContentType,
            asset.ContentLength,
            clock.GetUtcNow(),
            TripMemoryMediaState.Attached);

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(ct);

        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            // Confirm the provider still holds the recorded version.

            var before = await InspectAsync(
                operation,
                timeout.Token);

            if (before != asset)
                throw new TripMemoryUnavailableException();

            var now = clock.GetUtcNow();

            var fields = new SortedDictionary<string, string>(
                StringComparer.Ordinal)
            {
                ["public_id"] = publicId,
                ["format"] = format,
                ["type"] = "authenticated",
                ["timestamp"] = now.ToUnixTimeSeconds()
                    .ToString(CultureInfo.InvariantCulture),
                ["expires_at"] = now.AddMinutes(2)
                    .ToUnixTimeSeconds()
                    .ToString(CultureInfo.InvariantCulture)
            };

            var signature = Sign(fields, _options.ApiSecret!);

            var query = string.Join("&", fields.Select(field =>
                $"{Uri.EscapeDataString(field.Key)}=" +
                Uri.EscapeDataString(field.Value)));

            var uri =
                $"https://api.cloudinary.com/v1_1/" +
                $"{_options.CloudName}/{resource}/download?" +
                query +
                "&api_key=" + Uri.EscapeDataString(_options.ApiKey!) +
                "&signature=" + Uri.EscapeDataString(signature);

            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                uri);

            using var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);

            if (!response.IsSuccessStatusCode)
                throw new TripMemoryUnavailableException();

            if (response.Content.Headers.ContentLength is long length &&
                length != asset.ContentLength)
                throw new TripMemoryUnavailableException();

            await using var content =
                await response.Content.ReadAsStreamAsync(
                    timeout.Token);

            var bytes = new byte[(int)asset.ContentLength];

            await content.ReadExactlyAsync(
                bytes,
                timeout.Token);

            // Reject unexpected extra bytes.

            var extra = new byte[1];

            if (await content.ReadAsync(
                    extra.AsMemory(),
                    timeout.Token) != 0)
                throw new TripMemoryUnavailableException();

            // Verify actual downloaded content.

            var valid = asset.ContentType == "video/mp4"
                ? IsMp4(bytes)
                : DecodeImage(bytes, asset.ContentType);

            if (!valid)
                throw new TripMemoryUnavailableException();

            // Recheck the immutable object receipt before returning media.

            var after = await InspectAsync(
                operation,
                timeout.Token);

            if (after != asset)
                throw new TripMemoryUnavailableException();

            return new MemoryStream(
                bytes,
                writable: false);
        }
        catch (OperationCanceledException)
            when (!ct.IsCancellationRequested)
        {
            throw new TripMemoryUnavailableException();
        }
        catch (HttpRequestException)
        {
            throw new TripMemoryUnavailableException();
        }
        catch (IOException)
        {
            throw new TripMemoryUnavailableException();
        }
        catch (JsonException)
        {
            throw new TripMemoryUnavailableException();
        }
    }

    public async Task DeleteVerifiedVersionAsync(VerifiedMemoryAsset asset, CancellationToken ct)
    {
        if (!_options.Enabled || !_options.IsValid || !TryObject(asset.ObjectKey, out var resource, out var publicId))
            throw new TripMemoryUnavailableException();
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["invalidate"] = "false", ["public_id"] = publicId,
            ["timestamp"] = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), ["type"] = "authenticated"
        };
        using var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        form.Add(new StringContent(_options.ApiKey!), "api_key");
        form.Add(new StringContent(Sign(fields, _options.ApiSecret!)), "signature");
        using var response = await http.PostAsync($"https://api.cloudinary.com/v1_1/{_options.CloudName}/{resource}/destroy", form, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Cloudinary media cleanup failed.");
    }

    private HttpRequestMessage Authorized(HttpMethod method, string uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ApiKey}:{_options.ApiSecret}")));
        return request;
    }
    private static string Sign(SortedDictionary<string, string> fields, string secret) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + secret))).ToLowerInvariant();
    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static long Bytes(JsonElement root) => root.TryGetProperty("bytes", out var value) && value.TryGetInt64(out var number) ? number : -1;
    private static bool DecodeImage(byte[] bytes, string type)
    {
        if (type == "image/jpeg" && !(bytes.Length >= 4 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[^2] == 0xff && bytes[^1] == 0xd9)) return false;
        if (type == "image/png" && !(bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))) return false;
        using var bitmap = SKBitmap.Decode(bytes);
        return bitmap is { Width: > 0, Height: > 0 };
    }
    private static bool IsMp4(byte[] bytes) => bytes.Length >= 12 && bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8);
    private static bool TryObject(string key, out string resource, out string publicId)
    {
        var parts = key.Split(':', 4);
        resource = parts.Length == 4 ? parts[2] : string.Empty;
        publicId = parts.Length == 4 ? parts[3] : string.Empty;
        return parts.Length == 4 && parts[0] == "cloudinary" && parts[1] == "authenticated" && resource is "image" or "video" && publicId.StartsWith("wayhunter/trip-memories/", StringComparison.Ordinal);
    }
}
