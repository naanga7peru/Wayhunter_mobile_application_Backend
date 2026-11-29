using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Entities;
using Wayhunter.Domain.Modules.HomeAdsAnalytics.Enums;

namespace Wayhunter.Infrastructure.Persistence.Configurations.HomeAdsAnalytics;

public sealed class CampaignConfiguration : IEntityTypeConfiguration<Campaign>
{
    public void Configure(EntityTypeBuilder<Campaign> builder)
    {
        builder.ToTable("AdminCampaigns");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Type);
        builder.Property(x => x.ContentId);
        builder.Property(x => x.SponsorId);
        builder.Property(x => x.TargetDistrict).HasMaxLength(160);
        builder.Property(x => x.BudgetCoins);
        builder.Property(x => x.StartAtUtc);
        builder.Property(x => x.EndAtUtc);
        builder.Property<byte[]>("RowVersion").IsRowVersion();
        builder.HasOne<CampaignSponsor>().WithMany().HasForeignKey(x => x.SponsorId)
            .OnDelete(DeleteBehavior.NoAction);
    }

    public static void ConfigureSupportingTables(ModelBuilder model)
    {
        model.Entity<CampaignSponsor>(b =>
        {
            b.ToTable("CampaignSponsors");
            b.Property(x => x.Name).HasMaxLength(160).IsRequired();
        });
        model.Entity<CampaignContentAuthorization>(b =>
        {
            b.ToTable("CampaignContentAuthorizations");
            b.HasKey(x => new { x.SponsorId, x.Type, x.ContentId });
            b.HasOne<CampaignSponsor>().WithMany().HasForeignKey(x => x.SponsorId)
                .OnDelete(DeleteBehavior.NoAction);
            b.Property(x => x.VerifiedBy).HasMaxLength(256).IsRequired();
            b.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        });
        model.Entity<CampaignAdminAudit>(b =>
        {
            b.ToTable("CampaignAdminAudits");
            b.Property(x => x.Action).HasMaxLength(40).IsRequired();
            b.Property(x => x.Actor).HasMaxLength(256).IsRequired();
            b.HasIndex(x => new { x.RecordId, x.AtUtc });
        });
    }
}

public sealed class CampaignSponsor
{
    public Guid Id { get; init; }
    public required string Name { get; set; }
}

public sealed class CampaignContentAuthorization
{
    public Guid SponsorId { get; init; }
    public CampaignType Type { get; init; }
    public Guid ContentId { get; init; }
    public required string Reason { get; init; }
    public required string VerifiedBy { get; init; }
    public DateTimeOffset VerifiedAtUtc { get; init; }
}

public sealed class CampaignAdminAudit
{
    public Guid Id { get; init; }
    public Guid RecordId { get; init; }
    public required string Action { get; init; }
    public required string Actor { get; init; }
    public DateTimeOffset AtUtc { get; init; }
}
