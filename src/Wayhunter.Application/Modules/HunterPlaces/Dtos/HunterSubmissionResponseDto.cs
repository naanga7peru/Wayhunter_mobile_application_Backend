
using System;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;

namespace Wayhunter.Application.Modules.HunterPlaces.Dtos;

public sealed class HunterSubmissionResponseDto
{
    public Guid SubmissionId { get; set; }

    public string PlaceName { get; set; } = string.Empty;

    public string District { get; set; } = string.Empty;

    public string? Description { get; set; }

    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    public double? GpsAccuracyMeters { get; set; }

    public DateTimeOffset? LocationCapturedAtUtc { get; set; }

    public HunterSubmissionStatus Status { get; set; }
        = HunterSubmissionStatus.Draft;

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? SubmittedAtUtc { get; set; }

    public bool HasVerifiedEvidence { get; set; }
    public bool HasVerifiedVideo { get; set; }
    public bool HasVerifiedPhoto { get; set; }
    public string? ReviewReason { get; set; }
}
