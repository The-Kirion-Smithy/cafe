#!/usr/bin/env bash
# Disposable synthetic local demo only. Run at combined checkout root; no existing database accepted.
set -euo pipefail
test "${1:-}" = "--synthetic-only" || { echo "Usage: bash deploy/run-local-qualification.sh --synthetic-only"; exit 2; }
test -f src/Cafe.Api/Modules/Sales/SalesModule.cs
test -f src/Cafe.Api/Modules/Erp/ErpModule.cs
test -f web/package-lock.json
command -v docker >/dev/null
command -v psql >/dev/null
export RUNNER_TEMP="$(mktemp -d)"
container="cafe-local-qualification-$(basename "$RUNNER_TEMP")"
cleanup(){ if [[ -n "${CAFE_QUALIFICATION_PID:-}" ]]; then kill "$CAFE_QUALIFICATION_PID" 2>/dev/null || true; fi; if [[ -n "${container_id:-}" ]]; then docker rm -f "$container_id" >/dev/null 2>&1 || true; fi; rm -rf "$RUNNER_TEMP"; }
trap cleanup EXIT
container_id=$(docker run -d --name "$container" -p 127.0.0.1:5432:5432 -e POSTGRES_USER=cafe -e POSTGRES_PASSWORD=synthetic_ci_only -e POSTGRES_DB=cafe_qualification postgres:17)
for i in {1..30}; do if docker exec "$container" pg_isready -U cafe -d cafe_qualification >/dev/null 2>&1; then break; fi; sleep 1; done
(cd web; npm ci --ignore-scripts; npm audit; VITE_CAFE_QUALIFICATION_BUSINESS=1 npm run build)
export CAFE_QUALIFICATION_WEB_ROOT="$PWD/web/dist" CAFE_QUALIFICATION_BUSINESS=true
source deploy/start-qualification.sh
trap cleanup EXIT
python3 deploy/qualification-http.py --expect-modules --seed-browser
echo "Synthetic local host: https://localhost:5443 ; owner ci-owner / Synthetic-CI-owner-2026! ; operators ci-cashier, ci-kitchen, ci-manager, ci-buyer / Synthetic-CI-user-2026!"
echo "Local self-signed HTTPS certificate; use only this loopback demo. Ctrl+C deletes disposable container."
wait "$CAFE_QUALIFICATION_PID"
