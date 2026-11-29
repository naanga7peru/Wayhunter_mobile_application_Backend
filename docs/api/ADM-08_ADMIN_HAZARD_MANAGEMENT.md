# ADM-08 Admin Hazard Management API

## Routes

| Method and route | Result | Permission |
|---|---|---|
| `GET /api/admin/hazards?page=1&pageSize=20&status=Reported` | `{ items, page, pageSize, totalCount }`; stable order is newest `reportedAtUtc` first, then `hazardId` ascending. `status` is optional. `pageSize` is 1–100. Returns 503 after authorization when `TripSafety:EnableSqlPersistence` is false or missing. | Authenticated active session with server-resolved Admin role. |
| `GET /api/admin/hazards/{hazardId}` | One hazard review DTO; 404 if absent. Returns 503 after authorization when `TripSafety:EnableSqlPersistence` is false or missing. | Authenticated active session with server-resolved Admin role. |
| `POST /api/admin/hazards/{hazardId}/verify` | Existing Verify workflow; reviewer and verification timestamp are retained. | Existing trusted Admin role authorization. |
| `POST /api/admin/hazards/{hazardId}/resolve` | Existing Resolve workflow; request is `{ "reason": "..." }`; reviewer, reason, and resolution timestamp are retained. | Existing trusted Admin role authorization. |

All Admin read responses set `Cache-Control: no-store`. DTOs expose `hasPhotoEvidence`, never `photoAssetReference`, storage keys, or public evidence URLs. Hazard detail provides review metadata, not the media bytes. No authorized private hazard-media retrieval adapter exists in this checkout; protected retrieval needs a reviewed media-provider and authorization contract before it can be added.

## Audit and M3 behavior

Review state reuses the existing hazard SQL columns (`Status`, `VerifiedByUserId`, `VerifiedAtUtc`, `ResolvedByUserId`, `ResolvedAtUtc`, `ResolutionReason`); no schema change is introduced. The existing mobile report and route-scoped warning routes remain unchanged. A warning remains eligible only for a planned route within 1 km and before `ReportedAtUtc + 24 hours`.
