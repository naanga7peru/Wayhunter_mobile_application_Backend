using Microsoft.EntityFrameworkCore;
using Wayhunter.Domain.Modules.IdentitySocial.Entities;
using Wayhunter.Infrastructure.Persistence.Models.IdentitySocial;

namespace Wayhunter.Infrastructure.Persistence.Configurations.IdentitySocial;

public static class AdminBrowserReadConfiguration
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<AdminBrowserReadGrant>(b =>
        {
            b.ToTable("AdminBrowserReadGrants", "dbo");
            b.HasKey(x => new { x.UserId, x.Permission, x.ResourceType, x.ResourceId });
            b.Property(x => x.UserId).HasMaxLength(256);
            b.Property(x => x.Permission).HasMaxLength(64).UseCollation("Latin1_General_100_BIN2");
            b.Property(x => x.ResourceType).HasMaxLength(32).UseCollation("Latin1_General_100_BIN2");
            b.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
        });
        model.Entity<AdminBrowserVoucherStockRead>(b =>
        {
            b.ToTable("AdminBrowserVoucherStockReads", "dbo");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.UserId).HasMaxLength(256);
            b.HasIndex(x => new { x.OfferId, x.ReadAtUtc });
        });
    }
}
