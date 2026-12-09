using Microsoft.Extensions.Options;
using Wayhunter.Api.Services.HunterPlaces;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Application.Modules.HunterPlaces.Services;
using Wayhunter.Infrastructure.Integrations.HunterPlaces;

namespace Wayhunter.Api.Extensions;

public static class HunterMediaServiceCollectionExtensions
{
    public static IServiceCollection AddConfiguredHunterMedia(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddMemoryCache();
        services.AddOptions<CloudinaryHunterMediaOptions>()
            .Bind(configuration.GetSection(CloudinaryHunterMediaOptions.SectionName))
            .Validate(x => x.IsValid, "Hunter Cloudinary media requires server-side Cloudinary credentials when enabled.")
            .ValidateOnStart();
        services.AddHttpClient<CloudinaryHunterMediaReceiptVerifier>(client =>
            client.Timeout = TimeSpan.FromMinutes(3));
        services.AddHttpClient<CloudinaryHazardMediaProvider>(client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        services.AddHttpClient<CloudinaryHunterReviewMediaProvider>(client =>
            client.Timeout = TimeSpan.FromSeconds(100));
        services.AddScoped<IHunterMediaReceiptVerifier>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<CloudinaryHunterMediaOptions>>().Value;
            return options.Enabled
                ? provider.GetRequiredService<CloudinaryHunterMediaReceiptVerifier>()
                : provider.GetRequiredService<DisabledHunterMediaReceiptVerifier>();
        });
        services.AddScoped<IHunterEvidenceUploadService>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<CloudinaryHunterMediaOptions>>().Value;
            return options.Enabled
                ? provider.GetRequiredService<CloudinaryHunterMediaReceiptVerifier>()
                : provider.GetRequiredService<UnavailableHunterEvidenceUploadService>();
        });
        services.AddScoped<DisabledHunterMediaReceiptVerifier>();
        services.AddScoped<UnavailableHunterEvidenceUploadService>();
        return services;
    }
}

internal sealed class UnavailableHunterEvidenceUploadService : IHunterEvidenceUploadService
{
    public Task<string> UploadAsync(Stream content, long length, string contentType,
        string ownerUserId, Guid submissionId, Guid captureSessionId,
        Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterEvidenceType evidenceType,
        CancellationToken cancellationToken) =>
        throw new HunterMediaUnavailableException();

    public Task DeleteOrphanAsync(string providerReceipt, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
