#include "Stage1Update.h"
extern "C" {
#include "board.h"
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
 R(0x40007000u)=(R(0x40007000u)&~(3u<<14))|(3u<<14);
 // Qualified only at 2.7–3.6V VDD. Disable caches throughout flash programming.
 R(flash)=2u;if(!waitMask(flash,7u,2u))return false;
 R(rcc+4)=16u|(336u<<6)|(1u<<16)|(7u<<24);
 R(rcc+8)=(R(rcc+8)&~((15u<<4)|(7u<<10)|(7u<<13)))|(4u<<10);
 R(rcc)|=1u<<24;if(!waitMask(rcc,1u<<25,1u<<25))return false;
 R(rcc+8)=(R(rcc+8)&~3u)|2u;return waitMask(rcc+8,12u,8u);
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
 R(tim+0x0c)=1u<<12;R(tim)=1u;return true;
}
void baud(uint32_t b){while(!(R(usart)&(1u<<6))){} R(usart+12)=0;R(usart+8)=(cpu+b/2)/b;R(usart+12)=(1u<<13)|(1u<<3);}
void sendBytes(const uint8_t*p,unsigned n){while(n--){while(!(R(usart)&(1u<<7))){}R(usart+4)=*p++;}while(!(R(usart)&(1u<<6))){}}
uint32_t crcAt(uint32_t a,uint32_t n){uint32_t c=0xffffffffu;auto *p=flash_read(a);while(n--){uint8_t b=*p++;c=ram2::crcUpdate(c,&b,1);}return ~c;}
bool blank(uint32_t a,uint32_t n){auto *p=flash_read(a);while(n--)if(*p++!=255)return false;return true;}
bool equalFlash(uint32_t a,const uint8_t*p,unsigned n){auto*q=flash_read(a);while(n--)if(*q++!=*p++)return false;return true;}
bool locked(){return (R(flash+0x10)&(1u<<31))!=0;}
bool prepare(uint32_t n){
 if(!target_supported()||!s1::validSize(n)||!locked()||R(0xe000ed08u)!=base)return false;
 if(!flash_erase(1)||!blank(s1::kMeta,0x4000))return false;
 const uint32_t start[]={s1::kApp,0x0800c000u,0x08010000u,0x08020000u,0x08040000u};
 const uint32_t stop[]={0x0800c000u,0x08010000u,0x08020000u,0x08040000u,s1::kEnd};
 for(unsigned i=0;i<5&&start[i]<s1::kApp+n;++i)if(!flash_erase(i+2)||!blank(start[i],stop[i]-start[i]))return false;
 return locked();
}
bool number(const char*&s,uint32_t&v){v=0;unsigned n=0;while(*s>='0'&&*s<='9'){unsigned d=unsigned(*s++-'0');if(++n>10||v>(0xffffffffu-d)/10u)return false;v=v*10+d;}return n!=0;}
bool sep(const char*&s){if(*s!=' ')return false;++s;return true;}
bool prefix(const char*&s,const char*p){while(*p)if(*s++!=*p++)return false;return true;}
void session(uint32_t id,uint32_t n,uint32_t c,uint32_t sp,uint32_t entry){
 if(!id||!s1::validVectors(sp,entry,n)){wire_send("RAM2 S1 ERR MANIFEST");return;}
 // Stage0 and this loader are read-only during app update.
 const uint32_t bootCRC=crcAt(0x08000000u,0x4000),loaderCRC=crcAt(base,end-base);
 wire_send("RAM2 S1 PREPARING");
 if(!prepare(n)||crcAt(0x08000000u,0x4000)!=bootCRC||crcAt(base,end-base)!=loaderCRC){wire_send("RAM2 S1 ERR ERASE");return;}
 receiver.begin(id,n,c);R(rcc+0x44)|=1u;R(rcc+0x30)|=1u<<22;(void)R(rcc+0x30);(void)R(rcc+0x44);
 if(!armDMA()){wire_send("RAM2 S1 ERR ARM");return;}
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
     [bootCRC,loaderCRC,sp,entry](uint32_t size,uint32_t expected){
      const auto*v=reinterpret_cast<const volatile uint32_t*>(s1::kApp);
      if(v[0]!=sp||v[1]!=entry||!s1::validVectors(v[0],v[1],size)||crcAt(s1::kApp,size)!=expected||crcAt(0x08000000u,0x4000)!=bootCRC||crcAt(base,end-base)!=loaderCRC||!blank(s1::kMeta,0x4000)||!locked())return false;
      uint32_t info[2]={size,expected};const uint32_t magic=s1::kMagic;
      if(!flash_write(s1::kMeta+4,info,sizeof(info))||!flash_write(s1::kMeta,&magic,4)||!locked())return false;
      const auto*m=reinterpret_cast<const volatile uint32_t*>(s1::kMeta);
      return m[0]==magic&&m[1]==size&&m[2]==expected;
     });
   }
  }
  receiver.ack(ack,seq,result);if(!armDMA())break;sendBytes(ack,sizeof(ack));
 }
 stopDMA();baud(2400);board_init();
}
}
extern "C" void firmware_main(){
 // Reset handler disables IRQ; Stage1 never enables motors or jumps to the application.
 board_init();if(!target_supported()||!clock84())for(;;){}
 board_init();wire_send("RAM2 S1 READY V0");
 for(;;){
  const char*s=wire_poll();if(!s)continue;
  const char*version=s;if(prefix(version,"RAM2 S1 VERSION")&&!*version){wire_send("RAM2 S1 V0");continue;}
  const char*p=s;uint32_t id,n,c,sp,entry;
  if(prefix(p,"RAM2 S1 BEGIN ")&&number(p,id)&&sep(p)&&number(p,n)&&sep(p)&&number(p,c)&&sep(p)&&number(p,sp)&&sep(p)&&number(p,entry)&&!*p)session(id,n,c,sp,entry);
  else wire_send("RAM2 S1 ERR COMMAND");
 }
}
