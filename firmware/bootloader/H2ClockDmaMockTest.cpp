// Extracted H2 clock/preflight functions, register model only; no MMIO.
#include <cassert>
#include <cstdio>
#include <cstdint>
#include <map>
static std::map<uint32_t,uint32_t> reg;
#define R(a) reg[(a)]
constexpr uint32_t rcc=0x40023800,flash=0x40023c00,gpioa=0x40020000;
static unsigned checks=0,failAt=0,arms=0,stops=0;
static bool dmaFault=false,armOK=true,stopOK=true,rxOK=true;
static bool waitMask(uint32_t a,uint32_t mask,uint32_t value){++checks;if(checks==failAt)return false;R(a)=(R(a)&~mask)|value;return true;}
static bool armDMA(){++arms;return armOK;}
static bool stopDMA(){++stops;return stopOK;}
static bool rxHigh(){return rxOK;}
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

bool dmaPreflight(){
 R(rcc+0x44)|=1u;R(rcc+0x30)|=1u<<22;(void)R(rcc+0x30);(void)R(rcc+0x44);
 if(dmaFault||!armDMA()){dmaFault=true;return false;}
 bool ok=stopDMA();R(gpioa)&=~(3u<<22);
 if(!ok)dmaFault=true;
 return ok&&rxHigh();
}

int main(){
 reg.clear();assert(clock84());assert(checks==7);assert((R(0x40007000)&(3u<<14))==(2u<<14));assert((R(rcc+8)&12u)==8u);
 for(unsigned i=1;i<=7;++i){reg.clear();checks=0;failAt=i;assert(!clock84());assert(checks==i);}
 unsigned erase=0;
 auto gate=[&](){if(dmaPreflight())++erase;};
 gate();assert(erase==1&&arms==1&&stops==1);
 armOK=false;gate();assert(erase==1&&dmaFault);unsigned old=arms;gate();assert(arms==old);
 dmaFault=false;armOK=true;stopOK=false;gate();assert(erase==1&&dmaFault);
 dmaFault=false;stopOK=true;rxOK=false;gate();assert(erase==1);
 printf("H2 CLOCK/DMA MOCK PASS clock_ready=1 clock_failure_steps=7 preflight_cases=5 erase_blocked=4\n");
}
