#!/usr/bin/env bash
# Disposable GitHub-hosted synthetic environment only. Never runs against a client host.
set -euo pipefail
[[ "${GITHUB_ACTIONS:-}" == true && "${RUNNER_ENVIRONMENT:-}" == github-hosted ]] || exit 2
package=$(realpath "${1:?package}")
evidence=$(realpath "${2:?evidence}")
(cd "$package"; sha256sum -c SHA256SUMS)
image=$(sed -n 's/^CAFE_SERVER_IMAGE=//p' "$package/manifest.txt")
pg=$(sed -n 's/^CAFE_POSTGRES_IMAGE=//p' "$package/manifest.txt")
expected=$(sed -n 's/^SERVER_IMAGE_ID=//p' "$package/manifest.txt")
docker image rm "$image"
docker load -i "$package/server-image.tar.gz"
test "$(docker image inspect --format '{{.Id}}' "$image")" = "$expected"
tmp=$(mktemp -d)
cleanup() { docker logs cafe-package-app > "$evidence/container.log" 2>&1 || true; docker rm -f cafe-package-app cafe-package-db >/dev/null 2>&1 || true; sudo rm -rf -- "$tmp"; }
trap cleanup EXIT
docker run -d --name cafe-package-db -p 127.0.0.1:5432:5432 -e POSTGRES_USER=cafe -e POSTGRES_PASSWORD=synthetic_ci_only -e POSTGRES_DB=cafe_test "$pg"
export PGHOST=127.0.0.1 PGDATABASE=cafe_test PGUSER=cafe PGPASSWORD=synthetic_ci_only
for i in $(seq 1 60); do if psql -XqAt -c 'SELECT 1' >/dev/null 2>&1; then break; fi; sleep 1; done
psql -X -v ON_ERROR_STOP=1 <<'SQL'
CREATE ROLE cafe_migrator LOGIN NOINHERIT PASSWORD 'synthetic_migrator_only';
CREATE ROLE cafe_runtime LOGIN NOINHERIT PASSWORD 'synthetic_runtime_only';
CREATE ROLE cafe_backup LOGIN NOINHERIT PASSWORD 'synthetic_backup_only';
SQL
psql -X -v ON_ERROR_STOP=1 -f "$package/database-roles-prepare.sql"
export CAFE_BOOTSTRAP_USERNAME=ci-owner CAFE_BOOTSTRAP_PASSWORD='Synthetic-CI-owner-2026!' CAFE_BOOTSTRAP_DISPLAY_NAME='CI Owner' CAFE_BOOTSTRAP_BRANCH='CI Branch'
mkdir "$tmp/keys"
openssl req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=localhost -keyout "$tmp/key.pem" -out "$tmp/cert.pem" >/dev/null 2>&1
openssl pkcs12 -export -inkey "$tmp/key.pem" -in "$tmp/cert.pem" -out "$tmp/cert.pfx" -passout pass:synthetic-cert-only
uid=$(docker run --rm --entrypoint id "$image" -u)
chmod 755 "$tmp"; chmod 644 "$tmp/cert.pfx"; chmod 700 "$tmp/keys"; sudo chown "$uid" "$tmp/keys"
common=(--network host --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges -v "$tmp/keys:/var/cafe/keyring" -v "$tmp/cert.pfx:/run/cafe/server.pfx:ro" -e CAFE_DATA_PROTECTION_DIR=/var/cafe/keyring -e CAFE_PUBLIC_ORIGIN=https://localhost:5443 -e ASPNETCORE_URLS=https://localhost:5443 -e ASPNETCORE_Kestrel__Certificates__Default__Path=/run/cafe/server.pfx -e ASPNETCORE_Kestrel__Certificates__Default__Password=synthetic-cert-only)
migrator='Host=127.0.0.1;Database=cafe_test;Username=cafe_migrator;Password=synthetic_migrator_only'
runtime='Host=127.0.0.1;Database=cafe_test;Username=cafe_runtime;Password=synthetic_runtime_only'
docker run --rm "${common[@]}" -e ConnectionStrings__Cafe="$migrator" "$image" --migrate
docker run --rm "${common[@]}" -e ConnectionStrings__Cafe="$migrator" -e CAFE_BOOTSTRAP_USERNAME -e CAFE_BOOTSTRAP_PASSWORD -e CAFE_BOOTSTRAP_DISPLAY_NAME -e CAFE_BOOTSTRAP_BRANCH "$image" --bootstrap-owner
PGUSER=cafe_migrator PGPASSWORD=synthetic_migrator_only psql -X -v ON_ERROR_STOP=1 -f "$package/database-roles-grant.sql"
bash "$package/verify-database-privileges.sh" | tee "$evidence/package-privileges.txt"
docker run -d --name cafe-package-app "${common[@]}" -e ConnectionStrings__Cafe="$runtime" "$image"
curl -ksSf --retry 30 --retry-connrefused --retry-delay 1 https://localhost:5443/health/ready
curl -ksSf -D "$evidence/package-headers.txt" https://localhost:5443/ > "$evidence/package-index.html"
grep -qi '^strict-transport-security:' "$evidence/package-headers.txt"
python3 deploy/iam-smoke.py | tee "$evidence/package-iam.txt"
docker restart cafe-package-app
curl -ksSf --retry 30 --retry-connrefused --retry-delay 1 https://localhost:5443/health/ready
test -n "$(sudo find "$tmp/keys" -name '*.xml' -type f -print -quit)"
docker stop cafe-package-app
# Held restore/start refusal is tested separately in the retained recovery gate.
echo 'Packaged image checksum/reload, actual restricted role, HTTPS/IAM and restart PASS' | tee "$evidence/package-runtime-result.txt"
