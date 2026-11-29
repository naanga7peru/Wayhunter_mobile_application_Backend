namespace Wayhunter.Api.Authorization;

public enum AdminBrowserRead
{
    Hazards, Hazard, Merchants, MerchantOffers, VoucherStock, Campaigns, Campaign, Sponsors
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class AdminBrowserReadAttribute(AdminBrowserRead operation) : Attribute
{
    public AdminBrowserRead Operation { get; } = operation;
}
