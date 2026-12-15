#include "Stage1Installer.h"
#include "board.h"
extern const uint8_t approved_stage1_start[],approved_stage1_end[];
extern const uint8_t approved_desc_start[],approved_desc_end[];
extern const uint8_t approved_scratch_start[],approved_scratch_end[];
extern bool stage0_flash_locked(void);
#define REG(a) (*(volatile uint32_t*)(uintptr_t)(a))
static I7Package package;
static const volatile uint8_t *rd(void*c,uint32_t a){(void)c;return flash_read(a);}
static bool lock(void*c){(void)c;return stage0_flash_locked();}
static bool erase7(void*c){(void)c;return flash_erase(7);}
static bool wr7(void*c,uint32_t a,const uint8_t*p,uint32_t n){(void)c;return flash_write(a,p,n);}
static I7IO io={0,rd,lock,erase7,wr7};
static bool same(const char*a,const char*b){while(*a&&*a==*b){++a;++b;}return *a==*b;}
static bool prefix(const char**s,const char*p){while(*p)if(*(*s)++!=*p++)return false;return true;}
static bool num(const char**s,uint32_t*v){unsigned n=0;*v=0;while(**s>='0'&&**s<='9'){uint32_t d=(uint32_t)(*(*s)++-'0');if(++n>10||*v>(0xffffffffu-d)/10u)return false;*v=*v*10u+d;}return n!=0;}
static bool sep(const char**s){if(**s!=' ')return false;++*s;return true;}
static void tx(char c){while(!(REG(0x40011000u)&(1u<<7))){}REG(0x40011004u)=(uint8_t)c;}
static void txt(const char*s){while(*s)tx(*s++);}
static void dec(uint32_t n){char b[10];unsigned i=0;do{b[i++]=(char)('0'+n%10u);n/=10u;}while(n);while(i)tx(b[--i]);}
static void field(const char*s,uint32_t n){txt(s);dec(n);}
static void status(void){
 const volatile uint8_t*p=flash_read(S1_BASE);
 txt("RAM1 I7 STATUS");
 field(" uid0=",REG(0x1fff7a10u));field(" uid1=",REG(0x1fff7a14u));field(" uid2=",REG(0x1fff7a18u));
 field(" state=",i7_classify(p,&package));field(" prior=",s0_crc(p,S1_END-S1_BASE));
 field(" protected=",s0_crc(flash_read(BOOT_BASE),S1_BASE-BOOT_BASE));
 field(" expected=",s0_crc(package.image,package.image_size));field(" bytes=",package.image_size);
 field(" valid=",s0_stage1_valid(p,p+S1_CAP)?1u:0u);
 field(" lock=",stage0_flash_locked()?1u:0u);wire_send("");
}
void firmware_main(void){
 board_init();
 package.image=approved_stage1_start;package.image_size=(uint32_t)(approved_stage1_end-approved_stage1_start);
 package.descriptor=approved_desc_start;package.scratch=approved_scratch_start;package.scratch_size=(uint32_t)(approved_scratch_end-approved_scratch_start);
 bool ready=target_supported()&&REG(0xe000ed08u)==APP_BASE&&(approved_desc_end-approved_desc_start)==32&&i7_package_valid(&package);
 for(;;){
  char*l=wire_poll();if(!l)continue;
  if(!ready){wire_send("RAM1 I7 ERR TARGET");continue;}
  if(same(l,"RAM1 I7 VERSION")){wire_send("RAM1 I7 V1");continue;}
  if(same(l,"RAM1 I7 STATUS")){status();continue;}
  const char*p=l;uint32_t prior,prot,mode;
  if(prefix(&p,"RAM1 I7 INSTALL ")&&num(&p,&prior)&&sep(&p)&&num(&p,&prot)&&sep(&p)&&num(&p,&mode)&&!*p){
   bool result=i7_install(&io,&package,prior,prot,mode);
   wire_send(result?"RAM1 I7 COMPLETE":"RAM1 I7 ERR REFUSED_OR_INTERRUPTED");
  }else wire_send("RAM1 I7 ERR COMMAND");
 }
}
