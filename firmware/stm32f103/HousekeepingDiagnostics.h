#pragma once

#include <stdint.h>

namespace agv {

constexpr uint32_t kHxStaleMs = 750;
constexpr uint32_t kEchoTimeoutUs = 25000;

struct UltrasonicReading {
  uint32_t mm;
  const char *status;
};

inline UltrasonicReading evaluateEcho(bool echoHigh, uint32_t echoUs) {
  if (echoHigh) return {0, "echo_high"};
  if (!echoUs || echoUs >= kEchoTimeoutUs) return {0, "echo_timeout"};
  const uint32_t mm = (echoUs * 343UL + 1000UL) / 2000UL;
  if (mm < 20) return {0, "echo_short"};
  if (mm > 4000) return {0, "out_of_range"};
  return {mm, "ok"};
}

struct LoadReading {
  int32_t raw;
  const char *status;
  bool valid;
};

inline LoadReading evaluateLoad(uint32_t bits, bool released) {
  if (!released) return {0, "dout_stuck_low", false};
  if (bits == 0x800000u || bits == 0x7FFFFFu) return {0, "saturated", false};
  const int32_t raw = static_cast<int32_t>(bits) - ((bits & 0x800000u) ? 0x1000000 : 0);
  return {raw, "ok", true};
}

// Umur dihitung dari percobaan HX terakhir, termasuk konversi yang gagal.
struct LoadHistory {
  void record(uint32_t now, LoadReading reading) {
    sampled = true;
    sampledAt = now;
    last = reading;
  }
  uint32_t age(uint32_t now) const { return now - sampledAt; }
  bool valid(uint32_t now) const { return sampled && last.valid && age(now) < kHxStaleMs; }
  const char *health(uint32_t now) const {
    if (!sampled) return age(now) < kHxStaleMs ? "waiting" : "no_ready";
    return age(now) < kHxStaleMs ? last.status : "stale";
  }

  LoadReading last{0, "waiting", false};
  uint32_t sampledAt = 0;
  bool sampled = false;
};

struct AdcLimits {
  uint16_t low = 0, high = 0;

  void observe(uint8_t channel, uint16_t raw) {
    const uint16_t bit = uint16_t(1u << channel);
    if (raw <= 16) low |= bit;
    if (raw >= 4079) high |= bit;
  }
};

}  // namespace agv
