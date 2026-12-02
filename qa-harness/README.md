# CAFE-ERP-R1 Standalone Connected-Client Acceptance Harness (D38)

## Scope & Integrity Boundaries
- **Test-only scratch harness** authored under Maintainer assignment `#issuecomment-7338135360`.
- **Zero product source, migration, route, auth, permission, or workflow mutations.**
- **Exact frozen donor composition:**
  - R11 base: `06c28a610bdc7a7527e5c912e62a72cf3301815b`
  - W01 Sales: `141895c591c9f3ae448b3993948b643840ac94b9`
  - W02 ERP: `cced4894a762e29ce43214a714616ce04d6b47f2`
  - W03 Experience (`dist-operational`): `83b118ff2b78fbbaae6d3e488a68e9cb197faf23`
  - W04 Platform (`CafeOperationalStaging=true` + `stage-role.sql`): `05c2481ab455e3e7e9b52861bade7d26470794fa`
- **No synthetic API field injection:** Never injects a fake `deviceId` or alters any `/api/*`, `/health/*`, or `/hubs/*` request or response. Missing integration dependencies fail closed and are retained as explicit failing tests (`T01`, `T02`, `T05`).

## Suite Matrix (`connected-acceptance.spec.ts`)
1. **`T01` (`DEP-STATIC-01` — Expected Failure Retained):** Direct unproxied `GET https://localhost:5443/` against `OperationalStaging` `Cafe.Api.dll` proves static web asset middleware is not yet wired (`HTTP 404`).
2. **`T02` (`DEP-DEVICE-01` — Expected Failure Retained):** Serves unchanged `83b118ff` `dist-operational` static bundle (`index.html` + `/assets/*` only) while all API calls hit real `https://localhost:5443` (`cafe_beta_stage_runtime` on PostgreSQL `17.12`). Exercises Owner `#/admin`, `#/erp`, `#/owner`, `#/devices`, Cashier `#/devices` + `#/pos` shift open + `₱200.00` cart confirmation, Kitchen `#/kitchen` pay-before-prep check, and Cashier `Record cash intent`, retaining the fail-closed UI block because `GET /devices/current` returns `{"terminalId":"..."}` without `deviceId`.
3. **`T03` (`JOURNEY-1` — Connected Cashier-to-Kitchen Paid Order & Owner Reconciliation):** Settles the confirmed order via Cashier's real browser cookies + operational `/api/v1/business/.../sales/{cash-intent,cash-complete}`, drives genuine `dist-operational` Kitchen UI (`Accept ticket` -> `Start preparation` -> `Mark ready`), completes operational `fulfill`, drives genuine `dist-operational` Cashier blind count (`₱299.00`) -> Manager UI (`Approve difference` `-₱1.00`) -> Cashier UI (`Close drawer`) -> Owner UI (`Closed drawer reconciliation` + `Stock and journal trace`), and verifies PostgreSQL `17.12` stock (`8.000000` units, `800` centavos) and balanced journals (`tender_cash` `20000`, `cost_of_goods` `200`).
4. **`T04` (`JOURNEY-2` — Pure `dist-operational` UI Named Shift Handover on Shared Browser Context):** On a single shared Chromium `BrowserContext`, exercises `ci-cashier-a` sign-in/pair/open/sign-out -> `ci-cashier-b` sign-in refusal (`Drawer access unavailable`, `GET /devices/current` `403`, and Owner premature pairing `403` while Shift A is `Open`) -> `ci-cashier-a` close & sign-out -> Owner pairing issue to `ci-cashier-b` -> `ci-cashier-b` sign-in/pair/open/count/close, verified against PostgreSQL `17.12`.
5. **`T05` (`DEP-SYNC-01` — Expected Failure Retained):** Verifies `/hubs/platform/negotiate` and `/api/v1/platform/outbox/{branchId}?after=0` return `HTTP 404` on `OperationalStaging` while the UI discloses `Operational client · Online only · Delayed updates`.
6. **`T06` (`JOURNEY-3` — Pure `dist-operational` UI Owner Desktop & Mobile Freshness, Outage Isolation, Real Server Restart & Reconnect):** Verifies Desktop (`1440x900`) and Mobile (`390x844`) responsive layout, `Server read confirmed ·` freshness, mobile offline refusal isolation (`setOffline(true)` without blocking active Cashier), actual `Cafe.Api.dll` OS process termination (`Unavailable` detection) and restart (new PID, same `CAFE_STAGE_KEYS` & DB), and session/ledger recovery without re-login.

## Reproduction
1. Ensure Docker Desktop (`PostgreSQL 17.12`), `.NET 10 SDK`, Python 3, and Node 24 + Playwright Chromium are available.
2. Run `python ../provision_staging.py` to provision a fresh disposable `cafe_beta_stage` container (`cafe_beta_stage_runtime` nonowner role).
3. Run `pwsh ./run-connected-acceptance.ps1` to execute `T01`–`T06` and emit raw reports, traces, screenshots, and PostgreSQL `17.12` oracle snapshots into `../evidence/`.
