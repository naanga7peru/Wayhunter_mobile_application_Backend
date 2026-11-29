using System.ComponentModel.DataAnnotations;
using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Wayhunter.Api.Authorization;
using Wayhunter.Api.Contracts;
using Wayhunter.Api.Contracts.Responses;
using Wayhunter.Domain.Modules.Games.Enums;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Entities;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Enums;
using Wayhunter.Domain.Modules.HunterPlaces.Enums;
using Wayhunter.Infrastructure.Persistence.Configurations.HomeAdsAnalytics;
using Wayhunter.Infrastructure.Persistence.DbContexts;

namespace Wayhunter.Api.Controllers.Admin.HomeAdsAnalytics;

[ApiController]
[Authorize(Policy = AdvertisementAdministratorPolicy.Name)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/admin/campaigns")]
public sealed class CampaignsController(
    IConfiguration configuration, TimeProvider clock, WayhunterSharedDbContext? db = null) : ControllerBase
{
    [HttpGet]
    [AdminBrowserReadAttribute(AdminBrowserRead.Campaigns)]
    public Task<IActionResult> List(int page = 1, int pageSize = 20, CancellationToken ct = default) =>
        Execute(async (store, _) =>
        {
            if (page < 1 || pageSize is < 1 or > 100 || (long)(page - 1) * pageSize > int.MaxValue)
                throw new ArgumentException("Page or page size is out of range.");
            var query = store.Set<Campaign>().AsNoTracking();
            var totalCount = await query.CountAsync(ct);
            var items = await query.OrderBy(x => x.StartAtUtc).ThenBy(x => x.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).ToArrayAsync(ct);
            return Ok(new { items, page, pageSize, totalCount });
        });

    [HttpGet("{id:guid}")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Campaign)]
    public Task<IActionResult> Get(Guid id, CancellationToken ct) =>
        Execute(async (store, _) => Ok(await FindCampaign(store, id, ct)));

    [HttpPost]
    public Task<IActionResult> Create(CampaignRequest request, CancellationToken ct) =>
        Execute(async (store, actor) =>
        {
            var campaign = request.ToCampaign(Guid.NewGuid());
            await RequireSponsor(store, campaign.SponsorId, ct);
            store.Add(campaign);
            await Save(store, campaign.Id, "Create", actor, ct);
            return CreatedAtAction(nameof(Get), new { id = campaign.Id }, campaign);
        });

    [HttpPut("{id:guid}")]
    public Task<IActionResult> Edit(Guid id, CampaignRequest request, CancellationToken ct) =>
        Execute(async (store, actor) =>
        {
            var campaign = await FindCampaign(store, id, ct);
            var replacement = request.ToCampaign(id);
            await RequireSponsor(store, replacement.SponsorId, ct);
            campaign.Edit(replacement);
            await Save(store, id, "Edit", actor, ct);
            return Ok(campaign);
        });

    [HttpPost("{id:guid}/schedule")]
    public Task<IActionResult> Schedule(Guid id, CancellationToken ct) =>
        Change(id, "Schedule", campaign => campaign.Schedule(clock.GetUtcNow()), ct);

    [HttpPost("{id:guid}/unpublish")]
    public Task<IActionResult> Unpublish(Guid id, CancellationToken ct) =>
        Change(id, "Unpublish", campaign => campaign.Pause(), ct);

    [HttpPost("{id:guid}/archive")]
    public Task<IActionResult> Archive(Guid id, CancellationToken ct) =>
        Change(id, "Archive", campaign => campaign.Archive(), ct);

    [HttpPost("{id:guid}/publish")]
    public Task<IActionResult> Publish(Guid id, CancellationToken ct) =>
        Execute((store, actor) => store.Database.CreateExecutionStrategy().ExecuteAsync<IActionResult>(async () =>
        {
            store.ChangeTracker.Clear();
            await using var transaction = await store.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var campaign = await FindCampaign(store, id, ct);
            var now = clock.GetUtcNow();
            var budgetCap = configuration.GetValue<long?>("Campaigns:MaxBudgetCoins");
            if (budgetCap is null || campaign.BudgetCoins > budgetCap.Value)
                throw new InvalidOperationException("Publication requires a configured budget cap and a budget within that cap.");
            var authorized = await store.Set<CampaignContentAuthorization>().AnyAsync(
                x => x.SponsorId == campaign.SponsorId && x.Type == campaign.Type &&
                     x.ContentId == campaign.ContentId, ct);
            campaign.Publish(now, authorized && await IsEligible(store, campaign.Type, campaign.ContentId, now, ct));
            await Save(store, id, "Publish", actor, ct);
            await transaction.CommitAsync(ct);
            return Ok(campaign);
        }));

    [HttpGet("sponsors")]
    [AdminBrowserReadAttribute(AdminBrowserRead.Sponsors)]
    public Task<IActionResult> Sponsors(CancellationToken ct) =>
        Execute(async (store, _) => Ok(await store.Set<CampaignSponsor>().AsNoTracking()
            .OrderBy(x => x.Name).ThenBy(x => x.Id).ToArrayAsync(ct)));

    [HttpPost("sponsors")]
    public Task<IActionResult> CreateSponsor(SponsorRequest request, CancellationToken ct) =>
        Execute(async (store, actor) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name))
                throw new ArgumentException("Sponsor name is required.");
            var sponsor = new CampaignSponsor { Id = Guid.NewGuid(), Name = request.Name.Trim() };
            store.Add(sponsor);
            await Save(store, sponsor.Id, "CreateSponsor", actor, ct);
            return StatusCode(StatusCodes.Status201Created, sponsor);
        });

    [HttpPost("sponsors/{sponsorId:guid}/content-authorizations")]
    public Task<IActionResult> VerifyContent(Guid sponsorId, CampaignContentRequest request, CancellationToken ct) =>
        Execute(async (store, actor) =>
        {
            await RequireSponsor(store, sponsorId, ct);
            if (string.IsNullOrWhiteSpace(request.Reason))
                throw new ArgumentException("A verification reason is required.");
            if (!await IsEligible(store, request.Type, request.ContentId, clock.GetUtcNow(), ct))
                throw new InvalidOperationException("The linked content is ineligible or its type has no eligibility source.");
            var links = store.Set<CampaignContentAuthorization>();
            var existing = await links.FindAsync([sponsorId, request.Type, request.ContentId], ct);
            if (existing is not null)
                return Ok(existing);

            var link = new CampaignContentAuthorization
            {
                SponsorId = sponsorId,
                Type = request.Type,
                ContentId = request.ContentId,
                Reason = request.Reason.Trim(),
                VerifiedBy = actor,
                VerifiedAtUtc = clock.GetUtcNow()
            };
            links.Add(link);
            await Save(store, sponsorId, "VerifyContent", actor, ct);
            return StatusCode(StatusCodes.Status201Created, link);
        });

    private Task<IActionResult> Change(Guid id, string action, Action<Campaign> change, CancellationToken ct) =>
        Execute(async (store, actor) =>
        {
            var campaign = await FindCampaign(store, id, ct);
            change(campaign);
            await Save(store, id, action, actor, ct);
            return Ok(campaign);
        });

    private static async Task<Campaign> FindCampaign(WayhunterSharedDbContext store, Guid id, CancellationToken ct) =>
        await store.Set<Campaign>().SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new KeyNotFoundException("Campaign was not found.");

    private static async Task RequireSponsor(WayhunterSharedDbContext store, Guid id, CancellationToken ct)
    {
        if (!await store.Set<CampaignSponsor>().AnyAsync(x => x.Id == id, ct))
            throw new KeyNotFoundException("Sponsor was not found.");
    }

    private static Task<bool> IsEligible(WayhunterSharedDbContext store, CampaignType type, Guid id, DateTimeOffset now, CancellationToken ct) =>
        type switch
        {
            CampaignType.SponsoredGame => store.Games.AnyAsync(x => x.Id == id &&
                x.Status == GameStatus.Published && !x.IsFlaggedForReview &&
                x.SubmittedAtUtc.HasValue && x.ApprovedAtUtc <= now && x.ExpiresAtUtc > now &&
                x.Title != null && x.Title.Trim() != "", ct),
            CampaignType.SponsoredPlace => store.HunterSubmissions.AnyAsync(x => x.Id == id &&
                x.Status == HunterSubmissionStatus.Approved &&
                store.HunterReviewDecisions.Any(review => review.HunterSubmissionId == id &&
                    review.ResultingStatus == HunterSubmissionStatus.Approved), ct),
            _ => Task.FromResult(false)
        };

    private async Task Save(WayhunterSharedDbContext store, Guid id, string action, string actor, CancellationToken ct)
    {
        store.Add(new CampaignAdminAudit
        {
            Id = Guid.NewGuid(), RecordId = id, Action = action, Actor = actor, AtUtc = clock.GetUtcNow()
        });
        await store.SaveChangesAsync(ct);
    }

    private async Task<IActionResult> Execute(Func<WayhunterSharedDbContext, string, Task<IActionResult>> operation)
    {
        if (!TrustedIdentityAccessContract.TryResolveUserId(User, out var actor))
            return Unauthorized();
        if (db is null || !configuration.GetValue<bool>("Campaigns:EnableAdminManagement"))
            return Error(503, "campaign_management_unavailable", "Campaign management is unavailable.");
        try
        {
            return await operation(db, actor);
        }
        catch (ArgumentException ex)
        {
            return Error(400, "invalid_campaign_request", ex.Message);
        }
        catch (KeyNotFoundException ex)
        {
            return Error(404, "campaign_record_not_found", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Error(409, "campaign_state_conflict", ex.Message);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 })
        {
            return Error(409, "campaign_record_conflict", "The record already exists. Refresh and retry.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error(409, "campaign_concurrency_conflict", "The record changed. Refresh and retry.");
        }
    }

    private ObjectResult Error(int status, string code, string message) =>
        StatusCode(status, ApiErrorResponse.Create(code, message, HttpContext.TraceIdentifier));

    public sealed record CampaignRequest(CampaignType Type, Guid SponsorId, Guid ContentId,
        [StringLength(160)] string? TargetDistrict, long BudgetCoins, DateTimeOffset StartAtUtc, DateTimeOffset EndAtUtc)
    {
        public Campaign ToCampaign(Guid id) =>
            new(id, Type, SponsorId, ContentId, TargetDistrict, BudgetCoins, StartAtUtc, EndAtUtc);
    }

    public sealed record SponsorRequest([Required, StringLength(160)] string Name);
    public sealed record CampaignContentRequest(CampaignType Type, Guid ContentId,
        [Required, StringLength(1000)] string Reason);
}
