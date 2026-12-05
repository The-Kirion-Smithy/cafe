# M01 UX Evidence Manifest (E1 — Jane Independent Acceptance)

All screenshots below are stored directly in `docs/m01/evidence/screenshots/` at the exact candidate commit so Jane can inspect them without local host access.

## Responsive & Keyboard Accessibility Verification
- **Viewports verified (`overflow === false`):** Desktop (`1440×900`), Tablet (`834×1194`), Mobile (`390×844`).
- **Keyboard accessibility (`Tab` traversal):** Verified on `#/pos` (`keyboard-focus-pos.png`, `1440×900`); sequential `Tab` presses advance visible focus to `<a href="#/devices">Open device custody</a>` (`activeElement.tagName === "A"`).

## Screenshot & Integrity Manifest

| File | Route / Workspace | Role | Viewport | Bytes | SHA-256 |
|---|---|---|---|---:|---|
| `r2-credit-policy-ar.png` | `#/owner` (Approvals queue — Credit policy + AR) | `m01owner` | `1440×900` | 361,038 | `6252612702cf09c67c248001a9ac0e7460c3045ac53d9ba56deedf22bb5be905` |
| `r3-disbursement-date-guard.png` | `#/inventory` (Payables — Permitted-date guard) | `m01owner` | `1440×900` | 294,038 | `8f45d78d5247d3891f2afd7b64d586bae1833cf3b6b2b1de27f1cffd2d37aae7` |
| `c1-closed-period-guard.png` | `#/inventory` (Payables — Closed period `2026-12` guard) | `m01owner` | `1440×900` | 325,954 | `00bb73d1946edf23d4e71814a78b2da6df32f16b9e60146a11f7683c254b0d3a` |
| `r3-disbursement-recorded.png` | `#/inventory` (Payables — Recorded disbursement) | `m01owner` | `1440×900` | 252,498 | `c83841cc37a114a486678ed7ee7fb0c6caac0f4e293524b412cc5e088c949402` |
| `owner-approvals-tablet.png` | `#/owner` (Approvals queue) | `m01owner` | `834×1194` | 336,633 | `a0aca390d34d75397b0bf4380b5a9a86f6b1c6d5e7aeca6b996a97f541552dc0` |
| `owner-treasury-desktop.png` | `#/owner` (Treasury & refunds) | `m01owner` | `1440×900` | 111,909 | `56af8bdf4aa88584f93cf527be2443506cd8ff27729f0f28d115d8ebfb311358` |
| `owner-accounting-desktop.png` | `#/owner` (Accounting & close) | `m01owner` | `1440×900` | 117,408 | `ed38e33b362b92fa722d28d243dc383862639312e5fb1d42a54b70967660e0cd` |
| `pos-desktop.png` | `#/pos` (Point of sale) | `m01cashier` | `1440×900` | 89,989 | `c06dbf0ef55c50a502b183694186b6eced42a76f47d87842b5ece959e5b27e59` |
| `pos-mobile.png` | `#/pos` (Point of sale) | `m01cashier` | `390×844` | 61,416 | `b667c53dacbb9d3a3fbc4e13722787120d70ba48dddf9295e5ee32e8d73dc7ff` |
| `keyboard-focus-pos.png` | `#/pos` (`Tab` keyboard focus) | `m01cashier` | `1440×900` | 88,589 | `83799f0089ca6eb8e890517757ae59d865c010af386bc402ca453399dd27e265` |
| `kitchen-desktop.png` | `#/kitchen` (Kitchen display) | `m01kitchen` | `1440×900` | 53,348 | `cb6cf48b2b3fce28e763d552661ac0edbbcd5593103d49066d7281036a932a63` |
| `fulfillment-desktop.png` | `#/fulfillment` (Delivery & bookings) | `m01owner` | `1440×900` | 79,090 | `b1187b0cdfc0bf545406c7b61b6a61a158d397f82d48f75bd3225d73ca97ce09` |
| `inventory-desktop.png` | `#/erp` (Inventory & receiving) | `m01buyer` | `1440×900` | 298,184 | `f7d446a981186d3738ac9daeb4d410556df759d92357eaacde5591f79dbdceb3` |
| `inventory-mobile.png` | `#/erp` (Inventory & receiving) | `m01buyer` | `390×844` | 247,490 | `92b0bb48486c0c5e941363d575fb938cdb112e51f3ff2b1672bf3918bcb84dd8` |
| `reports-desktop.png` | `#/reports` (Financial reports) | `m01owner` | `1440×900` | 106,377 | `d4601250382aa58ebda3c98b0dcd703246e2fbf563ed97437afb0c54c7c20c83` |
| `people-desktop.png` | `#/people` (People & attendance) | `m01employee` | `1440×900` | 122,101 | `65c937a31192ddb32bb516f68d945f30c4c1624c30522d7dfdb350f16873f0e4` |
| `documents-desktop.png` | `#/documents` (Internal documents) | `m01owner` | `1440×900` | 122,259 | `70853619f8d94a91fee4c67ca4c1be34132f8bf13570c4733d8b549b8f263f3d` |
| `devices-desktop.png` | `#/devices` (Terminal custody) | `m01owner` | `1440×900` | 112,336 | `41183f7d1acd413d6f88add07a469fc0e3b9da9aa7350d18e8c9b86eab53ed59` |
| `iam-desktop.png` | `#/iam` (Users & roles) | `m01owner` | `1440×900` | 382,584 | `fb4ba1f897a2b96aba5463dbefb10b6150a6948d1fb1e30beef0d851a83c8a5b` |
| `owner-approvals-desktop.png` | `#/owner` (Branch access view) | `m01owner` | `1440×900` | 39,231 | `f09ae6dc5aaa1b861e4281963e7a39c3c0ea4b73cb5cd818bd474aa7881f1a10` |
