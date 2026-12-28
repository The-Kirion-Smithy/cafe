# W03 execution 01 — observed local evidence

Node v22.16.0; npm 10.9.2. Executed npm test from a local copy of exactly these staged blobs, verified via git hash-object:
- web/package.json 1733b95786f14b185413768c094b2d121705a4d8
- web/src/api.mjs d432e182007ae35267164180ffcf59131f52317e
- web/tests/api.test.mjs 5d2050a59bc3c457c86a67e7ecca5d70624c1c46

TAP: 6 tests, 6 passed, 0 failed, 0 skipped, duration 128.626714 ms. Cases: published health GET paths and same-origin credentials; 503 not ready; HTML fallback invalid; wrong payload invalid; network unknown; labels distinguish unavailable/checking. Synthetic HTTP responses only; not an API integration test.

Registry probe curl -IL --max-time 5 https://registry.npmjs.org/react: curl 6 DNS failure. npm install --offline --ignore-scripts --no-audit --no-fund: exit 1 ENOTCACHED @playwright/test. npm run build attempted in partial local directory, no tsconfig/dependencies available at that moment, exit 1; no full-candidate build execution or compile claim. dotnet --info: exit 127 command not found. Browser tests, screenshots, API/PostgreSQL journeys, native builds/install/runtime, physical printer and offline reconciliation NOT RUN. Request W04 exact-checkout CI with registry resolution, lockfile and audit; no source workflow change by W03. No acceptance inferred from unit tests.
