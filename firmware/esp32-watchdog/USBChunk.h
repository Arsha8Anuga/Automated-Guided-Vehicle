#pragma once
#include "RAM2Protocol.h"
namespace usbchunk {
constexpr unsigned kChunk=512,kHeader=16,kRaw=kHeader+kChunk+4,kEncoded=kRaw+kRaw/254+2;
constexpr uint32_t kMagic=0x32425355u; // USB2, little-endian
enum Status:uint32_t{OK=0,DUP=1,BAD_FRAME=2,BAD_SESSION=3,BAD_SEQ=4,BAD_CONTENT=5,COMPLETE=6};
inline unsigned decode(const uint8_t*in,unsigned n,uint8_t*out,unsigned cap){
 unsigned i=0,j=0;
 while(i<n){
  unsigned code=in[i++];if(!code||code-1>n-i||code-1>cap-j)return 0;
  for(unsigned k=1;k<code;++k){if(!in[i])return 0;out[j++]=in[i++];}
  if(code!=255&&i<n){if(j==cap)return 0;out[j++]=0;}
 }
 return j;
}
struct State{
 uint32_t id=0,size=0,expected=0,next=0,bytes=0,rolling=0xffffffffu,duplicates=0,nacks=0;
 void begin(uint32_t s,uint32_t n,uint32_t crc){id=s;size=n;expected=crc;next=0;bytes=0;rolling=0xffffffffu;duplicates=0;nacks=0;}
 Status accept(const uint8_t*p,unsigned n,uint8_t*image,uint32_t &seq){
  seq=next;
  if(n<kHeader+4||ram2::get32(p)!=kMagic||ram2::crc32(p,n-4)!=ram2::get32(p+n-4)){++nacks;return BAD_FRAME;}
  seq=ram2::get32(p+8);
  if(ram2::get32(p+4)!=id){++nacks;return BAD_SESSION;}
  uint32_t len=ram2::get32(p+12);
  if(len>kChunk||n!=kHeader+len+4){++nacks;return BAD_FRAME;}
  if(!len){if(seq==next&&bytes==size&&~rolling==expected&&ram2::crc32(image,size)==expected)return COMPLETE;++nacks;return BAD_CONTENT;}
  if(seq>=((size+kChunk-1)/kChunk)){++nacks;return BAD_SEQ;}
  uint32_t offset=seq*kChunk,remain=size-offset,required=remain<kChunk?remain:kChunk;
  if(len!=required){++nacks;return BAD_CONTENT;}
  if(next&&seq==next-1){if(memcmp(image+offset,p+kHeader,len)){++nacks;return BAD_CONTENT;}++duplicates;return DUP;}
  if(seq!=next||offset!=bytes){++nacks;return BAD_SEQ;}
  memcpy(image+offset,p+kHeader,len);rolling=ram2::crcUpdate(rolling,p+kHeader,len);bytes+=len;++next;return OK;
 }
 uint32_t ackCRC(uint32_t seq,Status status)const{
  uint8_t a[28];uint32_t v[]={id,seq,next,bytes,~rolling,uint32_t(status),duplicates};
  for(unsigned i=0;i<7;++i)ram2::put32(a+4*i,v[i]);
  return ram2::crc32(a,sizeof(a));
 }
};
}
