namespace Wayhunter.Api.Authorization;

public enum AdminBrowserRead
{
    Hazards, Hazard, Merchants, MerchantOffers, VoucherStock, Campaigns, Campaign, Sponsors,
    HunterQueue, Advertisements, Advertisement, CoinOperations, CoinRules, CoinReconciliation, RedemptionQueue,
    Users, Places, Place, GameQueue, NotificationHistory, NotificationSummary, OwnAudit, DashboardRegistrations, DashboardPlannedTrips, Trips, SafetySessions, SafetySession,
    DashboardTripActivityByDistrict
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class AdminBrowserReadAttribute(AdminBrowserRead operation) : Attribute
{
    public AdminBrowserRead Operation { get; } = operation;
}
