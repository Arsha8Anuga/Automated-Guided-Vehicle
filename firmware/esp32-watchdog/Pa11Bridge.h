#pragma once

#include <Arduino.h>
#include <atomic>
#include <driver/gpio.h>
#include <driver/uart.h>
#include <esp_random.h>
#include <esp_rom_gpio.h>
#include <freertos/FreeRTOS.h>
#include <freertos/task.h>
#include <soc/gpio_sig_map.h>
#include <string.h>

#include "AppUpdateBridgeCore.h"
#include "USBChunk.h"

namespace agv {

// Protokol B1 memakai pengemudi UART yang juga dipakai telemetri F401.
// Konfigurasi dan kepemilikan dikendalikan loop utama. Task hanya memproses
// satu perintah pada satu waktu dan membaca CDC langsung selama upload COBS.
class Pa11Bridge {
 public:
  Pa11Bridge(uart_port_t port, int tx, int reset)
      : port_(port), tx_(tx), reset_(static_cast<gpio_num_t>(reset)) {}

  void begin(size_t usbRxCapacity) {
    usbRxCapacity_ = usbRxCapacity;
    if (reset_ >= 0) {
      gpio_config_t config{};
      config.pin_bit_mask = 1ULL << reset_;
      config.mode = GPIO_MODE_INPUT;
      resetReady_ = gpio_config(&config) == ESP_OK;
    }
    if (usbRxCapacity_ >= 2048) {
      xTaskCreate(taskEntry, "agv-ram2", 8192, this, 1, &task_);
    }
  }

  bool probe(const char* command) const {
    if (!strcmp(command, "BRIDGE ID")) {
      Serial.println("AGV ESP32 BRIDGE H2R1-B1-OP");
      return true;
    }
    if (!strcmp(command, "RAM2 BRIDGE")) {
      Serial.println(task_ && !uartFault_ ? "RAM2 BRIDGE READY APP_H2" :
                                            "RAM2 FILE ERR BRIDGE_UNAVAILABLE");
      return true;
    }
    return false;
  }

  static bool serviceCommand(const char* command) {
    return !strncmp(command, "RAM1 ", 5) || !strncmp(command, "S1 ", 3);
  }

  bool active() const { return ownsUart_; }
  bool processing() const { return processing_.load(); }
  bool uartUnavailable() const { return uartFault_; }
  bool blocksMotion() const { return ownsUart_ || uartFault_ || targetUncertain_.load(); }

  bool start(const char* command) {
    const size_t length = strlen(command);
    if (!task_ || uartFault_ || processing() || length >= sizeof(command_)) return false;
    if (!ownsUart_) {
      if (!setBaud(kControlBaud) || uart_flush_input(port_) != ESP_OK ||
          uart_set_pin(port_, tx_, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE) != ESP_OK) {
        restore();
        return false;
      }
      releaseRequested_ = false;
      ownsUart_ = true;
    }
    memcpy(command_, command, length + 1);
    processing_.store(true);
    xTaskNotifyGive(task_);
    return true;
  }

  void expire() {
    if (ownsUart_ && !processing() && (releaseRequested_ || millis() - lastCommand_ >= idleLimitMs_)) restore();
  }

 private:
  static constexpr unsigned kControlBaud = 2400;
  static constexpr unsigned kFastBaud = 921600;
  static constexpr unsigned kTelemetryBaud = 115200;
  static constexpr uint32_t kIdleMs = 15000;
  // Stage0 listens for HELLO for 5 s. Keep TX and control baud stable
  // through that window; an unattended reset returns to telemetry afterward.
  static constexpr uint32_t kResetIdleMs = 6500;
  static constexpr uint32_t kDataAckMs = 700, kFinishAckMs = 1450, kCloseMs = 5500;
  uart_port_t port_;
  int tx_;
  gpio_num_t reset_;
  TaskHandle_t task_ = nullptr;
  size_t usbRxCapacity_ = 0;
  char command_[176]{};
  std::atomic<bool> processing_{false};
  std::atomic<bool> targetUncertain_{false};
  uint32_t lastCommand_ = 0;
  uint32_t idleLimitMs_ = kIdleMs;
  bool ownsUart_ = false;
  bool uartFault_ = false;
  bool resetReady_ = false;
  bool releaseRequested_ = false;

  static void taskEntry(void* context) {
    auto& bridge = *static_cast<Pa11Bridge*>(context);
    for (;;) {
      ulTaskNotifyTake(pdTRUE, portMAX_DELAY);
      bridge.idleLimitMs_ = kIdleMs;
      bridge.dispatch(bridge.command_);
      bridge.lastCommand_ = millis();
      bridge.processing_.store(false);
    }
  }

  void restore() {
    esp_rom_gpio_connect_out_signal(tx_, SIG_GPIO_OUT_IDX, false, false);
    const bool detached = gpio_set_direction(static_cast<gpio_num_t>(tx_), GPIO_MODE_INPUT) == ESP_OK;
    const bool baud = uart_set_baudrate(port_, kTelemetryBaud) == ESP_OK;
    const bool flushed = uart_flush_input(port_) == ESP_OK;
    uartFault_ = !detached || !baud || !flushed;
    ownsUart_ = false;
    releaseRequested_ = false;
  }

  bool setBaud(unsigned baud) {
    if (uart_set_baudrate(port_, baud) == ESP_OK) return true;
    releaseRequested_ = true;
    return false;
  }

  int readUart() {
    uint8_t byte;
    return uart_read_bytes(port_, &byte, 1, 0) == 1 ? byte : -1;
  }

  bool writeUart(const void* data, size_t size) {
    return uart_write_bytes(port_, data, size) == static_cast<int>(size) &&
           uart_wait_tx_done(port_, pdMS_TO_TICKS(100)) == ESP_OK;
  }

  bool sendCommand(const char* command) {
    if (uart_flush_input(port_) != ESP_OK) return false;
    for (; *command; ++command) {
      if (!writeUart(command, 1)) return false;
      delay(10);
    }
    return writeUart("\n", 1);
  }

  bool dmaLine(char *line, size_t capacity, uint32_t timeout, const char* prefix = nullptr) {
    size_t n=0; bool invalid=false; const uint32_t start=millis();
    while (millis()-start<timeout) {
      const int b=readUart();
      if (b<0) { delay(1); continue; }
      if (b=='\n') {
        if (!invalid && n) {
          line[n]=0;
          if (!prefix || !strncmp(line,prefix,strlen(prefix))) return true;
        }
        n=0; invalid=false;
      } else if(b!='\r') {
        if (b<32 || b>126 || n+1>=capacity) invalid=true;
        else if(!invalid) line[n++]=char(b);
      }
    }
    return false;
  }

  bool readRAM2Ack(uint8_t *ack,uint32_t session,uint32_t seq,uint32_t timeout){
   const uint32_t t=millis();unsigned n=0;
   while(millis()-t<timeout){
    int b=readUart();
    if(b<0){delay(1);continue;}
    if(n<4){
     const uint8_t magic[]={0x41,0x43,0x4b,0x32};
     if(uint8_t(b)==magic[n])ack[n++]=uint8_t(b);
     else {n=uint8_t(b)==magic[0]?1:0;if(n)ack[0]=uint8_t(b);}
    }else{
     ack[n++]=uint8_t(b);
     if(n==ram2::kAck){if(ram2::ackValid(ack,session,seq))return true;n=0;}
    }
   }
   return false;
  }

  void usbAck(const usbchunk::State &s,uint32_t seq,usbchunk::Status status){
   Serial.printf("RAM2 USB ACK id=%lu seq=%lu next=%lu bytes=%lu crc=%lu status=%lu dup=%lu ackcrc=%lu\n",
   (unsigned long)s.id,(unsigned long)seq,(unsigned long)s.next,(unsigned long)s.bytes,(unsigned long)~s.rolling,
   (unsigned long)status,(unsigned long)s.duplicates,(unsigned long)s.ackCRC(seq,status));
  }
  bool usbReadFile(uint8_t *p,uint32_t size,uint32_t expected){
   if(usbRxCapacity_<2048){Serial.println("RAM2 FILE ERR USB_BUFFER");return false;}
   static uint8_t encoded[usbchunk::kEncoded],raw[usbchunk::kRaw];
   usbchunk::State s;s.begin((esp_random()%999999998u)+1,size,expected);
   Serial.printf("RAM2 USB READY id=%lu chunk=%u rx=%u\n",(unsigned long)s.id,usbchunk::kChunk,(unsigned)usbRxCapacity_);
   const uint32_t start=millis();uint32_t last=start,wireBytes=0;unsigned n=0;bool overflow=false;
   while(millis()-start<90000u&&millis()-last<6000u){
    int b=Serial.read();if(b<0){delay(1);continue;}
    last=millis();++wireBytes;
    if(b==0){
     if(!n&&!overflow)continue;
     unsigned len=overflow?0:usbchunk::decode(encoded,n,raw,sizeof(raw));n=0;overflow=false;
     uint32_t seq=s.next;auto status=s.accept(raw,len,p,seq);
     if(status==usbchunk::COMPLETE){
      Serial.printf("RAM2 USB VERIFIED bytes=%lu crc=%lu chunks=%lu dup=%lu nacks=%lu wire=%lu\n",
        (unsigned long)s.bytes,(unsigned long)~s.rolling,(unsigned long)s.next,(unsigned long)s.duplicates,(unsigned long)s.nacks,(unsigned long)wireBytes);
      return true;
     }
     usbAck(s,seq,status);
    }else if(n<sizeof(encoded)&&!overflow)encoded[n++]=uint8_t(b);
    else overflow=true;
   }
   Serial.printf("RAM2 FILE ERR USB_TIMEOUT bytes=%lu next=%lu wire=%lu nacks=%lu\n",
   (unsigned long)s.bytes,(unsigned long)s.next,(unsigned long)wireBytes,(unsigned long)s.nacks);
   // Discard any residual binary bytes before reentering the legacy command parser.
   while(Serial.available())Serial.read();
   return false;
  }

  bool resetF401(){
   if(!resetReady_ || gpio_get_level(reset_) != 1)return false;
   if(gpio_set_level(reset_,0)!=ESP_OK||gpio_set_direction(reset_,GPIO_MODE_INPUT_OUTPUT_OD)!=ESP_OK){gpio_set_direction(reset_,GPIO_MODE_INPUT);return false;}
   delay(25);bool low=gpio_get_level(reset_)==0;auto e=gpio_set_level(reset_,1);auto d=gpio_set_direction(reset_,GPIO_MODE_INPUT);
   delay(250);return low&&e==ESP_OK&&d==ESP_OK&&gpio_get_level(reset_)==1;
  }
  void enterStage1(){
   if(!resetF401()){Serial.println("S1 ERR RESET");return;}
   char reply[192]={};
   if (!sendCommand("RAM1 STAGE1")) { Serial.println("S1 ERR TX"); return; }
   if(!dmaLine(reply,sizeof(reply),3200)||strcmp(reply,"RAM1 STAGE1 READY")){Serial.println("S1 ERR STAGE0_HANDOFF");return;}
   if(!dmaLine(reply,sizeof(reply),6000)||strcmp(reply,"RAM2 S1 READY H2")){Serial.println("S1 ERR STAGE1_START");return;}
   Serial.println("S1 ENTER PASS");
  }
  bool s1Error(const char *line){return !strncmp(line,"RAM2 S1 ERR ",12);}
  void printS1Error(const char *line){Serial.printf("S1 ERR %s\n",line+12);}
  void diagnostic(){
   char line[256]={};
   if (!sendCommand("RAM2 S1 DIAG")) { Serial.println("S1 ERR TX"); return; }
   if(!dmaLine(line,sizeof(line),2200)){Serial.println("S1 ERR DIAG_TIMEOUT");return;}
   if(s1Error(line)){printS1Error(line);return;}
   if(strncmp(line,"RAM2 S1 DIAG ",13)){Serial.println("S1 ERR DIAG");return;}
   Serial.println(line);
  }
  bool version(const char*cmd,const char*expected){
   char reply[192]={};return sendCommand(cmd) && dmaLine(reply,sizeof(reply),4000)&&!strcmp(reply,expected);
  }
  void query(uint32_t n){
   if(n<514||n>appbridge::kCapacity||!version("RAM2 S1 VERSION","RAM2 S1 H2")){Serial.println("S1 ERR STATUS_VERSION");return;}
   char req[64],reply[320]={};snprintf(req,sizeof(req),"RAM2 S1 STATUS %lu",(unsigned long)n);
   if (!sendCommand(req)) { Serial.println("S1 ERR TX"); return; }
   if(!dmaLine(reply,sizeof(reply),12000)){Serial.println("S1 ERR STATUS_TIMEOUT");return;}
   if(s1Error(reply)){printS1Error(reply);return;}
   if(strncmp(reply,"RAM2 S1 STATUS ",15)){Serial.println("S1 ERR STATUS");return;}
   Serial.println(reply);
  }
  void updateApp(const appbridge::Manifest&m){
   if(targetUncertain_){Serial.println("RAM2 FILE ERR S1_UNCERTAIN_LATCHED");return;}
   if(!appbridge::valid(m)||!version("RAM2 S1 VERSION","RAM2 S1 H2")){Serial.println("RAM2 FILE ERR CONFIG_OR_VERSION");return;}
   static uint8_t image[appbridge::kCapacity],frame[ram2::kFrame],p[1024],a[ram2::kAck];
   if(!usbReadFile(image,m.size,m.crc))return;
   // Full image and first vectors verified before target sees any erase command.
   if(!appbridge::imageOK(m,image)){Serial.println("RAM2 FILE ERR IMAGE");return;}
   char req[160],reply[192]={};
   snprintf(req,sizeof(req),"RAM2 S1 BEGIN %lu %lu %lu %lu %lu %lu %lu %lu",(unsigned long)m.id,(unsigned long)m.size,(unsigned long)m.crc,(unsigned long)m.sp,(unsigned long)m.entry,(unsigned long)m.boot,(unsigned long)m.loader,(unsigned long)m.slot);
   targetUncertain_=true;
   if (!sendCommand(req)) { Serial.println("RAM2 FILE ERR S1_BEGIN_TX"); return; }
   if(!dmaLine(reply,sizeof(reply),10000)||strcmp(reply,"RAM2 S1 PREPARING")||!dmaLine(reply,sizeof(reply),90000)||strcmp(reply,"RAM2 S1 READY")){
    Serial.printf("RAM2 FILE ERR S1_PREPARE id=%lu detail=%s\n",(unsigned long)m.id,*reply?reply:"TIMEOUT");return;
   }
   if (!setBaud(kFastBaud)) { Serial.println("RAM2 FILE ERR S1_BAUD"); return; }
   delay(2);
   Serial.printf("S1 ERASED id=%lu\n",(unsigned long)m.id);
   unsigned blocks=(m.size+1023)/1024,done=0,retries=0;
   uint32_t rolling=0xffffffffu;bool success=true;
   for(unsigned seq=0;seq<=blocks;++seq){
    bool final=seq==blocks;unsigned n=0;
    if(final){memset(p,0,1024);ram2::put32(p,m.crc);}
    else n=appbridge::payload(m,image,seq,p);
    uint32_t next=final?rolling:ram2::crcUpdate(rolling,p,n);
    ram2::makeFrame(frame,m.id,seq,final?ram2::FINISH:ram2::DATA,p);
    bool accepted=false;
    // Data retry is idempotent within session; an uncertain final commit is queried, never blindly replayed.
    for(unsigned attempt=0;attempt<(final?1u:2u);++attempt){
     if(attempt)++retries;
     if(writeUart(frame, sizeof(frame))){
      if(readRAM2Ack(a,m.id,seq,final?kFinishAckMs:kDataAckMs)){
       if(appbridge::ackOK(a,m,seq,final,~next)){accepted=true;break;}
       if(ram2::get32(a+12)!=ram2::BAD_FRAME)break;
      }
     }
    }
    if(!accepted){success=false;break;}
    rolling=next;done+=n;
    if(final)Serial.printf("S1 TARGET_FINISHED id=%lu bytes=%u crc=%lu\n",(unsigned long)m.id,done,(unsigned long)~rolling);
    else Serial.printf("S1 WRITING id=%lu block=%u bytes=%u\n",(unsigned long)m.id,seq+1,done);
   }
   // Kembali ke baud kontrol sebelum jendela idle 2 detik berakhir.
   if (!setBaud(kControlBaud)) { Serial.println("RAM2 FILE ERR S1_BAUD"); return; }
   char closed[96]={};
   bool synchronized=false;
   const uint32_t waitStarted=millis();
   while(millis()-waitStarted<kCloseMs){
    const uint32_t elapsed=millis()-waitStarted;
    if(elapsed>=kCloseMs||!dmaLine(closed,sizeof(closed),kCloseMs-elapsed))break;
    if(!strcmp(closed,"RAM2 S1 CLOSED")){synchronized=true;break;}
    if(s1Error(closed))break;
   }
   if(!success||!synchronized||done!=m.size||~rolling!=m.crc){
    Serial.printf("RAM2 FILE ERR S1_UNCERTAIN id=%lu bytes=%u detail=%s\n",
                  (unsigned long)m.id,done,s1Error(closed)?closed:(synchronized?"ACK":"CLOSE_TIMEOUT"));
    return;
   }
   targetUncertain_=false;
   Serial.printf("S1 PASS id=%lu bytes=%u crc=%lu retries=%u\n",(unsigned long)m.id,done,(unsigned long)~rolling,retries);
  }
  bool parse(const char*&s,uint32_t&n){unsigned i=0;n=0;while(*s>='0'&&*s<='9'){unsigned d=unsigned(*s++-'0');if(++i>10||n>(0xffffffffu-d)/10u)return false;n=n*10u+d;}return i!=0;}
  bool sep(const char*&s){if(*s!=' ')return false;++s;return true;}
  void legacy(const char*s){
   if(targetUncertain_&&(!strcmp(s,"RAM1 RESET F401")||!strcmp(s,"RAM1 END")||
                       !strncmp(s,"RAM1 BEGIN ",11)||!strncmp(s,"RAM1 DATA ",10))){
    Serial.println("RAM1 ERR S1_UNCERTAIN_LATCHED");return;
   }
   if (!strcmp(s, "RAM1 RESET F401")) {
    const bool resetOk = resetF401();
    if (resetOk) idleLimitMs_ = kResetIdleMs;
    Serial.println(resetOk ? "RAM1 RESET PULSED" : "RAM1 ERR RESET");
    return;
   }
   if(strlen(s)>=64){Serial.println("RAM1 ERR COMMAND");return;}
   const bool allowed=!strcmp(s,"RAM1 HELLO")||!strcmp(s,"RAM1 STATUS")||!strcmp(s,"RAM1 END")||!strcmp(s,"RAM1 VERSION")||!strcmp(s,"RAM1 S0 VERSION")||!strncmp(s,"RAM1 BEGIN ",11)||!strncmp(s,"RAM1 DATA ",10);
   if(!allowed){Serial.println("RAM1 ERR COMMAND");return;}
   char reply[160]={};
   if (!sendCommand(s)) { Serial.println("RAM1 ERR TX"); return; }
   if(dmaLine(reply,sizeof(reply),2200,"RAM1 "))Serial.println(reply);else Serial.println("RAM1 ERR TIMEOUT");
  }
  void readSlot(uint32_t id,uint32_t block){
   if(!id||block>=368){Serial.println("S1 ERR READ_RANGE");return;}
   char req[64],reply[96]={};static uint8_t raw[1044];unsigned n=0;
   snprintf(req,sizeof(req),"RAM2 S1 READ %lu %lu",(unsigned long)id,(unsigned long)block);
   if (!sendCommand(req)) { Serial.println("S1 ERR TX"); return; }
   if(!dmaLine(reply,sizeof(reply),2000)){Serial.println("S1 ERR READ_TIMEOUT");return;}
   if(s1Error(reply)){printS1Error(reply);return;}
   if(strcmp(reply,"RAM2 S1 READ READY")){Serial.println("S1 ERR READ_READY");return;}
   if (!setBaud(kFastBaud)) { Serial.println("S1 ERR BAUD"); return; }
   uint32_t start=millis();
   while(n<sizeof(raw)&&millis()-start<600){int b=readUart();if(b<0){delay(1);continue;}raw[n++]=uint8_t(b);}
   delay(3);
   if (!setBaud(kControlBaud)) { Serial.println("S1 ERR BAUD"); return; }
   if(n!=sizeof(raw)||ram2::get32(raw)!=0x32444252u||ram2::get32(raw+4)!=id||ram2::get32(raw+8)!=block||ram2::get32(raw+12)!=1024||ram2::crc32(raw,1040)!=ram2::get32(raw+1040)){Serial.println("S1 ERR READ_FRAME");return;}
   // Resync after any truncated CDC response; preserve the existing line protocol.
   static char frame[2144];
   const int head=snprintf(frame,sizeof(frame),"\nS1 READ id=%lu block=%lu crc=%lu data=",(unsigned long)id,(unsigned long)block,(unsigned long)ram2::get32(raw+1040));
   if(head<0 || size_t(head)+2049>sizeof(frame)){Serial.println("S1 ERR READ_FORMAT");return;}
   const char*d="0123456789abcdef";
   for(unsigned i=0;i<1024;++i){frame[head+2*i]=d[raw[16+i]>>4];frame[head+2*i+1]=d[raw[16+i]&15];}
   frame[head+2048]='\n';
   const size_t length=size_t(head)+2049;
   const uint32_t started=millis();
   size_t sent=0;
   // Pace short writes and respect partial acceptance by the HWCDC TX queue.
   // Never restart a partial line; a fresh read request starts with a newline.
   while(sent<length && millis()-started<2000){
    const int space=Serial.availableForWrite();
    if(space>0){
     size_t count=length-sent;
     if(count>64)count=64;
     if(count>size_t(space))count=size_t(space);
     const size_t written=Serial.write(reinterpret_cast<const uint8_t*>(frame+sent),count);
     if(written>count)return;
     sent+=written;
    }
    delay(1);
   }
  }

  void dispatch(const char*s){
   if(!strncmp(s,"RAM1 ",5)){legacy(s);return;}
   if(!strncmp(s,"S1 READ ",8)){const char*q=s+8;uint32_t id,b;if(parse(q,id)&&sep(q)&&parse(q,b)&&!*q){readSlot(id,b);return;}}
   if(!strcmp(s,"S1 DIAG")){diagnostic();return;}
   if(!strcmp(s,"S1 ENTER")){
    if(targetUncertain_)Serial.println("S1 ERR UNCERTAIN_LATCHED");
    else enterStage1();
    return;
   }
   if(!strncmp(s,"S1 STATUS ",10)){const char*q=s+10;uint32_t n;if(parse(q,n)&&!*q){query(n);return;}}
   if(!strncmp(s,"S1 FILE ",8)){
    const char*q=s+8;appbridge::Manifest m{};
    if(parse(q,m.id)&&sep(q)&&parse(q,m.size)&&sep(q)&&parse(q,m.crc)&&sep(q)&&parse(q,m.sp)&&sep(q)&&parse(q,m.entry)&&sep(q)&&parse(q,m.boot)&&sep(q)&&parse(q,m.loader)&&sep(q)&&parse(q,m.slot)&&!*q){updateApp(m);return;}
   }
   Serial.println("RAM2 FILE ERR COMMAND");
  }
};
}  // namespace agv
