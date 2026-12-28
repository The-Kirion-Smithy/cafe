#!/usr/bin/env bash
# Disposable synthetic local demo only, at combined checkout root.
set -euo pipefail
if [[ "${1:-}" != --synthetic-only || ( "${2:-}" != "" && "${2:-}" != --verify ) || $# -gt 2 ]]; then
  echo "Usage: bash deploy/run-local-qualification.sh --synthetic-only [--verify]"; exit 2
fi
verify="${2:-}"
for tool in docker psql python3 dotnet node npm curl; do command -v "$tool" >/dev/null; done
test -f src/Cafe.Api/Modules/Sales/SalesModule.cs
test -f src/Cafe.Api/Modules/Erp/ErpModule.cs
test -f src/Cafe.Api/Modules/Erp/ErpWorkspace.cs
test -f web/package-lock.json
# Fail before touching any DB if the local ports are already occupied.
python3 - <<'PY'
import socket
for port in (5432,5443):
    for family,address in [(socket.AF_INET,("127.0.0.1",port)),(socket.AF_INET6,("::1",port,0,0))]:
        try:
            with socket.socket(family,socket.SOCK_STREAM) as s:
                s.bind(address)
        except OSError as e:
            if family==socket.AF_INET6 and e.errno in (97,99):continue
            raise SystemExit(f"Local port {port} unavailable; refusing to use existing service: {e}")
PY
export RUNNER_TEMP="$(mktemp -d)"
container="cafe-local-qualification-$(basename "$RUNNER_TEMP")"
cleanup(){
  if [[ -n "${CAFE_QUALIFICATION_PID:-}" ]]; then kill "$CAFE_QUALIFICATION_PID" 2>/dev/null || true; wait "$CAFE_QUALIFICATION_PID" 2>/dev/null || true; fi
  if [[ -n "${container_id:-}" ]]; then docker rm -f "$container_id" >/dev/null 2>&1 || true; fi
  rm -rf "$RUNNER_TEMP"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
container_id=$(docker run -d --name "$container" -p 127.0.0.1:5432:5432 -e POSTGRES_USER=cafe -e POSTGRES_PASSWORD=synthetic_ci_only -e POSTGRES_DB=cafe_qualification postgres:17)
ready=0
for i in {1..30}; do if docker exec "$container_id" pg_isready -U cafe -d cafe_qualification >/dev/null 2>&1; then ready=1; break; fi; sleep 1; done
test "$ready" = 1
(cd web; npm ci --ignore-scripts; npm audit; VITE_CAFE_QUALIFICATION_BUSINESS=1 npm run build)
export CAFE_QUALIFICATION_WEB_ROOT="$PWD/web/dist" CAFE_QUALIFICATION_BUSINESS=true CAFE_QUALIFICATION_EXTERNAL_CLEANUP=1
source deploy/start-qualification.sh
# Confirm the actual built application, not only the API health endpoint.
curl -ksSf "$CAFE_BROWSER_BASE_URL/" > "$RUNNER_TEMP/served-index.html"
cmp web/dist/index.html "$RUNNER_TEMP/served-index.html"
if [[ "$verify" = --verify ]]; then
  python3 deploy/qualification-http.py --expect-modules
  echo "Local launcher verification PASS: built web index served, named setup, cash, procurement, reports; browser interaction separate"
  exit 0
fi
python3 deploy/qualification-http.py --expect-modules --seed-browser
echo "Synthetic local host: https://localhost:5443 ; owner ci-owner / Synthetic-CI-owner-2026! ; operators ci-cashier, ci-kitchen, ci-manager, ci-buyer / Synthetic-CI-user-2026!"
echo "Local self-signed HTTPS certificate; use only this loopback demo. Ctrl+C deletes disposable container."
wait "$CAFE_QUALIFICATION_PID"
