# ADM-14 Admin campaigns

The API uses the existing M7 Admin policy and trusted session identity.
Campaign management is disabled by default. Enable
`Campaigns:EnableAdminManagement` with shared identity and SQL persistence
after applying the reviewed schema. Set `Campaigns:MaxBudgetCoins` to the
approved Coins budget cap before publishing.

All routes use the base path `/api/admin/campaigns`.

| Route | Request and response |
|---|---|
| GET | Optional `page` and `pageSize`. Returns items, page, pageSize and totalCount. |
| POST | Campaign draft. Returns 201 and the created draft. |
| GET /{id} | Returns the campaign and current status. |
| PUT /{id} | Campaign draft. Returns the edited draft. |
| POST /{id}/schedule | Schedules a draft with a future start. |
| POST /{id}/publish | Publishes an eligible, authorized campaign within the configured budget cap. |
| POST /{id}/unpublish | Pauses a published campaign. |
| POST /{id}/archive | Archives the campaign. |
| GET /sponsors | Returns existing sponsor IDs and names. |
| POST /sponsors | Accepts `name`. Returns 201 and the new sponsor. |
| POST /sponsors/{sponsorId}/content-authorizations | Accepts `type`, `contentId`, and `reason`. Returns the verified link, actor and time. |

Campaign drafts accept `type`, `sponsorId`, `contentId`, optional
`targetDistrict`, `budgetCoins`, `startAtUtc` and `endAtUtc`.
Status values are Draft (0), Scheduled (1), Published (2), Paused (3)
and Archived (4). Types are SponsoredGame (1), SponsoredPlace (2),
SponsoredMission (3) and DistrictPass (4). Mission and DistrictPass can
be drafted. Publish requires an authoritative eligibility source. The
current sources cover published, approved, unexpired, unflagged games and
approved Hunter places with a recorded approval.

The link attests to a sponsor's authorization to promote the named
content. Publication rechecks the exact sponsor, type and content ID
and the current approved content state. Writes persist authenticated
actor, operation and UTC time. Main failures are 400 for validation,
401/403 for authentication/authorization, 404 for missing records,
409 for state conflicts and 503 for disabled management.
