# Synthetic CI-only HTTPS smoke, no token or password emitted.
import json, ssl, urllib.request, urllib.error, http.cookiejar, os, uuid, socket, base64, struct, subprocess, time
BASE="https://localhost:5443"
def client():
    jar=http.cookiejar.CookieJar()
    opener=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(jar),urllib.request.HTTPSHandler(context=ssl._create_unverified_context()))
    opener.jar=jar
    return opener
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
call(a,f"/api/v1/qualification/branches/{branch}/sales/open","POST",{},csrf,404)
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
# Direct WebSocket transport, synthetic loopback TLS only. No external client package.
class SignalR:
    def __init__(self,c):
        self.sock=ssl._create_unverified_context().wrap_socket(socket.create_connection(("localhost",5443),timeout=15),server_hostname="localhost")
        self.sock.settimeout(15)
        self.f=self.sock.makefile("rb")
        cookie="; ".join(f"{x.name}={x.value}" for x in c.jar)
        key=base64.b64encode(os.urandom(16)).decode()
        self.sock.sendall(("GET /hubs/platform HTTP/1.1\r\nHost: localhost:5443\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: "+key+"\r\nOrigin: https://localhost:5443\r\nCookie: "+cookie+"\r\n\r\n").encode())
        status=self.f.readline()
        assert b" 101 " in status, "SignalR WebSocket handshake rejected"
        while self.f.readline()!=b"\r\n": pass
        self.pending=[]
        self.send({"protocol":"json","version":1})
        assert self.recv()=={}
    def send(self,msg):
        data=json.dumps(msg).encode()+b"\x1e"
        mask=os.urandom(4)
        header=bytes([0x81,0x80|len(data)]) if len(data)<126 else bytes([0x81,0xfe])+struct.pack(">H",len(data))
        self.sock.sendall(header+mask+bytes(v^mask[i%4] for i,v in enumerate(data)))
    def recv(self):
        while not self.pending:
            h=self.f.read(2); assert len(h)==2,"WebSocket closed"
            opcode=h[0]&15; n=h[1]&127
            if n==126:n=struct.unpack(">H",self.f.read(2))[0]
            if n==127:n=struct.unpack(">Q",self.f.read(8))[0]
            assert not h[1]&128 and opcode==1,"Expected text WebSocket frame"
            data=self.f.read(n)
            self.pending.extend(json.loads(x) for x in data.split(b"\x1e") if x)
        return self.pending.pop(0)
    def wait(self,kind,invocation):
        for _ in range(20):
            m=self.recv()
            if m.get("type")==kind and m.get("invocationId")==invocation:return m
        raise AssertionError("Missing SignalR message")
    def close(self):
        self.f.close();self.sock.close()
ws=SignalR(b)
ws.send({"type":4,"invocationId":"watch","target":"Watch","arguments":[branch]})
assert ws.wait(2,"watch")["item"]==0
ws.send({"type":4,"invocationId":"denied","target":"Watch","arguments":[str(uuid.uuid4())]})
assert "error" in ws.wait(3,"denied")
# Test committed publication only; direct synthetic fixture inserts are not business operations.
event=str(uuid.uuid4())
db_env=dict(os.environ,PGPASSWORD="synthetic_ci_only")
psql=["psql","-X","-qAt","-h","localhost","-U","cafe","-d","cafe_test","-v","ON_ERROR_STOP=1"]
sql=f"""BEGIN; INSERT INTO branch_sequences VALUES ('{branch}',1);
INSERT INTO outbox ("Id","BranchId","Sequence","Type","Payload","OccurredAt") VALUES ('{event}','{branch}',1,'synthetic','{{}}',now());
SELECT pg_sleep(5); COMMIT;"""
proc=subprocess.Popen(psql+["-c",sql],env=db_env,stdout=subprocess.DEVNULL,stderr=subprocess.PIPE)
try:
    for _ in range(50):
        n=subprocess.check_output(psql+["-c","SELECT count(*) FROM pg_stat_activity WHERE wait_event='PgSleep' AND query LIKE 'BEGIN; INSERT INTO branch_sequences%'"],env=db_env,text=True).strip()
        if int(n)>0:break
        time.sleep(.1)
    else:raise AssertionError("Fixture did not hold transaction")
    assert call(b,out)=={"events":[],"next":0}
    assert proc.wait(timeout=15)==0,"Synthetic event commit failed"
    assert ws.wait(2,"watch")["item"]==1
    page=call(b,out); assert page["next"]==1 and len(page["events"])==1 and page["events"][0]["id"]==event
    assert call(b,f"/api/v1/platform/outbox/{branch}?after=1")=={"events":[],"next":1}
finally:
    if proc.poll() is None:proc.kill();proc.wait()
call(b,p+"/iam",expect=403)
call(b,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[]},bcsrf,403)
call(a,p+"/iam/members/"+owner["actorId"]+"/role","PUT",{"roleId":role},csrf,403)
call(a,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[]},csrf,204)
call(b,out,expect=403)
assert "error" in ws.wait(3,"watch")
ws.close()
call(a,p+"/iam/roles/"+role,"PUT",{"name":"Reader","permissions":[{"feature":"platform","action":"outbox.read"}]},csrf,204)
call(a,p+"/iam/features/platform","PUT",{"enabled":False},csrf,204)
call(b,out,expect=403)
call(a,p+"/iam/features/platform","PUT",{"enabled":True},csrf,204)
assert call(b,out)["next"]==1
call(b,"/api/v1/auth/logout","POST",{},expect=400)
call(b,"/api/v1/auth/logout","POST",{},bcsrf,204)
call(b,"/api/v1/auth/session",expect=401)
call(a,"/api/v1/auth/revoke-all","POST",{},csrf,204)
call(a,"/api/v1/auth/session",expect=401)
print("IAM HTTPS smoke PASS: bootstrap, anonymous denial, CSRF, named login, branch isolation, role ceiling, owner protection, live grant/feature revocation, logout/revoke-all, SignalR commit watermark and permission revocation")
