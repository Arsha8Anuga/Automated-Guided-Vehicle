#include "Stage1Protocol.h"
#include <cassert>
#include <cstdio>
#include <vector>
#include <cmath>
using namespace ram2;
static std::vector<uint16_t> edgesFor(const uint8_t*f,double bit){
 std::vector<uint16_t> e;bool high=true;double t=65500;uint32_t s=42;
 for(unsigned i=0;i<kFrame;++i)for(unsigned b=0;b<10;++b){
  const bool v=b==0?false:(b==9?true:bool(f[i]&(1u<<(b-1))));
  if(v!=high){e.push_back(uint16_t(uint32_t(std::lround(t)+int(randomWord(s)%5)-2)));high=v;}t+=bit;
 }
 return e;
}
int main(){
 Receiver r;uint8_t f[kFrame],p[kPayload],out[kFrame],a[kAck];r.begin(1234);
 uint32_t c=0xffffffffu;unsigned frames=0;
 for(unsigned i=0;i<200;++i){
  fillPayload(p,i);makeFrame(f,1234,i,DATA,p);
  for(double scale:{.98,1.0,1.02}){
   auto e=edgesFor(f,84000000.0/921600*scale);assert(decode(e.data(),e.size(),84000000,921600,out).error==OK);
   assert(!memcmp(f,out,kFrame));++frames;
  }
  assert(r.accept(out)==ACCEPTED);c=crcUpdate(c,p,kPayload);
  if(i%10==0){assert(r.accept(out)==DUPLICATE);assert(r.next==i+1&&r.rolling==c);}
 }
 fillPayload(p,199);p[0]^=1;makeFrame(f,1234,199,DATA,p);assert(r.accept(f)==BAD_CONTENT);
 makeFrame(f,1234,201,DATA,p);assert(r.accept(f)==BAD_SEQUENCE);
 makeFrame(f,1235,200,DATA,p);assert(r.accept(f)==BAD_SESSION);
 makeFrame(f,1234,200,DATA,p);f[kFrame-1]^=1;assert(r.accept(f)==BAD_FRAME);
 memset(p,0,sizeof(p));put32(p,~c^1);makeFrame(f,1234,200,FINISH,p);assert(r.accept(f)==BAD_FINAL);
 put32(p,~c);makeFrame(f,1234,200,FINISH,p);assert(r.accept(f)==FINISHED);
 assert(r.accept(f)==FINISHED&&r.duplicates==21&&r.next==200&&r.rolling==c);
 r.ack(a,200,FINISHED);assert(ackValid(a,1234,200));a[10]^=1;assert(!ackValid(a,1234,200));
 std::printf("RAM2 OFFLINE PASS: %u decoded frames; 200 unique blocks, 21 duplicates, CRC=%08x; sequence/session/content/CRC/finish checks passed\n",frames,~c);
}
