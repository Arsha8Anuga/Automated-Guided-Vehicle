#include <cassert>
#include <cstring>
#include <iostream>
#include "../firmware/AGV_STM32F401/ManualDrive.h"
#include "../firmware/AGV_STM32F401/SensorDiagnostics.h"
#include "../firmware/AGV_STM32F103/AGV_STM32F103.ino"

uint32_t fakeTime = 0, fakeEchoUs = 0;
bool fakeEchoHigh = false;
std::vector<int> hxDoutLevels;
size_t hxRead = 0;
std::array<int, 15> pinLevels{};
std::array<int, 15> adcLevels{};
std::ostringstream uartOutput;

void testDiagnosticsAndInterlocks() {
  for (unsigned mask = 0; mask < 32; ++mask) {
    const bool dip8 = mask & 8, dip9 = mask & 16;
    const bool permit = agv::benchMotionAllowed(mask & 1, mask & 2, mask & 4, dip8, dip9);
    assert(permit == (mask == 9));
    if (agv::sensorDiagnosticsSelected(dip8, dip9)) assert(!permit);
    assert(agv::kDiagnosticOnly);
    assert(!agv::applicationMotionAllowed(mask & 1, mask & 2, mask & 4, dip8, dip9));
  }
  agv::SensorDiagnostics diag;
  uint16_t first[agv::kIrCount] = {500, 4095, 1000, 4050, 2000, 2500, 3000, 3500};
  uint16_t second[agv::kIrCount] = {600, 4095, 2000, 3900, 2100, 2600, 3100, 3600};
  diag.observe(first, UINT32_MAX, 9);
  diag.observe(second, 1, 12);
  assert(diag.leftDelta == 2 && diag.rightDelta == 3);
  assert(diag.irMin[1] == 4095 && diag.irMax[1] == 4095);
  assert(diag.irMin[3] == 3900 && diag.irMax[3] == 4050);
  diag.reset();
  diag.observe(second, 7, 20);
  assert(diag.leftDelta == 0 && diag.rightDelta == 0);
  assert(diag.irMax[3] == 3900);
  assert(diag.irLow == 0 && diag.irHigh == 2);
}

void testInaConfiguration() {
  for (unsigned mode = 0; mode < 8; ++mode) {
    assert(agv::inaMeasuresBus(0x4120 | mode) == (mode == 6 || mode == 7));
    assert(agv::inaMeasuresShunt(0x7120 | mode) == (mode == 5 || mode == 7));
  }
  for (unsigned mask = 0; mask < 8; ++mask) {
    const uint16_t config = ((mask & 1) ? 0x4000 : 0) |
                            ((mask & 2) ? 0x2000 : 0) |
                            ((mask & 4) ? 0x1000 : 0) | 0x0127;
    assert(agv::ina3221EnabledChannels(config) == mask);
  }
}

void testLineAndJog() {
  agv::IrCalibration calibration;
  calibration.haveBlack = calibration.haveWhite = true;
  for (unsigned i = 0; i < agv::kIrCount; ++i) {
    calibration.white[i] = 1000;
    calibration.black[i] = 3000;
  }
  assert(calibration.validMask() == 0xFF);
  calibration.black[1] = 1100;
  assert(!calibration.ready() && calibration.validMask() == 0xFD);
  calibration.black[3] = 900;
  assert(calibration.validMask() == 0xF5);
  calibration.black[3] = 3000;
  calibration.black[1] = 3000;
  assert(calibration.ready());
  assert(calibration.darkness(0, 500) == 0);
  assert(calibration.darkness(0, 2000) == 0.5f);
  assert(calibration.darkness(0, 3500) == 1);
  uint16_t left[agv::kIrCount] = {3000, 1000, 1000, 1000, 1000, 1000, 1000, 1000};
  uint16_t mark[agv::kIrCount] = {3000, 3000, 3000, 3000, 3000, 3000, 3000, 3000};
  assert(calibration.read(left).error < 0);
  assert(calibration.read(mark).marker);

  agv::LineMotion motion;
  motion.start(0, 0);
  const auto pwm = motion.update(20, calibration.read(left), agv::Tag::None, true);
  assert(pwm.left < pwm.right);
  motion.update(40, calibration.read(mark), agv::Tag::None, true);
  motion.update(60, calibration.read(mark), agv::Tag::Other, true);
  assert(motion.state == agv::Motion::Fault && std::strcmp(motion.reason, "wrong_uid") == 0);
  motion.start(100, 0);
  motion.update(120, calibration.read(mark), agv::Tag::None, true);
  motion.update(140, calibration.read(mark), agv::Tag::Target, true);
  assert(motion.state == agv::Motion::AtNode);
  motion.start(200, 0);
  const auto stopped = motion.update(220, calibration.read(left), agv::Tag::None, false);
  assert(!stopped.left && !stopped.right && motion.state == agv::Motion::Fault);
  motion.start(300, 0);
  motion.update(401, calibration.read(left), agv::Tag::None, true);
  assert(std::strcmp(motion.reason, "control_timeout") == 0);

  agv::ManualDrive jog;
  jog.issue(10);
  jog.accept(160, 10, 'W', true, 0, 0);
  assert(!jog.direction());
  jog.issue(170);
  jog.accept(171, 170, 'W', true, 0, 0);
  assert(jog.direction() == 'W');
  jog.tick(381, true, 0, 0);
  assert(!jog.direction() && jog.needsRelease());
  jog.release(382);
  jog.issue(500);
  jog.accept(501, 500, 'S', true, 0, 0);
  jog.tick(502, true, 600, 0);
  assert(!jog.direction() && jog.needsRelease());
}

void testHousekeeping() {
  assert(std::strcmp(agv::evaluateEcho(true, 0).status, "echo_high") == 0);
  assert(std::strcmp(agv::evaluateEcho(false, 0).status, "echo_timeout") == 0);
  assert(std::strcmp(agv::evaluateEcho(false, 113).status, "echo_short") == 0);
  assert(agv::evaluateEcho(false, 114).mm == 20);
  assert(agv::evaluateEcho(false, 23326).mm == 4000);
  assert(std::strcmp(agv::evaluateEcho(false, 23327).status, "out_of_range") == 0);
  assert(std::strcmp(agv::evaluateEcho(false, 24999).status, "out_of_range") == 0);
  assert(std::strcmp(agv::evaluateEcho(false, 25000).status, "echo_timeout") == 0);
  assert(std::strcmp(agv::evaluateEcho(false, UINT32_MAX).status, "echo_timeout") == 0);

  assert(agv::evaluateLoad(0xFFFFFF, true).raw == -1);
  assert(agv::evaluateLoad(0x7FFFFE, true).raw == 8388606);
  assert(!agv::evaluateLoad(0x800000, true).valid);
  assert(!agv::evaluateLoad(0x7FFFFF, true).valid);
  assert(std::strcmp(agv::evaluateLoad(0, false).status, "dout_stuck_low") == 0);

  agv::LoadHistory history;
  assert(!history.valid(0) && std::strcmp(history.health(0), "waiting") == 0);
  assert(std::strcmp(history.health(750), "no_ready") == 0);
  history.record(UINT32_MAX - 20, agv::evaluateLoad(123, true));
  assert(history.valid(728) && history.age(728) == 749);
  assert(!history.valid(729) && std::strcmp(history.health(729), "stale") == 0);
  history.record(730, agv::evaluateLoad(123, false));
  assert(!history.valid(731) && std::strcmp(history.health(731), "dout_stuck_low") == 0);
  assert(std::strcmp(history.last.status, "dout_stuck_low") == 0);
  assert(std::strcmp(history.health(1480), "stale") == 0);
}

int main() {
  testDiagnosticsAndInterlocks();
  testInaConfiguration();
  testLineAndJog();
  testHousekeeping();

  setup();
  adcLevels[PA0] = 1489;
  adcLevels[PA1] = 0;
  adcLevels[PA2] = 16;
  adcLevels[PA3] = 4079;
  fakeEchoUs = 2000;
  fakeTime = 500;
  loop();
  fakeEchoUs = 0;
  fakeTime = 1000;
  loop();
  // DOUT siap, 24 bit nilai +1, lalu HIGH sesudah pulsa ke-25.
  hxDoutLevels.assign(26, LOW);
  hxDoutLevels[24] = HIGH;
  hxDoutLevels[25] = HIGH;
  fakeTime = 1500;
  loop();
  fakeEchoHigh = true;
  fakeTime = 2300;
  loop();
  // Bus DOUT tertahan rendah sesudah pulsa ke-25.
  hxDoutLevels.assign(26, LOW);
  hxRead = 0;
  fakeEchoHigh = false;
  fakeTime = 2800;
  loop();
  std::cout << uartOutput.str();
}
