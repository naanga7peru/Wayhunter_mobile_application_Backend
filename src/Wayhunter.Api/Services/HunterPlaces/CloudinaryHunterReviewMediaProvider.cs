using System.Globalization;
using System.Net.Http.Headers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Caching.Memory;
using Wayhunter.Domain.Modules.HunterPlaces.Entities;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Services.HunterPlaces;

public sealed class CloudinaryHunterReviewMediaProvider(HttpClient http,
    IOptions<CloudinaryHunterMediaOptions> options, TimeProvider clock,
    IMemoryCache cache, ILogger<CloudinaryHunterReviewMediaProvider> logger)
{
    public async Task<(byte[] Bytes, string ContentType)> ReadAsync(HunterEvidence evidence, CancellationToken ct)
    {
        var config = options.Value;
        var video = evidence.EvidenceType == HunterEvidenceType.Guided360Video;
        var resource = video ? "video" : "image";
        var format = video ? "mp4" : "jpg";
        var publicId = $"wayhunter/hunter/{evidence.HunterSubmissionId:D}/{evidence.CaptureSessionId:D}";
        var max = video ? 80L * 1024 * 1024 : 12L * 1024 * 1024;
        if (!config.Enabled || !config.IsValid || evidence.CaptureSessionId is null ||
            evidence.ProviderVerifiedAtUtc is null || string.IsNullOrWhiteSpace(evidence.OwnerUserId) ||
            string.IsNullOrWhiteSpace(evidence.ProviderAssetIdHash) ||
            evidence.PrivateMediaReference != $"cloudinary:authenticated:{resource}:{publicId}")
            throw new InvalidOperationException("Private Hunter evidence is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(video ? 90 : 30));
        var timer = Stopwatch.StartNew();
        var path = string.Join("/", publicId.Split('/').Select(Uri.EscapeDataString));
        using var metadata = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.cloudinary.com/v1_1/{config.CloudName}/resources/{resource}/authenticated/{path}");
        metadata.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{config.ApiKey}:{config.ApiSecret}")));
        using var response = await http.SendAsync(metadata, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Private Hunter evidence is unavailable.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        var root = json.RootElement;
        if (!root.TryGetProperty("asset_id", out var id) || id.GetString() is not string providerAssetId ||
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(providerAssetId))) != evidence.ProviderAssetIdHash ||
            !root.TryGetProperty("public_id", out var storedId) || storedId.GetString() != publicId ||
            !root.TryGetProperty("type", out var type) || type.GetString() != "authenticated" ||
            !root.TryGetProperty("resource_type", out var resourceType) || resourceType.GetString() != resource ||
            !root.TryGetProperty("format", out var providerFormat) || providerFormat.GetString() is not ("jpg" or "jpeg" or "mp4") ||
            providerFormat.GetString() != format && !(format == "jpg" && providerFormat.GetString() == "jpeg") ||
            !root.TryGetProperty("bytes", out var size) || !size.TryGetInt64(out var length) || length < 5 || length > max)
            throw new InvalidOperationException("Private Hunter evidence is unavailable.");
        logger.LogInformation("Hunter private media metadata validated: kind={Kind}, elapsedMs={ElapsedMs}",
            resource, timer.ElapsedMilliseconds);

        var now = clock.GetUtcNow();
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["expires_at"] = now.AddMinutes(2).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["format"] = format, ["public_id"] = publicId,
            ["timestamp"] = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["type"] = "authenticated"
        };
        var signature = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
            string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + config.ApiSecret))).ToLowerInvariant();
        var query = string.Join("&", fields.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"));
        using var download = await http.GetAsync(
            $"https://api.cloudinary.com/v1_1/{config.CloudName}/{resource}/download?{query}&api_key={Uri.EscapeDataString(config.ApiKey!)}&signature={signature}",
            HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!download.IsSuccessStatusCode || download.Content.Headers.ContentLength is long received && received != length)
            throw new InvalidOperationException("Private Hunter evidence is unavailable.");
        logger.LogInformation("Hunter private media response headers received: kind={Kind}, elapsedMs={ElapsedMs}",
            resource, timer.ElapsedMilliseconds);
        await using var source = await download.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream((int)length);
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + count > length) throw new InvalidOperationException("Invalid private media.");
            output.Write(buffer, 0, count);
        }
        var bytes = output.ToArray();
        if (bytes.LongLength != length || video && !(bytes[4] == (byte)'f' && bytes[5] == (byte)'t' && bytes[6] == (byte)'y' && bytes[7] == (byte)'p') ||
            !video && !(bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff && bytes[^2] == 0xff && bytes[^1] == 0xd9))
            throw new InvalidOperationException("Invalid private media.");
        logger.LogInformation("Hunter private media buffered: kind={Kind}, bytes={Bytes}, elapsedMs={ElapsedMs}",
            resource, bytes.LongLength, timer.ElapsedMilliseconds);
        return (bytes, video ? "video/mp4" : "image/jpeg");
    }

    public async Task<(HttpResponseMessage Response, long Length, long Start, long End)> OpenVideoAsync(
        HunterEvidence evidence, string? requestedRange, CancellationToken ct)
    {
        var config = options.Value;
        var publicId = $"wayhunter/hunter/{evidence.HunterSubmissionId:D}/{evidence.CaptureSessionId:D}";
        if (!config.Enabled || !config.IsValid || evidence.EvidenceType != HunterEvidenceType.Guided360Video ||
            evidence.CaptureSessionId is null || evidence.ProviderVerifiedAtUtc is null ||
            string.IsNullOrWhiteSpace(evidence.OwnerUserId) || string.IsNullOrWhiteSpace(evidence.ProviderAssetIdHash) ||
            evidence.PrivateMediaReference != $"cloudinary:authenticated:video:{publicId}")
            throw new InvalidOperationException("Private Hunter video is unavailable.");

        var timer = Stopwatch.StartNew();
        var cacheKey = $"hunter-video-metadata:{evidence.Id:D}:{evidence.ProviderAssetIdHash}";
        if (!cache.TryGetValue(cacheKey, out long length))
        {
            var path = string.Join("/", publicId.Split('/').Select(Uri.EscapeDataString));
            using var metadata = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.cloudinary.com/v1_1/{config.CloudName}/resources/video/authenticated/{path}");
            metadata.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{config.ApiKey}:{config.ApiSecret}")));
            using var metadataResponse = await http.SendAsync(metadata, ct);
            if (!metadataResponse.IsSuccessStatusCode)
                throw new InvalidOperationException("Private Hunter video is unavailable.");
            using var json = JsonDocument.Parse(await metadataResponse.Content.ReadAsStreamAsync(ct));
            var root = json.RootElement;
            if (!root.TryGetProperty("asset_id", out var id) || id.GetString() is not string assetId ||
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(assetId))) != evidence.ProviderAssetIdHash ||
                !root.TryGetProperty("public_id", out var storedId) || storedId.GetString() != publicId ||
                !root.TryGetProperty("type", out var type) || type.GetString() != "authenticated" ||
                !root.TryGetProperty("resource_type", out var resource) || resource.GetString() != "video" ||
                !root.TryGetProperty("format", out var format) || format.GetString() != "mp4" ||
                !root.TryGetProperty("bytes", out var size) || !size.TryGetInt64(out length) ||
                length < 12 || length > 80L * 1024 * 1024)
                throw new InvalidOperationException("Private Hunter video is unavailable.");
            cache.Set(cacheKey, length, TimeSpan.FromSeconds(30));
        }
        logger.LogInformation("Hunter private video metadata validated: elapsedMs={ElapsedMs}", timer.ElapsedMilliseconds);

        const long chunk = 128L * 1024;
        long start = 0, end = length - 1;
        if (!string.IsNullOrWhiteSpace(requestedRange))
        {
            if (!RangeHeaderValue.TryParse(requestedRange, out var parsed) ||
                !string.Equals(parsed.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                parsed.Ranges.Count != 1)
                throw new ArgumentOutOfRangeException(nameof(requestedRange));
            var item = parsed.Ranges.Single();
            if (item.From is null)
            {
                if (item.To is null || item.To <= 0) throw new ArgumentOutOfRangeException(nameof(requestedRange));
                start = Math.Max(0, length - Math.Min(item.To.Value, chunk));
                end = length - 1;
            }
            else
            {
                start = item.From.Value;
                end = Math.Min(length - 1, Math.Min(item.To ?? length - 1, start + chunk - 1));
            }
            if (start >= length) throw new ArgumentOutOfRangeException(nameof(requestedRange));
            if (end < start) throw new ArgumentOutOfRangeException(nameof(requestedRange));
        }

        var now = clock.GetUtcNow();
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["expires_at"] = now.AddMinutes(2).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["format"] = "mp4", ["public_id"] = publicId,
            ["timestamp"] = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["type"] = "authenticated"
        };
        var signature = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
            string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + config.ApiSecret))).ToLowerInvariant();
        var query = string.Join("&", fields.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.cloudinary.com/v1_1/{config.CloudName}/video/download?{query}&api_key={Uri.EscapeDataString(config.ApiKey!)}&signature={signature}");
        if (!string.IsNullOrWhiteSpace(requestedRange)) request.Headers.Range = new RangeHeaderValue(start, end);
        var result = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var expected = end - start + 1;
        if (!result.IsSuccessStatusCode || result.Content.Headers.ContentLength != expected ||
            !string.IsNullOrWhiteSpace(requestedRange) &&
            (result.StatusCode != System.Net.HttpStatusCode.PartialContent ||
             result.Content.Headers.ContentRange?.From != start ||
             result.Content.Headers.ContentRange?.To != end ||
             result.Content.Headers.ContentRange?.Length != length))
        {
            result.Dispose();
            throw new InvalidOperationException("Private Hunter video is unavailable.");
        }
        logger.LogInformation("Hunter private video range headers received: bytes={Bytes}, elapsedMs={ElapsedMs}",
            expected, timer.ElapsedMilliseconds);
        return (result, length, start, end);
    }
}
