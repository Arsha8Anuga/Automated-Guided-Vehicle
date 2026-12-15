#include "Stage1Transaction.h"
extern "C" {
#include "Stage1Installer.h"
}
#include <assert.h>
#include <stdio.h>
#include <vector>
#include <algorithm>
#include <string.h>
static std::vector<uint8_t> load(const char*path){FILE*f=fopen(path,"rb");assert(f);assert(!fseek(f,0,SEEK_END));long n=ftell(f);assert(n>0);rewind(f);std::vector<uint8_t> p((size_t)n);assert(fread(p.data(),1,p.size(),f)==p.size());fclose(f);return p;}
struct Sim{
 std::vector<uint8_t> f=std::vector<uint8_t>(512*1024,255);
 unsigned ops=0,erases=0,writes=0,cut=0,partial=0;
 bool installer=false;
 uint8_t*at(uint32_t a){assert(a>=BOOT_BASE&&a<BOOT_BASE+f.size());return f.data()+a-BOOT_BASE;}
 const volatile uint8_t*read(uint32_t a){return at(a);}
 bool locked(){return true;}
 uint32_t crc(uint32_t a,uint32_t n){assert(n<=BOOT_BASE+f.size()-a);return s0_crc(at(a),n);}
 bool blank(uint32_t a,uint32_t n){return std::all_of(at(a),at(a)+n,[](uint8_t x){return x==255;});}
 bool equal(uint32_t a,const uint8_t*p,unsigned n){return !memcmp(at(a),p,n);}
 bool erase(unsigned s){
  static const uint32_t b[]={0,0x4000,0x8000,0xc000,0x10000,0x20000,0x40000,0x60000,0x80000};
  assert(installer?s==7:(s>=1&&s<=6));++erases;++ops;unsigned n=b[s+1]-b[s];
  if(ops==cut){unsigned k=std::min(n,partial);memset(f.data()+b[s],255,k);return false;}
  memset(f.data()+b[s],255,n);return true;
 }
 bool write(uint32_t a,const uint8_t*p,unsigned n){
  assert(n&& (installer?(a>=S1_BASE&&a<S1_END&&n<=S1_END-a):((a>=META_BASE&&a<META_BASE+12&&n<=META_BASE+12-a)||(a>=APP_BASE&&a<APP_END&&n<=APP_END-a))));
  ++ops;++writes;unsigned k=ops==cut?std::min(n,partial):n;
  for(unsigned i=0;i<k;++i){assert((at(a)[i]&p[i])==p[i]);at(a)[i]&=p[i];}
  return ops!=cut;
 }
 bool app(){return s0_app_valid(read(APP_BASE),read(META_BASE));}
 bool stage(){return s0_stage1_valid(read(S1_BASE),read(S1_DESC));}
 appslot::Prior prior(){return {crc(BOOT_BASE,0x4000),crc(S1_BASE,0x20000),crc(META_BASE,appslot::kSlotLen)};}
};
static const volatile uint8_t*iread(void*c,uint32_t a){return ((Sim*)c)->read(a);}
static bool ilock(void*c){return ((Sim*)c)->locked();}
static bool ierase(void*c){return ((Sim*)c)->erase(7);}
static bool iwrite(void*c,uint32_t a,const uint8_t*p,uint32_t n){return ((Sim*)c)->write(a,p,n);}
static bool install(Sim&s,const I7Package&p,uint32_t mode,uint32_t prior,uint32_t protect){
 s.installer=true;I7IO io{&s,iread,ilock,ierase,iwrite};return i7_install(&io,&p,prior,protect,mode);
}
static void metadata(Sim&s,const std::vector<uint8_t>&p){ram2::put32(s.at(META_BASE),IMAGE_MAGIC);ram2::put32(s.at(META_BASE)+4,(uint32_t)p.size());ram2::put32(s.at(META_BASE)+8,s0_crc(p.data(),(uint32_t)p.size()));}
static void assertProtected(Sim&s,const Sim&b,bool stage){assert(!memcmp(s.at(BOOT_BASE),b.f.data(),0x4000));if(stage)assert(!memcmp(s.at(S1_BASE),b.f.data()+0x60000,0x20000));else assert(!memcmp(s.at(META_BASE),b.f.data()+0x4000,0x5c000));}
int main(int argc,char**argv){
 assert(argc==6);auto boot=load(argv[1]),s1bin=load(argv[2]),desc=load(argv[3]),prod=load(argv[4]),frames=load(argv[5]);
 uint32_t n=prod.size(),crc=s0_crc(prod.data(),n),sp=ram2::get32(prod.data()),entry=ram2::get32(prod.data()+4);
 I7Package pkg{s1bin.data(),desc.data(),prod.data(),(uint32_t)s1bin.size(),n};assert(desc.size()==32&&i7_package_valid(&pkg));
 Sim old;memcpy(old.at(BOOT_BASE),boot.data(),boot.size());memcpy(old.at(APP_BASE),prod.data(),n);metadata(old,prod);memcpy(old.at(S1_BASE),prod.data(),n);
 uint32_t oldSector=old.crc(S1_BASE,0x20000),protect=old.crc(BOOT_BASE,0x60000);assert(old.app()&&!old.stage()&&i7_classify(old.read(S1_BASE),&pkg)==I7_SCRATCH);
 unsigned cases=0;
 {Sim s=old;assert(!install(s,pkg,1,oldSector^1,protect)&&!s.ops);assert(!install(s,pkg,1,oldSector,protect^1)&&!s.ops);++cases;}
 {Sim s=old;s.at(S1_BASE)[0]^=1;assert(!install(s,pkg,1,s.crc(S1_BASE,0x20000),protect)&&!s.ops);++cases;}
 unsigned blocks=(s1bin.size()+255)/256,bodyOp=2+blocks,magicOp=bodyOp+1;
 const unsigned cuts[][2]={{1,0},{1,256},{2,0},{2,13},{4,256},{bodyOp,0},{bodyOp,15},{magicOp,0},{magicOp,1},{magicOp,3},{magicOp,4}};
 unsigned completed_without_ack=0,restarts=0,quarantine=0;
 for(auto&c:cuts){
  Sim s=old;s.cut=c[0];s.partial=c[1];assert(!install(s,pkg,1,oldSector,protect));assertProtected(s,old,false);
  bool valid=s.stage();assert(valid==(c[0]==magicOp&&c[1]==4));
  assert(s0_decide(true,s.app(),valid,REQUEST_AUTO,true)==BOOT_APP);
  assert(s0_decide(true,false,valid,REQUEST_AUTO,true)==(valid?BOOT_STAGE1:BOOT_RAM1));
  I7State state=i7_classify(s.read(S1_BASE),&pkg);s.cut=0;unsigned count=s.erases;
  if(state==I7_FOREIGN){assert(!install(s,pkg,2,s.crc(S1_BASE,0x20000),protect)&&s.erases==count);++quarantine;}
  else{unsigned mode=state==I7_SCRATCH?1:2;assert(install(s,pkg,mode,s.crc(S1_BASE,0x20000),protect)&&s.stage());if(valid){assert(s.erases==count);++completed_without_ack;}else ++restarts;}
  assertProtected(s,old,false);++cases;
 }
 Sim installed=old;assert(install(installed,pkg,1,oldSector,protect));assert(installed.stage()&&installed.app());assertProtected(installed,old,false);
 assert(installed.equal(S1_BASE,s1bin.data(),s1bin.size())&&installed.equal(S1_DESC,desc.data(),32));
 unsigned ec=installed.erases;assert(install(installed,pkg,2,installed.crc(S1_BASE,0x20000),protect)&&installed.erases==ec);++cases;
 printf("I7 INTEGRATION PASS cases=%u controlled_cuts=%zu restarts=%u quarantine=%u lost_commit_ack=%u stage1_crc=%08X\n",cases,sizeof(cuts)/sizeof(cuts[0]),restarts,quarantine,completed_without_ack,installed.crc(S1_BASE,0x20000));
 installed.installer=false;installed.ops=installed.writes=installed.erases=0;
 auto prior=installed.prior();
 {Sim s=installed;auto bad=prior;bad.slot^=1;assert(!appslot::prepare(s,n,bad)&&!s.ops);}
 {Sim s=installed;auto bad=prior;bad.loader^=1;assert(!appslot::prepare(s,n,bad)&&!s.ops);}
 {Sim s=installed;s.cut=1;s.partial=0;assert(!appslot::prepare(s,n,prior)&&s.app());assertProtected(s,installed,true);}
 {Sim s=installed;s.cut=1;s.partial=1;assert(!appslot::prepare(s,n,prior)&&!s.app()&&s.stage());assertProtected(s,installed,true);}
 {Sim s=installed;s.cut=3;s.partial=256;assert(!appslot::prepare(s,n,prior)&&!s.app()&&s.stage());assertProtected(s,installed,true);}
 unsigned dataBlocks=(n+1023)/1024;assert(frames.size()==(dataBlocks+1)*ram2::kFrame);
 auto apply=[&](Sim&s,bool finish,bool dup){
  assert(appslot::prepare(s,n,s.prior()));assert(!s.app()&&s.stage());s1::State st;st.begin(13579,n,crc);
  auto wr=[&](uint32_t off,const uint8_t*p,unsigned len){return s.write(APP_BASE+off,p,len);};
  auto vr=[&](uint32_t off,const uint8_t*p,unsigned len){return s.equal(APP_BASE+off,p,len);};
  auto cm=[&](uint32_t size,uint32_t expected){return appslot::commit(s,size,expected,sp,entry,prior);};
  for(unsigned i=0;i<dataBlocks;++i){const uint8_t*f=frames.data()+i*ram2::kFrame;assert(st.accept(f,wr,vr,cm)==ram2::ACCEPTED);if(dup&&i==17){auto w=s.writes;assert(st.accept(f,wr,vr,cm)==ram2::DUPLICATE&&s.writes==w);}assert(!s.app());if(!finish&&i==17)return;}
  assert(st.next==dataBlocks&&s.equal(APP_BASE,prod.data(),n));const uint8_t*last=frames.data()+dataBlocks*ram2::kFrame;
  assert(st.accept(last,wr,vr,cm)==ram2::FINISHED&&s.app());auto w=s.writes;assert(st.accept(last,wr,vr,cm)==ram2::FINISHED&&s.writes==w);
 };
 {Sim s=installed;apply(s,false,false);assert(!s.app()&&s.stage()&&s0_decide(true,false,true,REQUEST_AUTO,true)==BOOT_STAGE1);apply(s,true,true);assertProtected(s,installed,true);assert(s.app());}
 unsigned metaCuts=0;
 for(unsigned which=0;which<2;++which)for(unsigned bytes=0;bytes<=(which?4u:8u);++bytes){
  Sim s=installed;assert(appslot::prepare(s,n,prior));assert(s.write(APP_BASE,prod.data(),n));s.cut=s.ops+1+which;s.partial=bytes;
  assert(!appslot::commit(s,n,crc,sp,entry,prior));bool valid=s.app();assert(valid==(which==1&&bytes==4));assert(s.stage());assertProtected(s,installed,true);
  assert(s0_decide(true,valid,true,REQUEST_AUTO,true)==(valid?BOOT_APP:BOOT_STAGE1));++metaCuts;
 }
 Sim done=installed;apply(done,true,true);assert(done.app()&&done.stage()&&done.equal(APP_BASE,prod.data(),n));assertProtected(done,installed,true);
 printf("APP INTEGRATION PASS bridge_frames=%u bytes=%u crc=%08X metadata_cuts=%u erase_faults=3 restart_after_block18=1 duplicate_data_finish=1 protected_unchanged=1\n",dataBlocks+1,n,crc,metaCuts);
}
