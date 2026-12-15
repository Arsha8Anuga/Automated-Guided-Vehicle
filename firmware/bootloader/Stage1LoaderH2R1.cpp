#include "Stage1Transaction.h"
#include "H2R1Session.h"
extern "C" {
#include "board.h"
bool hard_flash_ok(void);
void *memcpy(void *d,const void *s,size_t n){auto *a=(uint8_t*)d;auto *b=(const uint8_t*)s;while(n--)*a++=*b++;return d;}
void *memset(void *d,int v,size_t n){auto *a=(uint8_t*)d;while(n--)*a++=uint8_t(v);return d;}
int memcmp(const void *a,const void *b,size_t n){auto *p=(const uint8_t*)a;auto *q=(const uint8_t*)b;while(n--){if(*p!=*q)return int(*p)-int(*q);++p;++q;}return 0;}
void __aeabi_memcpy(void*d,const void*s,size_t n){memcpy(d,s,n);}
void __aeabi_memcpy4(void*d,const void*s,size_t n){memcpy(d,s,n);}
void __aeabi_memcpy8(void*d,const void*s,size_t n){memcpy(d,s,n);}
void __aeabi_memset(void*d,size_t n,int v){memset(d,v,n);}
void __aeabi_memclr(void*d,size_t n){memset(d,0,n);}
void __aeabi_memclr4(void*d,size_t n){memset(d,0,n);}
void __aeabi_memclr8(void*d,size_t n){memset(d,0,n);}
}
namespace {
using namespace h2r1;
Mmio hw;
#define R(a) Mmio::word(a)
constexpr uint32_t base=0x08060000u,end=0x08080000u;
constexpr uint32_t edgeCapacity=ram2::kMaxEdges+1;
alignas(4) volatile uint16_t edges[edgeCapacity];
static uint8_t frame[ram2::kFrame],ack[ram2::kAck];
static s1::State receiver;
SessionHealth sessionHealth;
// Clock startup failure: try to recover HSI/control TX for a bounded diagnostic.
void clockFault(){
 R(rcc)|=1u;
 if(waitMask(hw, rcc,2u,2u)){
  R(rcc+8)&=~3u;
  if(waitMask(hw, rcc+8,12u,0)){
   R(rcc+8)&=~((15u<<4)|(7u<<10)|(7u<<13));
   R(usart+12)=0;R(usart+8)=(16000000u+1200u)/2400u;R(usart+12)=(1u<<13)|(1u<<3);
   const char*p="RAM2 S1 ERR CLOCK\n";
   while(*p&&waitMask(hw, usart,1u<<7,1u<<7))R(usart+4)=uint8_t(*p++);
   (void)waitMask(hw, usart,1u<<6,1u<<6);
  }
 }
 // Pending boot-health marker remains; don't reset autonomously or permit writes.
 for(;;){}
}
bool armCapture() {
 return armDMA(hw, uint32_t(reinterpret_cast<uintptr_t>(edges)), edgeCapacity);
}
void keepReadOnlyAfterDmaFault() {
 // Driver DMA harus berhenti sebelum buffer digunakan lagi.
 const bool stopped = stopDMA(hw);
 rxInput(hw);
 if (!stopped) {
  if (waitMask(hw, usart, 1u << 6, 1u << 6)) {
   R(usart + 12) = 0;
   R(usart + 8) = (cpu + 1200u) / 2400u;
   R(usart + 12) = (1u << 13) | (1u << 3);
   for (const char *p = closeLine(Close::DmaError); *p; ++p) {
    if (!waitMask(hw, usart, 1u << 7, 1u << 7)) break;
    R(usart + 4) = uint8_t(*p);
   }
   if (waitMask(hw, usart, 1u << 7, 1u << 7)) R(usart + 4) = '\n';
  }
  for (;;) {}
 }
}
bool dmaPreflight() {
 if (!sessionHealth.allowBegin()) return false;
 captureClocks(hw);
 if (armCapture()) {
  const Capture quiet = finishCapture(hw, true);
  rxInput(hw);
  if (sessionHealth.observe(quiet, edgeCapacity) == Frame::Idle && quiet.high) return true;
 } else {
  sessionHealth.dmaFailure();
 }
 if (!sessionHealth.dmaFault) sessionHealth.dmaFailure();
 keepReadOnlyAfterDmaFault();
 return false;
}
void baud(uint32_t b){while(!(R(usart)&(1u<<6))){} R(usart+12)=0;R(usart+8)=(cpu+b/2)/b;R(usart+12)=(1u<<13)|(1u<<3);}
void sendBytes(const uint8_t*p,unsigned n){while(n--){while(!(R(usart)&(1u<<7))){}R(usart+4)=*p++;}while(!(R(usart)&(1u<<6))){}}
uint32_t crcAt(uint32_t a,uint32_t n){uint32_t c=0xffffffffu;auto *p=flash_read(a);while(n--){uint8_t b=*p++;c=ram2::crcUpdate(c,&b,1);}return ~c;}
bool blank(uint32_t a,uint32_t n){auto *p=flash_read(a);while(n--)if(*p++!=255)return false;return true;}
bool equalFlash(uint32_t a,const uint8_t*p,unsigned n){auto*q=flash_read(a);while(n--)if(*q++!=*p++)return false;return true;}
bool locked(){return hard_flash_ok();}
struct IO{
 bool locked(){return ::locked();}
 const volatile uint8_t*read(uint32_t a){return flash_read(a);}
 uint32_t crc(uint32_t a,uint32_t n){return crcAt(a,n);}
 bool blank(uint32_t a,uint32_t n){return ::blank(a,n);}
 bool equal(uint32_t a,const uint8_t*p,unsigned n){return equalFlash(a,p,n);}
 bool erase(unsigned sector){return flash_erase(sector);}
 bool write(uint32_t a,const uint8_t*p,unsigned n){return flash_write(a,p,n);}
};
IO io;
void txText(const char*s){while(*s){while(!(R(usart)&(1u<<7))){}R(usart+4)=uint8_t(*s++);}}
void txNum(uint32_t v){char b[11];unsigned n=0;do{b[n++]=char('0'+v%10);v/=10;}while(v);while(n){while(!(R(usart)&(1u<<7))){}R(usart+4)=uint8_t(b[--n]);}}
void field(const char*k,uint32_t v){txText(k);txNum(v);}
void query(uint32_t n){
 // Jaga host lama agar pembacaan slot saja tidak dianggap transaksi sukses.
 if(sessionHealth.healthFault){wire_send(closeLine(Close::HealthError));return;}
 if(sessionHealth.dmaFault){wire_send(closeLine(Close::DmaError));return;}
 if(!target_supported()||!appslot::validSize(n)||!locked()||R(0xe000ed08u)!=base){wire_send("RAM2 S1 ERR STATUS");return;}
 const auto*m=reinterpret_cast<const volatile uint32_t*>(META_BASE);
 const auto*v=reinterpret_cast<const volatile uint32_t*>(APP_BASE);
 txText("RAM2 S1 STATUS");
 field(" uid0=",R(0x1fff7a10u));field(" uid1=",R(0x1fff7a14u));field(" uid2=",R(0x1fff7a18u));
 field(" boot=",crcAt(BOOT_BASE,0x4000u));field(" loader=",crcAt(base,end-base));field(" slot=",crcAt(META_BASE,appslot::kSlotLen));
 field(" valid=",s0_app_valid(flash_read(APP_BASE),flash_read(META_BASE))?1u:0u);
 field(" self=",s0_stage1_valid(flash_read(base),flash_read(S1_DESC))?1u:0u);
 field(" magic=",m[0]);field(" size=",m[1]);field(" meta=",m[2]);
 field(" image=",crcAt(APP_BASE,n));field(" sp=",v[0]);field(" entry=",v[1]);field(" lock=",locked()?1u:0u);
 wire_send("");
}
void readSlot(uint32_t id,uint32_t block){
 if(!id||block>=appslot::kSlotLen/1024u||!locked()){wire_send("RAM2 S1 ERR READ");return;}
 static uint8_t p[1044];ram2::put32(p,0x32444252u);ram2::put32(p+4,id);ram2::put32(p+8,block);ram2::put32(p+12,1024);
 const volatile uint8_t*v=flash_read(META_BASE+block*1024u);for(unsigned i=0;i<1024;++i)p[16+i]=v[i];
 ram2::put32(p+1040,ram2::crc32(p,1040));
 wire_send("RAM2 S1 READ READY");baud(921600);uint32_t t=ticks();while(ticks()-t<cpu/20u){}
 sendBytes(p,sizeof(p));baud(2400);
}

bool number(const char*&s,uint32_t&v){v=0;unsigned n=0;while(*s>='0'&&*s<='9'){unsigned d=unsigned(*s++-'0');if(++n>10||v>(0xffffffffu-d)/10u)return false;v=v*10+d;}return n!=0;}
bool sep(const char*&s){if(*s!=' ')return false;++s;return true;}
bool prefix(const char*&s,const char*p){while(*p)if(*s++!=*p++)return false;return true;}
void session(uint32_t id,uint32_t n,uint32_t c,uint32_t sp,uint32_t entry,appslot::Prior prior){
 if (sessionHealth.dmaFault) { wire_send(closeLine(Close::DmaError)); return; }
 if (sessionHealth.healthFault) { wire_send(closeLine(Close::HealthError)); return; }
 if (!locked() || !target_supported() || R(0xe000ed08u)!=base ||
     !id || !appslot::validVectors(sp,entry,n)) { wire_send("RAM2 S1 ERR MANIFEST"); return; }

 if (!dmaPreflight()) { wire_send(closeLine(Close::DmaError)); return; }
 wire_send("RAM2 S1 PREPARING");
 if (!appslot::prepare(io,n,prior)) { wire_send("RAM2 S1 ERR ERASE"); return; }
 receiver.begin(id,n,c);
 if (!armCapture()) {
  sessionHealth.dmaFailure();
  keepReadOnlyAfterDmaFault();
  wire_send(closeLine(Close::DmaError));
  return;
 }
 wire_send("RAM2 S1 READY");
 baud(921600);
 const uint32_t startSession=ticks();
 while (ticks()-startSession<cpu*40u) {
  const Capture captured = receive(hw, edgeCapacity, cpu*2u);
  const Frame action = sessionHealth.observe(captured, edgeCapacity);
  if (action == Frame::DmaError || action == Frame::Idle) break;

  uint32_t seq=receiver.next;
  ram2::Status result=ram2::BAD_FRAME;
  if (action == Frame::Decode) {
   const auto decoded=ram2::decode(edges,captured.count(edgeCapacity),cpu,921600,frame);
   if (decoded.error == ram2::OK) {
    seq=ram2::get32(frame+ram2::kTraining+8);
    result=receiver.accept(frame,
      [n,sp,entry](uint32_t off,const uint8_t*p,unsigned len){return s1::range(off,len,n)&&(!off?(ram2::get32(p)==sp&&ram2::get32(p+4)==entry):true)&&flash_write(s1::kApp+off,p,len)&&locked();},
      [](uint32_t off,const uint8_t*p,unsigned len){return equalFlash(s1::kApp+off,p,len);},
      [prior,sp,entry](uint32_t size,uint32_t expected){return appslot::commit(io,size,expected,sp,entry,prior);});
   } else {
    sessionHealth.decodeFailure();
   }
  }
  receiver.ack(ack,seq,result);
  // ACK hanya dikirim setelah DMA siap menerima frame berikutnya.
  if (!sessionHealth.rearmAndAck(armCapture, [] { sendBytes(ack,sizeof(ack)); })) break;
 }
 if (!stopDMA(hw)) {
  if (!sessionHealth.dmaFault) sessionHealth.dmaFailure();
 }
 if (sessionHealth.dmaFault) keepReadOnlyAfterDmaFault();

 baud(2400);
 board_init();
 const Close outcome = sessionHealth.close(receiver.finished, locked(), [] { return healthClear(hw); });
 const uint32_t closeStart=ticks();
 while (ticks()-closeStart<cpu/10u) {}
 wire_send(closeLine(outcome));
}
}
extern "C" void firmware_main(){
 // Reset handler disables IRQ; Stage1 never enables motors or jumps to the application.
 board_init();if(!target_supported())for(;;){}
 if(!clock84(hw))clockFault();
 board_init();if (dmaPreflight()) wire_send("RAM2 S1 READY H2");
 else wire_send(closeLine(Close::DmaError));
 for(;;){
  const char*s=wire_poll();if(!s)continue;
  const char*version=s;if(prefix(version,"RAM2 S1 VERSION")&&!*version){wire_send("RAM2 S1 H2");continue;}
  if(prefix(version=s,"RAM2 S1 DIAG")&&!*version){
   txText("RAM2 S1 DIAG");
   field(" dma=",sessionHealth.dmaErrors);
   field(" decode=",sessionHealth.decodeErrors);
   field(" flags=",sessionHealth.lastFlags);
   field(" count=",sessionHealth.lastCount);
   field(" fault=",sessionHealth.dmaFault?1u:0u);
   field(" overcapture=",sessionHealth.lastOvercapture?1u:0u);
   field(" health=",sessionHealth.healthFault?1u:0u);
   field(" rev=",1);
   wire_send("");
   continue;
  }
  const char*q=s;uint32_t querySize;
  if(prefix(q,"RAM2 S1 STATUS ")&&number(q,querySize)&&!*q){query(querySize);continue;}
  const char*r=s;uint32_t rid,block;
  if(prefix(r,"RAM2 S1 READ ")&&number(r,rid)&&sep(r)&&number(r,block)&&!*r){readSlot(rid,block);continue;}
  const char*p=s;uint32_t id,n,c,sp,entry,boot,loader,slot;
  if(prefix(p,"RAM2 S1 BEGIN ")&&number(p,id)&&sep(p)&&number(p,n)&&sep(p)&&number(p,c)&&sep(p)&&number(p,sp)&&sep(p)&&number(p,entry)&&sep(p)&&number(p,boot)&&sep(p)&&number(p,loader)&&sep(p)&&number(p,slot)&&!*p)session(id,n,c,sp,entry,{boot,loader,slot});
  else wire_send("RAM2 S1 ERR COMMAND");
 }
}
