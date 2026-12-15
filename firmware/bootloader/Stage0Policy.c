#include "Stage0Policy.h"
static uint32_t u32(const volatile uint8_t*p){
 return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);
}
uint32_t s0_crc(const volatile uint8_t*p,uint32_t n){
 uint32_t c=0xffffffffu;
 while(n--){c^=*p++;for(unsigned i=0;i<8;++i)c=(c>>1)^((c&1u)?0xedb88320u:0u);}
 return ~c;
}
static bool vectors(const volatile uint8_t *p,uint32_t n,uint32_t base,uint32_t min_offset){
 if(n<min_offset+2u)return false;
 uint32_t sp=u32(p),entry=u32(p+4),pc=entry&~1u;
 return sp>RAM_BASE&&sp<=RAM_END&&!(sp&7u)&&(entry&1u)&&pc>=base+min_offset&&pc-base<=n-2u;
}
bool s0_app_vectors(const volatile uint8_t*p,uint32_t n){
 return image_size_valid(n)&&vectors(p,n,APP_BASE,8u);
}
bool s0_app_valid(const volatile uint8_t*p,const volatile uint8_t*m){
 if(u32(m)!=IMAGE_MAGIC)return false;
 uint32_t n=u32(m+4);
 return s0_app_vectors(p,n)&&s0_crc(p,n)==u32(m+8);
}
bool s0_stage1_valid(const volatile uint8_t*p,const volatile uint8_t*d){
 if(u32(d)!=S1_MAGIC||u32(d+4)!=S1_FORMAT||u32(d+8)!=S1_BASE)return false;
 if(s0_crc(d+4,24)!=u32(d+28))return false;
 uint32_t n=u32(d+12);
 return n<=S1_CAP&&vectors(p,n,S1_BASE,S1_VECTOR_BYTES)
   &&u32(p)==u32(d+20)&&u32(p+4)==u32(d+24)&&s0_crc(p,n)==u32(d+16);
}
BootDecision s0_decide(bool supported,bool app,bool stage1,BootRequest request,bool expired){
 if(!supported||request==REQUEST_RAM1)return BOOT_RAM1;
 if(request==REQUEST_STAGE1)return stage1?BOOT_STAGE1:BOOT_RAM1;
 if(!expired)return BOOT_WAIT;
 return app?BOOT_APP:stage1?BOOT_STAGE1:BOOT_RAM1;
}
