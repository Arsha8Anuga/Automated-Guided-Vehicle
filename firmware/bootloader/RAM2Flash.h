#pragma once
#include "RAM2Protocol.h"
namespace f7 {
constexpr uint32_t kBase=0x08060000u,kEnd=0x08080000u,kCapacity=kEnd-kBase;
constexpr uint32_t kProtectedBase=0x08000000u;
constexpr uint32_t kFixtureCRC=0x11462241u;
inline bool range(uint32_t offset,uint32_t n){return n&&offset<kCapacity&&n<=kCapacity-offset;}
inline unsigned length(uint32_t size,uint32_t seq){if(!size||size>kCapacity||seq>=((size+1023u)/1024u))return 0;uint32_t left=size-seq*1024u;return left<1024u?left:1024u;}
inline bool padding(const uint8_t*p,unsigned n){for(unsigned i=n;i<1024;++i)if(p[i]!=0xff)return false;return true;}
inline uint32_t volatileCRC(const volatile uint8_t*p,uint32_t n){uint32_t c=0xffffffffu;while(n--){uint8_t v=*p++;c=ram2::crcUpdate(c,&v,1);}return ~c;}
inline unsigned inspect(const volatile uint8_t*p){
 bool blank=true,fixture=true;
 for(uint32_t i=0;i<kCapacity;++i){uint8_t v=p[i];blank&=v==255;uint8_t expected=i<256?uint8_t(i):i==256?0xa5:255;fixture&=v==expected;}
 return blank?0:fixture?1:2;
}
struct State{
 uint32_t id=0,size=0,expected=0,next=0,rolling=0xffffffffu,duplicates=0;
 bool finished=false,failed=false;uint8_t last[1024]={};
 void begin(uint32_t s,uint32_t n,uint32_t c){id=s;size=n;expected=c;next=0;rolling=0xffffffffu;duplicates=0;finished=false;failed=false;}
 // The callback must persist and verify the block before returning true.
 template<class Write,class Verify> ram2::Status accept(const uint8_t*f,Write write,Verify verify){
  const uint8_t*b=f+ram2::kTraining,*p=b+ram2::kHeader;
  if(ram2::get32(b)!=ram2::kMagic||ram2::crc32(b,ram2::kBody)!=ram2::get32(b+ram2::kBody))return ram2::BAD_FRAME;
  if(ram2::get32(b+4)!=id)return ram2::BAD_SESSION;
  if(failed)return ram2::BAD_CONTENT;
  uint32_t seq=ram2::get32(b+8),type=ram2::get32(b+12);
  if(type==ram2::DATA){
   unsigned n=length(size,seq);
   if(!n||!padding(p,n))return ram2::BAD_CONTENT;
   if(next&&seq==next-1){if(memcmp(last,p,1024)||!verify(seq*1024u,p,n,false)){failed=true;return ram2::BAD_CONTENT;}++duplicates;return ram2::DUPLICATE;}
   if(finished||seq!=next)return ram2::BAD_SEQUENCE;
   if(!write(seq*1024u,p,n)||!verify(seq*1024u,p,n,false)){failed=true;return ram2::BAD_CONTENT;}
   memcpy(last,p,1024);rolling=ram2::crcUpdate(rolling,p,n);++next;return ram2::ACCEPTED;
  }
  if(type==ram2::FINISH){
   if(seq!=next||next!=(size+1023u)/1024u)return ram2::BAD_SEQUENCE;
   if(ram2::get32(p)!=expected||~rolling!=expected)return ram2::BAD_FINAL;
   for(unsigned i=4;i<1024;++i)if(p[i])return ram2::BAD_CONTENT;
   if(!verify(0,nullptr,size,true)){failed=true;return ram2::BAD_FINAL;}
   if(finished)++duplicates;finished=true;return ram2::FINISHED;
  }return ram2::BAD_CONTENT;
 }
 void ack(uint8_t*a,uint32_t seq,ram2::Status status)const{
  ram2::put32(a,ram2::kAckMagic);ram2::put32(a+4,id);ram2::put32(a+8,seq);ram2::put32(a+12,status);ram2::put32(a+16,next);ram2::put32(a+20,~rolling);ram2::put32(a+24,duplicates);ram2::put32(a+28,ram2::crc32(a,28));
 }
};
}
