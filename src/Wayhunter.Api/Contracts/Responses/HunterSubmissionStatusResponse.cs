using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Api.Contracts.Responses;

/// <summary>
/// Owner-scoped Hunter status projection. Editable draft details are returned
/// only by the authenticated owner's single-submission route.
/// </summary>
public sealed record HunterSubmissionStatusResponse(
    string PlaceName,
    string District,
    HunterSubmissionStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? SubmittedAtUtc,
    string? Description,
    double? Latitude,
    double? Longitude,
    double? GpsAccuracyMeters,
    DateTimeOffset? LocationCapturedAtUtc,
    string? ReviewReason = null,
    bool HasVerifiedVideo = false,
    bool HasVerifiedPhoto = false);
