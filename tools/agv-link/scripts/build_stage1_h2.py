#!/usr/bin/env python3
"""Offline Stage1 build: Cortex-M4 ELF/BIN only; never flashes."""
import argparse,hashlib,json,shutil,struct,subprocess,zlib
from pathlib import Path
ROOT=Path(__file__).resolve().parent
BASE=0x08060000
CAP=0x1ffe0
def main():
    p=argparse.ArgumentParser();p.add_argument("--src",type=Path,default=ROOT/"src");p.add_argument("--out",type=Path,default=ROOT/"bin"/"stage1-h2");p.add_argument("--clang",default="clang");p.add_argument("--clangxx",default="clang++");p.add_argument("--objcopy",default="llvm-objcopy");a=p.parse_args()
    src=a.src.resolve();out=a.out.resolve();out.mkdir(parents=True,exist_ok=True)
    flags=["--target=arm-none-eabi","-mcpu=cortex-m4","-mthumb","-mfloat-abi=soft","-Os","-ffreestanding","-fno-builtin","-ffunction-sections","-fdata-sections","-Wall","-Wextra","-Werror"]
    def run(cmd):subprocess.run([str(x) for x in cmd],check=True)
    objects=[]
    for name,compiler,extra in [("startup.S",a.clang,[]),("Stage1BoardH2.c",a.clang,[]),("Stage0Policy.c",a.clang,[]),("Stage1LoaderH2.cpp",a.clangxx,["-nostdinc++","-std=c++17","-fno-exceptions","-fno-rtti","-fno-threadsafe-statics","-fno-unwind-tables","-fno-asynchronous-unwind-tables"])]:
        obj=out/(name+".o");run([compiler,*flags,*extra,"-c",src/name,"-o",obj]);objects.append(obj)
    elf=out/"Stage1-RAM2-H2.elf";bin=out/"Stage1-RAM2-H2.bin"
    run([a.clangxx,*flags,"-nostdlib","-fuse-ld=lld",*objects,f"-Wl,-T,{src/'image_h2.ld'}",f"-Wl,--defsym,image_origin={BASE:#x},--defsym,image_capacity={CAP:#x}","-Wl,--gc-sections,-z,max-page-size=0x1000",f"-Wl,-Map,{out/'Stage1-RAM2-H2.map'}","-o",elf])
    run([a.objcopy,"-O","binary",elf,bin])
    data=bin.read_bytes();sp,entry=struct.unpack_from("<II",data)
    if not (512<len(data)<=CAP and sp==0x20018000 and entry&1 and BASE+512<=entry-1<BASE+len(data)):raise ValueError("invalid vectors or capacity")
    # Validate ELF32 load segments, entry and section addresses without requiring a third-party package.
    b=elf.read_bytes();assert b[:6]==b"\x7fELF\x01\x01"
    _,machine,_,elfentry,phoff,shoff,_,_,phents,phnum,shents,shnum,shstr=struct.unpack_from("<HHIIIIIHHHHHH",b,16)
    assert machine==40 and elfentry==entry
    seg=[]
    for i in range(phnum):
        kind,off,va,pa,fs,ms,fl,align=struct.unpack_from("<8I",b,phoff+i*phents)
        if kind!=1:continue
        if fs and not BASE<=pa<=BASE+CAP-fs:raise ValueError(f"load outside stage1: {pa:#x}")
        if fs and b[off:off+fs]!=data[pa-BASE:pa-BASE+fs]:raise ValueError("ELF/BIN segment mismatch")
        if ms and not (BASE<=va<=BASE+CAP-ms or 0x20000000<=va<=0x20018000-ms):raise ValueError("invalid virtual range")
        seg.append(dict(vaddr=hex(va),paddr=hex(pa),file_bytes=fs,memory_bytes=ms))
    sh=[struct.unpack_from("<10I",b,shoff+i*shents) for i in range(shnum)]
    strings=b[sh[shstr][4]:sh[shstr][4]+sh[shstr][5]]
    names={strings[x[0]:].split(b"\0",1)[0].decode():x for x in sh}
    assert names[".isr_vector"][3]==BASE and names[".isr_vector"][5]==512
    ram_end=max(x[3]+x[5] for x in sh if x[2]&2 and 0x20000000<=x[3]<0x20018000)
    assert 0x20018000-ram_end>=4096
    report=dict(status="BUILD_PASS_NOT_DEPLOYED",target="STM32F401RET6",link_address=f"{BASE:#010x}",vtor=f"{BASE:#010x}",vtor_note="runtime board_init uses linked image_vectors; hardware not tested",bytes=len(data),stack=f"{sp:#010x}",reset_vector=f"{entry:#010x}",crc32=f"{zlib.crc32(data):08X}",sha256=hashlib.sha256(data).hexdigest(),elf_sha256=hashlib.sha256(b).hexdigest(),reserved_descriptor="0x0807FFE0..0x0807FFFF",ram_static_bytes=ram_end-0x20000000,stack_headroom=0x20018000-ram_end,load_segments=seg)
    (out/"manifest.json").write_text(json.dumps(report,indent=2)+"\n");print(json.dumps(report,indent=2))
if __name__=="__main__":main()
