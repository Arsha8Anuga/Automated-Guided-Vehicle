#pragma once

#include "LineMotion.h"

namespace agv {

// Kandidat sensor tetap terkunci walaupun DIP atau perintah UART berubah.
constexpr bool kDiagnosticOnly = true;

inline bool sensorDiagnosticsSelected(bool dip8On, bool dip9On) {
  return dip8On && dip9On;
}

inline bool benchMotionAllowed(bool bumperOk, bool estopActive, bool chargerPresent,
                               bool dip8On, bool dip9On) {
  return bumperOk && !estopActive && !chargerPresent && dip8On && !dip9On;
}

// Nilai 5–7 adalah mode kontinu. Mode lain tidak menjamin sampel baru.
inline bool inaMeasuresBus(uint16_t config) { return (config & 6u) == 6u; }
inline bool inaMeasuresShunt(uint16_t config) { return (config & 5u) == 5u; }

inline uint8_t ina3221EnabledChannels(uint16_t config) {
  // Urutan bit pada telemetri: bit 0 = CH1, bit 1 = CH2, bit 2 = CH3.
  return ((config >> 14) & 1u) | ((config >> 12) & 2u) | ((config >> 10) & 4u);
}

inline bool applicationMotionAllowed(bool bumperOk, bool estopActive, bool chargerPresent,
                                     bool dip8On, bool dip9On) {
  return !kDiagnosticOnly && benchMotionAllowed(bumperOk, estopActive, chargerPresent, dip8On, dip9On);
}

struct SensorDiagnostics {
  uint16_t irMin[kIrCount]{}, irMax[kIrCount]{};
  uint32_t leftDelta = 0, rightDelta = 0;
  uint8_t irLow = 0, irHigh = 0;

  void reset() { started_ = false; }

  void observe(const uint16_t (&ir)[kIrCount], uint32_t left, uint32_t right) {
    if (!started_) {
      for (uint8_t i = 0; i < kIrCount; ++i) irMin[i] = irMax[i] = ir[i];
      initialLeft_ = left;
      initialRight_ = right;
      started_ = true;
    }
    irLow = irHigh = 0;
    for (uint8_t i = 0; i < kIrCount; ++i) {
      if (ir[i] <= 16) irLow |= 1u << i;
      if (ir[i] >= 4079) irHigh |= 1u << i;
      if (ir[i] < irMin[i]) irMin[i] = ir[i];
      if (ir[i] > irMax[i]) irMax[i] = ir[i];
    }
    leftDelta = left - initialLeft_;
    rightDelta = right - initialRight_;
  }

 private:
  uint32_t initialLeft_ = 0, initialRight_ = 0;
  bool started_ = false;
};

}  // namespace agv
