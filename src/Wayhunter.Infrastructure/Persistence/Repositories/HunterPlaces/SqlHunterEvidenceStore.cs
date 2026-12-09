using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using Wayhunter.Application.Modules.HunterPlaces.Dtos;
using Wayhunter.Application.Modules.HunterPlaces.Interfaces;
using Wayhunter.Domain.Modules.HunterPlaces.Entities;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;
using Wayhunter.Infrastructure.Persistence.Models.HunterPlaces;

namespace Wayhunter.Infrastructure.Persistence.Repositories.HunterPlaces;

public sealed class SqlHunterEvidenceStore : IHunterEvidenceStore
{
    private readonly WayhunterSharedDbContext _db;
    private readonly ILogger<SqlHunterEvidenceStore>? _logger;
    public SqlHunterEvidenceStore(WayhunterSharedDbContext db, ILogger<SqlHunterEvidenceStore>? logger = null) { _db = db; _logger = logger; }

    public async Task<HunterEvidenceBindResult> BindAsync(Guid submissionId, Guid sessionId,
        string ownerUserId, Guid hunterId, VerifiedHunterMediaReceipt receipt,
        DateTimeOffset receivedAtUtc, CancellationToken cancellationToken = default)
    {
        if (submissionId == Guid.Empty || sessionId == Guid.Empty || hunterId == Guid.Empty ||
            !Guid.TryParseExact(ownerUserId, "D", out var parsed) || parsed != hunterId ||
            receivedAtUtc == default || receivedAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Evidence binding identity/time is invalid.");
        ArgumentNullException.ThrowIfNull(receipt);
        HunterEvidenceBindResult Reject(string reason, string? status = null, DateTimeOffset? issued = null,
            DateTimeOffset? expires = null, DateTimeOffset? previousUpload = null)
        {
            _logger?.LogWarning("Hunter evidence rejected: reason={Reason} submission={SubmissionId} session={SessionId} type={EvidenceType} status={Status} sessionIssued={IssuedAt} sessionExpires={ExpiresAt} providerCreated={ProviderCreatedAt} serverReceived={ReceivedAt} previousVideoUpload={PreviousUploadAt} trace={TraceId}",
                reason, submissionId, sessionId, receipt.EvidenceType, status, issued, expires,
                receipt.CapturedAtUtc, receivedAtUtc, previousUpload, Activity.Current?.Id);
            return new(false, false, Guid.Empty, reason);
        }

        var strategy = _db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync<HunterEvidenceBindResult>(async () =>
        {
        _db.ChangeTracker.Clear();
        await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var submission = await _db.HunterSubmissions
            .FromSqlInterpolated($"SELECT * FROM [Hunter_Submissions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {submissionId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (submission is null) return Reject("submission_missing");
        if (submission.UserId != ownerUserId) return Reject("submission_owner_mismatch");
        if (submission.Status != HunterSubmissionStatus.Draft) return Reject("submission_not_draft", submission.Status.ToString());

        var prior = await _db.HunterEvidence.AsNoTracking()
            .SingleOrDefaultAsync(x => x.CaptureSessionId == sessionId, cancellationToken);
        if (prior is not null)
        {
            bool same = prior.HunterSubmissionId == submissionId && prior.OwnerUserId == ownerUserId &&
                prior.ProviderAssetIdHash == receipt.ProviderAssetId && prior.ProviderReceiptDigest == receipt.ReceiptDigest &&
                prior.EvidenceType == receipt.EvidenceType && prior.ProviderVerifiedAtUtc.HasValue;
            return same ? new(true, true, prior.Id) : Reject("capture_session_already_bound");
        }
        if (await _db.HunterEvidence.AnyAsync(x => x.ProviderAssetIdHash == receipt.ProviderAssetId,
                cancellationToken))
            return Reject("provider_asset_already_bound");

        var session = await _db.HunterCaptureSessions
            .FromSqlInterpolated($"SELECT * FROM [Hunter_CaptureSessions] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {sessionId}")
            .AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (session is null) return Reject("session_missing");
        HunterEvidenceBindResult SessionReject(string code) => Reject(code, submission.Status.ToString(), session.IssuedAtUtc, session.ExpiresAtUtc);
        if (session.HunterId != hunterId || session.HunterSubmissionId != submissionId || session.OwnerUserId != ownerUserId) return SessionReject("session_owner_mismatch");
        if (session.IsConsumed) return SessionReject("session_consumed");
        if (session.IsRevoked) return SessionReject("session_revoked");
        if (session.IssuedAtUtc > receipt.CapturedAtUtc) return SessionReject("provider_time_before_session");
        if (session.ExpiresAtUtc <= receivedAtUtc) return SessionReject("session_expired");
        if (receipt.CapturedAtUtc > receivedAtUtc) return SessionReject("provider_time_in_future");

        var existing = await _db.HunterEvidence.AsNoTracking().Where(x => x.HunterSubmissionId == submissionId && x.ProviderVerifiedAtUtc != null)
            .OrderBy(x => x.UploadedAtUtc).ToListAsync(cancellationToken);
        if (existing.Any(x => x.EvidenceType == receipt.EvidenceType)) return SessionReject("evidence_type_already_bound");
        if (receipt.EvidenceType == HunterEvidenceType.LivePhoto)
        {
            var video = existing.SingleOrDefault(x => x.EvidenceType == HunterEvidenceType.Guided360Video);
            if (video is null) return SessionReject("verified_video_missing");
            if (video.UploadedAtUtc >= receipt.CapturedAtUtc)
                return Reject("photo_before_video_upload", submission.Status.ToString(), session.IssuedAtUtc, session.ExpiresAtUtc, video.UploadedAtUtc);
        }

        var evidence = new HunterEvidence
        {
            Id = Guid.NewGuid(), HunterSubmissionId = submissionId, CaptureSessionId = sessionId,
            OwnerUserId = ownerUserId, EvidenceType = receipt.EvidenceType,
            PrivateMediaReference = receipt.PrivateMediaReference,
            ProviderAssetIdHash = receipt.ProviderAssetId, ProviderReceiptDigest = receipt.ReceiptDigest,
            ProviderVerifiedAtUtc = receivedAtUtc, CapturedAtUtc = receipt.CapturedAtUtc,
            UploadedAtUtc = receivedAtUtc, CaptureLatitude = receipt.CaptureLatitude,
            CaptureLongitude = receipt.CaptureLongitude, DurationSeconds = receipt.DurationSeconds
        };
        await _db.HunterEvidence.AddAsync(evidence, cancellationToken);
        var consumed = await _db.HunterCaptureSessions.Where(x => x.Id == sessionId && x.HunterSubmissionId == submissionId &&
                x.HunterId == hunterId && !x.IsConsumed && !x.IsRevoked && x.ExpiresAtUtc > receivedAtUtc)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsConsumed, true), cancellationToken);
        if (consumed != 1) return SessionReject("session_consume_failed");
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            return SessionReject("sql_unique_conflict");
        }
        return new(true, false, evidence.Id);
        });
    }

    public async Task<bool> HasCompleteVerifiedEvidenceAsync(Guid submissionId, string ownerUserId,
        CancellationToken cancellationToken = default)
    {
        var rows = await _db.HunterEvidence.AsNoTracking()
            .Where(x => x.HunterSubmissionId == submissionId && x.OwnerUserId == ownerUserId &&
                        x.ProviderVerifiedAtUtc != null && x.CaptureSessionId != null &&
                        x.ProviderAssetIdHash != null && x.ProviderReceiptDigest != null)
            .OrderBy(x => x.UploadedAtUtc).ToListAsync(cancellationToken);
        var videos = rows.Where(x => x.EvidenceType == HunterEvidenceType.Guided360Video).ToArray();
        if (videos.Length != 1) return false;
        if (!Guid.TryParseExact(ownerUserId, "D", out var hunterId)) return false;
        var sessionIds = videos.Select(x => x.CaptureSessionId!.Value).ToArray();
        var sessions = await _db.HunterCaptureSessions.AsNoTracking()
            .Where(x => sessionIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, cancellationToken);
        return videos.All(x => x.CapturedAtUtc <= x.UploadedAtUtc && x.CapturedAtUtc.Offset == TimeSpan.Zero &&
                sessions.TryGetValue(x.CaptureSessionId!.Value, out var session) &&
                session.HunterId == hunterId && session.HunterSubmissionId == submissionId &&
                session.OwnerUserId == ownerUserId && session.IsConsumed && !session.IsRevoked &&
                x.CapturedAtUtc >= session.IssuedAtUtc && x.CapturedAtUtc < session.ExpiresAtUtc);
    }

    private static bool IsUniqueViolation(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException!)
            if (current is SqlException sql && sql.Number is 2601 or 2627) return true;
        return false;
    }
}
