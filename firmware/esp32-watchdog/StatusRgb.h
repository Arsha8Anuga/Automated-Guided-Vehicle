#pragma once

#include <stdint.h>
#include "WifiSetup.h"

namespace agv {

enum class ServerLink : uint8_t { Waiting, Unauthorized, Online };
enum class LinkStatus : uint8_t {
  Pairing, PairingFailed, Wifi, Server, Token, F401, F103, BothUarts, Phone, Ready
};

struct Rgb {
  uint8_t red;
  uint8_t green;
  uint8_t blue;

  bool operator!=(const Rgb &other) const {
    return red != other.red || green != other.green || blue != other.blue;
  }
};

constexpr Rgb kDark{0, 0, 0};
constexpr uint32_t kRgbTestMs = 1500;
constexpr uint32_t kBurstPeriodMs = 2000;

inline LinkStatus getLinkStatus(WifiSetup setup, bool wifi, ServerLink server,
                                bool f401, bool f103, bool hp) {
  if (setup == WifiSetup::Failed) return LinkStatus::PairingFailed;
  if (setup != WifiSetup::Off) return LinkStatus::Pairing;
  if (!wifi) return LinkStatus::Wifi;
  if (server == ServerLink::Unauthorized) return LinkStatus::Token;
  if (server != ServerLink::Online) return LinkStatus::Server;
  if (!f401 && !f103) return LinkStatus::BothUarts;
  if (!f401) return LinkStatus::F401;
  if (!f103) return LinkStatus::F103;
  return hp ? LinkStatus::Ready : LinkStatus::Phone;
}

inline const char *statusCode(LinkStatus status) {
  switch (status) {
    case LinkStatus::Pairing: return "pairing";
    case LinkStatus::PairingFailed: return "pairing_failed";
    case LinkStatus::Wifi: return "wifi";
    case LinkStatus::Server: return "server";
    case LinkStatus::Token: return "token";
    case LinkStatus::F401: return "f401";
    case LinkStatus::F103: return "f103";
    case LinkStatus::BothUarts: return "both_uarts";
    case LinkStatus::Phone: return "phone";
    case LinkStatus::Ready: return "ready";
  }
  return "";
}

inline bool burstOn(uint32_t elapsed, uint8_t flashes) {
  const uint32_t phase = elapsed % kBurstPeriodMs;
  return phase < flashes * 320u && phase % 320u < 160u;
}

inline Rgb statusColor(LinkStatus status, uint32_t elapsed, uint8_t level) {
  const Rgb amber{level, static_cast<uint8_t>(level / 3u), 0};
  switch (status) {
    case LinkStatus::Pairing:
      return elapsed % 1000u < 500u ? Rgb{level, level, level} : kDark;
    case LinkStatus::PairingFailed:
      return burstOn(elapsed, 2) ? Rgb{level, level, level} : kDark;
    case LinkStatus::Wifi:
      return elapsed % 360u < 180u ? Rgb{0, 0, level} : kDark;
    case LinkStatus::Server:
      return elapsed % 1000u < 500u ? Rgb{level, 0, level} : kDark;
    case LinkStatus::Token:
      return burstOn(elapsed, 2) ? Rgb{level, 0, 0} : kDark;
    case LinkStatus::F401:
      return burstOn(elapsed, 1) ? amber : kDark;
    case LinkStatus::F103:
      return burstOn(elapsed, 2) ? amber : kDark;
    case LinkStatus::BothUarts:
      return burstOn(elapsed, 3) ? amber : kDark;
    case LinkStatus::Phone:
      return elapsed % kBurstPeriodMs < 800u ? Rgb{0, level, level} : kDark;
    case LinkStatus::Ready:
      return Rgb{level, static_cast<uint8_t>(level * 105u / 255u),
                 static_cast<uint8_t>(level * 180u / 255u)};
  }
  return kDark;
}

inline Rgb testColor(uint32_t elapsed, uint8_t level) {
  if (elapsed >= kRgbTestMs || elapsed % 500u >= 400u) return kDark;
  if (elapsed < 500u) return Rgb{level, 0, 0};
  if (elapsed < 1000u) return Rgb{0, level, 0};
  return Rgb{0, 0, level};
}

}  // namespace agv
