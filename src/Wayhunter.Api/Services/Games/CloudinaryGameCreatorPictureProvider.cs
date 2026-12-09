using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Infrastructure.Persistence.Repositories.Games;

namespace Wayhunter.Api.Services.Games;

/// <summary>Uploads one server-scoped private JPEG and validates the provider metadata.</summary>
public sealed class CloudinaryGameCreatorPictureProvider(HttpClient http,
    IOptions<CloudinaryHunterMediaOptions> options, TimeProvider clock)
{
    public async Task<VerifiedCreatorPicture> UploadAsync(Stream content, long length,
        Guid gameId, int stepNumber, Guid reservationId, CancellationToken cancellationToken)
    {
        var config = options.Value;
        if (!config.Enabled || !config.IsValid) throw new InvalidOperationException("Private media is unavailable.");
        if (gameId == Guid.Empty || stepNumber <= 0 || reservationId == Guid.Empty ||
            content is null || !content.CanRead || length is <= 0 or > 12L * 1024 * 1024)
            throw new ArgumentException("Invalid creator picture upload.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var folder = $"wayhunter/games/creator/{gameId:D}/{stepNumber}";
        var publicId = $"{folder}/{reservationId:D}";
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal) {
            ["folder"] = folder, ["overwrite"] = "false", ["public_id"] = reservationId.ToString("D"),
            ["timestamp"] = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["type"] = "authenticated" };
        var signature = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
            string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + config.ApiSecret))).ToLowerInvariant();
        using var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        form.Add(new StringContent(config.ApiKey!), "api_key");
        form.Add(new StringContent(signature), "signature");
        var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "creator-picture.jpg");
        using var upload = await http.PostAsync($"https://api.cloudinary.com/v1_1/{config.CloudName}/image/upload", form, timeout.Token);
        string? assetId = null;

        if (upload.IsSuccessStatusCode)
        {
            using var uploadJson = JsonDocument.Parse(
                await upload.Content.ReadAsStreamAsync(timeout.Token));

            var u = uploadJson.RootElement;

            if (!u.TryGetProperty("asset_id", out var asset) ||
                asset.GetString() is not string uploadedAssetId ||
                string.IsNullOrWhiteSpace(uploadedAssetId) ||
                !u.TryGetProperty("public_id", out var id) ||
                id.GetString() != publicId ||
                !u.TryGetProperty("type", out var type) ||
                type.GetString() != "authenticated" ||
                !u.TryGetProperty("resource_type", out var resource) ||
                resource.GetString() != "image" ||
                !u.TryGetProperty("format", out var format) ||
                format.GetString() is not ("jpg" or "jpeg") ||
                !u.TryGetProperty("bytes", out var size) ||
                !size.TryGetInt64(out var uploadedLength) ||
                uploadedLength != length)
            {
                throw new InvalidOperationException(
                    "Private creator picture verification failed.");
            }

            assetId = uploadedAssetId;
        }
        else if ((int)upload.StatusCode != 409)
        {
            throw new HttpRequestException(
                "Private creator picture upload failed.");
        }

        // Recover only the server-controlled reservation asset.
        // Never overwrite an existing private image.
        var path = string.Join("/", publicId.Split('/').Select(Uri.EscapeDataString));
        using var metadata = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.cloudinary.com/v1_1/{config.CloudName}/resources/image/authenticated/{path}");
        metadata.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{config.ApiKey}:{config.ApiSecret}")));
        using var response = await http.SendAsync(metadata, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException("Private creator picture verification failed.");
        using var metadataJson = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        var m = metadataJson.RootElement;
        if (!m.TryGetProperty("asset_id", out var verifiedAsset) ||
            verifiedAsset.GetString() is not string recoveredAssetId ||
            string.IsNullOrWhiteSpace(recoveredAssetId) ||
            (assetId is not null && recoveredAssetId != assetId) ||
            !m.TryGetProperty("public_id", out var verifiedId) || verifiedId.GetString() != publicId ||
            !m.TryGetProperty("type", out var verifiedType) || verifiedType.GetString() != "authenticated" ||
            !m.TryGetProperty("resource_type", out var verifiedResource) || verifiedResource.GetString() != "image" ||
            !m.TryGetProperty("format", out var verifiedFormat) || verifiedFormat.GetString() is not ("jpg" or "jpeg") ||
            !m.TryGetProperty("bytes", out var verifiedSize) || !verifiedSize.TryGetInt64(out var verifiedLength) || verifiedLength != length)
            throw new InvalidOperationException("Private creator picture verification failed.");
        return new VerifiedCreatorPicture(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(recoveredAssetId))),
            $"cloudinary:authenticated:image:{publicId}");
    }
}
