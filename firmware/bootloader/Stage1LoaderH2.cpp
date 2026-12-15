#include "Stage1Transaction.h"
#include "BootHealthH2.h"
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
#define R(a) (*reinterpret_cast<volatile uint32_t*>(uintptr_t(a)))
constexpr uint32_t cpu=84000000u,base=0x08060000u,end=0x08080000u;
constexpr uint32_t rcc=0x40023800u,flash=0x40023c00u,gpioa=0x40020000u,tim=0x40010000u,dma=0x40026400u,stream=dma+0x70u,usart=0x40011000u;
alignas(4) volatile uint16_t edges[ram2::kMaxEdges+1];
static uint8_t frame[ram2::kFrame],ack[ram2::kAck];
static s1::State receiver;
bool waitMask(uint32_t addr,uint32_t mask,uint32_t want){for(uint32_t i=0;i<2000000u;++i)if((R(addr)&mask)==want)return true;return false;}
bool clock84(){
 // Stage0 must enter from reset-like state. Force HSI as source before configuring PLL.
 R(rcc)|=1u;if(!waitMask(rcc,2u,2u))return false;
 R(rcc+8)&=~3u;if(!waitMask(rcc+8,12u,0))return false;
 R(rcc)&=~(1u<<24);if(!waitMask(rcc,1u<<25,0))return false;
 R(rcc+0x40)|=1u<<28;(void)R(rcc+0x40);
 R(0x40007000u)=(R(0x40007000u)&~(3u<<14))|(2u<<14);
 // Qualified only at 2.7–3.6V VDD. Disable caches throughout flash programming.
 R(flash)=2u;if(!waitMask(flash,7u,2u))return false;
 R(rcc+4)=16u|(336u<<6)|(1u<<16)|(7u<<24);
 R(rcc+8)=(R(rcc+8)&~((15u<<4)|(7u<<10)|(7u<<13)))|(4u<<10);
 R(rcc)|=1u<<24;if(!waitMask(rcc,1u<<25,1u<<25))return false;
 if(!waitMask(0x40007004u,1u<<14,1u<<14))return false;
 R(rcc+8)=(R(rcc+8)&~3u)|2u;return waitMask(rcc+8,12u,8u);
}
// Clock startup failure: try to recover HSI/control TX for a bounded diagnostic.
void clockFault(){
 R(rcc)|=1u;
 if(waitMask(rcc,2u,2u)){
  R(rcc+8)&=~3u;
  if(waitMask(rcc+8,12u,0)){
   R(rcc+8)&=~((15u<<4)|(7u<<10)|(7u<<13));
   R(usart+12)=0;R(usart+8)=(16000000u+1200u)/2400u;R(usart+12)=(1u<<13)|(1u<<3);
   const char*p="RAM2 S1 ERR CLOCK\n";
   while(*p&&waitMask(usart,1u<<7,1u<<7))R(usart+4)=uint8_t(*p++);
   (void)waitMask(usart,1u<<6,1u<<6);
  }
 }
 // Pending boot-health marker remains; don't reset autonomously or permit writes.
 for(;;){}
}
bool rxHigh(){return R(gpioa+0x10)&(1u<<11);}
bool stopDMA(){
 R(tim+0x0c)=0;R(tim+0x20)=0;R(tim)=0;R(stream)&=~1u;
 uint32_t t=ticks();while(R(stream)&1u)if(ticks()-t>cpu/10)return false;
 asm volatile("dsb":::"memory");return true;
}
bool armDMA(){
 if(!rxHigh()||!stopDMA())return false;
 R(dma+0x0c)=0x3du;
 R(tim+0x28)=0;R(tim+0x2c)=0xffffu;R(tim+0x24)=0;
 R(tim+0x1c)=1u<<8;R(tim+0x14)=1u;R(tim+0x10)=0;
 R(gpioa+0x24)=(R(gpioa+0x24)&~(15u<<12))|(1u<<12);
 R(gpioa)=(R(gpioa)&~(3u<<22))|(2u<<22);
 R(stream+8)=tim+0x40;R(stream+12)=reinterpret_cast<uint32_t>(edges);
 R(stream+4)=ram2::kMaxEdges+1;R(stream+20)=0;
 R(stream)=(6u<<25)|(3u<<16)|(1u<<13)|(1u<<11)|(1u<<10);
 R(stream)|=1u;R(tim+0x20)=(1u<<12)|(1u<<13)|(1u<<15);
 R(tim+0x0c)=1u<<12;R(tim)=1u;return (R(stream)&1u)&&R(stream+4)==ram2::kMaxEdges+1;
}
static bool dmaFault=false;static uint32_t dmaErrors=0,decodeErrors=0,lastFlags=0,lastCount=0;
bool dmaPreflight(){
 R(rcc+0x44)|=1u;R(rcc+0x30)|=1u<<22;(void)R(rcc+0x30);(void)R(rcc+0x44);
 if(dmaFault||!armDMA()){dmaFault=true;return false;}
 bool ok=stopDMA();R(gpioa)&=~(3u<<22);
 if(!ok)dmaFault=true;
 return ok&&rxHigh();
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
 if(!id||block>=appslot::kSlotLen/1024u||!locked()||dmaFault){wire_send("RAM2 S1 ERR READ");return;}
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
 if(dmaFault||!locked()||!target_supported()||R(0xe000ed08u)!=base||!id||!appslot::validVectors(sp,entry,n)){wire_send("RAM2 S1 ERR MANIFEST");return;}
 // Stage0 and this loader are read-only during app update.
 if(!dmaPreflight()){wire_send("RAM2 S1 ERR PREFLIGHT");return;}
 wire_send("RAM2 S1 PREPARING");
 if(!appslot::prepare(io,n,prior)){wire_send("RAM2 S1 ERR ERASE");return;}
 receiver.begin(id,n,c);R(rcc+0x44)|=1u;R(rcc+0x30)|=1u<<22;(void)R(rcc+0x30);(void)R(rcc+0x44);
 if(!armDMA()){dmaFault=true;if(!stopDMA())for(;;){} R(gpioa)&=~(3u<<22);wire_send("RAM2 S1 ERR ARM");return;}
 wire_send("RAM2 S1 READY");baud(921600);
 const uint32_t startSession=ticks();
 while(ticks()-startSession<cpu*40u){
  uint32_t start=ticks(),last=start,first=start,prev=ram2::kMaxEdges+1;bool got=false,idle=false;
  while(ticks()-start<cpu*2u){uint32_t now=ticks(),rem=R(stream+4);if(rem!=prev){if(!got){got=true;first=now;}prev=rem;last=now;}if(!rem)break;if(got&&now-last>cpu/5000u){idle=true;break;}if(got&&now-first>cpu/25u)break;}
  bool stopped=stopDMA();uint32_t count=ram2::kMaxEdges+1-R(stream+4),flags=R(dma+4)&0x3du;
  if(!got)break;
  uint32_t seq=receiver.next;ram2::Status result=ram2::BAD_FRAME;
  if(stopped&&idle&&count<=ram2::kMaxEdges&&!(flags&0x0du)&&!(R(tim+0x10)&(1u<<12))&&rxHigh()){
   auto r=ram2::decode(edges,count,cpu,921600,frame);
   if(r.error==ram2::OK){
    seq=ram2::get32(frame+ram2::kTraining+8);
    result=receiver.accept(frame,
     [n,sp,entry](uint32_t off,const uint8_t*p,unsigned len){return s1::range(off,len,n)&&(!off?(ram2::get32(p)==sp&&ram2::get32(p+4)==entry):true)&&flash_write(s1::kApp+off,p,len)&&locked();},
     [](uint32_t off,const uint8_t*p,unsigned len){return equalFlash(s1::kApp+off,p,len);},
     [prior,sp,entry](uint32_t size,uint32_t expected){return appslot::commit(io,size,expected,sp,entry,prior);});
   }
  }
  receiver.ack(ack,seq,result);if(!armDMA())break;sendBytes(ack,sizeof(ack));
 }
 if(!stopDMA()){dmaFault=true;for(;;){} } // retain pending marker; external NRST recovery
 baud(2400);board_init();
 if(receiver.finished&&locked()&&!dmaFault)health_clear();
 uint32_t closeStart=ticks();while(ticks()-closeStart<cpu/10u){}
 wire_send("RAM2 S1 CLOSED");
}
}
extern "C" void firmware_main(){
 // Reset handler disables IRQ; Stage1 never enables motors or jumps to the application.
 board_init();if(!target_supported())for(;;){}
 if(!clock84())clockFault();
 board_init();if(!dmaPreflight()){wire_send("RAM2 S1 ERR DMA");for(;;){}}
 wire_send("RAM2 S1 READY H2");
 for(;;){
  const char*s=wire_poll();if(!s)continue;
  const char*version=s;if(prefix(version,"RAM2 S1 VERSION")&&!*version){wire_send("RAM2 S1 H2");continue;}
  if(prefix(version=s,"RAM2 S1 DIAG")&&!*version){txText("RAM2 S1 DIAG");field(" dma=",dmaErrors);field(" decode=",decodeErrors);field(" flags=",lastFlags);field(" count=",lastCount);field(" fault=",dmaFault?1u:0u);wire_send("");continue;}
  const char*q=s;uint32_t querySize;
  if(prefix(q,"RAM2 S1 STATUS ")&&number(q,querySize)&&!*q){query(querySize);continue;}
  const char*r=s;uint32_t rid,block;
  if(prefix(r,"RAM2 S1 READ ")&&number(r,rid)&&sep(r)&&number(r,block)&&!*r){readSlot(rid,block);continue;}
  const char*p=s;uint32_t id,n,c,sp,entry,boot,loader,slot;
  if(prefix(p,"RAM2 S1 BEGIN ")&&number(p,id)&&sep(p)&&number(p,n)&&sep(p)&&number(p,c)&&sep(p)&&number(p,sp)&&sep(p)&&number(p,entry)&&sep(p)&&number(p,boot)&&sep(p)&&number(p,loader)&&sep(p)&&number(p,slot)&&!*p)session(id,n,c,sp,entry,{boot,loader,slot});
  else wire_send("RAM2 S1 ERR COMMAND");
 }
}
