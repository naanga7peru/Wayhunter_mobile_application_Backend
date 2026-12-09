using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Infrastructure.Persistence.Configurations.IdentitySocial;

public sealed class UserModerationAuditConfiguration : IEntityTypeConfiguration<UserModerationAuditRow>
{
    public void Configure(EntityTypeBuilder<UserModerationAuditRow> builder)
    {
        builder.ToTable("UserModerationAudit", "dbo");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ActorUserId).HasMaxLength(256).IsRequired();
        builder.Property(x => x.TargetUserId).HasMaxLength(256).IsRequired();
        builder.Property(x => x.Action).HasMaxLength(16).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnType("datetimeoffset").IsRequired();
        builder.HasIndex(x => new { x.TargetUserId, x.OccurredAtUtc });
    }
}
