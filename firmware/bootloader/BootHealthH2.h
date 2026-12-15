#pragma once
#include <stdint.h>
#include <stdbool.h>
#define HEALTH_PENDING 0x53314832u
static inline bool health_auto_stage1(uint32_t a,uint32_t b){return a==0u&&b==0u;}
/* Reserved RTC BKP18/BKP19. No backup-domain reset or RTC clock-source changes. */
#ifdef __arm__
#define HR(a) (*(volatile uint32_t*)(uintptr_t)(a))
static inline bool health_open(void){
 HR(0x40023840u)|=1u<<28;(void)HR(0x40023840u);
 HR(0x40007000u)|=1u<<8;
 for(unsigned i=0;i<100000u;++i)if(HR(0x40007000u)&(1u<<8))return true;
 return false;
}
static inline bool health_read(uint32_t*a,uint32_t*b){
 if(!health_open())return false;
 *a=HR(0x40002898u);*b=HR(0x4000289cu);
 HR(0x40007000u)&=~(1u<<8);return true;
}
static inline bool health_mark(void){
 if(!health_open())return false;
 HR(0x40002898u)=HEALTH_PENDING;HR(0x4000289cu)=~HEALTH_PENDING;
 bool ok=HR(0x40002898u)==HEALTH_PENDING&&HR(0x4000289cu)==~HEALTH_PENDING;
 HR(0x40007000u)&=~(1u<<8);return ok;
}
static inline bool health_clear(void){
 if(!health_open())return false;
 HR(0x40002898u)=0;HR(0x4000289cu)=0;
 bool ok=!HR(0x40002898u)&&!HR(0x4000289cu);
 HR(0x40007000u)&=~(1u<<8);return ok;
}
#endif

