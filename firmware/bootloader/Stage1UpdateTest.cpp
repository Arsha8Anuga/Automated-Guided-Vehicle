#include "Stage1Update.h"
#include <assert.h>
#include <stdio.h>
static uint8_t image[s1::kCap],flash[s1::kCap],p[1024],frame[ram2::kFrame];
int main(int argc,char**argv){
 assert(argc==2);auto*f=fopen(argv[1],"rb");assert(f);unsigned n=fread(image,1,sizeof(image),f);fclose(f);
 assert(n==54336&&ram2::crc32(image,n)==0x05aef19f&&s1::validVectors(ram2::get32(image),ram2::get32(image+4),n));
 assert(!s1::validSize(511)&&!s1::validSize(s1::kCap+1)&&s1::validSize(s1::kCap));
 assert(!s1::range(0xffffffffu,4,n)&&!s1::range(n,1,n)&&!s1::range(n-1,2,n)&&s1::range(n-1,1,n));
 assert(!s1::validVectors(0x20018000,0x08060001,n));
 uint32_t crc=ram2::crc32(image,n);unsigned writes=0,commits=0;
 auto write=[&](uint32_t off,const uint8_t*q,unsigned len){assert(s1::range(off,len,n));++writes;memcpy(flash+off,q,len);return true;};
 auto verify=[&](uint32_t off,const uint8_t*q,unsigned len){return !memcmp(flash+off,q,len);};
 auto commit=[&](uint32_t len,uint32_t c){++commits;return len==n&&c==crc&&!memcmp(flash,image,n);};
 s1::State r;r.begin(15,n,crc);
 memset(flash,255,sizeof(flash));memset(p,0,1024);ram2::put32(p,crc);
 ram2::makeFrame(frame,15,0,ram2::FINISH,p);assert(r.accept(frame,write,verify,commit)==ram2::BAD_SEQUENCE&&commits==0);
 unsigned blocks=(n+1023)/1024;
 for(unsigned i=0;i<blocks;++i){
  unsigned len=n-i*1024; if(len>1024)len=1024;
  memset(p,255,1024);memcpy(p,image+i*1024,len);
  ram2::makeFrame(frame,16,i,ram2::DATA,p);assert(r.accept(frame,write,verify,commit)==ram2::BAD_SESSION);
  ram2::makeFrame(frame,15,i,ram2::DATA,p);
  frame[ram2::kFrame-1]^=1;assert(r.accept(frame,write,verify,commit)==ram2::BAD_FRAME);frame[ram2::kFrame-1]^=1;
  assert(r.accept(frame,write,verify,commit)==ram2::ACCEPTED&&commits==0);
  if(i==17){assert(r.accept(frame,write,verify,commit)==ram2::DUPLICATE&&writes==18);}
 }
 assert(writes==54&&commits==0&&n%1024==64);
 memset(p,0,1024);ram2::put32(p,crc^1);ram2::makeFrame(frame,15,blocks,ram2::FINISH,p);
 assert(r.accept(frame,write,verify,commit)==ram2::BAD_FINAL&&commits==0);
 ram2::put32(p,crc);ram2::makeFrame(frame,15,blocks,ram2::FINISH,p);
 assert(r.accept(frame,write,verify,commit)==ram2::FINISHED&&commits==1);
 assert(r.accept(frame,write,verify,commit)==ram2::FINISHED&&commits==1);
 assert(!memcmp(image,flash,n));for(unsigned i=n;i<sizeof(flash);++i)assert(flash[i]==255);
 r.begin(16,n,crc);assert(!r.finished&&!r.failed&&r.next==0); // volatile session lost; never auto-commit
 printf("STAGE1 STATE PASS blocks=%u bytes=%u writes=%u commits=%u crc=%08X; bounds/vector/session/CRC/duplicate/early finish\n",blocks,n,writes,commits,crc);
}
