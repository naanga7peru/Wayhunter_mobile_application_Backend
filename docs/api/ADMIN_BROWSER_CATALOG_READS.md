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

## Scoped administrative directories and own audit

| GET | Browser permission | Required scope |
| --- | --- | --- |
| /api/admin/users | users.directory.read | user, exact account GUID |
| /api/admin/places/published and /{placeId} | places.published.read | place, exact approved Hunter submission with an approval decision |
| /api/admin/games/reviews/creation-queue | games.creation-queue.read | game, exact pending creation submission |
| /api/admin/notifications/schedules and /{jobId}/summary | notifications.summary.read | notificationJob, exact job created by the signed-in Admin |
| /api/admin/settings/audit/own | settings.audit.own.read | Explicit zero-GUID module grant. SQL also filters audit rows to the signed-in actor. |

The Users projection contains identifier, display name, status, verification and creation time. The Places projection contains the name, district and publication state. Games exposes the creation submission and a review flag, while the legacy review controller stays feature-gated. Notification reads use the existing same-actor SQL summary and do not start a delivery worker. Settings projects timestamps and action labels from existing voucher stock read audits.

Settings configuration administration, session inventory, general audit searching and Games proof review require separate protected projections.

## Audited Trip and Group Trip reads

| GET | Browser permission | Resource grants |
| --- | --- | --- |
| /api/admin/trips | trips.directory.read | exact trip |
| /api/admin/trips?tripId={tripId} | trips.directory.read | exact requested trip |
| /api/admin/safety/sessions | group-trips.safety.read | exact trip and its exact tripSession |
| /api/admin/safety/trips/{tripPlanId}/sessions/{sessionId} | group-trips.safety.read | exact trip and exact session belonging to it |

Apply the isolated schema script `src/Wayhunter.Infrastructure/Persistence/Migrations/AdminAuditedTripReads.sql` with `sqlcmd -b -I` after checking the target database and confirming the existing browser grants and trip tables. The script installs the two audit tables, the two read procedures and the `WayhunterAdminTripReadRuntime` database role. It leaves EF entity tables and the migration snapshot untouched. Assign only the trusted application principal to the new role after review. The role grants EXECUTE on these procedures and denies direct audit-table access. The application still needs its existing identity and browser-session permissions.

Enable `AdminBrowserAuth:EnableAuditedTripReads` alongside the existing catalog flag only after schema and role verification. A disabled feature or missing procedure withholds the response. Within the browser middleware's serializable transaction, the procedures recheck non-revoked, unexpired exact grants, filter before totals and pagination, and persist audit rows for the records actually returned. The buffered result is sent only after transaction commit. The procedures trust the application principal to bind the verified actor from the authenticated cookie.

Trips return planned calendar dates and stop counts. The current Trips mapping has no creation timestamp. Group Trips return session timestamps, status, and a count of active trip memberships, which is distinct from attendance. Both projections omit identities, invitation data, and coordinates. Historical tracks, destinations, participant identities, and raw evidence require separate approved visibility contracts.

## ADM-02 registration analytics

`GET /api/admin/dashboard/registrations?days=7` returns daily UTC counts for accounts
covered by the browser Admin's active exact `users.directory.read` grants.
Pass exactly one `days` parameter with a value of `7`, `30`, or `90`.
An authorized range without registrations contains zero-count buckets.

The development server requires `AdminBrowserAuth:DashboardAnalyticsLocalDbInstance`
to be set to `WayhunterADM01Private`. Its existing shared DbContext connection must
point to `(localdb)\WayhunterADM01Private` and the exact disposable catalog
`Wayhunter_Test_AdminBrowserCatalog_Admin7`, with Windows Integrated Security.
The analytics route withholds its response before opening SQL if the environment or
target fails validation. Browser cookie, exact origin, and active Admin checks apply.

## ADM-02 audited planned trips

`GET /api/admin/dashboard/planned-trips?days=90&window=upcoming` accepts exactly
one `days` (7, 30, 90) and one `window` (upcoming or previous). Upcoming starts
at the current UTC date. Previous ends before that date. Date windows include
their start and exclude their end, and one bucket represents one calendar day.
Counts include saved draft plans at their actual `Trips.StartDate`. Cancelled
and unknown statuses are excluded. This series represents planned start dates.

The development target and configuration are the same as for registration
analytics. Enable the existing audited-trip switch and install
`AdminAuditedPlannedTripAnalytics.sql` with `sqlcmd -b -I`, the exact private
instance and catalog, and `-v ExpectedInstance=...` from that instance's
verified pipe name. The script adds only the procedure and its EXECUTE grant
on the existing runtime role. Removing the new procedure after disabling use
of the endpoint reverses the DDL. Retain successfully committed audit rows.

The browser middleware checks HTTPS origin, session cookie and active Admin
role. The procedure locks and rechecks the actor's exact trip grants and writes
one existing `ListTrips` audit row per counted trip. The middleware sends only
calendar buckets and counts after the serializable transaction commits.
The endpoint denies actors without scope, returns zeros for an empty authorized
window, and withholds analytics when required auditing fails.
Run `tests/VerifyAdminAuditedPlannedTripAnalytics.ps1 -Actor <demo Admin GUID>`
against idle development clients. Its working grant changes and audit rows
are rolled back.

District activity remains gated. The Trips schema and domain object lack a
canonical trip-level district. Hunter evidence and published places, campaign
targets and notification audiences describe different entities. A future
approved projection needs a defined authoritative business source, canonical
district codes and a missing-data policy. District reporting also requires
fixed non-overlapping windows, suppression below five, complementary
suppression, and rejection of every filter or total that enables reconstruction.

## Coins Wallet voucher approvals

The Admin voucher queue is `GET /api/admin/coins-wallet/vouchers/requests`.
It returns all pending requests only when the signed-in active Admin has the
explicit zero-GUID module grant `redemptions.queue.read`. Granting one
`voucherRequest` resource exposes only that request. Approval, rejection and
issuance use the existing bearer-protected POST routes under
`/api/admin/coins-wallet/vouchers/requests/{requestId}`. The opt-in browser
bridge accepts only `approve`, `reject` and `issue` POST actions, and requires
the separate `redemptions.request.write` zero-GUID module grant, active Admin
role, HTTPS, same-origin checks, the secure browser session cookie and CSRF
token. `AdminBrowserAuth:EnableVoucherWrites` must also be enabled. Existing
SQL voucher services retain the reservation, one-time debit, release and
issuance behavior; this bridge does not change those rules.

Before enabling browser auth, apply the existing shared-database migrations
and run `scripts/grant_admin_voucher_browser_access.sql` after replacing its
Admin user ID with the verified SQL `Users.UserId`. The script verifies that
the account has an active Admin role assignment and inserts only the two
voucher module grants. It is idempotent; revoke by setting `RevokedAtUtc` on
those exact grant rows. Do not use a display email as the grant key.

Configure `Identity:EnableSharedAuthentication=true`,
`Identity:AdministratorRole=Admin`, `AdminBrowserAuth:Enabled=true`,
`AdminBrowserAuth:EnableCatalogReads=true`,
`AdminBrowserAuth:EnableVoucherWrites=true`, and an exact HTTPS frontend origin
in `AdminBrowserAuth:AllowedOrigins`. The Angular app and its API proxy must be
served over HTTPS; the secure `__Host-` cookies are intentionally rejected on
HTTP. Keep the existing bearer-token flow for non-browser clients. Verify the
database target and Admin role before granting access.
