# Synthetic CI-only HTTPS smoke, no token or password emitted.
import json, ssl, urllib.request, urllib.error, http.cookiejar, os, uuid
BASE="https://localhost:5443"
def client():
    jar=http.cookiejar.CookieJar()
    return urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar),urllib.request.HTTPSHandler(context=ssl._create_unverified_context()))
def call(c,path,method="GET",body=None,token=None,expect=200):
    headers={"Accept":"application/json"}
    if body is not None: headers["Content-Type"]="application/json"
    if token: headers["X-CSRF-TOKEN"]=token
    r=urllib.request.Request(BASE+path,data=json.dumps(body).encode() if body is not None else None,headers=headers,method=method)
    try:
        with c.open(r,timeout=20) as f:
            code=f.status; data=f.read()
    except urllib.error.HTTPError as e:
        code=e.code; data=e.read()
    assert code==expect, f"{method} {path}: expected {expect}, got {code}"
    return json.loads(data) if data and code==200 else None
a=client()
call(a,"/api/v1/auth/session",expect=401)
call(a,"/api/v1/auth/login","POST",{"username":"ci-owner","password":"wrong"},expect=400)
csrf=call(a,"/api/v1/auth/csrf")["token"]
call(a,"/api/v1/auth/login","POST",{"username":"ci-owner","password":"wrong"},csrf,401)
owner=call(a,"/api/v1/auth/login","POST",{"username":"ci-owner","password":os.environ["CAFE_BOOTSTRAP_PASSWORD"]},csrf)
assert owner["username"]=="ci-owner" and "token" not in owner
assert call(a,"/api/v1/auth/session")["actorId"]==owner["actorId"]
csrf=call(a,"/api/v1/auth/csrf")["token"]
branches=call(a,"/api/v1/platform/branches"); assert len(branches)==1 and branches[0]["isOwner"]
branch=branches[0]["branchId"]; p=f"/api/v1/platform/branches/{branch}"
assert {"feature":"iam","action":"admin"} in call(a,p+"/permissions")["permissions"]
call(a,"/api/v1/platform/branches/"+str(uuid.uuid4())+"/permissions",expect=403)
call(a,p+"/iam/features/sales","PUT",{"enabled":True},csrf,409)
role=str(uuid.uuid4())
call(a,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[{"feature":"iam","action":"admin"}]},csrf,400)
call(a,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[{"feature":"platform","action":"outbox.read"}]},csrf,204)
password="Synthetic-CI-reader-2026!"
call(a,p+"/iam/users","POST",{"username":"ci-reader","displayName":"CI Reader","password":password,"roleId":role},csrf,204)
admin=call(a,p+"/iam"); assert len(admin["roles"])==1 and len(admin["members"])==2
assert all("passwordHash" not in m for m in admin["members"])
b=client(); bcsrf=call(b,"/api/v1/auth/csrf")["token"]
reader=call(b,"/api/v1/auth/login","POST",{"username":"ci-reader","password":password},bcsrf)
bcsrf=call(b,"/api/v1/auth/csrf")["token"]
assert call(b,p+"/permissions")["permissions"]==[{"feature":"platform","action":"outbox.read"}]
out=f"/api/v1/platform/outbox/{branch}?after=0"
assert call(b,out)=={"events":[],"next":0}
call(b,p+"/iam",expect=403)
call(b,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[]},bcsrf,403)
call(a,p+"/iam/members/"+owner["actorId"]+"/role","PUT",{"roleId":role},csrf,403)
call(a,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[]},csrf,204)
call(b,out,expect=403)
call(a,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[{"feature":"platform","action":"outbox.read"}]},csrf,204)
call(a,p+"/iam/features/platform","PUT",{"enabled":False},csrf,204)
call(b,out,expect=403)
call(a,p+"/iam/features/platform","PUT",{"enabled":True},csrf,204)
assert call(b,out)["next"]==0
call(b,"/api/v1/auth/logout","POST",{},expect=400)
call(b,"/api/v1/auth/logout","POST",{},bcsrf,204)
call(b,"/api/v1/auth/session",expect=401)
call(a,"/api/v1/auth/revoke-all","POST",{},csrf,204)
call(a,"/api/v1/auth/session",expect=401)
print("IAM HTTPS smoke PASS: bootstrap, anonymous denial, CSRF, named login, branch isolation, role ceiling, owner protection, live grant/feature revocation, logout/revoke-all")
