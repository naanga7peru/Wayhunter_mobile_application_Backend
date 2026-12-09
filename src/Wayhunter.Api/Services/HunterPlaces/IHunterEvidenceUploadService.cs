using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Services.HunterPlaces;

public interface IHunterEvidenceUploadService
{
    Task<string> UploadAsync(Stream content, long length, string contentType,
        string ownerUserId, Guid submissionId, Guid captureSessionId,
        HunterEvidenceType evidenceType, CancellationToken cancellationToken);
    Task DeleteOrphanAsync(string providerReceipt, CancellationToken cancellationToken);
}
