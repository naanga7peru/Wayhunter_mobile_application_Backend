# Admin browser catalog reads

An HTTPS browser session from an exact configured same-origin deployment
may use the eight GET routes below. The server checks persisted session
and Admin role state on each browser request. Every returned resource
must be covered by an active SQL grant for the authenticated actor. Requests
with an Authorization header follow the existing bearer pipeline.

| GET route | Permission | Grant resource type and ID |
|---|---|---|
| /api/admin/hazards | hazards.read | hazard, exact report ID |
| /api/admin/hazards/{hazardId} | hazards.read | hazard, exact requested report ID |
| /api/admin/coins-wallet/merchants | merchants.read | merchant, exact merchant ID |
| /api/admin/coins-wallet/merchants/{merchantId}/offers | merchants.read | merchant for the requested merchant plus merchantOffer for each linked offer |
| /api/admin/coins-wallet/vouchers/stock | vouchers.stock.read | module with zero GUID and voucherOffer for every returned offer |
| /api/admin/campaigns | campaigns.read | campaign, exact campaign ID |
| /api/admin/campaigns/{id} | campaigns.read | campaign, exact requested campaign ID |
| /api/admin/campaigns/sponsors | sponsors.read | sponsor, exact sponsor ID |

Catalog filtering precedes pagination and totals. The hazard queue omits
reporter IDs and coordinates and suppresses free-text descriptions. The
exact-report detail returns the existing detail DTO. Stock accepts an
optional exact offerId, uses the existing stock availability predicate,
and saves one audit row per returned offer before the SQL transaction
commits. Browser catalog requests do not authorize module writes.

Set AdminBrowserAuth:Enabled, AdminBrowserAuth:AllowedOrigins and
AdminBrowserAuth:EnableCatalogReads for the authorized HTTPS host.
Enable the existing identity SQL and applicable module settings
TripSafety:EnableSqlPersistence,
CoinsWallet:EnableSqlVoucherRuntime,
CoinsWallet:EnableAdminMerchantManagement and Campaigns:EnableAdminManagement.

The migration creates dbo.AdminBrowserReadGrants and
dbo.AdminBrowserVoucherStockReads. Grant IDs are provisioned by the
database operator through the approved administrative process. There
is no browser grant-management route. The schema was designed from
the approved requirements and compatibility with the earlier,
unavailable prototype SQL is unverified.

The opt-in voucher acceptance test requires the existing isolated
Wayhunter_Test_AdminBrowserCatalog database on (localdb)\MSSQLLocalDB
with Windows Integrated Security and the reviewed migrations applied.
Set WAYHUNTER_ADMIN_BROWSER_TEST_SQL_CONNECTION only for the test run.
The test writes uniquely identified fixtures and audits to that catalog.
