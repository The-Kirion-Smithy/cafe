import hashlib
import json
import os
import secrets
import shutil
import socket
import ssl
import subprocess
import time
import urllib.request
import uuid
from pathlib import Path

ROOT = Path(os.environ.get("CAFE_QA_ROOT", "/home/devstation/kurt-qa/cafe-runtime"))
REPO = Path(os.environ.get("CAFE_QA_REPO", str(ROOT / "source")))
WORK = Path(os.environ.get("CAFE_QA_WORK", str(ROOT / "work")))
D37_WEB = Path(os.environ.get("CAFE_QA_WEB", str(WORK / "w03-src" / "web")))
EVIDENCE_DIR = Path(os.environ.get("CAFE_QA_EVIDENCE_DIR", str(ROOT / "evidence" / "run-latest")))

PG_IMAGE = "postgres@sha256:97fb53376be3e4fb1a8a61421daa69dcc3bf2fa39bda3259f5245f9a455af1a9"
CONTAINER = "cafe-d38-pg17-stage"
PG_PORT = 55435

W01 = "141895c591c9f3ae448b3993948b643840ac94b9"
W02 = "cced4894a762e29ce43214a714616ce04d6b47f2"
W03_OLD = "0656f3c70f6a33de2fb5511d6c3cc5f68cc8c329"
W03 = "83b118ff2b78fbbaae6d3e488a68e9cb197faf23"
W04 = "05c2481ab455e3e7e9b52861bade7d26470794fa"
R11 = "06c28a610bdc7a7527e5c912e62a72cf3301815b"


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def run(cmd: list[str], env: dict[str, str] | None = None, input_text: str | None = None) -> str:
    res = subprocess.run(
        cmd,
        env=env,
        input=input_text,
        text=True,
        capture_output=True,
        check=False,
    )
    if res.returncode != 0:
        raise RuntimeError(f"Command failed ({res.returncode}): {' '.join(cmd)}\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}")
    return res.stdout.strip()


def psql_owner(dba_pw: str, sql: str) -> str:
    return run(
        [
            "docker", "exec", "-i",
            "-e", f"PGPASSWORD={dba_pw}",
            CONTAINER,
            "psql", "-X", "-qAt", "-h", "127.0.0.1", "-U", "cafe", "-d", "cafe_beta_stage",
            "-v", "ON_ERROR_STOP=1",
        ],
        input_text=sql,
    )


def main() -> None:
    runtime_dir = ROOT / "runtime"
    evidence_dir = EVIDENCE_DIR
    harness_dir = ROOT / "harness"
    keys_dir = runtime_dir / "stage-keys"
    for d in [runtime_dir, evidence_dir, harness_dir, keys_dir]:
        d.mkdir(parents=True, exist_ok=True)

    # Verify W03 83b118ff vs 0656f3c7 touched zero backend files so D34 backend union + D37 dist-operational is exact.
    w03_diff = run(["git", "-C", str(REPO), "diff", "--name-only", W03_OLD, W03]).splitlines()
    non_web = [p for p in w03_diff if not (p.startswith("web/") or p.startswith("tests/browser/"))]
    if non_web:
        raise RuntimeError(f"Unexpected non-web changes in W03: {non_web}")

    ord_dll = WORK / "out-ordinary" / "Cafe.Api.dll"
    stage_dll = WORK / "out-stage" / "Cafe.Api.dll"
    dist_op = D37_WEB / "dist-operational"
    if not ord_dll.exists() or not stage_dll.exists() or not (dist_op / "index.html").exists():
        raise RuntimeError("Missing verified compiled binaries or dist-operational bundle")

    # Record provenance manifest (redacted, safe for evidence).
    dist_hashes = {
        str(p.relative_to(dist_op)).replace("\\", "/"): sha256_file(p)
        for p in sorted(dist_op.rglob("*"))
        if p.is_file()
    }

    # Remove any prior d38 disposable container if present (never touch other containers).
    subprocess.run(["docker", "rm", "-f", CONTAINER], capture_output=True, text=True)

    dba_pw = "dba_" + secrets.token_urlsafe(24)
    runtime_pw = "rt_" + secrets.token_urlsafe(24)
    cert_pw = "cert_" + secrets.token_urlsafe(18)
    owner_pw = "Owner!" + secrets.token_urlsafe(18)
    operator_pw = "Oper!" + secrets.token_urlsafe(18)

    run([
        "docker", "run", "-d",
        "--name", CONTAINER,
        "-p", f"127.0.0.1:{PG_PORT}:5432",
        "-e", "POSTGRES_USER=cafe",
        "-e", f"POSTGRES_PASSWORD={dba_pw}",
        "-e", "POSTGRES_DB=cafe_beta_stage",
        PG_IMAGE,
    ])

    # Wait for PostgreSQL 17 readiness.
    pg_version = ""
    for _ in range(60):
        try:
            pg_version = psql_owner(dba_pw, "SELECT version();")
            if "PostgreSQL 17" in pg_version:
                break
        except Exception:
            time.sleep(0.5)
    else:
        raise RuntimeError(f"PostgreSQL 17 container did not become ready: {pg_version}")

    dba_conn = f"Host=127.0.0.1;Port={PG_PORT};Database=cafe_beta_stage;Username=cafe;Password={dba_pw}"
    runtime_conn = f"Host=127.0.0.1;Port={PG_PORT};Database=cafe_beta_stage;Username=cafe_beta_stage_runtime;Password={runtime_pw}"

    base_env = dict(os.environ)
    for k in list(base_env.keys()):
        if k.startswith("CAFE_"):
            base_env.pop(k, None)

    mig_env = dict(base_env, ConnectionStrings__Cafe=dba_conn, ASPNETCORE_ENVIRONMENT="Production")
    run(["dotnet", str(ord_dll), "--migrate"], env=mig_env)

    boot_env = dict(
        mig_env,
        CAFE_BOOTSTRAP_USERNAME="ci-owner",
        CAFE_BOOTSTRAP_PASSWORD=owner_pw,
        CAFE_BOOTSTRAP_DISPLAY_NAME="Owner Operator",
        CAFE_BOOTSTRAP_BRANCH="Main Cafe Branch",
    )
    run(["dotnet", str(ord_dll), "--bootstrap-owner"], env=boot_env)

    branch_id = psql_owner(dba_pw, 'SELECT "Id"::text FROM branches LIMIT 1;')
    second_branch_id = str(uuid.uuid4())
    psql_owner(
        dba_pw,
        f"""INSERT INTO branches("Id", "Name", "Active") VALUES ('{second_branch_id}', 'Second Cafe Branch', true);""",
    )
    accounts = {
        n: str(uuid.uuid4())
        for n in ["inventory", "receipt", "cogs", "cash", "tender", "clearing", "ap", "vault", "expense", "receivable"]
    }
    accounts_b2 = {
        n: str(uuid.uuid4())
        for n in ["inventory", "receipt", "cogs", "cash", "tender", "clearing", "ap", "vault", "expense", "receivable"]
    }
    mappings = [
        ("inventory_receipt", "inventory", "receipt"),
        ("cost_of_goods", "cogs", "inventory"),
        ("tender_cash", "cash", "tender"),
        ("tender_clearing", "clearing", "tender"),
        ("drawer_cash_in", "cash", "vault"),
        ("drawer_cash_out", "vault", "cash"),
        ("drawer_drop", "vault", "cash"),
        ("cash_expense", "expense", "cash"),
        ("ap_invoice", "receipt", "ap"),
        ("ap_payment", "ap", "cash"),
        ("ar_invoice", "receivable", "tender"),
        ("ar_collection", "cash", "receivable"),
        ("stock_count_loss", "expense", "inventory"),
        ("stock_waste", "expense", "inventory"),
    ]
    seed_sql = "BEGIN;\n"
    seed_sql += "INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES " + ",".join(
        f"('{branch_id}','{v}','{k}',true,'synthetic')" for k, v in accounts.items()
    ) + ";\n"
    seed_sql += "INSERT INTO erp_posting_map VALUES " + ",".join(
        f"('{branch_id}','{k}','{accounts[d]}','{accounts[c]}',true)" for k, d, c in mappings
    ) + ";\n"
    seed_sql += (
        f"INSERT INTO erp_period VALUES ('{branch_id}','{uuid.uuid4()}',"
        f"(now() AT TIME ZONE 'Asia/Manila')::date-1,(now() AT TIME ZONE 'Asia/Manila')::date+1,false,0);\n"
    )
    seed_sql += "INSERT INTO erp_account(branch_id,account_id,code,active,classification) VALUES " + ",".join(
        f"('{second_branch_id}','{v}','{k}',true,'synthetic')" for k, v in accounts_b2.items()
    ) + ";\n"
    seed_sql += "INSERT INTO erp_posting_map VALUES " + ",".join(
        f"('{second_branch_id}','{k}','{accounts_b2[d]}','{accounts_b2[c]}',true)" for k, d, c in mappings
    ) + ";\n"
    seed_sql += (
        f"INSERT INTO erp_period VALUES ('{second_branch_id}','{uuid.uuid4()}',"
        f"(now() AT TIME ZONE 'Asia/Manila')::date-1,(now() AT TIME ZONE 'Asia/Manila')::date+1,false,0);\n"
        "COMMIT;\n"
    )
    psql_owner(dba_pw, seed_sql)

    # Apply unchanged W04 stage-role.sql and verify stage-role-verify.sql as cafe_beta_stage_runtime.
    stage_role_sql = run(["git", "-C", str(REPO), "show", f"{W04}:deploy/beta/stage-role.sql"])
    stage_verify_sql = run(["git", "-C", str(REPO), "show", f"{W04}:deploy/beta/stage-role-verify.sql"])

    run(
        [
            "docker", "exec", "-i",
            "-e", f"PGPASSWORD={dba_pw}",
            "-e", f"STAGE_PASSWORD={runtime_pw}",
            CONTAINER,
            "psql", "-X", "-qAt", "-h", "127.0.0.1", "-U", "cafe", "-d", "cafe_beta_stage",
            "-v", "ON_ERROR_STOP=1",
        ],
        input_text=stage_role_sql,
    )

    verify_out = run(
        [
            "docker", "exec", "-i",
            "-e", f"PGPASSWORD={runtime_pw}",
            CONTAINER,
            "psql", "-X", "-qAt", "-h", "127.0.0.1", "-U", "cafe_beta_stage_runtime", "-d", "cafe_beta_stage",
            "-v", "ON_ERROR_STOP=1",
        ],
        input_text=stage_verify_sql,
    )
    if verify_out.strip() != "cafe_beta_stage_runtime":
        raise RuntimeError(f"Unexpected stage-role-verify output: {verify_out}")

    manila_day = psql_owner(dba_pw, "SELECT (now() AT TIME ZONE 'Asia/Manila')::date::text;")
    mig_count = psql_owner(dba_pw, 'SELECT count(*) FROM "__EFMigrationsHistory";')

    # Generate ephemeral loopback TLS certificate.
    pfx_path = runtime_dir / "stage-localhost.pfx"
    if pfx_path.exists():
        pfx_path.unlink()
    run(["dotnet", "dev-certs", "https", "-ep", str(pfx_path), "-p", cert_pw])

    # Clear stage-keys so fresh run starts with clean DataProtection ring.
    shutil.rmtree(keys_dir, ignore_errors=True)
    keys_dir.mkdir(parents=True, exist_ok=True)
    host_log = evidence_dir / "stage-host.log"
    if host_log.exists():
        host_log.unlink()

    secrets_path = ROOT / ".ephemeral-secrets.json"
    secrets_path.write_text(
        json.dumps(
            {
                "container": CONTAINER,
                "pgPort": PG_PORT,
                "dbaPassword": dba_pw,
                "runtimePassword": runtime_pw,
                "runtimeConnection": runtime_conn,
                "certPath": str(pfx_path),
                "certPassword": cert_pw,
                "stageKeysDir": str(keys_dir),
                "stageServerDll": str(stage_dll),
                "hostLog": str(host_log),
                "branchId": branch_id,
                "secondBranchId": second_branch_id,
                "manilaBusinessDate": manila_day,
                "ownerUsername": "ci-owner",
                "ownerPassword": owner_pw,
                "operatorPassword": operator_pw,
                "accounts": accounts,
            },
            indent=2,
        ),
        encoding="utf-8",
    )

    provenance = {
        "mission": "CAFE-ERP-R1",
        "dispatch": "issuecomment-7338135360",
        "donors": {
            "r11Base": R11,
            "w01Sales": W01,
            "w02Erp": W02,
            "w03Experience": W03,
            "w04Platform": W04,
        },
        "w03DiffVs0656f3c7": w03_diff,
        "postgresImage": PG_IMAGE,
        "postgresVersion": pg_version,
        "migrationCount": int(mig_count),
        "effectiveStageRoleVerify": verify_out.strip(),
        "branchId": branch_id,
        "manilaBusinessDate": manila_day,
        "artifacts": {
            "ordinaryApiDllSha256": sha256_file(ord_dll),
            "operationalStageApiDllSha256": sha256_file(stage_dll),
            "distOperationalFilesSha256": dist_hashes,
        },
    }
    (evidence_dir / "staging-provenance.json").write_text(json.dumps(provenance, indent=2), encoding="utf-8")
    print(json.dumps({
        "status": "PROVISIONED",
        "postgresVersion": pg_version,
        "migrationCount": int(mig_count),
        "stageRoleVerify": verify_out.strip(),
        "branchId": branch_id,
        "manilaBusinessDate": manila_day,
        "distOperationalFileCount": len(dist_hashes),
    }, indent=2))


if __name__ == "__main__":
    main()
