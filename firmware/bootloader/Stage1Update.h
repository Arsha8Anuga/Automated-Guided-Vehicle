#pragma once
#include "Stage1Protocol.h"
namespace s1 {
constexpr uint32_t kApp=0x08008000u,kEnd=0x08060000u,kCap=kEnd-kApp,kMeta=0x08004000u,kMagic=0x31475641u;
inline bool validSize(uint32_t n){return n>=512&&n<=kCap;}
inline bool validVectors(uint32_t sp,uint32_t entry,uint32_t n){return validSize(n)&&sp>0x20000000u&&sp<=0x20018000u&&!(sp&7u)&&(entry&1u)&&(entry&~1u)>=kApp+512u&&(entry&~1u)<kApp+n;}
inline bool range(uint32_t off,uint32_t len,uint32_t n){return validSize(n)&&len&&off<n&&len<=n-off;}
struct State{
 uint32_t id=0,size=0,expected=0,next=0,rolling=0xffffffffu,duplicates=0;
 bool finished=false,failed=false;uint8_t last[1024]={};
 void begin(uint32_t i,uint32_t n,uint32_t c){id=i;size=n;expected=c;next=0;rolling=0xffffffffu;duplicates=0;finished=false;failed=false;}
 template<class Write,class Verify,class Commit> ram2::Status accept(const uint8_t*f,Write write,Verify verify,Commit commit){
  const uint8_t*b=f+ram2::kTraining,*p=b+ram2::kHeader;
  if(ram2::get32(b)!=ram2::kMagic||ram2::crc32(b,ram2::kBody)!=ram2::get32(b+ram2::kBody))return ram2::BAD_FRAME;
  if(ram2::get32(b+4)!=id)return ram2::BAD_SESSION;
  if(failed||!validSize(size))return ram2::BAD_CONTENT;
  const uint32_t seq=ram2::get32(b+8),type=ram2::get32(b+12),blocks=(size+1023u)/1024u;
  if(type==ram2::DATA){
   if(seq>=blocks)return ram2::BAD_SEQUENCE;
   const uint32_t off=seq*1024u,remaining=size-off,n=remaining<1024u?remaining:1024u;
   for(unsigned i=n;i<1024;++i)if(p[i]!=255)return ram2::BAD_CONTENT;
   if(seq==0&&!validVectors(ram2::get32(p),ram2::get32(p+4),size))return ram2::BAD_CONTENT;
   if(next&&seq==next-1){if(memcmp(last,p,1024)||!verify(off,p,n)){failed=true;return ram2::BAD_CONTENT;}++duplicates;return ram2::DUPLICATE;}
   if(finished||seq!=next)return ram2::BAD_SEQUENCE;
   if(!range(off,n,size)||!write(off,p,n)||!verify(off,p,n)){failed=true;return ram2::BAD_CONTENT;}
   memcpy(last,p,1024);rolling=ram2::crcUpdate(rolling,p,n);++next;return ram2::ACCEPTED;
  }
  if(type!=ram2::FINISH||seq!=next||next!=blocks)return ram2::BAD_SEQUENCE;
  if(ram2::get32(p)!=expected||~rolling!=expected)return ram2::BAD_FINAL;
  for(unsigned i=4;i<1024;++i)if(p[i])return ram2::BAD_CONTENT;
  if(finished){++duplicates;return ram2::FINISHED;}
  if(!commit(size,expected)){failed=true;return ram2::BAD_FINAL;}
  finished=true;return ram2::FINISHED;
 }
 void ack(uint8_t*a,uint32_t seq,ram2::Status status)const{
  ram2::put32(a,ram2::kAckMagic);ram2::put32(a+4,id);ram2::put32(a+8,seq);ram2::put32(a+12,status);ram2::put32(a+16,next);ram2::put32(a+20,~rolling);ram2::put32(a+24,duplicates);ram2::put32(a+28,ram2::crc32(a,28));
 }
};
}
