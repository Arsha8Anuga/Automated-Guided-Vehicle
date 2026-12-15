#!/usr/bin/env python3
import contextlib,io,tempfile,zlib,struct
from pathlib import Path
from agv_application_update_h2 import Journal,execute,image_info,uid,sha, classify,SLOT,SECTORS,MAGIC
class Fake:
 def __init__(self,p,kind="ok"):
  self.i=image_info(p);self.kind=kind;self.calls=0
  self.raw=bytearray(b"\xff"*SLOT);old=b"\x55"*2048;self.raw[0x4000:0x4800]=old
  self.raw[:12]=struct.pack("<III",MAGIC,len(old),zlib.crc32(old))
  self.raw[-1]=0x42 # preserved trailing sector outside update
  self.s=dict(uid0=1,uid1=2,uid2=3,boot=111,loader=222,slot=0,valid=1,self=1,magic=MAGIC,size=2048,meta=zlib.crc32(old),image=0,sp=0x20018000,entry=0x08008201,lock=1)
 def status(self,n):
  assert n==self.i["size"];return dict(self.s,slot=zlib.crc32(self.raw))
 def read_slot(self):return bytes(self.raw)
 def transfer(self,p,i,s,session):
  self.calls+=1
  if self.kind=="usb_cut":raise TimeoutError("USB")
  stop=next(v for v in SECTORS[2:] if v>=0x4000+len(p))
  self.raw[:stop]=b"\xff"*stop;self.s.update(valid=0,magic=0xffffffff)
  yield "ERASED",dict(id=session)
  for off in range(0,len(p),1024):
   d=min(off+1024,len(p));self.raw[0x4000+off:0x4000+d]=p[off:d]
   yield "WRITING",dict(id=session,block=off//1024+1,bytes=d)
   if self.kind=="partial" and off//1024==17:raise TimeoutError("partial")
  self.raw[:12]=struct.pack("<III",MAGIC,i["size"],i["crc"])
  self.s.update(valid=1,magic=MAGIC,size=i["size"],meta=i["crc"],image=i["crc"],sp=i["sp"],entry=i["entry"])
  yield "TARGET_FINISHED",dict(id=session,bytes=len(p),crc=i["crc"])
  if self.kind=="lost_finish":raise TimeoutError("lost finish")
  yield "PASS",dict(id=session,bytes=len(p),crc=i["crc"])
def reject(fn):
 try:fn()
 except (RuntimeError,TimeoutError):return
 raise AssertionError("expected refusal")
def run(f,j,p,e,recover=False,confirm=True,hash_override=None):
 return execute(f,j,p,e,recover,f.status(len(p))["slot"],confirm,sha(f.raw) if hash_override is None else hash_override)
def main(p):
 tests=0
 with tempfile.TemporaryDirectory() as td,contextlib.redirect_stdout(io.StringIO()):
  root=Path(td)
  for kind in ("usb_cut","partial","lost_finish"):
   f=Fake(p,kind);e=dict(uid=uid(f.s),boot=111,loader=222);path=root/(kind+".json")
   reject(lambda:run(f,Journal(path),p,e));j=Journal(path);assert j.data["phase"]=="UNCERTAIN"
   prior=Path(j.data["prior_snapshot"]["path"]).read_bytes();assert sha(prior)==j.data["prior_snapshot"]["sha256"]
   expected={"usb_cut":"PRIOR","partial":"PROGRAM_PREFIX","lost_finish":"COMPLETE"}[kind]
   assert classify(f.raw,prior,p)==expected
   before=f.calls;f.kind="ok"
   if kind=="lost_finish":execute(f,j,p,e,recover=True);assert f.calls==before
   else:
    reject(lambda:run(f,j,p,e,True,hash_override="0"*64));assert f.calls==before
    run(f,j,p,e,True);assert f.calls==before+1
   assert Journal(path).data["phase"]=="VERIFIED";tests+=1
  f=Fake(p,"partial");e=dict(uid=uid(f.s),boot=111,loader=222);path=root/"foreign.json"
  reject(lambda:run(f,Journal(path),p,e));f.raw[-1]^=1;f.kind="ok"
  reject(lambda:run(f,Journal(path),p,e,True));assert f.calls==1;tests+=1
  f=Fake(p);e=dict(uid=uid(f.s),boot=111,loader=222);path=root/"fresh.json"
  reject(lambda:run(f,Journal(path),p,e,confirm=False));reject(lambda:run(f,Journal(path),p,e,hash_override="x"));assert f.calls==0;tests+=2
  run(f,Journal(path),p,e);assert Journal(path).data["phase"]=="VERIFIED";tests+=1
  # All targeted sectors erased in sequence, unknown partial erase quarantined.
  prior=Fake(p).read_slot();limit=next(v for v in SECTORS[2:] if v>=0x4000+len(p))
  for stop in SECTORS[1:]:
   if stop>limit:break
   assert classify(b"\xff"*stop+prior[stop:],prior,p) in ("ERASE_PREFIX","PRIOR");tests+=1
  bad=bytearray(prior);bad[-1]^=1;assert classify(bad,prior,p)=="FOREIGN";tests+=1
 print(f"H2 OWNERSHIP PASS cases={tests} foreign_invalid_refused=1 exact_snapshot=1 authorized_sha=1 lost_commit_no_erase=1")
if __name__=="__main__":main(Path(__import__("sys").argv[1]).read_bytes())
