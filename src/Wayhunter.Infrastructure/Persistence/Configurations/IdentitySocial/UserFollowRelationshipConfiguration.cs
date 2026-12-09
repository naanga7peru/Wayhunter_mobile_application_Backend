using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;

namespace Wayhunter.Infrastructure.Persistence.Configurations.IdentitySocial;

public sealed class UserFollowRelationshipConfiguration
    : IEntityTypeConfiguration<UserFollowRelationship>
{
    public void Configure(EntityTypeBuilder<UserFollowRelationship> builder)
    {
        builder.ToTable("UserFollowRelationships", table =>
        {
            table.HasCheckConstraint("CK_UserFollowRelationships_NoSelfFollow",
                "[FollowerUserId] <> [FollowedUserId]");
            table.HasCheckConstraint("CK_UserFollowRelationships_DecisionOrder",
                "[AcceptedAtUtc] IS NULL OR [AcceptedAtUtc] >= [RequestedAtUtc]");
        });
        builder.HasKey(x => new { x.FollowerUserId, x.FollowedUserId });
        builder.Property(x => x.FollowerUserId).HasMaxLength(256);
        builder.Property(x => x.FollowedUserId).HasMaxLength(256);
        builder.HasOne<UserAccount>().WithMany()
            .HasForeignKey(x => x.FollowerUserId).OnDelete(DeleteBehavior.NoAction);
        builder.HasOne<UserAccount>().WithMany()
            .HasForeignKey(x => x.FollowedUserId).OnDelete(DeleteBehavior.NoAction);
        builder.HasIndex(x => new { x.FollowedUserId, x.FollowerUserId });
    }
}
