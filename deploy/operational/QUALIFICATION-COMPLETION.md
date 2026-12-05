# R1 immutable artifact: focused qualification completion

2026-12-06 Asia/Manila. This addendum updates Kurt's handoff and the three deferred checks in the sealed package's `QUALIFICATION.md`. The original private ZIP, OCI archives, manifests, SHA-256 checksums, and image digests are unchanged. Accepted application source remains `f2dc29bdaab4d33537ed19a1a53039b7be580451`. Release-only PR #53 remains draft and unmerged.

**Exact artifact:** App OCI archive SHA-256 `4f20db2fd2edb3022357450674b0ac6108a95673de802f79b9800c18673164f7`, loaded image digest `sha256:549b933a7e35d4cbfd626790deaf906f908cce6bbfc4dab54d154145ee747fc2` (`linux/amd64`, UID 1654). PostgreSQL 17 OCI archive SHA-256 `9cdd2cd0dd1c55a30980076ba5aadf49477c3faca62eb3b0e7c0e574cd290469`, loaded digest `sha256:b9c93d8ee753f9f212e026e610d2711ed7b6c17c059e227c0c7456c0199ea6ff` (`linux/amd64`). These hashes were recomputed from the existing archives before qualification. All tests used disposable synthetic data and the existing image; no rebuild.

## 1. Device enrollment and current-device authority — PASS

On operational HTTPS, the accepted synthetic M01 owner and cashier logged in as distinct named users. An active old cashier device was revoked in the isolated fixture. A fresh unpaired cashier request to `/api/v1/platform/branches/{branch}/devices/current` returned 403. The owner issued a one-time code (200), cashier paired it (204), and current-device returned 200 with the exact issued device and assigned terminal. Revoking that same device returned 204; its previously paired cashier cookie then returned 403. No qualification terminal fallback was enabled.

```text
DEVICE: owner login 200; cashier login 200; unpaired current 403; issue 200; pair 204; current 200 with terminal/device match; revoke 204; revoked current 403
```

The first script attempt used the anonymous CSRF token after login and correctly received `400 csrf_invalid` on revoke. The script refreshed CSRF after authentication; the full result above passed. No application change was made.

## 2. Paid POS → kitchen → cashier handoff — PASS

The upgraded fixture's named cashier paired a new current device, opened a shift through the operational SPA, confirmed one M01 Espresso order, recorded and confirmed cash payment, and the named kitchen user accepted, prepared and marked the paid ticket ready. The cashier fulfilled that same sale. SQL reconciliation compared before and after stock, orders and journals and checked the sale's journal lines.

```text
BEFORE 910.000000|0.000000|86450;24;4
DEVICE current=200
SHIFT open
ORDER confirmed
PAYMENT completed
KITCHEN accepted prepared ready
HANDOFF fulfilled
AFTER 892.000000|0.000000|84740;26;5;Fulfilled;1;0;18210|18210
RECONCILIATION stock -18g/-1710c; orders +1 Fulfilled; journals +2; COGS 1; unbalanced 0; sale lines balanced
```

Columns in the first and second stock tuples are quantity in grams, reserved grams, and stock value in centavos. The next values are total journal and order counts; `Fulfilled`, one COGS journal for the new sale, zero unbalanced journals, and equal debit/credit sale lines follow in the after row. This is one focused synthetic transaction, not a full-day or physical printer qualification.

## 3. Populated compatible-baseline upgrade to migration 61 — PASS

The preserved synthetic M01 checkpoint dump (`m01-online-checkpoint-20261205-2105.dump`, SHA-256 `59cded24ee6d378885219ceb287abc16092f628b389c09586af2bc4027a47403`) was restored into a new isolated PostgreSQL 17 database. Its baseline contained 59 applied migrations, one branch, six named users, four orders, 24 journals, nonzero stock and zero unbalanced journals. The **same loaded app image** ran `--migrate`, applying `20261206000100_RecoveryReactivation` and `20261206000200_RecoveryApprovalAuthentication`. Before any new sale, lineage counts, branch ID digest, stock quantity and value, and journal balance were identical. The accepted exact operational grants were reapplied; `--verify-operational-db` exited 0 under `cafe_operational_runtime`, HTTPS readiness returned 200, and the grant verifier again exited 0 after the paid transaction.

```text
baseline:   59|1|6|4|24|12910.000000|206540|0|c7ce89785cfd78d1b9d4495cc4391d1c
upgraded:   61|1|6|4|24|12910.000000|206540|0|c7ce89785cfd78d1b9d4495cc4391d1c
post-sale:  61|1|6|5|26|12892.000000|204830|0|c7ce89785cfd78d1b9d4495cc4391d1c
runtime:    sha256:549b933a7e35d4cbfd626790deaf906f908cce6bbfc4dab54d154145ee747fc2 running
readiness:  200
```

Tuple order: migration count, branch count, user count, order count, journal count, total stock quantity, total stock value in centavos, unbalanced journal count, MD5 of sorted branch IDs. The post-sale stock and journal changes are exactly the transaction in check 2. No down migration or source database mutation occurred.

## Kurt handoff and remaining boundary

Use the **unchanged** private four-part `cafe-r1-f2dc29bdaab4-handoff-v2.zip` and its SHA-256 `8a3fe704ee7cb482049137330ec03d9befaf456f7174a5da4bc7a213d270a94d`, following the existing #40 receipt. This addendum supersedes only the three artifact deferrals named above. The package `README.md`, `manifest.json`, `SHA256SUMS`, Compose file, env templates, database grants, and recovery runbook remain the installation authority. Deploy by verified OCI digest only. Kurt's actual host compatibility, trusted TLS, external SSD mount, separate production key custody, physical device/printer, field UAT and Track Y stage work require their existing separate authority. No production deployment or promotion is authorized here. BETA/production HOLD remains.

CI was not dispatched for this continuation; no CI pass is claimed. Build-time npm audit (zero vulnerabilities) and NuGet audit are recorded in the original build log; no new scan was run. M01 acceptance remains closed. The existing local `.release-lab` directory contains synthetic credentials, keys and PFX; an automatic approval review blocked its deletion. No alternate cleanup was attempted. It is not in this addendum, the sealed archives, or the private handoff. Its cleanup remains unresolved pending an explicitly permitted procedure.
