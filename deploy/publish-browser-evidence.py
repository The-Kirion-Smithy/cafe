"""Publish only sanitized structured Playwright evidence from the isolated synthetic runner."""
import ast,base64,hashlib,json,os,re,sys,zipfile
from pathlib import Path
from urllib.parse import urlsplit
mode,source,target,*roots=sys.argv[1:]
source,target=Path(source),Path(target)
target.mkdir(parents=True,exist_ok=True)
roots=[Path(r) for r in roots]
# Tokens and passwords are deliberately not reproducible; business UUIDs, dates,
# amounts, status, action ordering and DOM structure are retained.
secret=re.compile(r'(?i)(?:Synthetic-CI-(?:owner|user)-2026!|synthetic_ci_only|SyntheticQA![a-z0-9]+-only|[a-f0-9-]{36}\.[a-f0-9]{64}|(?<![a-f0-9])[a-f0-9]{64}(?![a-f0-9])|[A-Za-z0-9_-]{80,}={0,2})')
sensitive=re.compile(r'(?i)(password|credential|pairingcode|secret|token|cookie|authorization|csrf|headers|base64)')
def clean(x):
    if isinstance(x,dict):
        # These exact synthetic business-label arrays are not HTTP headers.
        labels={"closeHeaders":["Business date","Float","Expected","Actual","Variance","Approval actor"],"statementHeaders":["Opening","Charges","Settled","Closing"]}
        return {k:(v if k in labels and v==labels[k] else "[REDACTED]" if sensitive.search(k) and not k.lower().endswith(("id","status")) else clean(v)) for k,v in x.items()}
    if isinstance(x,list):return [clean(v) for v in x]
    if isinstance(x,str):return secret.sub("[REDACTED]",x)
    return x
def dump(p,x):
    p.parent.mkdir(parents=True,exist_ok=True);p.write_text(json.dumps(clean(x),ensure_ascii=False,indent=2))
def sha(p):return hashlib.sha256(p.read_bytes()).hexdigest()
# Carry only text diagnostics, not the raw trace ZIP, raw attachments, videos,
# resource blobs, automatic failure screenshots or secret-bearing request headers.
for p in source.iterdir():
    if p.is_file() and p.suffix in (".txt",".log",".json") and p.name!="browser.json":
        if p.suffix==".json":dump(target/p.name,json.loads(p.read_text()))
        else:(target/p.name).write_text(clean(p.read_text(errors="replace")))
report=source/"browser.json"
assert report.is_file(),"No browser execution report"
data=json.loads(report.read_text())
def specs(suites):
    for suite in suites:
        yield from suite.get("specs",[])
        yield from specs(suite.get("suites",[]))
def locate(a):
    p=Path(a["path"])
    if p.is_file():return p
    found=[x for r in roots for x in r.rglob(p.name) if x.parent.name==p.parent.name]
    assert len(found)==1,(p.name,len(found))
    return found[0]
def body(z,part):
    name=part.get("_sha1")
    raw=part.get("text")
    if raw is None and name and "resources/"+name in z.namelist():
        raw=z.read("resources/"+name)
    if raw is None:return None
    try:return json.loads(raw)
    except (ValueError,UnicodeError):return None
def export_trace(p,d):
    d.mkdir(parents=True,exist_ok=True)
    counts={"actions":0,"dom":0,"api":0}
    with zipfile.ZipFile(p) as z, (d/"actions-dom.jsonl").open("w") as actions,(d/"api.jsonl").open("w") as net:
        assert z.testzip() is None
        for name in z.namelist():
            if not name.endswith((".trace",".network")):continue
            for line in z.open(name):
                x=json.loads(line);kind=x.get("type")
                if name.endswith(".trace"):
                    if kind not in ("before","after","input","frame-snapshot","error","log"):continue
                    # Do not export binary resources, screencast frames, contexts
                    # (storage state/credentials), or arbitrary console arguments.
                    if kind=="frame-snapshot":
                        s=x.get("snapshot",{})
                        x={"type":kind,"snapshot":{k:s[k] for k in ("callId","snapshotName","pageId","frameId","frameUrl","html","viewport","timestamp","isMainFrame") if k in s}}
                        counts["dom"]+=1
                    elif kind=="before":counts["actions"]+=1
                    actions.write(json.dumps(clean({"stream":name,"event":x}),ensure_ascii=False)+"\n")
                elif kind=="resource-snapshot":
                    s=x["snapshot"];q=s["request"];r=s["response"];url=urlsplit(q["url"])
                    if url.hostname not in ("localhost","127.0.0.1") or not url.path.startswith("/api/v1/"):continue
                    # No auth/credential payloads; only route/status is needed.
                    auth="/auth/" in url.path or "/devices/issue" in url.path or "/devices/pair" in url.path
                    record={"stream":name,"timestamp":s.get("startedDateTime"),"page":s.get("pageref"),"method":q["method"],"path":url.path,"query":url.query,"status":r["status"]}
                    if not auth:
                        record["request"]=body(z,q.get("postData",{}));record["response"]=body(z,r.get("content",{}))
                    net.write(json.dumps(clean(record),ensure_ascii=False)+"\n");counts["api"]+=1
    assert counts["actions"]>0 and counts["dom"]>0,counts
    return counts
# The capture allowlist is the existing acceptance verifier's literal registry;
# never weaken or replace its original successful-case/capture checks.
tree=ast.parse(Path("deploy/verify-browser-evidence.py").read_text())
required=next(ast.literal_eval(n.value) for n in tree.body if isinstance(n,ast.Assign) and any(isinstance(t,ast.Name) and t.id=="required" for t in n.targets))
minimum,names,cases=required[mode]
manifest={"schema":1,"mode":mode,"synthetic":True,"sha":os.environ.get("GITHUB_SHA"),"runId":os.environ.get("GITHUB_RUN_ID"),"attempt":os.environ.get("GITHUB_RUN_ATTEMPT"),"stats":data["stats"],"cases":[],"captures":{}}
for name in names:
    matches=[p for r in roots for p in r.rglob(name) if p.is_file()]
    if not matches:continue
    hashes={sha(p) for p in matches};assert len(hashes)==1,name
    p=matches[0];assert p.stat().st_size>100 and p.read_bytes()[:8]==b"\x89PNG\r\n\x1a\n",name
    dst=target/"captures"/name;dst.parent.mkdir(exist_ok=True);dst.write_bytes(p.read_bytes());manifest["captures"][name]=sha(dst)
for s in specs(data["suites"]):
    for t in s["tests"]:
        for i,r in enumerate(t["results"]):
            d=target/"cases"/(str(len(manifest["cases"])+1)+"-"+re.sub(r"[^a-z0-9]+","-",s["title"].lower()).strip("-"))
            entry={"title":s["title"],"status":r["status"],"attempt":i,"path":str(d.relative_to(target))}
            attachments=[]
            for a in r.get("attachments",[]):
                if a["name"]=="trace":
                    entry["trace"]=export_trace(locate(a),d)
                    attachments.append({"name":"sanitized-action-dom","contentType":"application/x-ndjson","path":str((d/"actions-dom.jsonl").relative_to(target))})
                    attachments.append({"name":"sanitized-api","contentType":"application/x-ndjson","path":str((d/"api.jsonl").relative_to(target))})
                elif a["name"] in ("full-day-oracles","full-day-browser-evidence"):
                    raw=base64.b64decode(a["body"]) if "body" in a else locate(a).read_bytes()
                    obj=json.loads(raw)
                    if a["name"]=="full-day-oracles":
                        assert (obj["drawer"],obj["ap"],obj["ar"])==(16250,1200,350)
                        assert obj["stock"]=={"ingredient":{"quantity":10,"valueCentavos":1000,"reserved":0},"packaged":{"quantity":10,"valueCentavos":10000,"reserved":0}}
                    else:
                        assert obj["synthetic"] and obj["closeCells"][2:5]==["₱162.50","₱162.50","₱0.00"]
                    dst=d/(a["name"]+".json");dump(dst,obj);entry[a["name"]]=str(dst.relative_to(target))
                    attachments.append({"name":a["name"],"contentType":"application/json","path":str(dst.relative_to(target))})
            r["attachments"]=attachments
            manifest["cases"].append(entry)
            if r["status"]=="passed":assert "trace" in entry,("Missing passing trace",s["title"])
dump(target/"browser.json",data)
stats=data["stats"];passed=stats["expected"]>=minimum and stats["unexpected"]==stats["skipped"]==stats["flaky"]==0
if passed:
    assert set(names)==set(manifest["captures"])
    assert all(any(e["title"]==c and e["status"]=="passed" and "trace" in e for e in manifest["cases"]) for c in cases)
    if mode=="operations":
        day=next(e for e in manifest["cases"] if e["title"]==cases[-1] and e["status"]=="passed")
        assert day["trace"]["api"]>0 and "full-day-oracles" in day and "full-day-browser-evidence" in day
manifest["files"]={str(p.relative_to(target)):sha(p) for p in sorted(target.rglob("*")) if p.is_file()}
# Hashes are integrity evidence, not credentials. Keep them exact.
(target/"manifest.json").write_text(json.dumps(manifest,ensure_ascii=False,indent=2))
print(f"{mode}: retained structured traces for {sum('trace' in e for e in manifest['cases'])} cases; {len(manifest['captures'])} named captures; synthetic secrets redacted")
