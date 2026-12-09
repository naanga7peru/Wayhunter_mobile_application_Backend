using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Application.Modules.Games.Interfaces;
using Wayhunter.Application.Modules.Games.Dtos;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Api.Services.Games;

/// <summary>Uploads private, authenticated Game proof images and verifies their SQL capture operation.</summary>
public sealed class CloudinaryGameProofCaptureVerifier : IGameProofCaptureVerifier
{
    private readonly HttpClient _http;
    private readonly CloudinaryHunterMediaOptions _options;
    private readonly WayhunterSharedDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ILogger<CloudinaryGameProofCaptureVerifier> _logger;

    public CloudinaryGameProofCaptureVerifier(HttpClient http, IOptions<CloudinaryHunterMediaOptions> options,
        WayhunterSharedDbContext db, TimeProvider clock, ILogger<CloudinaryGameProofCaptureVerifier> logger)
    { _http = http; _options = options.Value; _db = db; _clock = clock; _logger = logger; }

    public bool IsConfigured => _options.Enabled && _options.IsValid;

    public string CreateAdminPreviewUrl(string mediaId)
    {
        const string prefix = "cloudinary:authenticated:image:";
        if (!IsConfigured || !mediaId.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Private Game proof media is unavailable.");
        var publicId = mediaId[prefix.Length..];
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds();
        var expiresAt = timestamp + 600;
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["expires_at"] = expiresAt.ToString(CultureInfo.InvariantCulture),
            ["format"] = "jpg", ["public_id"] = publicId,
            ["timestamp"] = timestamp.ToString(CultureInfo.InvariantCulture), ["type"] = "authenticated"
        };
        var canonical = string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + _options.ApiSecret;
        var signature = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        var query = string.Join("&", fields.Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value)}")) +
                    $"&api_key={Uri.EscapeDataString(_options.ApiKey!)}&signature={signature}";
        return $"https://api.cloudinary.com/v1_1/{_options.CloudName}/image/download?{query}";
    }

    public async Task<byte[]> DownloadPrivateJpegAsync(string mediaId, CancellationToken cancellationToken)
    {
        const int maximumBytes = 12 * 1024 * 1024;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.GetAsync(
            CreateAdminPreviewUrl(mediaId), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maximumBytes)
            throw new InvalidOperationException("Private Game clue media is unavailable.");

        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await source.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + count > maximumBytes)
                throw new InvalidOperationException("Private Game clue media is unavailable.");
            output.Write(buffer, 0, count);
        }

        var bytes = output.ToArray();
        if (bytes.Length < 5 || bytes[0] != 0xff || bytes[1] != 0xd8 ||
            bytes[2] != 0xff || bytes[^2] != 0xff || bytes[^1] != 0xd9)
            throw new InvalidOperationException("Private Game clue media is unavailable.");
        return bytes;
    }

    public async Task<(string MediaId, string AssetId)> UploadAsync(Stream content, long length,
        string playerId, Guid gameId, Guid attemptId, string captureSessionId,
        CancellationToken cancellationToken)
    {
        if (!IsConfigured) throw new InvalidOperationException("Private Game media storage is not configured.");
        if (content is null || !content.CanRead || length is <= 0 or > 12L * 1024 * 1024 ||
            !Guid.TryParse(captureSessionId, out var sessionId) || sessionId == Guid.Empty)
            throw new ArgumentException("Game proof must be a JPEG image up to 12 MB.");

        var operation = await _db.GameProofSubmissionOperations.SingleOrDefaultAsync(x =>
            x.CaptureSessionId == captureSessionId && x.GameId == gameId && x.AttemptId == attemptId &&
            x.AuthenticatedPlayerUserId == playerId, cancellationToken);
        if (operation is null || operation.State != GameProofSubmissionOperationState.Pending ||
            _clock.GetUtcNow() - operation.CreatedAtUtc > TimeSpan.FromMinutes(15))
            throw new InvalidOperationException("Game proof capture session is missing, expired, or already used.");

        var folder = $"wayhunter/games/{gameId:D}/{attemptId:D}";
        var publicId = sessionId.ToString("D");
        var timestamp = _clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var fields = new SortedDictionary<string, string>(StringComparer.Ordinal)
        { ["folder"] = folder, ["overwrite"] = "false", ["public_id"] = publicId,
          ["timestamp"] = timestamp, ["type"] = "authenticated" };
        var canonical = string.Join("&", fields.Select(x => $"{x.Key}={x.Value}")) + _options.ApiSecret;
        var signature = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        using var form = new MultipartFormDataContent();
        foreach (var field in fields) form.Add(new StringContent(field.Value), field.Key);
        form.Add(new StringContent(_options.ApiKey!), "api_key");
        form.Add(new StringContent(signature), "signature");
        var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "game-proof.jpg");
        using var response = await _http.PostAsync(
            $"https://api.cloudinary.com/v1_1/{_options.CloudName}/image/upload", form, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var providerMessage = "No provider message.";
            try
            {
                using var errorDocument = JsonDocument.Parse(
                    await response.Content.ReadAsStreamAsync(cancellationToken));
                if (errorDocument.RootElement.TryGetProperty("error", out var error) &&
                    error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                    providerMessage = message.GetString() ?? providerMessage;
            }
            catch (JsonException) { }

            _logger.LogWarning("Cloudinary Game proof upload rejected with HTTP {StatusCode}: {ProviderMessage}",
                (int)response.StatusCode, providerMessage);
            throw new HttpRequestException("Cloudinary rejected the private Game proof image.", null,
                response.StatusCode);
        }
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        var root = document.RootElement;
        string? value(string key) => root.TryGetProperty(key, out var element) ? element.GetString() : null;
        var expectedPublicId = $"{folder}/{publicId}";
        if (value("type") != "authenticated" || value("resource_type") != "image" ||
            value("public_id") != expectedPublicId || string.IsNullOrWhiteSpace(value("asset_id")) ||
            !root.TryGetProperty("bytes", out var bytes) || bytes.GetInt64() != length)
            throw new InvalidOperationException("Cloudinary returned an unexpected Game proof receipt.");

        operation.MediaProviderNamespace = "cloudinary-game-private";
        operation.CanonicalMediaId = $"cloudinary:authenticated:image:{expectedPublicId}";
        operation.ProviderReceiptId = value("asset_id");
        operation.State = GameProofSubmissionOperationState.VerificationInFlight;
        operation.UpdatedAtUtc = _clock.GetUtcNow().ToUniversalTime();
        await _db.SaveChangesAsync(cancellationToken);
        return (operation.CanonicalMediaId, operation.ProviderReceiptId!);
    }

    public async Task<bool> VerifyAndConsumeAsync(string captureSessionId, string mediaId, Guid gameId,
        Guid attemptId, int stepNumber, string authenticatedPlayerUserId, DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        var operation = await _db.GameProofSubmissionOperations.SingleOrDefaultAsync(x =>
            x.CaptureSessionId == captureSessionId && x.GameId == gameId && x.AttemptId == attemptId &&
            x.StepNumber == stepNumber && x.AuthenticatedPlayerUserId == authenticatedPlayerUserId,
            cancellationToken);
        var uploadWindow = operation is null
            ? TimeSpan.MaxValue
            : operation.UpdatedAtUtc - operation.CreatedAtUtc;
        if (operation is null || operation.State != GameProofSubmissionOperationState.VerificationInFlight ||
            operation.ProviderReceiptId is null || operation.CanonicalMediaId != mediaId ||
            operation.MediaProviderNamespace != "cloudinary-game-private" ||
            uploadWindow < TimeSpan.Zero || uploadWindow > TimeSpan.FromMinutes(15)) return false;
        operation.State = GameProofSubmissionOperationState.CaptureConsumed;
        operation.ProviderConsumptionConfirmedAtUtc = nowUtc;
        operation.UpdatedAtUtc = nowUtc;
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
