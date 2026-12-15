#pragma once

#include <array>
#include <cstdint>
#include <sstream>
#include <vector>

enum Pin { PA0, PA1, PA2, PA3, PA4, PA5, PA7, PA8, PA9, PA10, PB0, PB1, PB12, PB13, PB15 };
constexpr int LOW = 0, HIGH = 1, OUTPUT = 2, INPUT_PULLDOWN = 3, INPUT_PULLUP = 4;
extern uint32_t fakeTime;
extern uint32_t fakeEchoUs;
extern bool fakeEchoHigh;
extern std::vector<int> hxDoutLevels;
extern size_t hxRead;
extern std::array<int, 15> pinLevels;
extern std::array<int, 15> adcLevels;
extern std::ostringstream uartOutput;

class HardwareSerial {
 public:
  HardwareSerial(Pin, Pin) {}
  void begin(uint32_t) {}
  template <typename T> void print(T value) { uartOutput << value; }
  void write(char value) { uartOutput << value; }
};

inline void pinMode(uint32_t, int) {}
inline void analogReadResolution(unsigned) {}
inline void digitalWrite(uint32_t pin, int level) { pinLevels[pin] = level; }
inline int digitalRead(uint32_t pin) {
  if (pin == PA8) return fakeEchoHigh;
  if (pin == PB13) return hxRead < hxDoutLevels.size() ? hxDoutLevels[hxRead++] : HIGH;
  return pinLevels[pin];
}
inline uint16_t analogRead(uint32_t pin) {
  if (pin != PA4) return adcLevels[pin];
  const int channel = pinLevels[PA5] + 2 * pinLevels[PA7] + 4 * pinLevels[PB1] + 8 * pinLevels[PB15];
  if (channel == 0) return 0;
  if (channel == 15) return 4095;
  return 200 * channel;
}
inline uint32_t millis() { return fakeTime; }
inline void delay(unsigned ms) { fakeTime += ms; }
inline void delayMicroseconds(unsigned) {}
inline unsigned long pulseIn(uint32_t, int, unsigned long) { return fakeEchoUs; }
inline void noInterrupts() {}
inline void interrupts() {}
