import json
import os
import signal
import socket
import ssl
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(os.environ.get("CAFE_QA_ROOT", "/home/devstation/kurt-qa/cafe-runtime"))
SECRETS_PATH = ROOT / ".ephemeral-secrets.json"
PID_PATH = ROOT / "runtime" / "stage-server.pid"


def is_port_open(port: int = 5443) -> bool:
    for host in ("127.0.0.1", "::1"):
        try:
            with socket.create_connection((host, port), timeout=0.3):
                return True
        except OSError:
            continue
    return False


def stop_server() -> dict:
    killed_pid = None
    if PID_PATH.exists():
        try:
            pid = int(PID_PATH.read_text(encoding="utf-8").strip())
            killed_pid = pid
            os.kill(pid, signal.SIGTERM)
            for _ in range(20):
                if not is_port_open(5443):
                    break
                time.sleep(0.15)
            try:
                os.kill(pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
        except Exception:
            pass
        PID_PATH.unlink(missing_ok=True)

    for _ in range(60):
        if not is_port_open(5443):
            break
        time.sleep(0.25)
    if is_port_open(5443):
        raise RuntimeError("Port 5443 is still open after stopping Cafe.Api.dll")
    return {"action": "stop", "stoppedPid": killed_pid, "portOpen": False}


def start_server() -> dict:
    if is_port_open(5443):
        stop_server()

    cfg = json.loads(SECRETS_PATH.read_text(encoding="utf-8"))
    env = dict(os.environ)
    for k in list(env.keys()):
        if k.startswith("CAFE_"):
            env.pop(k, None)

    env.update({
        "ASPNETCORE_ENVIRONMENT": "OperationalStaging",
        "CAFE_OPERATIONAL_STAGING_ACK": "synthetic-only",
        "ConnectionStrings__Cafe": cfg["runtimeConnection"],
        "Kestrel__Certificates__Default__Path": cfg["certPath"],
        "Kestrel__Certificates__Default__Password": cfg["certPassword"],
        "CAFE_STAGE_KEYS": cfg["stageKeysDir"],
    })

    log_file = open(cfg["hostLog"], "a", encoding="utf-8")
    proc = subprocess.Popen(
        ["dotnet", cfg["stageServerDll"]],
        stdout=log_file,
        stderr=subprocess.STDOUT,
        env=env,
    )
    PID_PATH.write_text(str(proc.pid), encoding="utf-8")

    ctx = ssl._create_unverified_context()
    ready_body = ""
    for _ in range(80):
        if proc.poll() is not None:
            log_file.close()
            tail = Path(cfg["hostLog"]).read_text(encoding="utf-8")[-2000:]
            raise RuntimeError(f"OperationalStaging server exited prematurely ({proc.returncode}):\n{tail}")
        try:
            req = urllib.request.Request("https://localhost:5443/health/ready")
            with urllib.request.urlopen(req, context=ctx, timeout=1.5) as resp:
                if resp.status == 200:
                    ready_body = resp.read().decode("utf-8")
                    break
        except Exception:
            time.sleep(0.25)
    else:
        log_file.close()
        raise RuntimeError("OperationalStaging server did not pass /health/ready within 20s")

    log_file.close()
    return {"action": "start", "pid": proc.pid, "ready": json.loads(ready_body)}


def main() -> None:
    if len(sys.argv) < 2 or sys.argv[1] not in ("start", "stop", "status"):
        raise SystemExit("Usage: control_stage_server.py [start|stop|status]")
    cmd = sys.argv[1]
    if cmd == "stop":
        print(json.dumps(stop_server()))
    elif cmd == "start":
        print(json.dumps(start_server()))
    else:
        print(json.dumps({"portOpen": is_port_open(5443), "pidFile": PID_PATH.read_text().strip() if PID_PATH.exists() else None}))


if __name__ == "__main__":
    main()
