#pragma once

#include <stdint.h>

namespace agv {

constexpr uint8_t kIrCount = 8;
constexpr uint32_t kControlIntervalMs = 20;

inline float clamp(float value, float low, float high) {
  return value < low ? low : (value > high ? high : value);
}

struct LineReading {
  float error;
  bool found;
  bool marker;
};

struct IrCalibration {
  uint16_t white[kIrCount]{};
  uint16_t black[kIrCount]{};
  bool haveWhite = false;
  bool haveBlack = false;

  uint8_t validMask() const {
    if (!haveWhite || !haveBlack) return 0;
    uint8_t mask = 0;
    for (uint8_t i = 0; i < kIrCount; ++i) {
      if (int(black[i]) - int(white[i]) >= 200) mask |= 1u << i;
    }
    return mask;
  }

  bool ready() const { return validMask() == 0xFF; }

  float darkness(uint8_t channel, uint16_t raw) const {
    return clamp((int(raw) - int(white[channel])) /
                 float(int(black[channel]) - int(white[channel])), 0, 1);
  }

  LineReading read(const uint16_t (&raw)[kIrCount]) const {
    if (!ready()) return {0, false, false};
    float total = 0, moment = 0;
    unsigned dark = 0;
    for (uint8_t i = 0; i < kIrCount; ++i) {
      const float contrast = darkness(i, raw[i]);
      if (contrast < 0.25f) continue;
      total += contrast;
      moment += contrast * (2 * int(i) - 7) / 7;
      if (contrast >= 0.65f) ++dark;
    }
    return {total > 0 ? moment / total : 0, total >= 0.55f, dark >= 6};
  }
};

enum class Tag : uint8_t { None, Target, Other };
enum class Motion : uint8_t { Idle, Following, Approach, AtNode, Fault };

inline const char *motionName(Motion state) {
  switch (state) {
    case Motion::Following: return "FOLLOW_LINE";
    case Motion::Approach: return "APPROACH_NODE";
    case Motion::AtNode: return "AT_NODE";
    case Motion::Fault: return "SAFE_STOP";
    default: return "IDLE";
  }
}

struct WheelPwm { uint8_t left, right; };

class LineMotion {
 public:
  Motion state = Motion::Idle;
  const char *reason = "idle";

  bool active() const { return state == Motion::Following || state == Motion::Approach; }

  void stop(Motion next, const char *why) { state = next; reason = why; }

  void start(uint32_t now, float initialError) {
    stop(Motion::Following, "running");
    started_ = lastUpdate_ = lastLine_ = now;
    integral_ = derivative_ = 0;
    lastError_ = initialError;
    markerFrames_ = 0;
    tag_ = Tag::None;
  }

  WheelPwm update(uint32_t now, LineReading line, Tag tag, bool safe) {
    if (!active()) return {0, 0};
    if (!safe) return fault("interlock");
    const uint32_t stepMs = now - lastUpdate_;
    lastUpdate_ = now;
    if (stepMs > 100) return fault("control_timeout");
    if (now - started_ >= 15000) return fault("edge_timeout");

    if (tag != Tag::None) { tag_ = tag; tagAt_ = now; }
    markerFrames_ = line.marker ? markerFrames_ + 1 : 0;
    if (markerFrames_ >= 2 && state == Motion::Following) {
      stop(Motion::Approach, "marker");
      approachAt_ = now;
    }
    if (state == Motion::Approach) {
      if (tag_ != Tag::None && now - tagAt_ <= 700) {
        if (tag_ != Tag::Target) return fault("wrong_uid");
        stop(Motion::AtNode, "target_uid");
        return {0, 0};
      }
      if (now - approachAt_ >= 2200) return fault("uid_timeout");
    }
    if (!line.found) {
      if (now - lastLine_ >= 120) return fault("line_lost");
      return {0, 0};
    }
    lastLine_ = now;

    const float dt = stepMs ? stepMs * 0.001f : 0.020f;
    const float error = line.marker ? lastError_ : line.error;
    integral_ = clamp(integral_ + error * dt, -0.5f, 0.5f);
    derivative_ = 0.7f * derivative_ + 0.3f * (error - lastError_) / dt;
    lastError_ = error;

    constexpr float kp = 32, ki = 8, kd = 1.2f;  // Nilai awal uji meja, perlu tuning fisik.
    const float turn = clamp(kp * error + ki * integral_ + kd * derivative_, -32, 32);
    const float base = state == Motion::Approach ? 60 : 77;
    return {static_cast<uint8_t>(clamp(base + turn, 0, 255)),
            static_cast<uint8_t>(clamp(base - turn, 0, 255))};
  }

 private:
  WheelPwm fault(const char *why) { stop(Motion::Fault, why); return {0, 0}; }

  uint32_t started_ = 0, lastUpdate_ = 0, lastLine_ = 0, approachAt_ = 0, tagAt_ = 0;
  unsigned markerFrames_ = 0;
  Tag tag_ = Tag::None;
  float lastError_ = 0, integral_ = 0, derivative_ = 0;
};

}  // namespace agv
