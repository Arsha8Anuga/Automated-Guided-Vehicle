#include <cassert>
#include <cstdio>
#include <cstring>
#include <string>
#include "BootHealthH2.h"
extern "C" {
#include "Stage0Policy.h"
#include "board.h"
#include "loader.h"
}
static unsigned resets=0,forwards=0,erases=0,writes=0;
static char target[160];static std::string output;
static uint8_t flash[512*1024],image[131072];
static bool resetF401(){++resets;return true;}
struct Printer{void println(const char*s){output=s;}} Serial;
extern "C" const volatile uint8_t*flash_read(uint32_t a){assert(a>=BOOT_BASE&&a<BOOT_BASE+sizeof(flash));return flash+a-BOOT_BASE;}
extern "C" bool target_supported(){return true;}
extern "C" void board_init(){}
extern "C" uint32_t ticks(){return 0;}
extern "C" char* wire_poll(){return nullptr;}
extern "C" void wire_send(const char*s){snprintf(target,sizeof(target),"%s",s);}
extern "C" void wire_ack(uint32_t off){snprintf(target,sizeof(target),"RAM1 ACK %u",off);}
extern "C" bool flash_erase(unsigned i){constexpr uint32_t b[]={0,0x4000,0x8000,0xc000,0x10000,0x20000,0x40000,0x60000,0x80000};assert(i>=1&&i<=6);memset(flash+b[i],255,b[i+1]-b[i]);++erases;return true;}
extern "C" bool flash_write(uint32_t a,const void*p,size_t n){assert((a>=META_BASE&&a<META_BASE+12&&n<=META_BASE+12-a)||(a>=APP_BASE&&a<APP_END&&n<=APP_END-a));auto*d=flash+a-BOOT_BASE;auto*s=(const uint8_t*)p;for(size_t i=0;i<n;++i){assert((d[i]&s[i])==s[i]);d[i]&=s[i];}++writes;return true;}
static void sendCommand(const char*s){++forwards;char buf[64];assert(strlen(s)<sizeof(buf));strcpy(buf,s);target[0]=0;loader_command(buf);}
static bool dmaLine(char*out,size_t n,uint32_t){if(!*target)return false;snprintf(out,n,"%s",target);return true;}
void legacy(const char*s){
 if(!strcmp(s,"RAM1 RESET F401")){Serial.println(resetF401()?"RAM1 RESET PULSED":"RAM1 ERR RESET");return;}
 if(strlen(s)>=64){Serial.println("RAM1 ERR COMMAND");return;}
 const bool allowed=!strcmp(s,"RAM1 HELLO")||!strcmp(s,"RAM1 STATUS")||!strcmp(s,"RAM1 END")||!strcmp(s,"RAM1 VERSION")||!strcmp(s,"RAM1 S0 VERSION")||!strncmp(s,"RAM1 BEGIN ",11)||!strncmp(s,"RAM1 DATA ",10);
 if(!allowed){Serial.println("RAM1 ERR COMMAND");return;}
 char reply[160]={};sendCommand(s);
 if(dmaLine(reply,sizeof(reply),2200)&&!strncmp(reply,"RAM1 ",5))Serial.println(reply);else Serial.println("RAM1 ERR TIMEOUT");
}

int main(int argc,char**argv){
 assert(argc==2);FILE*f=fopen(argv[1],"rb");assert(f);unsigned n=fread(image,1,sizeof(image),f);fclose(f);assert(n==54336);memset(flash,255,sizeof(flash));
 assert(health_auto_stage1(0,0));assert(!health_auto_stage1(HEALTH_PENDING,~HEALTH_PENDING));assert(!health_auto_stage1(HEALTH_PENDING,0));assert(!health_auto_stage1(0,~HEALTH_PENDING));
 assert(s0_decide(true,false,true&&health_auto_stage1(HEALTH_PENDING,~HEALTH_PENDING),REQUEST_AUTO,true)==BOOT_RAM1);
 legacy("RAM1 RESET F401");assert(output=="RAM1 RESET PULSED"&&resets==1);
 legacy("RAM1 HELLO");assert(output=="RAM1 BOOT PA11");
 unsigned before=forwards;legacy("RAM1 R1 BEGIN 1");assert(output=="RAM1 ERR COMMAND"&&forwards==before);
 legacy("RAM1 F7 BEGIN 1");assert(output=="RAM1 ERR COMMAND"&&forwards==before);
 char b[64],want[64];snprintf(b,sizeof(b),"RAM1 BEGIN %u %08X",n,s0_crc(image,n));legacy(b);assert(output=="RAM1 ACK BEGIN");legacy("RAM1 STATUS");assert(output=="RAM1 READY");
 for(unsigned off=0;off<n;off+=16){unsigned len=n-off<16?n-off:16;int k=snprintf(b,sizeof(b),"RAM1 DATA %u ",off);for(unsigned i=0;i<len;++i)k+=snprintf(b+k,sizeof(b)-k,"%02x",image[off+i]);legacy(b);snprintf(want,sizeof(want),"RAM1 ACK %u",off+len);assert(output==want);}
 legacy("RAM1 END");assert(output=="RAM1 COMMITTED"&&app_valid()&&!memcmp(flash+0x8000,image,n));
 printf("H2 LEGACY BRIDGE SIM PASS bytes=%u forwards=%u erase=%u writes=%u health_policy_cases=5\n",n,forwards,erases,writes);
}
