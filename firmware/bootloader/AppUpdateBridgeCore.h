#pragma once
#include "RAM2Protocol.h"
namespace appbridge {
constexpr uint32_t kBase=0x08008000u,kEnd=0x08060000u,kCapacity=128u*1024u;
struct Manifest{uint32_t id,size,crc,sp,entry,boot,loader,slot;};
inline bool valid(const Manifest&m){
 uint32_t pc=m.entry&~1u;
 return m.id&&m.size>=514&&m.size<=kCapacity&&m.sp>0x20000000u&&m.sp<=0x20018000u&&!(m.sp&7u)&&(m.entry&1u)&&pc>=kBase+512u&&pc-kBase<=m.size-2u;
}
inline bool imageOK(const Manifest&m,const uint8_t*p){
 return valid(m)&&ram2::get32(p)==m.sp&&ram2::get32(p+4)==m.entry&&ram2::crc32(p,m.size)==m.crc;
}
inline bool ackOK(const uint8_t*a,const Manifest&m,uint32_t seq,bool finish,uint32_t crc){
 if(!ram2::ackValid(a,m.id,seq))return false;
 const uint32_t st=ram2::get32(a+12),next=ram2::get32(a+16);
 return (finish?st==ram2::FINISHED:(st==ram2::ACCEPTED||st==ram2::DUPLICATE))&&next==seq+(finish?0u:1u)&&ram2::get32(a+20)==crc;
}
inline unsigned payload(const Manifest&m,const uint8_t*image,uint32_t seq,uint8_t*p){
 uint32_t off=seq*1024u;if(off>=m.size)return 0;
 unsigned n=m.size-off;if(n>1024)n=1024;memset(p,255,1024);memcpy(p,image+off,n);return n;
}
}
