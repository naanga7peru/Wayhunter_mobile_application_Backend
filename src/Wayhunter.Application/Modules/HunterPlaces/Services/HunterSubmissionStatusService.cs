using System;
using System.Threading;
using System.Threading.Tasks;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;

namespace Wayhunter.Application.Modules.HunterPlaces.Services;

/// <summary>
/// Provides the existing owner-scoped Hunter status read contract.
/// Callers must supply identity derived from trusted authentication.
/// Missing and foreign submissions are both concealed as null.
/// </summary>
public sealed class HunterSubmissionStatusService
{
    private readonly IHunterSubmissionStatusReader _reader;

    public HunterSubmissionStatusService(
        IHunterSubmissionStatusReader reader)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public async Task<HunterSubmissionResponseDto?> GetMySubmissionAsync(
        string? authenticatedUserId,
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetCanonicalId(authenticatedUserId, out var actorId) ||
            submissionId == Guid.Empty)
        {
            return null;
        }

        var snapshot = await _reader.FindByIdAsync(
            submissionId,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        if (snapshot is null ||
            snapshot.SubmissionId != submissionId ||
            !TryGetCanonicalId(snapshot.OwnerUserId, out var ownerId) ||
            ownerId != actorId)
        {
            return null;
        }

        return new HunterSubmissionResponseDto
        {
            SubmissionId = snapshot.SubmissionId,
            PlaceName = snapshot.PlaceName,
            District = snapshot.District,
            Description = snapshot.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Draft ? snapshot.Description : null,
            Latitude = snapshot.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Draft ? snapshot.Latitude : null,
            Longitude = snapshot.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Draft ? snapshot.Longitude : null,
            GpsAccuracyMeters = snapshot.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Draft ? snapshot.GpsAccuracyMeters : null,
            LocationCapturedAtUtc = snapshot.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Draft ? snapshot.LocationCapturedAtUtc : null,
            Status = snapshot.Status,
            CreatedAtUtc = snapshot.CreatedAtUtc,
            SubmittedAtUtc = snapshot.SubmittedAtUtc,
            HasVerifiedVideo = snapshot.HasVerifiedVideo,
            HasVerifiedPhoto = snapshot.HasVerifiedPhoto,
            ReviewReason = snapshot.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Rejected
                ? snapshot.ReviewReason : null
        };
    }

    public async Task<IReadOnlyList<HunterSubmissionResponseDto>> GetMySubmissionsAsync(
        string? authenticatedUserId,
        bool approvedOnly = false,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetCanonicalId(authenticatedUserId, out var actorId))
            return Array.Empty<HunterSubmissionResponseDto>();

        var rows = await _reader.FindMineAsync(authenticatedUserId!, approvedOnly, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return rows
            .Where(row => row.SubmissionId != Guid.Empty &&
                TryGetCanonicalId(row.OwnerUserId, out var ownerId) && ownerId == actorId)
            .OrderByDescending(row => row.CreatedAtUtc)
            .Select(row => new HunterSubmissionResponseDto
            {
                SubmissionId = row.SubmissionId,
                PlaceName = row.PlaceName,
                District = row.District,
                Status = row.Status,
                CreatedAtUtc = row.CreatedAtUtc,
                SubmittedAtUtc = row.SubmittedAtUtc,
                HasVerifiedVideo = row.HasVerifiedVideo,
                HasVerifiedPhoto = row.HasVerifiedPhoto,
                ReviewReason = row.Status == Wayhunter.Domain.Modules.HunterPlaces.Enums.HunterSubmissionStatus.Rejected
                    ? row.ReviewReason : null
            })
            .ToArray();
    }

    public Task<IReadOnlyList<ApprovedHunterPlaceDto>> GetApprovedPlacesAsync(
        CancellationToken cancellationToken = default) =>
        _reader.FindApprovedPlacesAsync(cancellationToken);

    public async Task<IReadOnlyList<HunterSubmissionResponseDto>> GetPendingReviewAsync(
        CancellationToken cancellationToken = default)
    {
        var rows = await _reader.FindPendingReviewAsync(cancellationToken);
        return rows.Select(row => new HunterSubmissionResponseDto
        {
            SubmissionId = row.SubmissionId,
            PlaceName = row.PlaceName,
            District = row.District,
            Description = row.Description,
            Latitude = row.Latitude,
            Longitude = row.Longitude,
            GpsAccuracyMeters = row.GpsAccuracyMeters,
            LocationCapturedAtUtc = row.LocationCapturedAtUtc,
            Status = row.Status,
            CreatedAtUtc = row.CreatedAtUtc,
            SubmittedAtUtc = row.SubmittedAtUtc,
            HasVerifiedEvidence = row.HasVerifiedEvidence
        }).ToArray();
    }

    private static bool TryGetCanonicalId(
        string? value,
        out Guid id)
    {
        id = Guid.Empty;
        return Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;
    }
}
