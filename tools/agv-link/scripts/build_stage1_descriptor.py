#!/usr/bin/env python3
"""Generate a separate uninstalled descriptor for a verified Stage1 BIN."""
import argparse,hashlib,json,struct,zlib
from pathlib import Path
BASE=0x08060000
DESC=0x0807FFE0
MAGIC=0x31475453
def descriptor(data):
    n=len(data)
    if not 514<=n<=DESC-BASE:raise ValueError("Stage1 length")
    sp,entry=struct.unpack_from("<II",data)
    if not(0x20000000<sp<=0x20018000 and sp%8==0 and entry&1 and BASE+512<=entry-1<=BASE+n-2):raise ValueError("Stage1 vectors")
    body=struct.pack("<6I",1,BASE,n,zlib.crc32(data),sp,entry)
    return struct.pack("<I",MAGIC)+body+struct.pack("<I",zlib.crc32(body))
def main():
    p=argparse.ArgumentParser();p.add_argument("bin",type=Path);p.add_argument("--manifest",type=Path,required=True);p.add_argument("--out",type=Path,required=True);a=p.parse_args()
    data=a.bin.read_bytes();m=json.loads(a.manifest.read_text())
    if m.get("status")!="BUILD_PASS_NOT_DEPLOYED" or int(m["link_address"],16)!=BASE or int(m["vtor"],16)!=BASE or m["bytes"]!=len(data) or m["sha256"]!=hashlib.sha256(data).hexdigest() or int(m["crc32"],16)!=zlib.crc32(data):raise ValueError("manifest mismatch")
    d=descriptor(data);a.out.mkdir(parents=True,exist_ok=True)
    (a.out/"Stage1-Descriptor-V1.bin").write_bytes(d)
    # Offline reference only. Never write to any serial device. Magic is written LAST by a future installer.
    packed=data+b"\xff"*(DESC-BASE-len(data))+d
    (a.out/"Stage1-Sector7-Reference.bin").write_bytes(packed)
    print(json.dumps(dict(status="DESCRIPTOR_ONLY_NOT_DEPLOYED",address=hex(DESC),magic=hex(MAGIC),size=len(d),image_crc=f"{zlib.crc32(data):08X}",descriptor_crc=f"{struct.unpack_from('<I',d,28)[0]:08X}",descriptor_sha256=hashlib.sha256(d).hexdigest(),sector_crc=f"{zlib.crc32(packed):08X}",sector_sha256=hashlib.sha256(packed).hexdigest()),indent=2))
if __name__=="__main__":main()
