#!/usr/bin/env bash
set -euo pipefail

HARNESS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${HARNESS_DIR}/.." && pwd)"
NODE24_BIN="${CAFE_NODE24_BIN:-${ROOT_DIR}/tools/node-v24.1.0-linux-x64/bin}"
if [[ -n "${NODE24_BIN}" && -d "${NODE24_BIN}" ]]; then
  export PATH="${NODE24_BIN}:${PATH}"
fi
if [[ -n "${PLAYWRIGHT_HOST_PLATFORM_OVERRIDE:-}" ]]; then
  export PLAYWRIGHT_HOST_PLATFORM_OVERRIDE
fi

RUN_ID="${CAFE_QA_RUN_ID:-run-$(date +%Y%m%d-%H%M%S)}"
EVIDENCE_DIR="${CAFE_QA_EVIDENCE_DIR:-${ROOT_DIR}/evidence/${RUN_ID}}"
mkdir -p "${EVIDENCE_DIR}"
export CAFE_QA_ROOT="${ROOT_DIR}"
export CAFE_QA_EVIDENCE_DIR="${EVIDENCE_DIR}"

SECRETS_FILE="${ROOT_DIR}/.ephemeral-secrets.json"
WEB_DIR="${ROOT_DIR}/work/w03-src/web"

if [[ "${CAFE_QA_REPROVISION:-0}" == "1" || ! -f "${SECRETS_FILE}" ]]; then
  echo "=== Provisioning fresh disposable PostgreSQL 17.12 staging DB ==="
  python3 "${HARNESS_DIR}/provision_staging.py"
fi

export CAFE_TEST_BRANCH_ID="$(python3 -c "import json; print(json.load(open('${SECRETS_FILE}'))['branchId'])")"
export CAFE_TEST_SECOND_BRANCH_ID="$(python3 -c "import json; print(json.load(open('${SECRETS_FILE}')).get('secondBranchId', ''))")"
export CAFE_TEST_MANILA_DATE="$(python3 -c "import json; print(json.load(open('${SECRETS_FILE}'))['manilaBusinessDate'])")"
export CAFE_TEST_OWNER_USER="$(python3 -c "import json; print(json.load(open('${SECRETS_FILE}'))['ownerUsername'])")"
export CAFE_TEST_OWNER_PASSWORD="$(python3 -c "import json; print(json.load(open('${SECRETS_FILE}'))['ownerPassword'])")"
export CAFE_TEST_OPERATOR_PASSWORD="$(python3 -c "import json; print(json.load(open('${SECRETS_FILE}'))['operatorPassword'])")"
export CAFE_DIST_OPERATIONAL_DIR="${WEB_DIR}/dist-operational"
export NODE_PATH="${WEB_DIR}/node_modules"

rm -f "${ROOT_DIR}/runtime/journey-state.json"

echo "=== Starting OperationalStaging Cafe.Api.dll on https://localhost:5443 ==="
python3 "${HARNESS_DIR}/control_stage_server.py" start

PW_CLI="${WEB_DIR}/node_modules/@playwright/test/cli.js"
LOG_FILE="${EVIDENCE_DIR}/playwright-console.log"
SPEC="${CAFE_QA_SPEC:-virtual-cafe-qa.spec.ts}"

set +e
(
  cd "${HARNESS_DIR}"
  CAFE_QA_SPEC="${SPEC}" node "${PW_CLI}" test --config playwright.connected.config.ts 2>&1 | tee "${LOG_FILE}"
)
EXIT_CODE=${PIPESTATUS[0]}
set -e

echo "=== Capturing final PostgreSQL 17.12 database oracle snapshot ==="
python3 "${HARNESS_DIR}/query_stage_db.py" snapshot > "${EVIDENCE_DIR}/final-db-snapshot.json"

echo "=== Stopping OperationalStaging Cafe.Api.dll ==="
python3 "${HARNESS_DIR}/control_stage_server.py" stop

echo "Playwright exit code: ${EXIT_CODE} (non-zero expected when retained missing-dependency tests T01/T02/T05 fail honestly)"
exit "${EXIT_CODE}"
