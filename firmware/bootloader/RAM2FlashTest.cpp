#include "RAM2Flash.h"
#include <cassert>
#include <cstdio>
#include <vector>
int main(){
 using namespace f7;
 assert(range(0,1)&&range(kCapacity-1,1)&&!range(kCapacity,1)&&!range(1,0)&&!range(0xffffffffu,4)&&!range(kCapacity-1,2));
 std::vector<uint8_t> flash(kCapacity,255),image(54336);
 assert(inspect(flash.data())==0);
 for(unsigned i=0;i<256;++i)flash[i]=uint8_t(i);
 flash[256]=0xa5;assert(inspect(flash.data())==1&&volatileCRC(flash.data(),kCapacity)==kFixtureCRC);
 flash[1000]=0;assert(inspect(flash.data())==2);
 std::fill(flash.begin(),flash.end(),255);
 uint32_t seed=123;for(auto &b:image)b=uint8_t(ram2::randomWord(seed));
 const uint32_t crc=ram2::crc32(image.data(),image.size());
 State state;state.begin(77,image.size(),crc);uint8_t payload[1024],frame[ram2::kFrame];unsigned writes=0;
 auto write=[&](uint32_t off,const uint8_t*p,unsigned n){assert(range(off,n));++writes;memcpy(flash.data()+off,p,n);return true;};
 auto verify=[&](uint32_t off,const uint8_t*p,unsigned n,bool final){return final?volatileCRC(flash.data(),n)==crc:memcmp(flash.data()+off,p,n)==0;};
 const unsigned blocks=(image.size()+1023)/1024;
 for(unsigned i=0;i<blocks;++i){unsigned n=length(image.size(),i);memset(payload,255,1024);memcpy(payload,image.data()+1024*i,n);
  ram2::makeFrame(frame,77,i,ram2::DATA,payload);
  assert(state.accept(frame,write,verify)==ram2::ACCEPTED);
  if(i==17){assert(state.accept(frame,write,verify)==ram2::DUPLICATE);assert(writes==18);}
 }
 assert(writes==blocks&&~state.rolling==crc&&length(image.size(),blocks-1)==64);
 assert(!memcmp(flash.data(),image.data(),image.size()));
 for(size_t i=image.size();i<flash.size();++i)assert(flash[i]==255);
 memset(payload,0,1024);ram2::put32(payload,crc);ram2::makeFrame(frame,77,blocks,ram2::FINISH,payload);
 assert(state.accept(frame,write,verify)==ram2::FINISHED);
 assert(state.accept(frame,write,verify)==ram2::FINISHED&&writes==blocks);
 flash[0]^=1;assert(state.accept(frame,write,verify)==ram2::BAD_FINAL);
 printf("F7 OFFLINE PASS: %u blocks, %zu bytes, partial final block 64 B, duplicate no rewrite, range/fixture/readback checks passed\n",blocks,image.size());
}
