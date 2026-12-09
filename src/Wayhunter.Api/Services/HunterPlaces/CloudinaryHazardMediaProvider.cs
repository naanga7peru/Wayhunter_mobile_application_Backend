using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Wayhunter.Api.Services.HunterPlaces;

// Accepts only associations loaded from trusted server-side evidence storage.
public sealed class CloudinaryHazardMediaProvider(HttpClient http,
    IOptions<CloudinaryHunterMediaOptions> options, TimeProvider clock)
{
    public async Task<byte[]> ReadAsync(string assetId, string reference, Guid submissionId,
        Guid captureSessionId, CancellationToken ct)
    {
        var config = options.Value;
        var publicId = $"wayhunter/hunter/{submissionId:D}/{captureSessionId:D}";
        if (!config.Enabled || !config.IsValid || submissionId == Guid.Empty || captureSessionId == Guid.Empty ||
            string.IsNullOrWhiteSpace(assetId) || reference != $"cloudinary:authenticated:image:{publicId}")
            throw new InvalidOperationException("Private hazard evidence is unavailable.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var path = string.Join("/", publicId.Split('/').Select(Uri.EscapeDataString));
        using var metadata = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.cloudinary.com/v1_1/{config.CloudName}/resources/image/authenticated/{path}");
        metadata.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{config.ApiKey}:{config.ApiSecret}")));
        using var response = await http.SendAsync(metadata, timeout.Token);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Private hazard evidence is unavailable.");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(timeout.Token));
        var root = json.RootElement;
        if (!root.TryGetProperty("asset_id", out var id) || id.GetString() != assetId ||
            !root.TryGetProperty("public_id", out var storedId) || storedId.GetString() != publicId ||
            !root.TryGetProperty("type", out var type) || type.GetString() != "authenticated" ||
            !root.TryGetProperty("resource_type", out var resource) || resource.GetString() != "image" ||
            !root.TryGetProperty("format", out var format) || format.GetString() is not ("jpg" or "jpeg") ||
            !root.TryGetProperty("bytes", out var size) || !size.TryGetInt64(out var length) || length < 5 || length > 12L * 1024 * 1024)
            throw new InvalidOperationException("Private hazard evidence is unavailable.");

        var now = clock.GetUtcNow();
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["expires_at"] = now.AddMinutes(2).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["format"] = "jpg", ["public_id"] = publicId,
            ["timestamp"] = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            ["type"] = "authenticated"
        };
        var signature = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
            string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + config.ApiSecret))).ToLowerInvariant();
        var query = string.Join("&", fields.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}"));
        using var download = await http.GetAsync($"https://api.cloudinary.com/v1_1/{config.CloudName}/image/download?{query}&api_key={Uri.EscapeDataString(config.ApiKey!)}&signature={signature}", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!download.IsSuccessStatusCode || download.Content.Headers.ContentLength is long received && received != length)
            throw new InvalidOperationException("Private hazard evidence is unavailable.");
        await using var source = await download.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream((int)length);
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + count > length) throw new InvalidOperationException("Invalid private image.");
            output.Write(buffer, 0, count);
        }
        var bytes = output.ToArray();
        if (bytes.LongLength != length || bytes[0] != 0xff || bytes[1] != 0xd8 || bytes[2] != 0xff || bytes[^2] != 0xff || bytes[^1] != 0xd9)
            throw new InvalidOperationException("Invalid private image.");
        return bytes;
    }
}
