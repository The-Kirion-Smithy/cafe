"""Static audit of candidate allowlist only. Does not start a server or grant rights."""
import json,pathlib,re,sys
root=pathlib.Path(sys.argv[1] if len(sys.argv)>1 else ".")
m=json.loads((root/"deploy/beta/operational-allowlist.json").read_text())
assert m["schemaVersion"]==1 and m["runtimeEnabled"] is False and m["denyByDefault"] is True
assert m["authority"]=="8932865cf1e0093e46c19653fe116c4c920a6e49"
assert m["productionRole"]!=m["proposedStagingRole"]
iam=(root/"src/Cafe.Api/Platform/IamPolicy.cs").read_text()
seen=set()
prefix="/api/v1/business/branches/{branchId:guid}/sales/"
for r in m["routes"]:
    assert r["path"].startswith(prefix) and "*" not in r["path"]
    assert (r["method"],r["path"]) not in seen
    seen.add((r["method"],r["path"]))
    assert r["feature"]=="sales" and f'new("sales","{r["action"]}")' in iam,r
    s=(root/r["source"]).read_text()
    suffix=r["path"][len(prefix):]
    if r["method"]=="GET":
        assert f'MapGet("/{suffix}"' in s,r
    else:
        assert (f'MapPost("/{suffix}"' in s or re.search(r'Sale<[^>]+>\\(s,"'+re.escape(suffix)+r'"',s)),r
    if r["mutation"]:
        assert r["method"]=="POST" and not r["readTables"]
    assert r["scope"] in ("named","paired-terminal","named-kitchen","named-independent-manager")
assert len(seen)==23
program=(root/"src/Cafe.Api/Program.cs").read_text()
assert "#if CAFE_QUALIFICATION_BUSINESS\nQualificationRoutes.Map(api);\n#endif" in program
assert "/api/v1/business/" not in program
assert "CAFE_QUALIFICATION_HOST" in (root/"src/Cafe.Api/Platform/QualificationHost.cs").read_text()
assert "app.MapHub<PlatformHub>" in program and "RequireAuthorization()" in program
assert 'RequireAsync(session,branchId,"platform","outbox.read",ct)' in (root/m["catchUp"]["source"]).read_text()
assert not m["catchUp"]["rawOutboxToOperator"] and m["catchUp"]["authorizeEveryRead"]
print("BETA operational allowlist static audit PASS: 23 candidate routes, exact source and IAM action; restricted/qualification separation unchanged; runtime staging NOT RUN")
