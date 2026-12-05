# R1 release artifact qualification — 2026-12-06 Manila

Accepted application source: `f2dc29bdaab4d33537ed19a1a53039b7be580451`. Isolated checkout was clean before the release delta. Executor: authenticated GitHub CLI `Kirch-Nairu`; local Docker 29.8.1 Linux/amd64, .NET SDK 10.0.401, Node 24.22.1, npm 11.10.1. Destination host architecture and configuration are unverified.

## Passed on this exact image

- Docker build with digest pinned Node 24, .NET SDK 10, and ASP.NET runtime 10 succeeded. `npm ci`, `npm audit` found 0 vulnerabilities; operational Vite build and `.cafe-operational-bundle` marker succeeded; `dotnet publish -p:CafeOperational=true` succeeded. Build log is in the handoff bundle. No untracked lab files existed at build time.
- OCI archive created from the built Docker image without a rebuild. `docker load -i` loaded the archive; running by OCI manifest digest found the operational marker and no ordinary marker. PostgreSQL 17 archive likewise loaded by its manifest digest.
- Disposable isolated PostgreSQL 17 clean install by the built image reached exactly 61 migrations. Separate `cafe_migrator`, `cafe_operational_runtime`, and `cafe_backup` roles were used. Generated SQL from the accepted `render-grants.py` applied; `--verify-operational-db` exited 0 under the runtime role and exact embedded privilege policy.
- HTTPS runtime returned `200` for `/health/ready` and `/`, and wrong Host returned `400`. It used a one day local development PFX only.
- The same loaded OCI digest performed one time synthetic owner bootstrap; HTTPS CSRF token, named `lab-owner` login, and authenticated session each returned `200` using cookie custody. Synthetic credentials and cookies are excluded from the bundle.
- Synthetic branch row was backed up with `cafe_backup`, restored into a new `cafe_restore` database, and verified present. Restore recorded an event and revoked runtime CONNECT (`false`). Independent lab ECDSA P-256 key signed approval. `release` verified it, the exact grants were reapplied, runtime CONNECT was explicitly restored, `--verify-operational-db` exited 0, and the **loaded OCI digest** started against the restored database with HTTPS ready `200`. Lab keys, passwords, PFX, dump, and SQL output are excluded from the handoff bundle.
- Compose syntax validated with external throwaway env files. Compose was **not** used to start the lab, so full Compose lifecycle remains for Kurt's host qualification.

## Failed attempts and corrections

- Accepted `deploy/Dockerfile` selects the ordinary business disabled profile. Its first build attempt also failed because `web/package.json` pinned `@types/react-dom` 19.2.0 while `package-lock.json` pinned 19.2.2. Release only delta uses the existing operational build switches and aligns `package.json` to the existing lock; no application logic, schema, authorization, or frontend code changed.
- Initial lab bind `https://+:8443` was rejected by the accepted host URL validator. Compose now uses `https://0.0.0.0:8443`, verified by HTTPS readiness.
- The checked in recovery shell script has CRLF in the Windows checkout. The lab used a byte for byte equivalent LF copy for Bash. The handoff bundle supplies an LF copy. This is a line ending packaging correction.

## Reused acceptance and deferred checks

M01 acceptance and its [technical evidence](https://github.com/The-Kirion-Smithy/cafe/blob/f2dc29bdaab4d33537ed19a1a53039b7be580451/docs/m01/evidence/TECHNICAL-EVIDENCE.md) remain the application evidence. This artifact run did **not** repeat device enrollment, paid POS→kitchen→handoff, stock/journal transactional smoke, or populated compatible baseline upgrade. They remain required artifact qualification before production authorization. Existing CI was not dispatched for this release delta; no CI pass is claimed. Static scanners beyond npm audit and NuGet audit in publish were not run. Stage compatibility remains Track Y. Automatic three-device sync, offline/distributed sync, formal CPA/BIR/UOM, additional keyboard, physical devices/printer, field UAT, and production key custody remain deferred. Production HOLD.
