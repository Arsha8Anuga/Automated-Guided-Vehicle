#pragma once
#include <stdint.h>
#include <stddef.h>

namespace pa11 {
constexpr unsigned kTraining=16, kPayload=1024, kFrame=kTraining+kPayload+4;
constexpr unsigned kMaxEdges=10*kFrame;
inline uint32_t prng(uint32_t &s) { s^=s<<13;s^=s>>17;s^=s<<5;return s; }
inline uint8_t pattern(unsigned mode, unsigned index, uint32_t &s) {
  switch(mode){
    case 0:return 0;case 1:return 255;case 2:return index&1?0xaa:0x55;
    case 3:return uint8_t(index);default:return uint8_t(prng(s));
  }
}
inline uint32_t crc32(const uint8_t *p,size_t n){
 uint32_t c=0xffffffffu;
 while(n--){c^=*p++;for(unsigned b=0;b<8;++b)c=(c>>1)^((c&1)?0xedb88320u:0u);}
 return ~c;
}
inline void makeFrame(uint8_t *out,unsigned mode,uint32_t seed){
 for(unsigned i=0;i<kTraining;++i)out[i]=0x55;
 if(!seed)seed=1;
 for(unsigned i=0;i<kPayload;++i)out[kTraining+i]=pattern(mode,i,seed);
 const uint32_t crc=crc32(out+kTraining,kPayload);
 for(unsigned i=0;i<4;++i)out[kTraining+kPayload+i]=uint8_t(crc>>(8*i));
}
enum Error:unsigned { OK, COUNT, TRAINING, ZERO_DELTA, START, STOP, GAP, EXTRA, CRC_MISMATCH, DATA };
struct Result{Error error;unsigned decoded;uint32_t bitQ16;unsigned edgeIndex;};
// Capture starts with idle high. First transition must therefore be falling.
// 16-bit timestamps can wrap between edges, provided no edge gap reaches 65536 ticks.
// Each byte is independently synchronized to its falling start edge.
inline Result decode(const volatile uint16_t *e,unsigned n,uint32_t timerHz,uint32_t baud,uint8_t *out){
 Result r={COUNT,0,0,0};
 if(n<10*kTraining || n>kMaxEdges || !baud || timerHz/baud<12 || timerHz/baud>1000)return r;
 const uint32_t nominal=(timerHz+baud/2)/baud;
 const uint32_t tolerance=nominal/20+3;
 uint32_t sum=0;
 for(unsigned j=1;j<10*kTraining;++j){
   const uint32_t dt=uint16_t(e[j]-e[j-1]);
   if(!dt || dt+tolerance<nominal || dt>nominal+tolerance){r.error=TRAINING;r.edgeIndex=j;return r;}
   sum+=dt;
 }
 // Q16 fractional period. 159 intervals, bounded by nominal/tolerance above.
 r.bitQ16=uint32_t((uint64_t(sum)<<16)/(10*kTraining-1));
 unsigned pos=0;uint32_t at=0;bool high=false;
 for(unsigned i=0;i<kFrame;++i){
   if(high){r.error=START;r.edgeIndex=pos;return r;}
   const uint32_t start=at;uint8_t data=0;
   for(unsigned b=0;b<10;++b){
     const uint32_t sample=start+(((2*b+1)*r.bitQ16+65536u)>>17);
     while(pos+1<n){
       const uint32_t dt=uint16_t(e[pos+1]-e[pos]);
       if(!dt){r.error=ZERO_DELTA;r.edgeIndex=pos+1;return r;}
       if(at+dt>sample)break;
       at+=dt;++pos;high=!high;
     }
     if(b==0 && high){r.error=START;r.edgeIndex=pos;return r;}
     if(b>=1 && b<=8 && high)data|=1u<<(b-1);
     if(b==9 && !high){r.error=STOP;r.edgeIndex=pos;return r;}
   }
   out[i]=data;r.decoded=i+1;
   if(i+1==kFrame)break;
   if(pos+1>=n){r.error=COUNT;r.edgeIndex=pos;return r;}
   const uint32_t dt=uint16_t(e[pos+1]-e[pos]);
   // Reject long idle gaps; the experiment requires continuous UART bursts.
   const uint32_t elapsed=at+dt-start;
   if(!dt || elapsed>uint32_t((uint64_t(r.bitQ16)*64)>>16)){
     r.error=GAP;r.edgeIndex=pos+1;return r;
   }
   at+=dt;++pos;high=!high;
 }
 r.edgeIndex=pos;
 if(pos+1!=n){r.error=EXTRA;return r;}
 for(unsigned i=0;i<kTraining;++i)if(out[i]!=0x55){r.error=TRAINING;return r;}
 uint32_t sent=0;for(unsigned i=0;i<4;++i)sent|=uint32_t(out[kTraining+kPayload+i])<<(8*i);
 if(crc32(out+kTraining,kPayload)!=sent){r.error=CRC_MISMATCH;return r;}
 r.error=OK;return r;
}
inline unsigned comparePayload(const uint8_t *out,unsigned mode,uint32_t seed){
 if(!seed)seed=1;unsigned errors=0;
 for(unsigned i=0;i<kPayload;++i)if(out[kTraining+i]!=pattern(mode,i,seed))++errors;
 return errors;
}
}
