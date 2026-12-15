#include "PA11Binary.h"
#include <cstdio>
#include <cstdlib>
#include <cmath>
#include <vector>
#include <cassert>
using namespace pa11;
static std::vector<uint16_t> edgesFor(const uint8_t *data,double period,uint32_t seed,unsigned start,unsigned idle=0){
 std::vector<uint16_t> e;bool high=true;double t=start;
 for(unsigned i=0;i<kFrame;++i){
  for(unsigned b=0;b<10;++b){
   bool v=b==0?false:(b==9?true:((data[i]>>(b-1))&1));
   if(v!=high){int jitter=int(prng(seed)%5)-2;e.push_back(uint16_t(uint32_t(std::lround(t)+jitter)));high=v;}
   t+=period;
  }
  t+=idle*period;
 }
 return e;
}
int main(){
 uint8_t in[kFrame],out[kFrame];unsigned passed=0;
 for(unsigned rate: {115200u,460800u,921600u}){
  for(unsigned mode=0;mode<=4;++mode){
   for(unsigned seed=1;seed<=40;++seed){
    makeFrame(in,mode,seed);
    for(double scale:{.98,1.0,1.02}){
     auto e=edgesFor(in,84000000.0/rate*scale,seed*37,65500);
     auto r=decode(e.data(),e.size(),84000000,rate,out);
     if(r.error!=OK||comparePayload(out,mode,seed)||r.decoded!=kFrame){
       std::printf("FAIL rate=%u mode=%u seed=%u error=%u decoded=%u edge=%u\n",rate,mode,seed,r.error,r.decoded,r.edgeIndex);return 1;}
     ++passed;
    }
   }
  }
 }
 makeFrame(in,4,123);
 auto valid=edgesFor(in,92.0,42,65500);
 assert(decode(valid.data(),valid.size(),84000000,921600,out).error==OK);
 // Explicit error detection: bit corruption with unchanged CRC; truncated capture; extra edges; zero intervals.
 in[kTraining+50]^=1;
 auto corrupt=edgesFor(in,92.0,42,65500);
 assert(decode(corrupt.data(),corrupt.size(),84000000,921600,out).error==CRC_MISMATCH);
 assert(decode(valid.data(),valid.size()-2,84000000,921600,out).error!=OK);
 auto extra=valid;extra.push_back(uint16_t(extra.back()+92));extra.push_back(uint16_t(extra.back()+184));
 assert(decode(extra.data(),extra.size(),84000000,921600,out).error!=OK);
 auto zero=valid;zero[300]=zero[299];assert(decode(zero.data(),zero.size(),84000000,921600,out).error!=OK);
 // Valid CRC but wrong data must still be detected by independent pattern check.
 makeFrame(in,4,124);auto wrong=edgesFor(in,92.0,42,65500);
 assert(decode(wrong.data(),wrong.size(),84000000,921600,out).error==OK);
 assert(comparePayload(out,4,123)>0);
 assert(crc32(reinterpret_cast<const uint8_t*>("123456789"),9)==0xcbf43926u);
 std::printf("OFFLINE PASS: %u frames, %u payload bytes, 6 negative/reference checks\n",passed,passed*kPayload);
}
