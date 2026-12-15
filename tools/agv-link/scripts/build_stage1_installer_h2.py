#!/usr/bin/env python3
"""Offline Stage1 installer build: Cortex-M4 ELF/BIN only; never flashes."""
import argparse,hashlib,json,shutil,struct,subprocess,zlib
from pathlib import Path
ROOT=Path(__file__).resolve().parent
BASE=0x08008000
CAP=0x58000
def main():
    p=argparse.ArgumentParser();p.add_argument("--src",type=Path,default=ROOT/"src");p.add_argument("--out",type=Path,default=ROOT/"bin"/"stage1-installer-h2");p.add_argument("--clang",default="clang");p.add_argument("--clangxx",default="clang++");p.add_argument("--objcopy",default="llvm-objcopy");p.add_argument("--stage1",type=Path,required=True);p.add_argument("--descriptor",type=Path,required=True);p.add_argument("--stage1-manifest",type=Path,required=True);p.add_argument("--scratch",type=Path,required=True);a=p.parse_args()
    src=a.src.resolve();out=a.out.resolve();out.mkdir(parents=True,exist_ok=True)
    flags=["--target=arm-none-eabi","-mcpu=cortex-m4","-mthumb","-mfloat-abi=soft","-Os","-ffreestanding","-fno-builtin","-ffunction-sections","-fdata-sections","-Wall","-Wextra","-Werror"]
    def run(cmd):subprocess.run([str(x) for x in cmd],check=True)
    image=a.stage1.read_bytes();desc=a.descriptor.read_bytes();scratch=a.scratch.read_bytes();m=json.loads(a.stage1_manifest.read_text())
    if hashlib.sha256(image).hexdigest()!=m["sha256"] or int(m["link_address"],16)!=0x08060000 or len(desc)!=32:raise ValueError("Stage1 package identity")
    sp,entry=struct.unpack_from("<II",image);body=struct.pack("<6I",1,0x08060000,len(image),zlib.crc32(image),sp,entry)
    if desc!=struct.pack("<I",0x31475453)+body+struct.pack("<I",zlib.crc32(body)):raise ValueError("descriptor mismatch")
    if hashlib.sha256(scratch).hexdigest()!="b40e0cbbb83ad36f611c4c40307b00df798d45743b285852cd7bc95b16455555":raise ValueError("unknown scratch image")
    asm=[".section .rodata.approved,\"a\",%progbits"]
    for key,data in (("stage1",image),("desc",desc),("scratch",scratch)):
        asm += [".balign 4",f".global approved_{key}_start,approved_{key}_end",f"approved_{key}_start:"]
        asm += [".byte "+",".join(str(x) for x in data[i:i+32]) for i in range(0,len(data),32)]
        asm += [f"approved_{key}_end:"]
    package=out/"ApprovedPackage.S";package.write_text("\n".join(asm)+"\n")
    objects=[]
    for name,compiler,extra in [("Stage0Startup.S",a.clang,[]),("Stage1InstallerBoardH2.c",a.clang,[]),("Stage0Policy.c",a.clang,[]),("Stage1Installer.c",a.clang,[]),("Stage1InstallerMain.c",a.clang,[]),(str(package),a.clang,[])]:
        obj=out/(Path(name).name+".o");run([compiler,*flags,*extra,"-c",src/name,"-o",obj]);objects.append(obj)
    elf=out/"Stage1-Installer-H2.elf";bin=out/"Stage1-Installer-H2.bin"
    run([a.clangxx,*flags,"-nostdlib","-fuse-ld=lld",*objects,f"-Wl,-T,{src/'image_h2.ld'}",f"-Wl,--defsym,image_origin={BASE:#x},--defsym,image_capacity={CAP:#x}","-Wl,--gc-sections,-z,max-page-size=0x1000",f"-Wl,-Map,{out/'Stage1-Installer-H2.map'}","-o",elf])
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
        if fs and not BASE<=pa<=BASE+CAP-fs:raise ValueError(f"load outside installer slot: {pa:#x}")
        if fs and b[off:off+fs]!=data[pa-BASE:pa-BASE+fs]:raise ValueError("ELF/BIN segment mismatch")
        if ms and not (BASE<=va<=BASE+CAP-ms or 0x20000000<=va<=0x20018000-ms):raise ValueError("invalid virtual range")
        seg.append(dict(vaddr=hex(va),paddr=hex(pa),file_bytes=fs,memory_bytes=ms))
    sh=[struct.unpack_from("<10I",b,shoff+i*shents) for i in range(shnum)]
    strings=b[sh[shstr][4]:sh[shstr][4]+sh[shstr][5]]
    names={strings[x[0]:].split(b"\0",1)[0].decode():x for x in sh}
    assert names[".isr_vector"][3]==BASE and names[".isr_vector"][5]==512
    ram_end=max(x[3]+x[5] for x in sh if x[2]&2 and 0x20000000<=x[3]<0x20018000)
    assert 0x20018000-ram_end>=4096
    report=dict(status="BUILD_PASS_NOT_DEPLOYED",target="STM32F401RET6",link_address=f"{BASE:#010x}",vtor=f"{BASE:#010x}",vtor_note="runtime board_init uses linked image_vectors; hardware not tested",bytes=len(data),stack=f"{sp:#010x}",reset_vector=f"{entry:#010x}",crc32=f"{zlib.crc32(data):08X}",sha256=hashlib.sha256(data).hexdigest(),elf_sha256=hashlib.sha256(b).hexdigest(),embedded_stage1_sha256=m["sha256"],embedded_descriptor_sha256=hashlib.sha256(desc).hexdigest(),approved_scratch_sha256=hashlib.sha256(scratch).hexdigest(),ram_static_bytes=ram_end-0x20000000,stack_headroom=0x20018000-ram_end,load_segments=seg)
    (out/"manifest.json").write_text(json.dumps(report,indent=2)+"\n");print(json.dumps(report,indent=2))
if __name__=="__main__":main()
