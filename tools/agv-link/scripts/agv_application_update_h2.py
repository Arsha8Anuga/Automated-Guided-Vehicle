#!/usr/bin/env python3
"""Application slot journal and explicit update client. No implicit reset or erase."""
import argparse,hashlib,json,os,secrets,struct,time,zlib
from pathlib import Path
CAP=131072
MAGIC=0x31475641
KEYS={"uid0","uid1","uid2","boot","loader","slot","valid","self","magic","size","meta","image","sp","entry","lock"}
def log(event,**kw):print(event+" "+json.dumps(kw,sort_keys=True),flush=True)
def sha(p):return hashlib.sha256(p).hexdigest()
def atomic(path,data):
    path=Path(path);path.parent.mkdir(parents=True,exist_ok=True,mode=0o700)
    tmp=path.with_name(path.name+".tmp-"+secrets.token_hex(8))
    try:
        with os.fdopen(os.open(tmp,os.O_WRONLY|os.O_CREAT|os.O_EXCL,0o600),"wb") as f:f.write(data);f.flush();os.fsync(f.fileno())
        os.replace(tmp,path);fd=os.open(path.parent,os.O_RDONLY|os.O_DIRECTORY)
        try:os.fsync(fd)
        finally:os.close(fd)
    finally:
        if tmp.exists():tmp.unlink()
def image_info(p):
    if not 514<=len(p)<=CAP:raise RuntimeError("image outside bridge capacity")
    sp,entry=struct.unpack_from("<II",p)
    if not(0x20000000<sp<=0x20018000 and sp%8==0 and entry&1 and 0x08008200<=entry-1<=0x08008000+len(p)-2):raise RuntimeError("invalid application vectors")
    return dict(size=len(p),crc=zlib.crc32(p),sp=sp,entry=entry,sha256=sha(p))
def uid(s):return "-".join(f"{s[k]:08X}" for k in ("uid0","uid1","uid2"))
def validate_status(s,expected):
    if set(s)!=KEYS or any(type(v)!=int or not 0<=v<=0xffffffff for v in s.values()):raise RuntimeError("invalid status fields")
    if s["lock"]!=1 or s["self"]!=1 or s["valid"] not in (0,1):raise RuntimeError("target not safe/Stage1 invalid")
    if uid(s)!=expected["uid"] or s["boot"]!=expected["boot"] or s["loader"]!=expected["loader"]:raise RuntimeError("device or protected CRC mismatch")
    return s
def matches(s,i):return s["valid"]==1 and s["magic"]==MAGIC and all(s[k]==v for k,v in (("size",i["size"]),("meta",i["crc"]),("image",i["crc"]),("sp",i["sp"]),("entry",i["entry"])))

SLOT=0x5c000
SECTORS=(0,0x4000,0x8000,0xc000,0x1c000,0x3c000,0x5c000)
def snapshot(t,n,expected):
    before=validate_status(t.status(n),expected)
    raw=t.read_slot()
    after=validate_status(t.status(n),expected)
    if before!=after or len(raw)!=SLOT or zlib.crc32(raw)!=before["slot"]:raise RuntimeError("snapshot inconsistent")
    return before,raw
def prefix_exact(live,target,order):
    missing=False
    for k in order:
        a,b=live[k],target[k]
        if missing:
            if a!=255:return False
        elif a!=b:
            if a!=255:return False
            missing=True
    return True
def classify(raw,prior,p):
    if len(raw)!=SLOT or len(prior)!=SLOT:return "FOREIGN"
    if raw==prior:return "PRIOR"
    n=len(p);limit=next(v for v in SECTORS[2:] if v>=0x4000+n)
    # Accept completed sequential sector erases, not arbitrary partially erased bytes.
    for stop in SECTORS[1:]:
        if stop>limit:break
        if raw==b"\xff"*stop+prior[stop:]:return "ERASE_PREFIX"
    target=bytearray(b"\xff"*limit+prior[limit:])
    target[0x4000:0x4000+n]=p
    target[:12]=struct.pack("<III",MAGIC,n,zlib.crc32(p))
    if raw==target:return "COMPLETE"
    if raw[12:0x4000]!=target[12:0x4000] or raw[0x4000+n:]!=target[0x4000+n:]:return "FOREIGN"
    order=__import__("itertools").chain(range(0x4000,0x4000+n),range(4,12),range(4))
    return "PROGRAM_PREFIX" if prefix_exact(raw,target,order) else "FOREIGN"
def save_snapshot(j,label,raw):
    path=j.path.parent/(j.path.name+"."+label+"."+sha(raw)+".bin")
    atomic(path,raw)
    return {"path":str(path.resolve()),"sha256":sha(raw),"bytes":len(raw)}
def load_snapshot(ref):
    raw=Path(ref["path"]).read_bytes()
    if len(raw)!=SLOT or sha(raw)!=ref["sha256"]:raise RuntimeError("prior snapshot invalid")
    return raw

class Journal:
    def __init__(self,path):self.path=Path(path);self.data=json.loads(self.path.read_text()) if self.path.exists() else None
    def create(self,image,expected,prior,raw):
        if self.data is not None:raise RuntimeError("journal exists")
        self.data=dict(protocol="APP_SLOT_H2",transaction=secrets.token_hex(16),image=image,expected=expected,prior=prior,events=[])
        self.data["prior_snapshot"]=save_snapshot(self,"prior",raw)
        self.record("PREPARED")
    def record(self,phase,**kw):
        if self.data is None:raise RuntimeError("missing journal")
        event=dict(phase=phase,time=time.time(),**kw)
        self.data["phase"]=phase;self.data["events"].append(event)
        atomic(self.path,(json.dumps(self.data,indent=2,sort_keys=True)+"\n").encode());log("APP_JOURNAL",**event)
    def bind(self,image,expected):
        if self.data is None or self.data.get("protocol")!="APP_SLOT_H2" or self.data.get("image")!=image or self.data.get("expected")!=expected:raise RuntimeError("journal binding mismatch")
def execute(transport,j,p,expected,recover=False,authorize=None,confirm=False,authorize_sha=None):
    i=image_info(p);s,raw=snapshot(transport,i['size'],expected)
    if recover:j.bind(i,expected)
    elif j.data is not None:raise RuntimeError("use recovery or new journal")
    if recover:
        prior=load_snapshot(j.data["prior_snapshot"])
        kind=classify(raw,prior,p)
    else:kind=None
    if matches(s,i) and raw[0x4000:0x4000+len(p)]==p and (not recover or kind in ("PRIOR","COMPLETE")):
        if not recover:j.create(i,expected,s,raw)
        final_ref=save_snapshot(j,"verified",raw)
        j.record("VERIFIED",status=s,snapshot=final_ref,reason="readback already complete, no erase");return
    if recover:
        if j.data["phase"] not in ("PREPARED","ERASE_AUTHORIZED","ERASED","WRITING","VERIFYING","UNCERTAIN"):raise RuntimeError("journal not recoverable")
        if kind=="FOREIGN" or (s["valid"] and kind!="PRIOR"):raise RuntimeError("foreign or unrecognized slot: recovery refused")
    if not confirm or authorize is None or authorize!=s["slot"] or authorize_sha!=sha(raw):raise RuntimeError("explicit authorization for current slot CRC and SHA256 required")
    if not recover:j.create(i,expected,s,raw)
    session=secrets.randbelow(999999998)+1
    j.record("ERASE_AUTHORIZED",session=session,prior_slot=s["slot"],status=s,snapshot=save_snapshot(j,"authorized",raw))
    done=0;erased=False;finished=False;passed=False
    try:
        for kind,d in transport.transfer(p,i,s,session):
            if d.get("id")!=session:raise RuntimeError("session mismatch")
            if kind=="ERASED" and not erased and not done:
                erased=True;j.record("ERASED",session=session)
            elif kind=="WRITING" and erased and not finished and d.get("block")==done//1024+1 and d.get("bytes")==min(done+1024,i["size"]) and done<i["size"]:
                done=d["bytes"];j.record("WRITING",session=session,bytes=done)
            elif kind=="TARGET_FINISHED" and erased and done==i["size"] and not finished and d.get("bytes")==done and d.get("crc")==i["crc"]:
                finished=True;j.record("VERIFYING",session=session,bytes=done)
            elif kind=="PASS" and finished and d.get("bytes")==done and d.get("crc")==i["crc"]:
                passed=True;break
            else:raise RuntimeError("unexpected transfer event")
        if not passed:raise RuntimeError("missing completion")
        final,final_raw=snapshot(transport,i["size"],expected)
        if not matches(final,i) or classify(final_raw,load_snapshot(j.data["prior_snapshot"]),p)!="COMPLETE":raise RuntimeError("independent status verification failed")
        j.record("VERIFIED",status=final,session=session,snapshot=save_snapshot(j,"verified",final_raw))
    except BaseException as e:
        j.record("UNCERTAIN",session=session,acked_bytes=done,reason=str(e));raise
class SerialTransport:
    def __init__(self,w,enter=False):
        self.w=w
        if w.command("\nRAM2 BRIDGE","RAM2 BRIDGE")!="RAM2 BRIDGE READY APP_H2":raise RuntimeError("wrong bridge")
        if enter and w.command("S1 ENTER","S1 ",12)!="S1 ENTER PASS":raise RuntimeError("handoff failed")
    def status(self,n):
        from uji_pa11_ram2_flash_usb2 import fields
        line=self.w.command(f"S1 STATUS {n}",("RAM2 S1 STATUS ","S1 ERR "),20)
        if not line.startswith("RAM2 S1 STATUS "):raise RuntimeError(line)
        return fields(line)

    def read_slot(self):
        from uji_pa11_ram2_flash_usb2 import fields
        raw=bytearray();sid=secrets.randbelow(999999998)+1
        for b in range(SLOT//1024):
            for attempt in range(3):
                try:
                    self.w.send(f"S1 READ {sid} {b}\n".encode())
                    deadline=time.monotonic()+5
                    while True:
                        remaining=deadline-time.monotonic()
                        if remaining<=0:raise TimeoutError("readback")
                        line=self.w.line(("S1 READ ","S1 ERR "),remaining)
                        if line.startswith("S1 ERR "):raise RuntimeError(line)
                        head,sep,payload=line.partition(" data=")
                        f=fields(head)
                        if f.get("id")!=sid or f.get("block")!=b:continue
                        if not sep or len(payload)!=2048:raise ValueError("readback incomplete frame")
                        data=bytes.fromhex(payload)
                        if len(data)!=1024 or zlib.crc32(struct.pack("<IIII",0x32444252,sid,b,1024)+data)!=f.get("crc"):raise RuntimeError("readback CRC")
                        raw.extend(data);break
                    break
                except (ValueError,RuntimeError,TimeoutError):
                    if attempt==2:raise
        return bytes(raw)

    def transfer(self,p,i,s,session):
        from uji_pa11_ram2_flash_usb2 import fields,usb_transfer
        request=f"S1 FILE {session} {i['size']} {i['crc']} {i['sp']} {i['entry']} {s['boot']} {s['loader']} {s['slot']}"
        ready=self.w.command(request,"RAM2 USB READY",10)
        usb_transfer(self.w,p,ready,0,0)
        while True:
            line=self.w.line("S1 ",100)
            kind=line.split()[1]
            if kind not in ("ERASED","WRITING","TARGET_FINISHED","PASS"):raise RuntimeError(line)
            yield kind,fields(line)
            if kind=="PASS":return
def crc_arg(v):return int(v,16)
def main():
    a=argparse.ArgumentParser()
    g=a.add_mutually_exclusive_group(required=True);g.add_argument("--status",action="store_true");g.add_argument("--apply",action="store_true");g.add_argument("--recover",action="store_true")
    a.add_argument("--hardware",action="store_true",help="explicitly enable real serial access")
    a.add_argument("--enter-stage1",action="store_true",help="explicitly reset F401 and select Stage1")
    a.add_argument("--image",type=Path,required=True);a.add_argument("--image-sha",required=True);a.add_argument("--uid",required=True)
    a.add_argument("--boot-crc",type=crc_arg,required=True);a.add_argument("--loader-crc",type=crc_arg,required=True)
    a.add_argument("--journal",type=Path,required=True);a.add_argument("--authorize-slot-crc",type=crc_arg);a.add_argument("--confirm-update",action="store_true");a.add_argument("--authorize-slot-sha")
    v=a.parse_args()
    if not v.hardware:raise SystemExit("real hardware disabled; use offline integration test")
    p=v.image.read_bytes();i=image_info(p)
    if i["sha256"]!=v.image_sha.lower():raise RuntimeError("approved SHA256 mismatch")
    expected=dict(uid=v.uid.upper(),boot=v.boot_crc,loader=v.loader_crc)
    from provision_usb import usb_serial,serial_device_lock
    from uji_pa11_ram2_flash_usb2 import Wire
    import termios
    with serial_device_lock(),usb_serial("/dev/ttyACM0") as fd:
        termios.tcflush(fd,termios.TCIOFLUSH)
        t=SerialTransport(Wire(fd),v.enter_stage1)
        if v.status:
            st,raw=snapshot(t,i["size"],expected);log("APP_STATUS",**st,slot_sha256=sha(raw));return
        execute(t,Journal(v.journal),p,expected,v.recover,v.authorize_slot_crc,v.confirm_update,v.authorize_slot_sha)
if __name__=="__main__":main()
