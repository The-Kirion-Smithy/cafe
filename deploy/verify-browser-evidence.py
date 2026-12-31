"""Fail closed unless named successful browser cases and stage captures exist."""
import json, pathlib, sys
mode, report, *roots=sys.argv[1:]
data=json.loads(pathlib.Path(report).read_text())
stats=data["stats"]
required={
 "ordinary": (5,["owner-320.png","owner-768.png","owner-1440.png","login-320.png","login-768.png","login-1440.png"],
 ["actual HTTPS IAM: login, create role and user, deny nonowner, logout","unauthenticated deep links do not expose operations","responsive unauthenticated 320","responsive unauthenticated 768","responsive unauthenticated 1440"]),
 "operations": (4,["cashier-320.png","cashier-768.png","cashier-1440.png","kitchen.png","owner-reconciliation.png","erp.png","buyer-procurement-ap.png","device-paired.png","manager-reconciliation.png","mixed-tender.png","drawer-movement.png","owner-journal-detail.png","finance-mixed-reversal.png","finance-expense.png","fulfillment-delivery.png","fulfillment-retry.png","fulfillment-reservations.png","buyer-receivable.png","erp-ar-report.png","erp-journal-report.png","erp-stock-operations.png","erp-purchase-batches.png","erp-period-reports.png","people-320.png","people-768.png","people-1440.png","internal-document-void.png","fulfillment-stale-refusal.png","internal-document-copy.png","full-day-opening-stock.png","full-day-device.png","full-day-drawer-open.png","full-day-stale-refusal.png","full-day-delivery-retry.png","full-day-delivery.png","full-day-reservations.png","full-day-mixed.png","full-day-refund.png","full-day-replay.png","full-day-ap-ar.png","full-day-count.png","full-day-documents.png","full-day-close.png","full-day-attendance.png","full-day-reports-320.png","full-day-reports-768.png","full-day-reports-1440.png"],
 ["actual named cashier, kitchen, manager and owner journey","actual buyer procurement, independent approval and partial AP settlement","actual named people, attendance, roster, incidents and internal documents","actual integrated full-day operator and ledger reconciliation"]),
 "pilot": (2,["pilot-owner.png","pilot-settings-390.png","pilot-pos-unpaired-390.png","pilot-pos-active.png","pilot-kitchen.png","pilot-manager-close.png"],
 ["actual pilot HTTPS owner workspaces, settings 58/80mm preview, and mobile zero-overflow","actual pilot HTTPS unpaired POS guard, terminal pairing, FORGE shift lifecycle, sale, KDS, variance close, and re-lock"])
}
minimum, names, cases=required[mode]
assert stats["expected"]>=minimum and stats["unexpected"]==stats["skipped"]==stats["flaky"]==0,stats
def specs(suites):
    for suite in suites:
        yield from suite.get("specs",[])
        yield from specs(suite.get("suites",[]))
for case in cases:
    matches=[s for s in specs(data["suites"]) if s["title"]==case]
    assert matches and all(s["ok"] and all(t["status"]=="expected" and t["results"] and all(r["status"]=="passed" for r in t["results"]) for t in s["tests"]) for s in matches),f"Missing successful case: {case}"
for name in names:
    matches=[p for root in roots for p in pathlib.Path(root).rglob(name) if p.is_file()]
    assert matches,f"Missing stage screenshot: {name}"
    assert any(p.stat().st_size>100 and p.read_bytes()[:8]==b"\x89PNG\r\n\x1a\n" for p in matches),f"Invalid screenshot: {name}"
print(f"{mode}: {stats['expected']} successful tests, {len(names)} named PNG captures")
