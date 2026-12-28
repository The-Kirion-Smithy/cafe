#!/usr/bin/env bash
# Isolated CI only; builds business-disabled ordinary image, does not run or deploy it.
set -euo pipefail
[[ "${1:-}" == --restricted-ci-only ]] || { echo "Restricted CI package only"; exit 2; }
version=${2:?version}
dest=${3:?output directory}
pins=${4:?donor manifest}
[[ "$version" =~ ^cafe-beta-r1-restricted-[a-f0-9]{12}$ ]] || exit 2
[[ ! -e "$dest" ]] || exit 2
mkdir -p "$dest"
resolve() {
  docker pull "$1" >&2
  docker image inspect --format '{{index .RepoDigests 0}}' "$1"
}
node=$(resolve node:24-bookworm-slim)
sdk=$(resolve mcr.microsoft.com/dotnet/sdk:10.0)
runtime=$(resolve mcr.microsoft.com/dotnet/aspnet:10.0)
pg=$(resolve postgres:17)
for pin in "$node" "$sdk" "$runtime" "$pg"; do [[ "$pin" =~ @sha256:[a-f0-9]{64}$ ]]; done
image="cafe-beta-r1-restricted:$version"
docker build --build-arg NODE_BASE="$node" --build-arg SDK_BASE="$sdk" --build-arg RUNTIME_BASE="$runtime" -t "$image" -f deploy/Dockerfile .
id=$(docker image inspect --format '{{.Id}}' "$image")
arch=$(docker image inspect --format '{{.Os}}/{{.Architecture}}' "$image")
docker save "$image" | gzip -n > "$dest/server-image.tar.gz"
cp deploy/beta/{compose.yaml,README.md,OPERATIONAL-HOST-DESIGN.md,operational-allowlist.json} "$dest/"
cp deploy/{database-roles-prepare.sql,database-roles-grant.sql,database-recovery.sh,verify-database-privileges.sh} "$dest/"
cp "$pins" "$dest/donor-trees.txt"
printf 'VERSION=%s\nCAFE_SERVER_IMAGE=%s\nCAFE_POSTGRES_IMAGE=%s\nSERVER_IMAGE_ID=%s\nARCHITECTURE=%s\nNODE_BASE=%s\nSDK_BASE=%s\nRUNTIME_BASE=%s\nAUTHORITY=%s\nSCOPE=restricted-platform-only\n' "$version" "$image" "$pg" "$id" "$arch" "$node" "$sdk" "$runtime" "8932865cf1e0093e46c19653fe116c4c920a6e49" > "$dest/manifest.txt"
# Validate the template with throwaway empty env files and non-secret placeholders.
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
touch "$tmp/runtime.env" "$tmp/maintenance.env" "$tmp/dba" "$tmp/cert.pfx"
mkdir "$tmp/keys"
CAFE_SERVER_IMAGE="$image" CAFE_POSTGRES_IMAGE="$pg" CAFE_RUNTIME_ENV="$tmp/runtime.env" CAFE_MAINTENANCE_ENV="$tmp/maintenance.env" CAFE_DBA_SECRET_FILE="$tmp/dba" CAFE_KEY_DIR="$tmp/keys" CAFE_CERT_FILE="$tmp/cert.pfx" docker compose -f "$dest/compose.yaml" --profile restricted --profile maintenance config --quiet
(cd "$dest"; sha256sum -- * > SHA256SUMS; sha256sum -c SHA256SUMS)
echo "Restricted image packaged with exact digest/provenance and validated Compose syntax; installation and operation NOT RUN."
