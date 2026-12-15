#pragma once

#include <stdint.h>

namespace agv {

constexpr uint32_t kJogTicketMs = 150;
constexpr uint32_t kJogLeaseMs = 210;
constexpr uint32_t kJogPauseMs = 60;
constexpr uint32_t kJogReverseMs = 150;
constexpr uint32_t kJogReverseEdges = 600;  // Batas tambahan bila encoder terbaca.
constexpr int16_t kJogDuty = 64;          // PWM awal uji meja, 8 bit.

struct JogPwm {
  int16_t left;
  int16_t right;
};

inline JogPwm jogPwm(char direction) {
  switch (direction) {
    case 'W': return {kJogDuty, kJogDuty};
    case 'A': return {-kJogDuty, kJogDuty};
    case 'S': return {-kJogDuty, -kJogDuty};
    case 'D': return {kJogDuty, -kJogDuty};
    default: return {0, 0};
  }
}

class ManualDrive {
 public:
  void issue(uint32_t now) {
    if (issued_ && ticket_ == now) return;
    ticket_ = now;
    issued_ = haveTicket_ = true;
  }

  void release(uint32_t now) {
    if (direction_ || needsRelease_) {
      stopped_ = true;
      stoppedAt_ = now;
    }
    direction_ = 0;
    needsRelease_ = false;
    haveTicket_ = false;
  }

  void accept(uint32_t now, uint32_t ticket, char direction, bool safe, uint32_t left, uint32_t right) {
    tick(now, safe, left, right);
    if (!safe || needsRelease_ || !jogPwm(direction).left
        || (stopped_ && now - stoppedAt_ < kJogPauseMs)
        || now - ticket >= kJogTicketMs || !haveTicket_ || ticket != ticket_) return;
    haveTicket_ = false;
    if (direction_ && direction != direction_) {
      cut();
      return;
    }
    if (!direction_) {
      startAt_ = now;
      startLeft_ = left;
      startRight_ = right;
      stopped_ = false;
    }
    direction_ = direction;
    renewedAt_ = now;
  }

  void tick(uint32_t now, bool safe, uint32_t left, uint32_t right) {
    if (direction_ && (!safe || now - renewedAt_ >= kJogLeaseMs
        || (direction_ == 'S' && (now - startAt_ >= kJogReverseMs
            || left - startLeft_ >= kJogReverseEdges || right - startRight_ >= kJogReverseEdges)))) {
      cut();
    }
  }

  char direction() const { return direction_; }
  bool needsRelease() const { return needsRelease_; }

 private:
  void cut() {
    direction_ = 0;
    needsRelease_ = true;
    haveTicket_ = false;
  }

  uint32_t ticket_ = 0, stoppedAt_ = 0;
  uint32_t startAt_ = 0, startLeft_ = 0, startRight_ = 0, renewedAt_ = 0;
  char direction_ = 0;
  bool issued_ = false, haveTicket_ = false, stopped_ = false, needsRelease_ = false;
};

}  // namespace agv
