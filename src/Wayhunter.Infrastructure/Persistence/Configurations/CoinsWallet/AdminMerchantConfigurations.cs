using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Wayhunter.Infrastructure.Persistence.Models.CoinsWallet;

namespace Wayhunter.Infrastructure.Persistence.Configurations.CoinsWallet;

public sealed class AdminMerchantRowConfiguration : IEntityTypeConfiguration<AdminMerchantRow>
{
    public void Configure(EntityTypeBuilder<AdminMerchantRow> b)
    {
        b.ToTable("AdminMerchants");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(160).IsRequired();
        b.Property(x => x.CreatedByAdminUserId).HasMaxLength(256).IsRequired();
        b.Property(x => x.UpdatedByAdminUserId).HasMaxLength(256).IsRequired();
        b.Property(x => x.VerifiedByAdminUserId).HasMaxLength(256);
        b.Property(x => x.VerificationReason).HasMaxLength(1000);
        b.Property(x => x.RowVersion).IsRowVersion();
    }
}

public sealed class AdminMerchantVoucherOfferRowConfiguration : IEntityTypeConfiguration<AdminMerchantVoucherOfferRow>
{
    public void Configure(EntityTypeBuilder<AdminMerchantVoucherOfferRow> b)
    {
        b.ToTable("AdminMerchantVoucherOffers");
        b.HasKey(x => x.OfferId);
        b.Property(x => x.OfferId).ValueGeneratedNever();
        b.HasOne(x => x.Offer).WithOne()
            .HasForeignKey<AdminMerchantVoucherOfferRow>(x => x.OfferId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<AdminMerchantRow>().WithMany()
            .HasForeignKey(x => x.MerchantId).OnDelete(DeleteBehavior.NoAction);
        b.Property(x => x.CreatedByAdminUserId).HasMaxLength(256).IsRequired();
        b.Property(x => x.VerifiedByAdminUserId).HasMaxLength(256);
        b.Property(x => x.VerificationReason).HasMaxLength(1000);
        b.Property(x => x.RowVersion).IsRowVersion();
    }
}
