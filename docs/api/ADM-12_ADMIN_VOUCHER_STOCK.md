# ADM-12 Admin voucher stock

`GET /api/admin/coins-wallet/vouchers/stock?page=1&pageSize=20` returns
authoritative SQL stock counts for sample voucher offers. It requires an
active session with the existing `M6CoinsWalletAdministrator` policy and
the `CoinsWallet:EnableSqlVoucherRuntime` opt-in. The endpoint returns
`401` for anonymous callers, `403` for callers without the Admin role,
and `503 voucher_stock_unavailable` for authorized requests when the stock
reader is unavailable. Responses to authorized requests are non-cacheable.

The response contains `items`, `page`, `pageSize`, and `totalCount`.
Each item contains `offerId`, `offerCode`, `costCoins`,
`referenceValueLkr`, `isActive`, `validFromUtc`, `validUntilUtc`, and
`availableStock`. All offers are listed, including inactive and zero-stock
offers, ordered by offer code and then ID. Availability counts unassigned
units that have yet to expire. The offer's active flag and validity window
are separate from its stock count, as the existing mobile eligibility filter
also applies offer validity and wallet eligibility. Page sizes are limited
to 1–100. Invalid pagination returns `400`. The DTO contains aggregate
counts and offer metadata. Voucher codes, QR payloads, and private media
references stay in their existing protected flows.

This stock read uses existing tables and requires no migration.

## Admin-managed merchants and manual stock

Staff buy vouchers from the supplier manually. Wayhunter Admins create and
verify the supplier record, link an offer, and record the purchased stock.
The API makes no payment or supplier-network call. The merchant directory
uses the same existing Admin policy as stock.

| Method and route | Request and successful response |
|---|---|
| `GET /api/admin/coins-wallet/merchants` | Optional `page`, `pageSize`. Returns `200` and a page of merchant records. |
| `POST /api/admin/coins-wallet/merchants` | `{ "name": "…" }`. Returns `201` and the unverified merchant record. |
| `PUT /api/admin/coins-wallet/merchants/{merchantId}` | `{ "name": "…" }`. Returns `200` and the updated directory record. |
| `POST /api/admin/coins-wallet/merchants/{merchantId}/verify` | `{ "reason": "…" }`. Returns `200` and the verified merchant. |
| `GET /api/admin/coins-wallet/merchants/{merchantId}/offers` | Optional `page`, `pageSize`. Returns `200` and a page of offers for that merchant, including drafts and zero-stock offers. |
| `POST /api/admin/coins-wallet/merchants/{merchantId}/offers` | `{ "offerCode": "…", "validFromUtc": "…", "validUntilUtc": "…" }`. Returns `201` and an inactive, linked offer for a verified merchant. |
| `POST /api/admin/coins-wallet/merchants/{merchantId}/offers/{offerId}/verify` | `{ "reason": "…" }`. Returns `200` and activates the linked offer after the Admin confirms the offer and manually acquired stock. |

Pages have the same envelope as the stock read. Merchant items contain
`merchantId`, `name`, creation and latest edit actor/time, and verification
actor/time/reason. Merchant offer items contain `merchantId`, `offerId`,
`offerCode`, `validFromUtc`, `validUntilUtc`, `isActive`, `availableStock`,
creation actor/time, and verification actor/time/reason. Actors come from
the authenticated session. Replaying verification preserves the first
review decision. A linked offer stays inactive until verification, requires
available stock to activate, and uses the existing offer window for mobile
eligibility. Wrong merchant/offer pairs return `404`. Verification that
conflicts with the current state returns `409`. Invalid input returns
`400`. Anonymous and unauthorized callers receive `401` and `403`.

Record purchased stock using the existing
`POST /api/admin/coins-wallet/vouchers/inventory` operation with the new
`offerId`. Production stock intake uses an authorized protected media
reference and the existing voucher code protection. Existing sample offers
that have no merchant link keep their current behavior. Existing redemption,
issuance, and wallet rules continue to apply.

## Schema review and enablement

Keep `CoinsWallet:EnableAdminMerchantManagement` disabled until a reviewed
migration creates `AdminMerchants` and `AdminMerchantVoucherOffers`. The
merchant-management routes return `503` for authorized callers while the
store is disabled. Enable the new opt-in only with the existing
`CoinsWallet:EnableSqlVoucherRuntime` and trusted Admin identity settings.

The proposed schema is additive. The link table has one row per offer
and foreign keys to the merchant and the existing `SampleVoucherOffers`
row. Both new tables use SQL row versions. Verification metadata is stored
with the verified record, and offer verification updates the link and
activates the offer in one EF save. The proposal needs a DB Coordinator
review and a live SQL run against an isolated database after the schema is
available.
