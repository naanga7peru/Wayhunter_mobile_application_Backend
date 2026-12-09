using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.Models.Games;

namespace Wayhunter.Infrastructure.Persistence.Configurations.Games;

public sealed class GameCreatorPictureRowConfiguration : IEntityTypeConfiguration<GameCreatorPictureRow>
{
    public void Configure(EntityTypeBuilder<GameCreatorPictureRow> b)
    {
        b.ToTable("GameCreatorPictures", t => {
            t.HasCheckConstraint("CK_GameCreatorPictures_State", "([VerificationStatus] = 0 AND [ProviderAssetIdHash] IS NULL AND [PrivateMediaReference] IS NULL AND [VerifiedAtUtc] IS NULL) OR ([VerificationStatus] = 1 AND [ProviderAssetIdHash] IS NOT NULL AND [PrivateMediaReference] IS NOT NULL AND [VerifiedAtUtc] IS NOT NULL)");
            t.HasCheckConstraint("CK_GameCreatorPictures_Expiry", "[ExpiresAtUtc] > [CreatedAtUtc] AND ([VerifiedAtUtc] IS NULL OR ([VerifiedAtUtc] >= [CreatedAtUtc] AND [VerifiedAtUtc] < [ExpiresAtUtc]))");
        });
        b.HasKey(x => x.MediaId);
        b.Property(x => x.MediaId).ValueGeneratedNever();
        b.Property(x => x.CreatorUserId).HasMaxLength(256).IsRequired();
        b.Property(x => x.ProviderAssetIdHash).HasMaxLength(64).IsUnicode(false);
        b.Property(x => x.PrivateMediaReference).HasMaxLength(2048);
        b.HasIndex(x => x.ReservationId).IsUnique().HasDatabaseName("UX_GameCreatorPictures_Reservation");
        b.HasIndex(x => x.ProviderAssetIdHash).IsUnique().HasFilter("[ProviderAssetIdHash] IS NOT NULL").HasDatabaseName("UX_GameCreatorPictures_ProviderAsset");
        b.HasIndex(x => new { x.GameId, x.StepNumber }).HasDatabaseName("IX_GameCreatorPictures_Stage");
        b.HasOne<GameStepRow>().WithMany().HasForeignKey(x => new { x.GameId, x.StepNumber }).HasPrincipalKey(x => new { x.GameId, x.StepNumber }).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.CreatorUserId).OnDelete(DeleteBehavior.NoAction);
    }
}
