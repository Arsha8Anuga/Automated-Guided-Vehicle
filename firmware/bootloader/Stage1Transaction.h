#pragma once
#include "Stage1Update.h"
extern "C" {
#include "Stage0Policy.h"
}
namespace appslot {
constexpr uint32_t kBoot=0x08000000u,kBootLen=0x4000u,kLoader=S1_BASE,kLoaderLen=0x20000u,kSlotLen=S1_BASE-META_BASE;
struct Prior {uint32_t boot,loader,slot;};
inline bool validSize(uint32_t n){return n>=514u&&n<=s1::kCap;}
inline bool validVectors(uint32_t sp,uint32_t entry,uint32_t n){return validSize(n)&&s1::validVectors(sp,entry,n)&&(entry&~1u)-s1::kApp<=n-2u;}
template<class IO> bool protectedOK(IO&io,const Prior&prior){
 return io.locked()&&io.crc(kBoot,kBootLen)==prior.boot&&io.crc(kLoader,kLoaderLen)==prior.loader&&s0_stage1_valid(io.read(kLoader),io.read(S1_DESC));
}
template<class IO> bool prepare(IO&io,uint32_t n,const Prior&prior){
 if(!validSize(n)||!protectedOK(io,prior)||io.crc(META_BASE,kSlotLen)!=prior.slot)return false;
 if(!io.erase(1)||!io.blank(META_BASE,0x4000u))return false;
 constexpr uint32_t starts[]={APP_BASE,0x0800c000u,0x08010000u,0x08020000u,0x08040000u,APP_END};
 for(unsigned i=0;i<5&&starts[i]<APP_BASE+n;++i)if(!io.erase(i+2)||!io.blank(starts[i],starts[i+1]-starts[i]))return false;
 return protectedOK(io,prior);
}
template<class IO> bool commit(IO&io,uint32_t n,uint32_t crc,uint32_t sp,uint32_t entry,const Prior&prior){
 if(!validVectors(sp,entry,n)||!protectedOK(io,prior)||!io.blank(META_BASE,0x4000u))return false;
 const volatile uint8_t*p=io.read(APP_BASE);
 uint8_t v[8];for(unsigned i=0;i<8;++i)v[i]=p[i];
 if(ram2::get32(v)!=sp||ram2::get32(v+4)!=entry||!s0_app_vectors(p,n)||io.crc(APP_BASE,n)!=crc)return false;
 uint8_t info[8],magic[4];ram2::put32(info,n);ram2::put32(info+4,crc);ram2::put32(magic,IMAGE_MAGIC);
 if(!io.write(META_BASE+4,info,8)||!io.equal(META_BASE+4,info,8)||!io.blank(META_BASE,4)||!protectedOK(io,prior))return false;
 if(!io.write(META_BASE,magic,4)||!io.equal(META_BASE,magic,4))return false;
 return protectedOK(io,prior)&&s0_app_valid(io.read(APP_BASE),io.read(META_BASE));
}
}
