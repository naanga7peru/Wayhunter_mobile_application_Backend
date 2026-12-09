namespace Wayhunter.Api.Authorization;

public enum AdminBrowserRead
{
    Hazards, Hazard, HazardPhoto, Merchants, MerchantOffers, VoucherStock, Campaigns, Campaign, Sponsors,
    HunterQueue, HunterEvidence, Advertisements, Advertisement, CoinOperations, CoinRules, CoinReconciliation, RedemptionQueue,
    Users, Places, Place, GameQueue, GameStageProofs, GameCompletions, NotificationHistory, NotificationSummary, OwnAudit, DashboardRegistrations, DashboardPlannedTrips, Trips, SafetySessions, SafetySession, GameCreatorPicture, GameLeaderboard, GameInventory
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class AdminBrowserReadAttribute(AdminBrowserRead operation) : Attribute
{
    public AdminBrowserRead Operation { get; } = operation;
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AdminBrowserWriteAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}
