#!/usr/bin/env python3
"""Render only the checked-in operational column grants for the migration owner."""
import json
import re
from pathlib import Path

policy = json.loads(Path(__file__).with_name("privileges.json").read_text())
identifier = re.compile(r"[A-Za-z_][A-Za-z_0-9]*\Z")


def quoted(value):
    if not isinstance(value, str) or not identifier.fullmatch(value):
        raise ValueError(f"Invalid privilege identifier: {value!r}")
    return '"' + value + '"'


def unique(values):
    if len(values) != len(set(values)):
        raise ValueError("Duplicate privilege declaration")
    return values


print("\\set ON_ERROR_STOP on")
print("DO $$ BEGIN IF current_user <> 'cafe_migrator' THEN RAISE EXCEPTION 'Migration owner required'; END IF; END $$;")
print("BEGIN;")
print("REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC, cafe_operational_runtime, cafe_backup;")
print("REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC, cafe_operational_runtime, cafe_backup;")
print("REVOKE ALL ON ALL FUNCTIONS IN SCHEMA public FROM PUBLIC, cafe_operational_runtime, cafe_backup;")
print("ALTER FUNCTION public.erp_guard_line() SECURITY DEFINER;")
print("ALTER FUNCTION public.erp_guard_line() SET search_path TO pg_catalog, public;")
fn_sig = re.compile(r"[A-Za-z_][A-Za-z_0-9]*\([A-Za-z0-9_ ,]+\)\Z")
for fn in unique(policy.get("functions", [])):
    if not isinstance(fn, str) or not fn_sig.fullmatch(fn):
        raise ValueError(f"Invalid function signature: {fn!r}")
    print(f"GRANT EXECUTE ON FUNCTION public.{fn} TO cafe_operational_runtime;")
print("GRANT USAGE ON SCHEMA public TO cafe_operational_runtime, cafe_backup;")
print("GRANT SELECT ON ALL TABLES IN SCHEMA public TO cafe_backup;")
for table in unique(policy["select"]):
    print(f"GRANT SELECT ON public.{quoted(table)} TO cafe_operational_runtime;")
for action in ("insert", "update"):
    for table, columns in policy[action].items():
        cols = ",".join(map(quoted, unique(columns)))
        if not cols:
            raise ValueError(f"Empty column grant: {action} {table}")
        print(f"GRANT {action.upper()} ({cols}) ON public.{quoted(table)} TO cafe_operational_runtime;")
for table in unique(policy["delete"]):
    print(f"GRANT DELETE ON public.{quoted(table)} TO cafe_operational_runtime;")
print("COMMIT;")
