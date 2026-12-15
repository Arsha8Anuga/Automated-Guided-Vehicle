#pragma once

#include <stdint.h>

namespace agv {

enum class WifiSetup : uint8_t { Off, Waiting, Connecting, Failed };
constexpr uint32_t kSetupHoldMs = 3000;
constexpr uint32_t kSetupDebounceMs = 60;

class SetupButton {
 public:
  // Aktifkan mode setup setelah tombol dilepas dengan stabil.
  bool sample(bool pressed, uint32_t now) {
    if (pressed != raw_) {
      raw_ = pressed;
      changedAt_ = now;
    }
    if (raw_ == stable_ || now - changedAt_ < kSetupDebounceMs) return false;
    stable_ = raw_;
    if (stable_) {
      pressedAt_ = changedAt_;
      return false;
    }
    return changedAt_ - pressedAt_ >= kSetupHoldMs;
  }

 private:
  bool raw_ = false;
  bool stable_ = false;
  uint32_t changedAt_ = 0;
  uint32_t pressedAt_ = 0;
};

}  // namespace agv
