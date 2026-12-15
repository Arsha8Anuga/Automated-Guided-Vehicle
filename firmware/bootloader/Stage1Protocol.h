#pragma once
#include <stdint.h>
#include <stddef.h>
extern "C" void *memcpy(void *, const void *, size_t);
extern "C" void *memset(void *, int, size_t);
extern "C" int memcmp(const void *, const void *, size_t);
namespace ram2 {
constexpr unsigned kTraining=16,kHeader=16,kPayload=1024,kBody=kHeader+kPayload,kFrame=kTraining+kBody+4,kMaxEdges=10*kFrame;
constexpr unsigned kAck=32;
constexpr uint32_t kMagic=0x324d4152u,kAckMagic=0x324b4341u;
constexpr uint32_t DATA=1,FINISH=2;
enum Status:uint32_t{ACCEPTED=0,DUPLICATE=1,FINISHED=2,BAD_FRAME=3,BAD_SESSION=4,BAD_SEQUENCE=5,BAD_CONTENT=6,BAD_FINAL=7};
inline uint32_t get32(const uint8_t*p){return uint32_t(p[0])|(uint32_t(p[1])<<8)|(uint32_t(p[2])<<16)|(uint32_t(p[3])<<24);}
inline void put32(uint8_t*p,uint32_t v){for(unsigned i=0;i<4;++i)p[i]=uint8_t(v>>(8*i));}
inline uint32_t crcUpdate(uint32_t c,const uint8_t*p,size_t n){while(n--){c^=*p++;for(unsigned b=0;b<8;++b)c=(c>>1)^((c&1)?0xedb88320u:0u);}return c;}
inline uint32_t crc32(const uint8_t*p,size_t n){return ~crcUpdate(0xffffffffu,p,n);}
inline uint32_t randomWord(uint32_t&s){s^=s<<13;s^=s>>17;s^=s<<5;return s;}
inline void fillPayload(uint8_t*p,uint32_t seq){
 uint32_t seed=1001u+seq*7919u;
 for(unsigned i=0;i<kPayload;++i){
  switch(seq%20){
   case 0:p[i]=0;break;case 1:p[i]=255;break;case 2:p[i]=i&1?0xaa:0x55;break;case 3:p[i]=uint8_t(i);break;
   default:p[i]=uint8_t(randomWord(seed));break;
  }
 }
}
inline void makeFrame(uint8_t*f,uint32_t session,uint32_t seq,uint32_t type,const uint8_t*p){
 memset(f,0x55,kTraining);uint8_t*b=f+kTraining;
 put32(b,kMagic);put32(b+4,session);put32(b+8,seq);put32(b+12,type);
 memcpy(b+kHeader,p,kPayload);put32(b+kBody,crc32(b,kBody));
}
enum Error:unsigned { OK, COUNT, TRAINING, ZERO_DELTA, START, STOP, GAP, EXTRA, CRC_MISMATCH, DATA_ERROR };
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
 r.bitQ16=((sum/(10*kTraining-1))<<16)+(((sum%(10*kTraining-1))<<16)/(10*kTraining-1));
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
   if(!dt || elapsed>(r.bitQ16>>10)){
     r.error=GAP;r.edgeIndex=pos+1;return r;
   }
   at+=dt;++pos;high=!high;
 }
 r.edgeIndex=pos;
 if(pos+1!=n){r.error=EXTRA;return r;}
 for(unsigned i=0;i<kTraining;++i)if(out[i]!=0x55){r.error=TRAINING;return r;}
 uint32_t sent=0;for(unsigned i=0;i<4;++i)sent|=uint32_t(out[kTraining+kBody+i])<<(8*i);
 if(crc32(out+kTraining,kBody)!=sent){r.error=CRC_MISMATCH;return r;}
 r.error=OK;return r;
}

struct Receiver{
 uint32_t session=0,next=0,rolling=0xffffffffu,duplicates=0;
 bool finished=false;
 uint8_t last[kPayload]={};
 void begin(uint32_t id){session=id;next=0;rolling=0xffffffffu;duplicates=0;finished=false;}
 Status accept(const uint8_t*f){
  const uint8_t*b=f+kTraining;
  if(get32(b)!=kMagic||crc32(b,kBody)!=get32(b+kBody))return BAD_FRAME;
  if(get32(b+4)!=session)return BAD_SESSION;
  const uint32_t seq=get32(b+8),type=get32(b+12);
  const uint8_t*p=b+kHeader;
  if(type==DATA){
   if(next&&seq==next-1){if(memcmp(last,p,kPayload))return BAD_CONTENT;++duplicates;return DUPLICATE;}
   if(finished||seq!=next||next>=1000)return BAD_SEQUENCE;
   memcpy(last,p,kPayload);rolling=crcUpdate(rolling,p,kPayload);++next;return ACCEPTED;
  }
  if(type==FINISH){
   if(seq!=next||!next)return BAD_SEQUENCE;
   if(get32(p)!=~rolling)return BAD_FINAL;
   for(unsigned i=4;i<kPayload;++i)if(p[i])return BAD_CONTENT;
   if(finished)++duplicates;
   finished=true;return FINISHED;
  }
  return BAD_CONTENT;
 }
 void ack(uint8_t*a,uint32_t seq,Status status)const{
  put32(a,kAckMagic);put32(a+4,session);put32(a+8,seq);put32(a+12,status);put32(a+16,next);
  put32(a+20,~rolling);put32(a+24,duplicates);put32(a+28,crc32(a,28));
 }
};
inline bool ackValid(const uint8_t*a,uint32_t session,uint32_t seq){
 return get32(a)==kAckMagic&&get32(a+4)==session&&get32(a+8)==seq&&get32(a+28)==crc32(a,28);
}
}
