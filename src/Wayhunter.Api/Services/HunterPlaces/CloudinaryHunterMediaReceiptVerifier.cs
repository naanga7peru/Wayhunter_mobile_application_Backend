using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Services.HunterPlaces;

/// <summary>Private Cloudinary upload plus server-issued, signed evidence receipts.</summary>
public sealed class CloudinaryHunterMediaReceiptVerifier :
    IHunterMediaReceiptVerifier, IHunterEvidenceUploadService
{
    private readonly HttpClient _http;
    private readonly CloudinaryHunterMediaOptions _options;
    private readonly TimeProvider _clock;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public CloudinaryHunterMediaReceiptVerifier(HttpClient http,
        IOptions<CloudinaryHunterMediaOptions> options, TimeProvider clock)
    { _http = http; _options = options.Value; _clock = clock; }

    public bool IsConfigured => _options.Enabled && _options.IsValid;

    public async Task<string> UploadAsync(Stream content, long length, string contentType,
        string ownerUserId, Guid submissionId, Guid captureSessionId,
        HunterEvidenceType evidenceType, CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("Hunter Cloudinary storage is disabled or not configured.");
        if (content is null || !content.CanRead || length <= 0 ||
            !Guid.TryParseExact(ownerUserId, "D", out _) || submissionId == Guid.Empty || captureSessionId == Guid.Empty)
            throw new ArgumentException("Invalid Hunter media upload.");

        var video = evidenceType == HunterEvidenceType.Guided360Video;
        var expectedType = video ? "video/mp4" : "image/jpeg";
        var resource = video ? "video" : "image";
        var maxBytes = video ? 80L * 1024 * 1024 : 12L * 1024 * 1024;
        if (!Enum.IsDefined(evidenceType) || length > maxBytes || contentType != expectedType)
            throw new ArgumentException("Hunter evidence must be a supported live MP4 video or JPEG photo within the size limit.");

        var publicId = $"{captureSessionId:D}";
        var folder = $"wayhunter/hunter/{submissionId:D}";
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["folder"] = folder, ["overwrite"] = "false", ["public_id"] = publicId,
            ["timestamp"] = timestamp, ["type"] = "authenticated"
        };
        var signature = CloudinarySignature(fields, _options.ApiSecret!);
        using var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        form.Add(new StringContent(_options.ApiKey!), "api_key");
        form.Add(new StringContent(signature), "signature");
        var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(expectedType);
        form.Add(file, "file", video ? "hunter-evidence.mp4" : "hunter-evidence.jpg");

        using var response = await _http.PostAsync(
            $"https://api.cloudinary.com/v1_1/{_options.CloudName}/{resource}/upload", form, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Cloudinary rejected the private Hunter upload.");
        using var result = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = result.RootElement;
        if (GetString(root, "type") != "authenticated" || GetString(root, "resource_type") != resource ||
            GetString(root, "public_id") != $"{folder}/{publicId}" ||
            string.IsNullOrWhiteSpace(GetString(root, "asset_id")) || GetLong(root, "bytes") != length)
            throw new InvalidOperationException("Cloudinary returned an unexpected private asset receipt.");

        var payload = new ReceiptPayload(ownerUserId, submissionId, captureSessionId, evidenceType,
            GetString(root, "asset_id")!, GetString(root, "public_id")!, resource,
            DateTimeOffset.Parse(GetString(root, "created_at")!, CultureInfo.InvariantCulture).ToUniversalTime(), length,
            video && root.TryGetProperty("duration", out var duration) && duration.TryGetDouble(out var seconds) ? seconds : null);
        return SignReceipt(payload);
    }

    public async Task<VerifiedHunterMediaReceipt?> VerifyAsync(string opaqueReceipt, string ownerUserId,
        Guid submissionId, Guid captureSessionId, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured || !TryReadReceipt(opaqueReceipt, out var payload) || payload is null ||
            payload.OwnerUserId != ownerUserId || payload.SubmissionId != submissionId ||
            payload.CaptureSessionId != captureSessionId) return null;

        // The Admin API encodes the delivery type in the path. Keep folder
        // separators in the signed public ID intact while escaping each path
        // segment independently.
        var publicIdPath = string.Join("/", payload.PublicId.Split('/')
            .Select(Uri.EscapeDataString));
        var uri = $"https://api.cloudinary.com/v1_1/{_options.CloudName}/resources/{payload.ResourceType}/authenticated/{publicIdPath}";
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.ApiKey}:{_options.ApiSecret}")));
        using var response = await _http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        using var result = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = result.RootElement;
        if (GetString(root, "asset_id") != payload.AssetId || GetLong(root, "bytes") != payload.Length ||
            GetString(root, "type") != "authenticated" || GetString(root, "public_id") != payload.PublicId)
            return null;

        var signedPayload = opaqueReceipt[..opaqueReceipt.LastIndexOf('.')];
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(signedPayload)));
        return new VerifiedHunterMediaReceipt(payload.OwnerUserId, payload.SubmissionId, payload.CaptureSessionId,
            payload.AssetId, $"cloudinary:authenticated:{payload.ResourceType}:{payload.PublicId}", digest,
            payload.EvidenceType, payload.CapturedAtUtc, null, null, payload.DurationSeconds);
    }

    public async Task DeleteOrphanAsync(string providerReceipt, CancellationToken cancellationToken)
    {
        if (!TryReadReceipt(providerReceipt, out var payload) || payload is null) return;
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        { ["invalidate"] = "false", ["public_id"] = payload.PublicId, ["timestamp"] = timestamp, ["type"] = "authenticated" };
        var signature = CloudinarySignature(fields, _options.ApiSecret!);
        using var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        form.Add(new StringContent(_options.ApiKey!), "api_key");
        form.Add(new StringContent(signature), "signature");
        using var response = await _http.PostAsync(
            $"https://api.cloudinary.com/v1_1/{_options.CloudName}/{payload.ResourceType}/destroy", form, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private string SignReceipt(ReceiptPayload payload)
    {
        var json = JsonSerializer.Serialize(payload, _json);
        var encoded = Base64Url(Encoding.UTF8.GetBytes(json));
        var macKey = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_options.ApiSecret!), Encoding.UTF8.GetBytes("wayhunter-hunter-receipt-v1"));
        var mac = HMACSHA256.HashData(macKey, Encoding.UTF8.GetBytes(encoded));
        return $"{encoded}.{Base64Url(mac)}";
    }

    private bool TryReadReceipt(string receipt, out ReceiptPayload? payload)
    {
        payload = null;
        try
        {
            var dot = receipt.LastIndexOf('.');
            if (dot <= 0 || dot == receipt.Length - 1) return false;
            var encoded = receipt[..dot];
            var macKey = HMACSHA256.HashData(Encoding.UTF8.GetBytes(_options.ApiSecret!), Encoding.UTF8.GetBytes("wayhunter-hunter-receipt-v1"));
            var expected = HMACSHA256.HashData(macKey, Encoding.UTF8.GetBytes(encoded));
            if (!CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(receipt[(dot + 1)..]))) return false;
            payload = JsonSerializer.Deserialize<ReceiptPayload>(FromBase64Url(encoded), _json);
            return payload is { Length: > 0 } && payload.CapturedAtUtc.Offset == TimeSpan.Zero &&
                Enum.IsDefined(payload.EvidenceType) && payload.ResourceType is "video" or "image";
        }
        catch (Exception) { return false; }
    }

    private static string CloudinarySignature(SortedDictionary<string, string> fields, string secret)
    {
        var canonical = string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + secret;
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] FromBase64Url(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));
    private static string? GetString(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static long GetLong(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : -1;

    private sealed record ReceiptPayload(string OwnerUserId, Guid SubmissionId, Guid CaptureSessionId,
        HunterEvidenceType EvidenceType, string AssetId, string PublicId, string ResourceType,
        DateTimeOffset CapturedAtUtc, long Length, double? DurationSeconds);
}
