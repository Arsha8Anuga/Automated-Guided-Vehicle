#pragma once

#include <array>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <sstream>
#include <string>

enum {
  PA0, PA1, PA10, PA15, PA2, PA3, PA4, PA6, PA7, PA9,
  PB0, PB1, PB10, PB12, PB13, PB14, PB15, PB3, PB4, PB5, PB6, PB7, PB8, PB9,
  PC0, PC1, PC10, PC11, PC2, PC3, PC4, PC5, PC6, PC7, PC8, PC9, PD2, PIN_COUNT
};
constexpr int HIGH = 1, LOW = 0, INPUT = 2, INPUT_PULLUP = 3;
constexpr int OUTPUT = 4, OUTPUT_OPEN_DRAIN = 5, CHANGE = 6;

inline uint32_t fakeMillis = 0;
inline std::array<int,PIN_COUNT> levels{};
inline std::array<uint16_t,PIN_COUNT> analogLevels{};
inline std::string input;
inline std::ostringstream serialOut;
inline unsigned pwmWrites = 0;
inline unsigned motorHighWrites = 0;

inline uint32_t millis() { return fakeMillis; }
inline void delay(uint32_t ms) { fakeMillis += ms; }
inline void delayMicroseconds(unsigned) {}
inline void pinMode(int, int) {}
inline void analogReadResolution(int) {}
inline void analogWriteResolution(int) {}
inline void analogWriteFrequency(int) {}
inline int digitalRead(int pin) { return levels[pin]; }
inline void digitalWrite(int pin, int level) {
  if (pin == PB5 && level == HIGH) ++motorHighWrites;
  levels[pin] = level;
}
inline uint16_t analogRead(int pin) { return analogLevels[pin]; }
inline void analogWrite(int pin, int pwm) { ++pwmWrites; levels[pin] = pwm; }
inline int digitalPinToInterrupt(int pin) { return pin; }
inline void attachInterrupt(int, void (*)(), int) {}

class HardwareSerial {
 public:
  HardwareSerial(int, int) {}
  void begin(int) {}
  size_t available() const { return input.size(); }
  char read() { const char byte = input.front(); input.erase(0, 1); return byte; }
  template <class T> void print(T value) { serialOut << value; }
  template <class T> void println(T value) { serialOut << value << '\n'; }
  void println() { serialOut << '\n'; }
  void write(char byte) { serialOut.put(byte); }
  void write(const uint8_t *bytes, size_t size) {
    serialOut.write(reinterpret_cast<const char *>(bytes), size);
  }
};

inline uint16_t railConfig1 = 0x5127;
inline uint16_t railConfig2 = 0x0127;

class TwoWire {
 public:
  TwoWire(int, int) {}
  void begin() {}
  void setClock(int) {}
  void beginTransmission(uint8_t address) { addr_ = address; }
  void write(uint8_t reg) { reg_ = reg; }
  int endTransmission(bool = true) { return ack() ? 0 : 2; }
  uint8_t requestFrom(uint8_t, uint8_t count) {
    index_ = 0;
    response_ = {};
    if (addr_ == 0x41 || addr_ == 0x42 || addr_ == 0x40) {
      uint16_t value = 0;
      if (reg_ == 0xFF) value = addr_ == 0x40 ? 0x2260 : 0x3220;
      if (reg_ == 0x00) value = addr_ == 0x40 ? 0x4127 : addr_ == 0x41 ? railConfig1 : railConfig2;
      response_[0] = value >> 8;
      response_[1] = value;
    } else if (addr_ == 0x68 && reg_ == 0x75) {
      response_[0] = 0x68;
    } else if (addr_ == 0x68 && reg_ == 0x3B) {
      response_.fill(0x80);
    }
    return ack() ? count : 0;
  }
  int read() { return response_[index_++]; }
 private:
  bool ack() const {
    return addr_ == 0x40 || addr_ == 0x41 || addr_ == 0x42 ||
           addr_ == 0x70 || addr_ == 0x29 || addr_ == 0x68;
  }
  uint8_t addr_ = 0, reg_ = 0, index_ = 0;
  std::array<uint8_t,16> response_{};
};

struct TestSPI {
  void setMISO(int) {}
  void setMOSI(int) {}
  void setSCLK(int) {}
  void begin() {}
};
inline TestSPI SPI;

struct VL53L0X {
  enum : uint8_t {RESULT_INTERRUPT_STATUS, RESULT_RANGE_STATUS, SYSTEM_INTERRUPT_CLEAR};
  void setBus(TwoWire*) {}
  void setTimeout(unsigned) {}
  bool init() { return true; }
  uint16_t readRangeSingleMillimeters() { return 412; }
  bool timeoutOccurred() { return false; }
  void startContinuous(unsigned) {}
  void stopContinuous() {}
};

struct MFRC522 {
  enum {VersionReg};
  struct Uid { uint8_t size = 0; uint8_t uidByte[10]{}; } uid;
  MFRC522(int, int) {}
  void PCD_Init() {}
  uint8_t PCD_ReadRegister(int) { return 0x92; }
  bool PICC_IsNewCardPresent() { return false; }
  bool PICC_ReadCardSerial() { return false; }
  void PICC_HaltA() {}
};
