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

Merchant ownership, merchant-to-offer linkage, and merchant verification
require an approved ownership and schema contract. Existing stock intake,
redemption, and issuance keep their current API contracts. This read uses
existing tables and requires no migration.
