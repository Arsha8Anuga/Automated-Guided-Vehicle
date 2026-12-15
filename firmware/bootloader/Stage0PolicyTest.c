#include "Stage0Policy.h"
#include "loader.h"
#include "board.h"
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
static uint8_t flash[512*1024],app[APP_END-APP_BASE],stage[128*1024];
static uint8_t original_stage[128*1024],original_boot[16*1024];
static unsigned erase_count,write_count;
static char reply[100];
static void put(uint8_t*p,uint32_t v){for(unsigned i=0;i<4;++i)p[i]=(uint8_t)(v>>(8*i));}
static uint32_t get(const uint8_t*p){return (uint32_t)p[0]|((uint32_t)p[1]<<8)|((uint32_t)p[2]<<16)|((uint32_t)p[3]<<24);}
static size_t load(const char*path,uint8_t*p,size_t cap){FILE*f=fopen(path,"rb");assert(f);size_t n=fread(p,1,cap,f);assert(!ferror(f)&&fgetc(f)==EOF);fclose(f);return n;}
static uint8_t *ptr(uint32_t a){assert(a>=BOOT_BASE&&a<BOOT_BASE+sizeof(flash));return flash+a-BOOT_BASE;}
const volatile uint8_t *flash_read(uint32_t a){return ptr(a);}
bool target_supported(void){return true;}
bool stage0_flash_locked(void){return true;}
void board_init(void){}
uint32_t ticks(void){return 0;}
char *wire_poll(void){return NULL;}
void wire_send(const char*s){snprintf(reply,sizeof(reply),"%s",s);}
void wire_ack(uint32_t off){snprintf(reply,sizeof(reply),"RAM1 ACK %u",off);}
bool flash_erase(unsigned i){
 static const uint32_t bounds[]={0,0x4000,0x8000,0xc000,0x10000,0x20000,0x40000,0x60000,0x80000};
 assert(i>=1&&i<=6);memset(flash+bounds[i],255,bounds[i+1]-bounds[i]);++erase_count;return true;
}
bool flash_write(uint32_t a,const void*p,size_t n){
 assert(n&&((a>=META_BASE&&a<META_BASE+12&&n<=META_BASE+12-a)||(a>=APP_BASE&&a<APP_END&&n<=APP_END-a)));
 uint8_t*d=ptr(a);const uint8_t*s=p;for(size_t i=0;i<n;++i){assert((d[i]&s[i])==s[i]);d[i]=s[i];}
 ++write_count;return true;
}
void stage0_handoff(uint32_t base,uint32_t stack,uint32_t entry,bool appboot){(void)base;(void)stack;(void)entry;(void)appboot;abort();}
void boot_application(uint32_t stack,uint32_t entry){(void)stack;(void)entry;abort();}
static void cmd(const char*s){char b[100];assert(strlen(s)<sizeof(b));strcpy(b,s);loader_command(b);}
static void expect(const char*s){assert(!strcmp(reply,s));}
static void fix_desc(uint8_t*d){put(d+28,s0_crc(d+4,24));}
static void fix_app_meta(uint8_t*m,uint32_t n){put(m,IMAGE_MAGIC);put(m+4,n);put(m+8,s0_crc(app,n));}
int main(int argc,char**argv){
 assert(argc==3);uint32_t n=(uint32_t)load(argv[1],app,sizeof(app));assert(n==54336);
 assert(load(argv[2],stage,sizeof(stage))==sizeof(stage));uint8_t*d=stage+S1_CAP;
 uint8_t meta[12];fix_app_meta(meta,n);
 assert(s0_app_valid(app,meta)&&s0_stage1_valid(stage,d));
 // Exhaustively test boot decision policy across all valid input combinations.
 unsigned decisions=0;
 for(unsigned supported=0;supported<2;++supported)for(unsigned a=0;a<2;++a)for(unsigned b=0;b<2;++b)
 for(unsigned r=0;r<3;++r)for(unsigned expired=0;expired<2;++expired){
  BootDecision want;
  if(!supported||r==REQUEST_RAM1)want=BOOT_RAM1;
  else if(r==REQUEST_STAGE1)want=b?BOOT_STAGE1:BOOT_RAM1;
  else if(!expired)want=BOOT_WAIT;
  else if(a)want=BOOT_APP;
  else if(b)want=BOOT_STAGE1;
  else want=BOOT_RAM1;
  assert(s0_decide(supported,a,b,(BootRequest)r,expired)==want);++decisions;
 }
 // Every single bit of the descriptor must be detected.
 for(unsigned i=0;i<32;++i)for(unsigned b=0;b<8;++b){d[i]^=1u<<b;assert(!s0_stage1_valid(stage,d));d[i]^=1u<<b;}
 uint8_t saved[32];memcpy(saved,d,32);
 // Missing/partially programmed commit magic and bounds even with recalculated descriptor CRC.
 for(unsigned i=0;i<4;++i){d[i]=255;assert(!s0_stage1_valid(stage,d));memcpy(d,saved,32);}
 put(d,0xffffffffu);assert(!s0_stage1_valid(stage,d));memcpy(d,saved,32);
 const uint32_t invalid_sizes[]={0,8,512,513,S1_CAP+1,0xffffffffu};
 for(unsigned i=0;i<sizeof(invalid_sizes)/sizeof(invalid_sizes[0]);++i){put(d+12,invalid_sizes[i]);fix_desc(d);assert(!s0_stage1_valid(stage,d));memcpy(d,saved,32);}
 put(d+4,2);fix_desc(d);assert(!s0_stage1_valid(stage,d));memcpy(d,saved,32);
 put(d+8,APP_BASE);fix_desc(d);assert(!s0_stage1_valid(stage,d));memcpy(d,saved,32);
 uint32_t oldsp=get(stage),oldpc=get(stage+4),len=get(d+12);
 const uint32_t bad_sp[]={0,0x20000000,0x20018008,0x20017ffc};
 for(unsigned i=0;i<4;++i){put(stage,bad_sp[i]);put(d+20,bad_sp[i]);put(d+16,s0_crc(stage,len));fix_desc(d);assert(!s0_stage1_valid(stage,d));put(stage,oldsp);memcpy(d,saved,32);}
 const uint32_t bad_pc[]={S1_BASE+512,S1_BASE+1,S1_DESC+1,APP_BASE+513,S1_BASE+len+1};
 for(unsigned i=0;i<5;++i){put(stage+4,bad_pc[i]);put(d+24,bad_pc[i]);put(d+16,s0_crc(stage,len));fix_desc(d);assert(!s0_stage1_valid(stage,d));put(stage+4,oldpc);memcpy(d,saved,32);}
 stage[1000]^=1;assert(!s0_stage1_valid(stage,d));stage[1000]^=1;
 assert(s0_stage1_valid(stage,d));
 for(unsigned i=0;i<12;++i)for(unsigned b=0;b<8;++b){meta[i]^=1u<<b;assert(!s0_app_valid(app,meta));meta[i]^=1u<<b;}
 app[n-1]^=1;assert(!s0_app_valid(app,meta));app[n-1]^=1;
 put(meta+4,0xffffffffu);assert(!s0_app_valid(app,meta));fix_app_meta(meta,n);
 uint32_t apc=get(app+4);put(app+4,S1_BASE+513);fix_app_meta(meta,n);assert(!s0_app_valid(app,meta));put(app+4,apc);fix_app_meta(meta,n);
 // Actual RAM1 command parser, legacy metadata format, simulated flash.
 memset(flash,255,sizeof(flash));memset(flash,0xa5,0x4000);memcpy(ptr(S1_BASE),stage,sizeof(stage));
 memcpy(original_boot,flash,sizeof(original_boot));memcpy(original_stage,stage,sizeof(stage));
 memcpy(ptr(APP_BASE),app,n);memcpy(ptr(META_BASE),meta,12);assert(app_valid());
 cmd("RAM1 HELLO");expect("RAM1 BOOT PA11");cmd("RAM1 STATUS");expect("RAM1 IDLE");
 cmd("RAM1 BEGIN 360449 00000000");expect("RAM1 ERR BEGIN");assert(!erase_count);
 char b[100];snprintf(b,sizeof(b),"RAM1 BEGIN %u %08X",n,s0_crc(app,n));cmd(b);expect("RAM1 ACK BEGIN");assert(!app_valid());
 cmd("RAM1 STATUS");expect("RAM1 READY");
 cmd("RAM1 DATA 16 00");expect("RAM1 ERR OFFSET");cmd("RAM1 END");expect("RAM1 ERR INCOMPLETE");
 // At this point, incomplete app must route to verified Stage1 or RAM1.
 assert(s0_decide(true,app_valid(),s0_stage1_valid(ptr(S1_BASE),ptr(S1_DESC)),REQUEST_AUTO,true)==BOOT_STAGE1);
 assert(s0_decide(true,app_valid(),false,REQUEST_AUTO,true)==BOOT_RAM1);
 for(unsigned off=0;off<n;off+=16){unsigned z=n-off<16?n-off:16;int used=snprintf(b,sizeof(b),"RAM1 DATA %u ",off);for(unsigned k=0;k<z;++k)used+=snprintf(b+used,sizeof(b)-(size_t)used,"%02X",app[off+k]);cmd(b);char want[40];snprintf(want,sizeof(want),"RAM1 ACK %u",off+z);expect(want);}
 assert(!app_valid());cmd("RAM1 END");expect("RAM1 COMMITTED");assert(app_valid());
 cmd("RAM1 STATUS");expect("RAM1 COMMITTED");
 assert(!memcmp(ptr(APP_BASE),app,n)&&!memcmp(flash,original_boot,sizeof(original_boot))&&!memcmp(ptr(S1_BASE),original_stage,sizeof(original_stage)));
 printf("STAGE0 PASS decisions=%u descriptor_bit_flips=256 metadata_bit_flips=96 RAM1_bytes=%u erases=%u writes=%u protected_unchanged=1\n",decisions,n,erase_count,write_count);
 return 0;
}
