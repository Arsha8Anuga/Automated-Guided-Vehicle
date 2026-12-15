#include <assert.h>
#include <string.h>

#include "../firmware/AGV_ESP32_Watchdog/StatusRgb.h"

using agv::LinkStatus;
using agv::Rgb;
using agv::ServerLink;
using agv::WifiSetup;

namespace {
constexpr uint8_t kLevel = 48;

int countFlashes(LinkStatus status) {
  bool wasOn = false;
  int flashes = 0;
  for (uint32_t elapsed = 0; elapsed < agv::kBurstPeriodMs; elapsed += 20) {
    const bool on = agv::statusColor(status, elapsed, kLevel) != agv::kDark;
    if (on && !wasOn) ++flashes;
    wasOn = on;
  }
  return flashes;
}
}

int main() {
  using agv::getLinkStatus;
  constexpr auto off = WifiSetup::Off;
  assert(getLinkStatus(WifiSetup::Waiting, false, ServerLink::Waiting, true, true, true) == LinkStatus::Pairing);
  assert(getLinkStatus(WifiSetup::Connecting, true, ServerLink::Online, true, true, true) == LinkStatus::Pairing);
  assert(getLinkStatus(WifiSetup::Failed, false, ServerLink::Waiting, false, true, true) == LinkStatus::PairingFailed);
  assert(getLinkStatus(off, false, ServerLink::Unauthorized, true, true, true) == LinkStatus::Wifi);
  assert(getLinkStatus(off, true, ServerLink::Waiting, true, true, true) == LinkStatus::Server);
  assert(getLinkStatus(off, true, ServerLink::Unauthorized, false, false, false) == LinkStatus::Token);
  assert(getLinkStatus(off, true, ServerLink::Online, false, false, false) == LinkStatus::BothUarts);
  assert(getLinkStatus(off, true, ServerLink::Online, false, true, true) == LinkStatus::F401);
  assert(getLinkStatus(off, true, ServerLink::Online, true, false, true) == LinkStatus::F103);
  assert(getLinkStatus(off, true, ServerLink::Online, true, true, false) == LinkStatus::Phone);
  assert(getLinkStatus(off, true, ServerLink::Online, true, true, true) == LinkStatus::Ready);
  assert(strcmp(agv::statusCode(LinkStatus::BothUarts), "both_uarts") == 0);

  assert(countFlashes(LinkStatus::Token) == 2);
  assert(countFlashes(LinkStatus::PairingFailed) == 2);
  assert(countFlashes(LinkStatus::F401) == 1);
  assert(countFlashes(LinkStatus::F103) == 2);
  assert(countFlashes(LinkStatus::BothUarts) == 3);
  assert(countFlashes(LinkStatus::Phone) == 1);
  const Rgb red{kLevel, 0, 0}, green{0, kLevel, 0}, blue{0, 0, kLevel};
  const Rgb violet{kLevel, 0, kLevel}, amber{kLevel, kLevel / 3, 0}, cyan{0, kLevel, kLevel};
  const Rgb white{kLevel, kLevel, kLevel};
  const Rgb pink{kLevel, 19, 33};
  assert(!(agv::statusColor(LinkStatus::Token, 0, kLevel) != red));
  assert(!(agv::statusColor(LinkStatus::F401, 0, kLevel) != amber));
  assert(!(agv::statusColor(LinkStatus::Phone, 1200, kLevel) != agv::kDark));
  assert(!(agv::statusColor(LinkStatus::Phone, 700, kLevel) != cyan));
  assert(!(agv::statusColor(LinkStatus::Ready, 0, kLevel) != pink));
  assert(!(agv::statusColor(LinkStatus::Ready, 9000, kLevel) != pink));
  assert(!(agv::statusColor(LinkStatus::Pairing, 499, kLevel) != white));
  assert(!(agv::statusColor(LinkStatus::Pairing, 500, kLevel) != agv::kDark));
  assert(!(agv::statusColor(LinkStatus::PairingFailed, 320, kLevel) != white));
  assert(!(agv::statusColor(LinkStatus::Wifi, 179, kLevel) != blue));
  assert(!(agv::statusColor(LinkStatus::Wifi, 180, kLevel) != agv::kDark));
  assert(!(agv::statusColor(LinkStatus::Server, 499, kLevel) != violet));
  assert(!(agv::statusColor(LinkStatus::Server, 500, kLevel) != agv::kDark));
  assert(!(agv::testColor(0, kLevel) != red));
  assert(!(agv::testColor(450, kLevel) != agv::kDark));
  assert(!(agv::testColor(500, kLevel) != green));
  assert(!(agv::testColor(1000, kLevel) != blue));
  assert(!(agv::testColor(agv::kRgbTestMs, kLevel) != agv::kDark));

  agv::SetupButton button;
  assert(!button.sample(true, 100));
  assert(!button.sample(false, 120));  // Bounce pada tombol belum dianggap ditahan.
  assert(!button.sample(true, 150));
  assert(!button.sample(true, 210));
  assert(!button.sample(false, 700));
  assert(!button.sample(false, 760));
  assert(!button.sample(true, 1000));
  assert(!button.sample(true, 1060));
  assert(!button.sample(true, 4100));  // Tahan cukup lama; tunggu sampai dilepas.
  assert(!button.sample(false, 4110));
  assert(!button.sample(true, 4120));
  assert(!button.sample(false, 4140));
  assert(!button.sample(false, 4199));
  assert(button.sample(false, 4200));
  assert(!button.sample(false, 4300));
}
