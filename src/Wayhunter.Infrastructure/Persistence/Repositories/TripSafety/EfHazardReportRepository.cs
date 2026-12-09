
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

using Wayhunter.Application.Modules.TripSafety.Interfaces;
using Wayhunter.Domain.Modules.TripSafety.Entities;
using Wayhunter.Domain.Modules.TripSafety.Enums;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Infrastructure.Persistence.Repositories.TripSafety;

public sealed class EfHazardReportRepository
    : IHazardReportRepository
{
    private readonly WayhunterSharedDbContext _context;
    private readonly IConfiguration? _configuration;

    public EfHazardReportRepository(
        WayhunterSharedDbContext context,
        IConfiguration? configuration = null)
    {
        _context = context ??
            throw new ArgumentNullException(nameof(context));
        _configuration = configuration;
    }

    public async Task<HazardReportPage> GetAdminPageAsync(
        int offset,
        int pageSize,
        HazardStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        if (offset < 0 || pageSize < 1)
            throw new ArgumentOutOfRangeException(nameof(offset));

        var query = _context.HazardReports.AsNoTracking().AsQueryable();
        if (status.HasValue)
            query = query.Where(x => x.Status == status.Value);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(x => x.ReportedAtUtc)
            .ThenBy(x => x.Id)
            .Skip(offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new HazardReportPage(items, total);
    }

    public Task<HazardReport?> GetAdminByIdAsync(
        Guid hazardId,
        CancellationToken cancellationToken = default) =>
        _context.HazardReports.AsNoTracking().SingleOrDefaultAsync(
            x => x.Id == hazardId, cancellationToken);

    public async Task AddAsync(
        HazardReport hazard,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hazard);

        await _context.HazardReports.AddAsync(
            hazard,
            cancellationToken);

        await AdminHazardReadGrantService.ProvisionAsync(
            _context, _configuration, hazard, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task AddVerifiedAsync(HazardReport hazard, VerifiedHazardEvidence evidence,
        CancellationToken cancellationToken = default)
    {
        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            await _context.HazardReports.AddAsync(hazard, cancellationToken);
            await AdminHazardReadGrantService.ProvisionAsync(_context, _configuration, hazard, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            await _context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO dbo.HazardVerifiedPhotoEvidence (HazardId, ReporterUserId, ProviderAssetId, PrivateMediaReference, SubmissionId, CaptureSessionId, CapturedAtUtc) VALUES ({hazard.Id}, {evidence.ReporterUserId}, {evidence.ProviderAssetId}, {evidence.PrivateMediaReference}, {evidence.SubmissionId}, {evidence.CaptureSessionId}, {evidence.CapturedAtUtc})", cancellationToken);
            await AdminHazardReadGrantService.ProvisionVerifiedModerationAsync(_context, _configuration, hazard, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });
    }

    public Task<HazardReport?> GetByIdAsync(
        Guid hazardId,
        CancellationToken cancellationToken = default)
    {
        return _context.HazardReports
            .AsTracking()
            .SingleOrDefaultAsync(
                x => x.Id == hazardId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<HazardReport>>
        GetActiveAtAsync(
            DateTimeOffset serverTimeUtc,
            CancellationToken cancellationToken = default)
    {
        var now = serverTimeUtc.ToUniversalTime();

        return await _context.HazardReports
            .AsNoTracking()
            .Where(x =>
                (x.Status == HazardStatus.Reported ||
                 x.Status == HazardStatus.Verified) &&
                (x.Description == null ||
                 !x.Description.ToUpper().Contains("LOCAL DEMO TEST ONLY")) &&
                x.ReportedAtUtc <= now &&
                x.ExpiresAtUtc > now)
            .OrderByDescending(x => x.ReportedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<HazardReport>>
        GetDueForExpiryAsync(
            DateTimeOffset serverTimeUtc,
            int maxResults,
            CancellationToken cancellationToken = default)
    {
        if (maxResults < 1 || maxResults > 1000)
        {
            throw new ArgumentException(
                "Batch size must be between 1 and 1000.");
        }

        var now = serverTimeUtc.ToUniversalTime();

        return await _context.HazardReports
            .AsTracking()
            .Where(x =>
                (x.Status == HazardStatus.Reported ||
                 x.Status == HazardStatus.Verified) &&
                x.ExpiresAtUtc <= now)
            .OrderBy(x => x.ExpiresAtUtc)
            .Take(maxResults)
            .ToListAsync(cancellationToken);
    }

    public async Task UpdateAsync(
        HazardReport hazard,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hazard);

        // Lifecycle updates must use a tracked entity so
        // EF can enforce the original Status concurrency token.
        if (_context.Entry(hazard).State ==
            EntityState.Detached)
        {
            throw new InvalidOperationException(
                "Hazard must be loaded by this SQL context.");
        }

        try
        {
            await _context.SaveChangesAsync(
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new InvalidOperationException(
                "Hazard was changed by another request.");
        }
    }
}
