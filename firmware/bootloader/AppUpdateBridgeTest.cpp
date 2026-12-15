#include "AppUpdateBridgeCore.h"
#include "USBChunk.h"
#include <assert.h>
#include <stdio.h>
#include <string.h>
static uint8_t image[appbridge::kCapacity],received[appbridge::kCapacity];
static uint8_t raw[usbchunk::kRaw],encoded[usbchunk::kEncoded],frame[ram2::kFrame],payload[1024],ack[32];
static unsigned encode(const uint8_t*p,unsigned n){
 unsigned code=1,start=0,pos=1;
 for(unsigned i=0;i<n;++i){if(p[i]==0){encoded[start]=uint8_t(code);start=pos++;code=1;}else{encoded[pos++]=p[i];if(++code==255){encoded[start]=255;start=pos++;code=1;}}}
 encoded[start]=uint8_t(code);return pos;
}
static unsigned packet(uint32_t id,uint32_t seq,const uint8_t*p,unsigned n,bool bad=false){
 ram2::put32(raw,usbchunk::kMagic);ram2::put32(raw+4,id);ram2::put32(raw+8,seq);ram2::put32(raw+12,n);
 if(n)memcpy(raw+16,p,n);
 ram2::put32(raw+16+n,ram2::crc32(raw,16+n)^(bad?1u:0u));
 return encode(raw,20+n);
}
int main(int argc,char**argv){
 assert(argc==3);FILE*f=fopen(argv[1],"rb");assert(f);unsigned size=fread(image,1,sizeof(image),f);assert(!ferror(f)&&fgetc(f)==EOF);fclose(f);
 appbridge::Manifest m{13579u,size,ram2::crc32(image,size),ram2::get32(image),ram2::get32(image+4),1,2,3};
 assert(appbridge::imageOK(m,image));auto invalid=m;invalid.size=appbridge::kCapacity+1;assert(!appbridge::valid(invalid));
 invalid=m;invalid.entry=0x08060001;assert(!appbridge::valid(invalid));
 invalid=m;invalid.crc^=1;assert(!appbridge::imageOK(invalid,image));
 usbchunk::State rx;rx.begin(12345,size,m.crc);
 unsigned chunks=(size+511)/512,seq=0;
 for(unsigned i=0;i<chunks;++i){
  unsigned n=size-i*512;if(n>512)n=512;
  if(i==4){unsigned k=packet(rx.id,i,image+i*512,n,true);unsigned z=usbchunk::decode(encoded,k,raw,sizeof(raw));assert(rx.accept(raw,z,received,seq)==usbchunk::BAD_FRAME);}
  unsigned k=packet(rx.id,i,image+i*512,n);unsigned z=usbchunk::decode(encoded,k,raw,sizeof(raw));
  assert(rx.accept(raw,z,received,seq)==usbchunk::OK&&seq==i);
  if(i==17)assert(rx.accept(raw,z,received,seq)==usbchunk::DUP);
 }
 unsigned k=packet(rx.id,chunks,nullptr,0);unsigned z=usbchunk::decode(encoded,k,raw,sizeof(raw));
 assert(rx.accept(raw,z,received,seq)==usbchunk::COMPLETE&&rx.duplicates==1&&rx.nacks==1&&!memcmp(image,received,size));
 f=fopen(argv[2],"wb");assert(f);uint32_t rolling=0xffffffffu;unsigned blocks=(size+1023)/1024;
 for(unsigned i=0;i<=blocks;++i){
  bool end=i==blocks;
  if(end){memset(payload,0,1024);ram2::put32(payload,m.crc);}else{unsigned n=appbridge::payload(m,received,i,payload);rolling=ram2::crcUpdate(rolling,payload,n);}
  ram2::makeFrame(frame,m.id,i,end?ram2::FINISH:ram2::DATA,payload);assert(fwrite(frame,1,sizeof(frame),f)==sizeof(frame));
  ram2::put32(ack,ram2::kAckMagic);ram2::put32(ack+4,m.id);ram2::put32(ack+8,i);ram2::put32(ack+12,end?ram2::FINISHED:ram2::ACCEPTED);
  ram2::put32(ack+16,i+(end?0:1));ram2::put32(ack+20,~rolling);ram2::put32(ack+24,0);ram2::put32(ack+28,ram2::crc32(ack,28));
  assert(appbridge::ackOK(ack,m,i,end,~rolling));ack[28]^=1;assert(!appbridge::ackOK(ack,m,i,end,~rolling));ack[28]^=1;
  assert(!appbridge::ackOK(ack,m,i,end,~rolling^1));
 }
 fclose(f);assert(~rolling==m.crc);
 printf("BRIDGE OFFLINE PASS usb_chunks=%u duplicate=1 corrupt=1 ram2_data=%u finish=1 bytes=%u crc=%08X frames_exported=%u\n",chunks,blocks,size,m.crc,blocks+1);
}
