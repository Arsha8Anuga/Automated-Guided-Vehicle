#include "Stage1Installer.h"
static bool eq(const volatile uint8_t*p,const uint8_t*q,uint32_t n){while(n--)if(*p++!=*q++)return false;return true;}
static bool erased(const volatile uint8_t*p,uint32_t n){while(n--)if(*p++!=255u)return false;return true;}
bool i7_package_valid(const I7Package*p){
 return p&&p->image&&p->descriptor&&p->scratch&&p->image_size>=514u&&p->image_size<=S1_CAP
   &&p->scratch_size>0u&&p->scratch_size<=S1_CAP
   &&((uint32_t)p->descriptor[12]|((uint32_t)p->descriptor[13]<<8)|((uint32_t)p->descriptor[14]<<16)|((uint32_t)p->descriptor[15]<<24))==p->image_size
   &&s0_stage1_valid(p->image,p->descriptor);
}
// Prefix is in PROGRAM order: image, descriptor body, magic LAST. Torn
// bytes or non-FF data after first missing expected byte are quarantined.
static bool prefix_byte(uint8_t actual,uint8_t expected,bool *missing){
 if(*missing)return actual==255u;
 if(actual==expected)return true;
 if(actual==255u){*missing=true;return true;}
 return false;
}
I7State i7_classify(const volatile uint8_t*live,const I7Package*p){
 if(!i7_package_valid(p))return I7_FOREIGN;
 if(eq(live,p->scratch,p->scratch_size)&&erased(live+p->scratch_size,S1_END-S1_BASE-p->scratch_size))return I7_SCRATCH;
 if(erased(live,S1_END-S1_BASE))return I7_BLANK;
 if(!erased(live+p->image_size,S1_CAP-p->image_size))return I7_FOREIGN;
 bool missing=false;
 for(uint32_t i=0;i<p->image_size;++i)if(!prefix_byte(live[i],p->image[i],&missing))return I7_FOREIGN;
 for(unsigned i=4;i<32;++i)if(!prefix_byte(live[S1_CAP+i],p->descriptor[i],&missing))return I7_FOREIGN;
 for(unsigned i=0;i<4;++i)if(!prefix_byte(live[S1_CAP+i],p->descriptor[i],&missing))return I7_FOREIGN;
 return missing?I7_PREFIX:I7_COMPLETE;
}
static bool protected_ok(I7IO*io,uint32_t expected){
 return io->locked(io->context)&&s0_crc(io->read(io->context,BOOT_BASE),S1_BASE-BOOT_BASE)==expected;
}
bool i7_install(I7IO*io,const I7Package*p,uint32_t prior,uint32_t protected_crc,uint32_t mode){
 if(!i7_package_valid(p)||!(mode==1u||mode==2u)||!protected_ok(io,protected_crc))return false;
 const volatile uint8_t*live=io->read(io->context,S1_BASE);
 if(s0_crc(live,S1_END-S1_BASE)!=prior)return false;
 I7State state=i7_classify(live,p);
 if(state==I7_COMPLETE)return s0_stage1_valid(live,live+S1_CAP);
 if((mode==1u&&state!=I7_SCRATCH)||(mode==2u&&state!=I7_PREFIX&&state!=I7_BLANK))return false;
 if(!io->erase7(io->context)||!erased(live,S1_END-S1_BASE)||!protected_ok(io,protected_crc))return false;
 for(uint32_t off=0;off<p->image_size;){
  uint32_t n=p->image_size-off;if(n>256u)n=256u;
  if(!io->write7(io->context,S1_BASE+off,p->image+off,n)||!eq(live+off,p->image+off,n)||!io->locked(io->context))return false;
  off+=n;
 }
 if(!eq(live,p->image,p->image_size)||!erased(live+p->image_size,S1_CAP-p->image_size)||!erased(live+S1_CAP,32)||!protected_ok(io,protected_crc))return false;
 // Commit body first. Magic remains FF until exact full readback succeeds.
 if(!io->write7(io->context,S1_DESC+4,p->descriptor+4,28)||!eq(live+S1_CAP+4,p->descriptor+4,28)||!erased(live+S1_CAP,4)||!protected_ok(io,protected_crc))return false;
 if(!io->write7(io->context,S1_DESC,p->descriptor,4)||!eq(live+S1_CAP,p->descriptor,4))return false;
 return protected_ok(io,protected_crc)&&i7_classify(live,p)==I7_COMPLETE&&s0_stage1_valid(live,live+S1_CAP);
}
