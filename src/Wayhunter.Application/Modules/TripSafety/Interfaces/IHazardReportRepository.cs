
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;

namespace Wayhunter.Application.Modules.TripSafety.Interfaces;

public sealed record VerifiedHazardEvidence(string ReporterUserId, string ProviderAssetId,
    string PrivateMediaReference, Guid SubmissionId, Guid CaptureSessionId, DateTimeOffset CapturedAtUtc);

public interface IHazardReportRepository
{
    Task AddVerifiedAsync(HazardReport hazard, VerifiedHazardEvidence evidence,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Verified hazard evidence storage is unavailable.");
    Task<HazardReportPage> GetAdminPageAsync(
        int offset,
        int pageSize,
        HazardStatus? status = null,
        CancellationToken cancellationToken = default);

    Task<HazardReport?> GetAdminByIdAsync(
        Guid hazardId,
        CancellationToken cancellationToken = default);

    Task AddAsync(
        HazardReport hazard,
        CancellationToken cancellationToken = default);

    Task<HazardReport?> GetByIdAsync(
        Guid hazardId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HazardReport>> GetActiveAtAsync(
        DateTimeOffset serverTimeUtc,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HazardReport>> GetDueForExpiryAsync(
        DateTimeOffset serverTimeUtc,
        int maxResults,
        CancellationToken cancellationToken = default);

    Task UpdateAsync(
        HazardReport hazard,
        CancellationToken cancellationToken = default);
}

public sealed record HazardReportPage(
    IReadOnlyList<HazardReport> Items,
    int TotalCount);
