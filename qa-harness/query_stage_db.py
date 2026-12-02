import json
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(os.environ.get("CAFE_QA_ROOT", "/home/devstation/kurt-qa/cafe-runtime"))
SECRETS_PATH = ROOT / ".ephemeral-secrets.json"


def run_sql(sql: str) -> str:
    cfg = json.loads(SECRETS_PATH.read_text(encoding="utf-8"))
    res = subprocess.run(
        [
            "docker", "exec", "-i",
            "-e", f"PGPASSWORD={cfg['dbaPassword']}",
            cfg["container"],
            "psql", "-X", "-qAt", "-h", "127.0.0.1", "-U", "cafe", "-d", "cafe_beta_stage",
            "-v", "ON_ERROR_STOP=1",
        ],
        input=sql,
        text=True,
        capture_output=True,
        check=False,
    )
    if res.returncode != 0:
        raise RuntimeError(f"SQL query failed ({res.returncode}): {res.stderr}")
    return res.stdout.strip()


def snapshot() -> dict:
    cfg = json.loads(SECRETS_PATH.read_text(encoding="utf-8"))
    branch = cfg["branchId"]
    sql = f"""
SELECT json_build_object(
  'postgresVersion', version(),
  'branchId', '{branch}',
  'users', COALESCE((SELECT json_agg(row_to_json(u)) FROM (SELECT "Id" AS id, "Username" AS username, "DisplayName" AS display_name, "IsOwner" AS is_owner FROM named_users ORDER BY "Username") u), '[]'::json),
  'devices', COALESCE((SELECT json_agg(row_to_json(d)) FROM (SELECT device_id, terminal_id, actor_id, u."Username" AS username, label, paired_at IS NOT NULL AS paired, revoked_at IS NOT NULL AS revoked FROM platform_device pd JOIN named_users u ON u."Id" = pd.actor_id WHERE branch_id = '{branch}' ORDER BY issued_at) d), '[]'::json),
  'shifts', COALESCE((SELECT json_agg(row_to_json(s)) FROM (SELECT ss.shift_id, ss.drawer_id, ss.terminal_id, ss.cashier_id, u."Username" AS cashier_username, ss.business_date, ss.state, ss.version, ss.opening_centavos, sc.expected_centavos, sc.actual_centavos, (sc.actual_centavos - sc.expected_centavos) AS variance_centavos, scl.approved_by, au."Username" AS approved_by_username FROM sales_shift ss JOIN named_users u ON u."Id" = ss.cashier_id LEFT JOIN sales_count sc ON sc.branch_id = ss.branch_id AND sc.shift_id = ss.shift_id LEFT JOIN sales_close scl ON scl.branch_id = ss.branch_id AND scl.shift_id = ss.shift_id LEFT JOIN named_users au ON au."Id" = scl.approved_by WHERE ss.branch_id = '{branch}' ORDER BY ss.opened_at) s), '[]'::json),
  'orders', COALESCE((SELECT json_agg(row_to_json(o)) FROM (SELECT sale_id, shift_id, state, version, confirmed_at FROM sales_order WHERE branch_id = '{branch}' ORDER BY confirmed_at) o), '[]'::json),
  'tenders', COALESCE((SELECT json_agg(row_to_json(t)) FROM (SELECT tender_id, sale_id, kind, state, applied_centavos, received_centavos FROM sales_tender WHERE branch_id = '{branch}') t), '[]'::json),
  'exchanges', COALESCE((SELECT json_agg(row_to_json(e)) FROM (SELECT exchange_id, shift_id, sale_id, actor_id, terminal_id, kind, received_centavos, change_centavos, applied_centavos, state FROM sales_exchange WHERE branch_id = '{branch}') e), '[]'::json),
  'cashMovements', COALESCE((SELECT json_agg(row_to_json(m)) FROM (SELECT movement_id, shift_id, actor_id, movement_type, amount_centavos, direction, reason FROM sales_cash_movement WHERE branch_id = '{branch}' ORDER BY occurred_at) m), '[]'::json),
  'tickets', COALESCE((SELECT json_agg(row_to_json(tk)) FROM (SELECT sale_id, outbox_id, delivered_at IS NOT NULL AS delivered, delivered_by FROM sales_ticket WHERE branch_id = '{branch}') tk), '[]'::json),
  'stockBalances', COALESCE((SELECT json_agg(row_to_json(sb)) FROM (SELECT location_id, item_id, quantity::text AS quantity, reserved::text AS reserved, allocated::text AS allocated, value_centavos, version FROM erp_stock_balance WHERE branch_id = '{branch}') sb), '[]'::json),
  'openDocuments', COALESCE((SELECT json_agg(row_to_json(od)) FROM (SELECT document_id, party_id, kind, principal_centavos, outstanding_centavos, version, journal_id, business_date FROM erp_open_document WHERE branch_id = '{branch}' ORDER BY created_at) od), '[]'::json),
  'journals', COALESCE((SELECT json_agg(row_to_json(j)) FROM (SELECT ej.journal_id, ej.posting_type, ej.business_date, ej.source_event_id, ej.subject_id, SUM(ejl.debit_centavos) AS debit_centavos, SUM(ejl.credit_centavos) AS credit_centavos FROM erp_journal ej JOIN erp_journal_line ejl USING(branch_id, journal_id) WHERE ej.branch_id = '{branch}' GROUP BY ej.journal_id, ej.posting_type, ej.business_date, ej.source_event_id, ej.subject_id, ej.created_at ORDER BY ej.created_at) j), '[]'::json),
  'unbalancedJournalCount', (SELECT count(*) FROM (SELECT journal_id FROM erp_journal_line WHERE branch_id = '{branch}' GROUP BY journal_id HAVING SUM(debit_centavos) <> SUM(credit_centavos)) u),
  'activeSessions', (SELECT count(*) FROM sessions WHERE NOT "Revoked" AND "ExpiresAt" > now())
)::text;
"""
    return json.loads(run_sql(sql))


def main() -> None:
    if len(sys.argv) < 2:
        raise SystemExit("Usage: query_stage_db.py [snapshot | --sql <query>]")
    if sys.argv[1] == "snapshot":
        print(json.dumps(snapshot(), indent=2))
    elif sys.argv[1] == "--sql" and len(sys.argv) >= 3:
        print(run_sql(sys.argv[2]))
    else:
        raise SystemExit("Invalid arguments")


if __name__ == "__main__":
    main()
