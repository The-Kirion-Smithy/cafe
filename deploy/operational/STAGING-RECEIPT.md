# R1 local staging deployment receipt — 2026-12-06

## Scope and identity

- Authorized staging host: `verio@192.168.1.100`, Ubuntu 26.04.1, Docker 29.1.3, Compose 2.40.3, Linux amd64. SSH ED25519 fingerprint was confirmed against the operator record before transfer.
- Accepted application source: `f2dc29bdaab4d33537ed19a1a53039b7be580451`. The application image was not rebuilt on the host. Project `cafe-r1` is separate from the host's earlier synthetic staging database and files.
- Runtime URL: `https://verio.local:8443/`. The app port is bound only to `192.168.1.100`; PostgreSQL 17 is on the private Compose network with no published port. Existing Nginx on 80/443 and native PostgreSQL 18 remain untouched.

## Corrected immutable OCI successor

The initial sealed OCI export mislabeled gzip-compressed layers as plain tar. Its archive hashes passed, but a cold Docker host failed unpacking the app layer with `unexpected EOF`. The converter now checks each uncompressed layer against the immutable image config `rootfs.diff_ids` and records the gzip media type. Docker image configs and layer payloads were retained; there was no application build.

| Artifact | Docker/OCI image digest | OCI archive SHA-256 |
| --- | --- | --- |
| Café API | `sha256:a76452471068d3a52715124355e9cfa4c8f75b14831581edd9ad5b82c2118637` | `f1c4f22b39a7dceda8371b08f269d1fd670a0a3243dcf5ce5d70d01e54709dd2` |
| PostgreSQL 17.12 | `sha256:7d4d6d2e77edfef9b6b3dcfee44909da37cc9fb70e0c49d5aaea5097b0e618dc` | `72bd816cf9a85f599033655f0fbf555203083dd4d17d0da70977be997bbbb375` |

Successor ZIP SHA-256: `e75320631936f68c98aa6395ab90dfe46732788a86ecbb1b4b03dc4821b418e6`. Original sealed handoff ZIP remains preserved for provenance. On the host the successor archive hashes passed, both images loaded, the app marker ran from the loaded digest, and PostgreSQL reported 17.12. Use the successor digests for future cold loads.

## Installation and verification

- Files: `/srv/cafe-stage/r1` holds root-only configuration, TLS material, keyring and backup; `/srv/cafe-stage/releases/r1-f2dc29bdaab4` holds transferred archives. Compose manifest is the sealed release manifest. Configuration is outside the bundle and Git.
- Database `cafe`: dedicated `cafe_dba`, `cafe_migrator`, `cafe_operational_runtime`, `cafe_backup` roles. All 61 migrations applied. Generated exact grants applied. `--verify-operational-db` exited 0 with the runtime identity.
- One-time staging owner `stage-owner` bootstrapped; password is only in `/srv/cafe-stage/r1/config/owner-bootstrap-password` (root 0600). Operator retrieves it over the confirmed SSH connection using `sudo cat` and should change it after first login. The bootstrap env is root-only; remove it after the owner account is confirmed accessible.
- Private staging CA and 30-day leaf were generated for `verio.local` and `192.168.1.100`. Public CA is at `/home/verio/cafe-r1-stage-ca.crt` on the host. Import this CA on each internal test device before visiting the URL. The CA is not yet installed in the workstation's system trust store. This workstation has no IPv4 record for `verio.local`; its verified request used `curl --resolve verio.local:8443:192.168.1.100` with that CA and Schannel revocation disabled, returning `ready:200 tls:0` and SPA `200`. Supply a LAN DNS A record or client hosts mapping for normal browser access. Linux host `curl --cacert` returned `ready:200 tls:0`.
- Containers `cafe-r1-app-1` and `cafe-r1-db-1` were left running; DB healthy. Compose restart policy is `no`, so an operator must inspect recovery state before a restart after reboot.
- Custom-format host backup `/srv/cafe-stage/r1/backups/cafe-r1-stage-20261206.dump` passed SHA-256 and `pg_restore --list`; digest `59f7cb32359edddcb128b0cba73cb8aef5542403f166eca622ec646f116bbc35`. It restored atomically to distinct `cafe_r1_restore`, held runtime access, was released with the independent lab ECDSA key, exact grants reapplied, and runtime verification exited 0. Restore ID `d94997e4-4388-4317-a0e4-f88ca430c4c2`, release ID `dee5f443-e9c0-453e-b5c3-64910d9bf071`. The primary `cafe` database remained online.

## Kurt handoff and remaining field gates

Use the checked-in Compose manifest with `/srv/cafe-stage/r1/config/compose.env` and only the successor digests. SSH access and secrets are handed off privately. The staging owner can add named staff, branches, menu, devices, and run internal workflows at the HTTPS URL. The prior workstation device, POS, and populated migration qualification remains accepted; it was not repeated on this blank staging database. A real-device field pass remains for Kurt and internal testers.

The backup and restored database are on `/srv/cafe-stage`, which is an LVM mount on the same NVMe device as the host. It is **not an independent off-host backup**. Configure and verify an external encrypted copy and retention before relying on this as recovery protection. The staging CA requires distribution to test devices; replace it with the separately provided organization-trusted certificate when available. Production deployment remains separately authorized.

## Windows Chrome access follow-up

The workstation's initial `verio.local` lookup returned only an unusable IPv6 address. An elevated, backed-up Windows hosts edit now maps `verio.local` to `192.168.1.100`; the IPv4 lookup was verified. The server CA file and workstation copy share SHA-256 `c5da5350f4bd5c0e284391fcb186baae78aed4fbae96f868cc2c949651065f8e`; the CA certificate SHA-256 fingerprint is `027b321a84827aba52b65a0b3f278711dfadefff8f9c5044e90198fe30de1b99`. The CA was added to the Windows **Current User Trusted Root Certification Authorities** store. No browser warning was bypassed.

The runtime has `CAFE_PUBLIC_ORIGIN=https://verio.local:8443`; operational middleware enforces that exact authority. An IP-address request still returns HTTP 400 as designed. Chrome opened the normal `https://verio.local:8443/` login page, authenticated `stage-owner`, and displayed the owner workspace and first-run setup page for `R1 Internal Stage`. The browser tab remains open for internal setup. The duplicate root-only bootstrap environment file was removed after successful login; the one-time password file remains root-only for the operator. Other internal test devices still need trusted CA installation and a working `verio.local` IPv4 mapping.
