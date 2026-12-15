#include <Arduino.h>
#include <ArduinoJson.h>
#include <Wire.h>
#include <SPI.h>
#include <VL53L0X.h>
#include <MFRC522.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "LineMotion.h"
#include "ManualDrive.h"
#include "SensorDiagnostics.h"

#if !defined(ARDUINO_ARCH_STM32)
#error "Pilih STM32F401RET6 di Arduino IDE."
#endif

namespace {
HardwareSerial telemetryPort(PA10, PA9);  // RX perintah, TX telemetri.
TwoWire boardI2c(PB7, PB6);               // SDA, SCL
TwoWire tofI2c(PB3, PB10);
MFRC522 rfid(PB12, PD2);
VL53L0X tof[3];

constexpr uint32_t kIrPins[] = {PC0, PC1, PC2, PC3, PC4, PC5, PB0, PB1};
constexpr uint32_t kIrLedEnable = PA6;   // Board C J13.3 → DIP 10 → Q1 Board A.
constexpr uint32_t kWheelPins[] = {PB5, PA2, PA3, PB8, PB9};
constexpr uint32_t kMotorEnable = PB5;
constexpr uint32_t kLeftPwm = PB8, kRightPwm = PA2;
constexpr uint32_t kLeftReversePwm = PB9, kRightReversePwm = PA3;
constexpr uint16_t kMinClearanceMm = 350;
constexpr uint32_t kEncoderLeftA = PA0;
constexpr uint32_t kEncoderRightA = PC6;
constexpr uint32_t kTcaReset = PC8;       // Board C R8.4: R83 menarik /RESET ke rail ToF.
constexpr uint8_t kTcaAddress = 0x70;
constexpr uint8_t kTofAddress = 0x29;
constexpr uint8_t kMpuAddresses[] = {0x68, 0x69};
constexpr uint8_t kQmcAddress = 0x0D;
constexpr uint8_t kQmcControl = 0x15;    // Kontinu, 50 Hz, ±8 G, OSR 512.
constexpr uint8_t kBatteryIna = 0x40;
constexpr uint32_t kSampleMs = 500;
constexpr uint32_t kProbeMs = 2500;
constexpr float kShuntOhms = 0.005f;

bool tofReady[3]{};
const char *tofState[3] = {"waiting", "waiting", "waiting"};
uint32_t lastTofProbe = 0;
bool tofProbeAttempted = false;
bool rfidReady = false;
uint8_t rfidVersion = 0;
uint32_t lastSample = 0;
bool sampled = false;
uint32_t lastProbe = 0;
uint32_t sequence = 0;
char lastUid[21]{};
uint32_t lastTag = 0;
volatile uint32_t leftEdges = 0;
volatile uint32_t rightEdges = 0;
agv::IrCalibration calibration;
agv::LineMotion motion;
agv::ManualDrive manualDrive;
agv::SensorDiagnostics sensorDiagnostics;
char appliedJog = 0;
uint32_t lastJogHeartbeat = 0;
char targetUid[21]{};
uint8_t runningTofMask = 0;
uint16_t motionRange[3]{};
uint32_t motionRangeTime[3]{};
uint8_t nextTof = 0;
uint32_t lastControl = 0, lastMotionTag = 0;
uint32_t motionLeftEdges = 0, motionRightEdges = 0, leftMoved = 0, rightMoved = 0;

void countLeft() { ++leftEdges; }
void countRight() { ++rightEdges; }

bool readRegister(TwoWire &bus, uint8_t device, uint8_t reg, uint8_t *dst, uint8_t size) {
  bus.beginTransmission(device);
  bus.write(reg);
  if (bus.endTransmission(false) != 0) return false;
  if (bus.requestFrom(device, size) != size) return false;
  for (uint8_t i = 0; i < size; ++i) dst[i] = static_cast<uint8_t>(bus.read());
  return true;
}

uint16_t word(const uint8_t *bytes) {
  return (static_cast<uint16_t>(bytes[0]) << 8) | bytes[1];
}

bool read16(uint8_t device, uint8_t reg, uint16_t &value) {
  uint8_t data[2]{};
  if (!readRegister(boardI2c, device, reg, data, sizeof(data))) return false;
  value = word(data);
  return true;
}

bool writeRegister(TwoWire &bus, uint8_t device, uint8_t reg, uint8_t value) {
  bus.beginTransmission(device);
  bus.write(reg);
  bus.write(value);
  return bus.endTransmission() == 0;
}

void sampleBoardAddresses(JsonObject diag) {
  constexpr uint8_t kAddresses[] = {0x0D, 0x40, 0x41, 0x42, 0x43, 0x68, 0x69};
  JsonArray found = diag["board_ack"].to<JsonArray>();
  for (const uint8_t address : kAddresses) {
    boardI2c.beginTransmission(address);
    const uint8_t result = boardI2c.endTransmission();
    if (result == 0) {
      found.add(address);
    } else if (result != 2) {  // Hentikan pemindaian saat bus gagal, bukan saat alamat NACK.
      diag["board_scan_ok"] = false;
      return;
    }
  }
  diag["board_scan_ok"] = true;
}

void resetTofMux() {
  digitalWrite(kTcaReset, LOW);
  delayMicroseconds(20);
  digitalWrite(kTcaReset, HIGH);
  delay(1);
}

bool setTofChannels(uint8_t mask) {
  tofI2c.beginTransmission(kTcaAddress);
  tofI2c.write(mask);
  return tofI2c.endTransmission() == 0;
}

uint16_t readTof(uint8_t i, bool probeDue) {
  if (!tofReady[i] && !probeDue) return 0;
  if (!setTofChannels(uint8_t(1u << i))) {
    resetTofMux();
    if (!setTofChannels(uint8_t(1u << i))) {
      tofState[i] = "select_failed";
      tofReady[i] = false;
      return 0;
    }
  }
  tofI2c.beginTransmission(kTofAddress);
  if (tofI2c.endTransmission() != 0) {
    tofState[i] = "no_ack";
    tofReady[i] = false;
    return 0;
  }
  if (!tofReady[i]) {
    tof[i].setBus(&tofI2c);
    tof[i].setTimeout(75);
    tofReady[i] = tof[i].init();
    if (!tofReady[i]) {
      tofState[i] = "init_failed";
      return 0;
    }
  }
  // Hanya satu ToF mengukur pada satu waktu.
  const uint16_t mm = tof[i].readRangeSingleMillimeters();
  if (tof[i].timeoutOccurred()) {
    tofState[i] = "timeout";
    tofReady[i] = false;
    return 0;
  }
  if (mm == 0 || mm >= 8190) {
    tofState[i] = "out_of_range";
    return 0;
  }
  tofState[i] = "ok";
  return mm;
}

void sampleTof(JsonArray ranges, JsonObject diag, uint32_t now) {
  bool muxReady = setTofChannels(0);
  if (!muxReady) {
    // Reset dapat melepas cabang yang menahan SDA/SCL rendah.
    resetTofMux();
    muxReady = setTofChannels(0);
  }
  diag["mux_ack"] = muxReady;
  JsonArray states = diag["tof"].to<JsonArray>();
  if (!muxReady) tofProbeAttempted = false;
  const bool probeDue = muxReady && (!tofProbeAttempted || now - lastTofProbe >= kProbeMs);
  if (probeDue) {
    lastTofProbe = now;
    tofProbeAttempted = true;
  }
  for (uint8_t i = 0; i < 3; ++i) {
    if (!muxReady) {
      tofReady[i] = false;
      tofState[i] = "mux_unavailable";
    }
    const uint16_t mm = muxReady ? readTof(i, probeDue) : 0;
    if (mm) ranges.add(mm);
    else ranges.add(nullptr);
    states.add(tofState[i]);
  }
  if (muxReady && !setTofChannels(0)) resetTofMux();
}

void sampleImu(JsonDocument &packet, JsonObject diag) {
  packet["imu_accel_raw"] = nullptr;
  packet["imu_gyro_raw"] = nullptr;
  diag["imu"] = "no_id";
  uint8_t address = 0;
  for (const uint8_t candidate : kMpuAddresses) {
    uint8_t who = 0;
    if (!readRegister(boardI2c, candidate, 0x75, &who, 1)) continue;
    diag["imu_addr"] = candidate;
    diag["imu_id"] = who;
    if (who == 0x70 || who == 0x68) {    // MPU6500 atau MPU6050.
      address = candidate;
      break;
    }
    diag["imu"] = "id_mismatch";
  }
  if (!address) return;

  diag["imu"] = "read_failed";
  uint8_t power = 0;
  if (!readRegister(boardI2c, address, 0x6B, &power, 1)) return;
  if (power & 0x40) {
    diag["imu"] = writeRegister(boardI2c, address, 0x6B, 0x01) ? "waking" : "write_failed";
    return;
  }
  uint8_t motion[14]{};
  if (!readRegister(boardI2c, address, 0x3B, motion, sizeof(motion))) return;
  diag["imu"] = "ok";
  JsonArray accel = packet["imu_accel_raw"].to<JsonArray>();
  JsonArray gyro = packet["imu_gyro_raw"].to<JsonArray>();
  for (uint8_t i = 0; i < 3; ++i) {
    accel.add(static_cast<int16_t>(word(motion + i * 2)));
    gyro.add(static_cast<int16_t>(word(motion + 8 + i * 2)));
  }
}

void sampleQmc(JsonDocument &packet, JsonObject diag) {
  packet["qmc_raw"] = nullptr;
  uint8_t id = 0;
  if (!readRegister(boardI2c, kQmcAddress, 0x0D, &id, 1)) {
    diag["qmc"] = "no_id";
    return;
  }
  diag["qmc_id"] = id;
  if (id != 0xFF) {
    diag["qmc"] = "id_mismatch";
    return;
  }

  diag["qmc"] = "read_failed";
  uint8_t control = 0;
  if (!readRegister(boardI2c, kQmcAddress, 0x09, &control, 1)) return;
  if (control != kQmcControl) {
    const bool configured = writeRegister(boardI2c, kQmcAddress, 0x0B, 0x01) &&
                            writeRegister(boardI2c, kQmcAddress, 0x09, kQmcControl);
    diag["qmc"] = configured ? "waking" : "write_failed";
    return;
  }

  uint8_t status = 0;
  if (!readRegister(boardI2c, kQmcAddress, 0x06, &status, 1)) return;
  if ((status & 0x01) == 0) {
    diag["qmc"] = (status & 0x02) ? "out_of_range" : "waiting_data";
    return;
  }

  uint8_t data[6]{};
  if (!readRegister(boardI2c, kQmcAddress, 0x00, data, sizeof(data))) return;
  if (status & 0x02) {
    diag["qmc"] = "out_of_range";
    return;
  }
  JsonArray magnetic = packet["qmc_raw"].to<JsonArray>();
  for (uint8_t i = 0; i < sizeof(data); i += 2) {
    const uint16_t value = (static_cast<uint16_t>(data[i + 1]) << 8) | data[i];
    magnetic.add(static_cast<int16_t>(value));
  }
  diag["qmc"] = "ok";
}

const char *checkInaId(uint8_t address, uint16_t expected) {
  uint16_t id = 0;
  if (!read16(address, 0xFF, id)) return "no_id";
  if ((id & 0xFFF0) != expected) return "id_mismatch";
  return nullptr;
}

const char *readInaConfig(uint8_t address, uint16_t expectedId, uint16_t &config) {
  if (const char *problem = checkInaId(address, expectedId)) return problem;
  return read16(address, 0x00, config) ? nullptr : "config_read_failed";
}

void samplePack(JsonDocument &packet, JsonObject diag) {
  packet["battery_v"] = nullptr;
  packet["battery_ma"] = nullptr;
  uint16_t config = 0;
  if (const char *problem = readInaConfig(kBatteryIna, 0x2260, config)) {
    diag["ina226"] = problem;
    return;
  }
  uint16_t value = 0;
  const bool bus = agv::inaMeasuresBus(config), shunt = agv::inaMeasuresShunt(config);
  if (!bus && !shunt) {
    diag["ina226"] = "not_continuous";
    return;
  }
  const bool voltsOk = !bus || read16(kBatteryIna, 0x02, value);
  if (bus && voltsOk) packet["battery_v"] = value * 0.00125f;
  const bool currentOk = !shunt || read16(kBatteryIna, 0x01, value);
  if (shunt && currentOk) {
    packet["battery_ma"] = static_cast<int16_t>(value) * 0.0025f / kShuntOhms;
  }
  diag["ina226"] = !voltsOk || !currentOk ? "read_failed" : bus && shunt ? "ok" : "partial";
}

const char *sampleRailMonitor(uint8_t address, JsonArray volts, JsonArray currentMa,
                              JsonArray enabledMasks) {
  uint16_t config = 0;
  const char *problem = readInaConfig(address, 0x3220, config);
  const uint8_t enabled = agv::ina3221EnabledChannels(config);
  if (problem) enabledMasks.add(nullptr);
  else enabledMasks.add(enabled);
  const bool bus = agv::inaMeasuresBus(config), shunt = agv::inaMeasuresShunt(config);
  bool readFailed = false;
  for (uint8_t i = 0; i < 3; ++i) {
    const bool active = !problem && (enabled & (1u << i));
    JsonVariant voltage = volts.add<JsonVariant>();
    JsonVariant current = currentMa.add<JsonVariant>();
    uint16_t value = 0;
    if (active && bus) {
      if (read16(address, 0x02 + 2 * i, value)) voltage.set((value >> 3) * 0.008f);
      else readFailed = true;
    }
    if (active && shunt) {
      if (read16(address, 0x01 + 2 * i, value)) {
        // Nilai register bertanda, 3 bit bawah diabaikan. LSB efektif 40 uV.
        const auto steps = static_cast<int16_t>(value & 0xFFF8) / 8;
        current.set(steps * 0.04f / kShuntOhms);
      } else {
        readFailed = true;
      }
    }
  }
  if (problem) return problem;
  if (readFailed) return "read_failed";
  if (!enabled) return "channels_disabled";
  if (!bus && !shunt) return "not_continuous";
  return enabled == 7 && bus && shunt ? "ok" : "partial";
}

void probeRfid() {
  if (!rfidReady) rfid.PCD_Init();
  rfidVersion = rfid.PCD_ReadRegister(MFRC522::VersionReg);
  rfidReady = rfidVersion != 0 && rfidVersion != 0xFF;
}

bool pollRfid(uint32_t now) {
  if (rfidReady && rfid.PICC_IsNewCardPresent() && rfid.PICC_ReadCardSerial()) {
    for (uint8_t i = 0; i < rfid.uid.size && i < 10; ++i) {
      snprintf(lastUid + 2 * i, 3, "%02X", static_cast<unsigned int>(rfid.uid.uidByte[i]));
    }
    lastTag = now;
    rfid.PICC_HaltA();
    return true;
  }
  return false;
}

void sampleRfid(JsonDocument &packet, uint32_t now) {
  packet["rfid_reader_ok"] = rfidReady;
  pollRfid(now);
  if (lastUid[0]) {
    packet["rfid_uid"] = lastUid;
    packet["rfid_age_ms"] = now - lastTag;
  } else {
    packet["rfid_uid"] = nullptr;
  }
}

void holdWheelOutputsLow() {
  // PB5 adalah pin pertama, sehingga enable turun sebelum sinyal arah/PWM.
  for (const auto pin : kWheelPins) digitalWrite(pin, LOW);
}

void setWheelOutputs(int16_t left, int16_t right) {
  if (agv::kDiagnosticOnly) {
    holdWheelOutputsLow();
    return;
  }
  if (!left && !right) digitalWrite(kMotorEnable, LOW);
  analogWrite(left < 0 ? kLeftPwm : kLeftReversePwm, 0);
  analogWrite(right < 0 ? kRightPwm : kRightReversePwm, 0);
  analogWrite(left < 0 ? kLeftReversePwm : kLeftPwm, abs(left));
  analogWrite(right < 0 ? kRightReversePwm : kRightPwm, abs(right));
  if (left || right) digitalWrite(kMotorEnable, HIGH);
}

void setWheels(agv::WheelPwm pwm) {
  if (agv::kDiagnosticOnly) {
    holdWheelOutputsLow();
    return;
  }
  if (!pwm.left && !pwm.right) digitalWrite(kMotorEnable, LOW);
  analogWrite(kLeftPwm, pwm.left);
  analogWrite(kRightPwm, pwm.right);
  if (pwm.left || pwm.right) digitalWrite(kMotorEnable, HIGH);
}

bool motionInputsSafe() {
  return agv::applicationMotionAllowed(digitalRead(PC11) == HIGH, digitalRead(PC10) == HIGH,
                                 digitalRead(PC9) == LOW, digitalRead(PA15) == LOW,
                                 digitalRead(PB4) == LOW);
}

void sendMotionHeartbeat(bool permit) {
  telemetryPort.print("{\"board\":\"f401\",\"kind\":\"motion_trial\",\"seq\":");
  telemetryPort.print(sequence++);
  telemetryPort.print(",\"permit\":");
  telemetryPort.print(permit && !agv::kDiagnosticOnly ? "true" : "false");
  telemetryPort.println("}");
}

void serviceManualDrive(uint32_t now) {
  manualDrive.tick(now, motionInputsSafe() && !motion.active(), leftEdges, rightEdges);
  const char direction = manualDrive.direction();
  if (direction != appliedJog) {
    const auto pwm = agv::jogPwm(direction);
    setWheelOutputs(pwm.left, pwm.right);
    appliedJog = direction;
    lastJogHeartbeat = now;
    sendMotionHeartbeat(direction != 0);
  } else if (direction && now - lastJogHeartbeat >= agv::kControlIntervalMs) {
    lastJogHeartbeat = now;
    sendMotionHeartbeat(true);
  }
}

void handleJog(const char *command) {
  const uint32_t now = millis();
  if (strcmp(command, "0") == 0) {
    manualDrive.release(now);
    serviceManualDrive(now);
    return;
  }
  const bool safe = motionInputsSafe();
  if (strcmp(command, "P") == 0) {
    manualDrive.issue(now);
    const char *status = motion.active() ? "LINE"
        : !safe ? "INTERLOCK" : manualDrive.needsRelease() ? "RELEASE"
        : manualDrive.direction() ? "MOVING" : "READY";
    telemetryPort.print("# JOG ");
    telemetryPort.print(now);
    telemetryPort.print(' ');
    telemetryPort.println(status);
    return;
  }
  if (*command < '0' || *command > '9') return;
  char *end = nullptr;
  const auto ticket = strtoul(command, &end, 10);
  if (*end == ' ' && end[1] && end[2] == '\0') {
    manualDrive.accept(now, ticket, end[1], safe && !motion.active(), leftEdges, rightEdges);
  }
}

void motionNote(const char *message) {
  telemetryPort.print("# ");
  telemetryPort.println(message);
}

void releaseMotionTof() {
  for (uint8_t i = 0; i < 3; ++i) {
    if ((runningTofMask & (1u << i)) && setTofChannels(uint8_t(1u << i))) {
      tof[i].stopContinuous();
    }
  }
  runningTofMask = 0;
  if (!setTofChannels(0)) resetTofMux();
}

void stopTrial(agv::Motion state, const char *reason) {
  motion.stop(state, reason);
  setWheels({0, 0});
  sendMotionHeartbeat(false);
  if (runningTofMask) releaseMotionTof();
  motionNote(reason);
}

bool startMotionTof() {
  for (uint8_t i = 0; i < 3; ++i) {
    motionRange[i] = readTof(i, true);
    if (motionRange[i] <= kMinClearanceMm) return false;
  }
  for (uint8_t i = 0; i < 3; ++i) {
    if (!setTofChannels(uint8_t(1u << i))) return false;
    tof[i].startContinuous(70);
    runningTofMask |= 1u << i;
  }
  const uint32_t now = millis();
  for (auto &time : motionRangeTime) time = now;
  nextTof = 0;
  return true;
}

bool motionTofSafe(uint32_t now) {
  const uint8_t channel = nextTof;
  nextTof = (nextTof + 1) % 3;
  if (!setTofChannels(uint8_t(1u << channel))) return false;
  uint8_t status = 0;
  if (!readRegister(tofI2c, kTofAddress, VL53L0X::RESULT_INTERRUPT_STATUS, &status, 1)) return false;
  if (status & 0x07) {
    uint8_t raw[2]{};
    if (!readRegister(tofI2c, kTofAddress, VL53L0X::RESULT_RANGE_STATUS + 10, raw, sizeof(raw)) ||
        !writeRegister(tofI2c, kTofAddress, VL53L0X::SYSTEM_INTERRUPT_CLEAR, 0x01)) return false;
    motionRange[channel] = word(raw);
    motionRangeTime[channel] = now;
  }
  for (uint8_t i = 0; i < 3; ++i) {
    if (now - motionRangeTime[i] > 250 || motionRange[i] <= kMinClearanceMm || motionRange[i] >= 8190) return false;
  }
  return true;
}

agv::LineReading readLine() {
  uint16_t raw[agv::kIrCount];
  for (uint8_t i = 0; i < agv::kIrCount; ++i) raw[i] = analogRead(kIrPins[i]);
  return calibration.read(raw);
}

void captureSurface(bool black) {
  if (motion.active() || manualDrive.direction() || digitalRead(PB4) != LOW) {
    motionNote("CAL: DIP 9 ON, motor berhenti");
    return;
  }
  uint32_t sums[agv::kIrCount]{};
  for (unsigned pass = 0; pass < 24; ++pass) {
    for (uint8_t i = 0; i < agv::kIrCount; ++i) sums[i] += analogRead(kIrPins[i]);
    delay(4);
  }
  auto &surface = black ? calibration.black : calibration.white;
  for (uint8_t i = 0; i < agv::kIrCount; ++i) surface[i] = sums[i] / 24;
  (black ? calibration.haveBlack : calibration.haveWhite) = true;
  telemetryPort.print(black ? "# BLACK" : "# WHITE");
  for (uint16_t value : surface) { telemetryPort.print(' '); telemetryPort.print(value); }
  telemetryPort.println();
  if (!calibration.haveBlack || !calibration.haveWhite) motionNote("Perlu kedua permukaan");
  else motionNote(calibration.ready() ? "Kalibrasi valid" : "Kontras <200 pada satu atau beberapa kanal IR");
}

bool copyTarget(const char *uid) {
  const size_t size = strlen(uid);
  if (size != 8 && size != 14 && size != 20) return false;
  char decoded[21]{};
  for (size_t i = 0; i < size; ++i) {
    char c = uid[i];
    if (c >= 'a' && c <= 'f') c -= 'a' - 'A';
    if ((c < '0' || c > '9') && (c < 'A' || c > 'F')) return false;
    decoded[i] = c;
  }
  memcpy(targetUid, decoded, sizeof(targetUid));
  return true;
}

void startTrial(const char *uid) {
  if (motion.active() || manualDrive.direction() || manualDrive.needsRelease()) return;
  if (!copyTarget(uid)) { motionNote("Format: GO <UID RFID hex>"); return; }
  if (!calibration.ready()) { motionNote("Kalibrasi IR belum valid"); return; }
  if (!motionInputsSafe()) { motionNote("Periksa bumper, E-stop, charger serta DIP 8/9"); return; }
  if (!rfidReady) { motionNote("RFID belum siap"); return; }
  pollRfid(millis());
  if (lastUid[0] && strcmp(lastUid, targetUid) == 0 && millis() - lastTag < 1000) {
    motionNote("UID tujuan baru saja terlihat di posisi awal");
    return;
  }
  if (!startMotionTof()) { stopTrial(agv::Motion::Fault, "ToF gagal atau jarak awal <=350 mm"); return; }
  const auto line = readLine();
  if (!line.found || !motionInputsSafe()) { stopTrial(agv::Motion::Fault, "Garis awal / interlock"); return; }
  const uint32_t now = millis();
  motionLeftEdges = leftEdges;
  motionRightEdges = rightEdges;
  leftMoved = rightMoved = lastControl = now;
  lastMotionTag = now;
  motion.start(now, line.error);
  sendMotionHeartbeat(true);
  motionNote("Mulai uji satu segmen");
}

void serviceMotionConsole() {
  static char line[48]{};
  static unsigned length = 0;
  static bool overflow = false;
  for (unsigned i = 0; i < sizeof(line) && telemetryPort.available(); ++i) {
    const char c = static_cast<char>(telemetryPort.read());
    if (c == '\r') continue;
    if (c != '\n') {
      if (c != '\0' && length + 1 < sizeof(line)) line[length++] = c;
      else overflow = true;
      continue;
    }
    line[length] = '\0';
    if (!overflow && length) {
      if (agv::kDiagnosticOnly &&
          (strncmp(line, "JOG ", 4) == 0 || strncmp(line, "GO ", 3) == 0)) {
        motionNote("Gerak dikunci oleh firmware diagnostik");
      }
      else if (strcmp(line, "STOP") == 0) {
        manualDrive.release(millis());
        serviceManualDrive(millis());
        stopTrial(agv::Motion::Idle, "operator_stop");
      }
      else if (strncmp(line, "JOG ", 4) == 0) handleJog(line + 4);
      else if (strcmp(line, "CAL WHITE") == 0) captureSurface(false);
      else if (strcmp(line, "CAL BLACK") == 0) captureSurface(true);
      else if (strncmp(line, "GO ", 3) == 0) startTrial(line + 3);
      else if (strcmp(line, "STATUS") == 0) { motionNote(agv::motionName(motion.state)); motionNote(motion.reason); }
      else motionNote("CAL WHITE | CAL BLACK | GO <UID> | STOP | STATUS");
    }
    length = 0;
    overflow = false;
  }
}

void serviceLineMotion(uint32_t now) {
  if (!motionInputsSafe()) { stopTrial(agv::Motion::Fault, "interlock"); return; }
  if (now - lastControl < agv::kControlIntervalMs) return;
  lastControl = now;
  if (!motionTofSafe(now)) { stopTrial(agv::Motion::Fault, "obstacle_or_tof_lost"); return; }

  agv::Tag tag = agv::Tag::None;
  if (now - lastMotionTag >= 60) {
    lastMotionTag = now;
    if (pollRfid(now)) tag = strcmp(lastUid, targetUid) == 0 ? agv::Tag::Target : agv::Tag::Other;
  }
  const uint32_t left = leftEdges, right = rightEdges;
  if (left != motionLeftEdges) { motionLeftEdges = left; leftMoved = now; }
  if (right != motionRightEdges) { motionRightEdges = right; rightMoved = now; }
  if (now - leftMoved >= 1400 || now - rightMoved >= 1400) {
    stopTrial(agv::Motion::Fault, "encoder_no_motion");
    return;
  }
  const auto pwm = motion.update(millis(), readLine(), tag, motionInputsSafe());
  if (!motion.active()) { stopTrial(motion.state, motion.reason); return; }
  setWheels(pwm);
  sendMotionHeartbeat(true);
}

void sendSample(uint32_t now, uint32_t periodMs) {
  JsonDocument packet;
  packet["board"] = "f401";
  packet["seq"] = sequence++;
  JsonArray ir = packet["ir_raw"].to<JsonArray>();
  uint16_t irRaw[agv::kIrCount];
  for (uint8_t i = 0; i < agv::kIrCount; ++i) {
    irRaw[i] = analogRead(kIrPins[i]);
    ir.add(irRaw[i]);
  }
  packet["bumper_ok"] = digitalRead(PC11) == HIGH;
  packet["bumper_tap1_raw"] = digitalRead(PA4) == HIGH;
  packet["bumper_tap2_raw"] = digitalRead(PA7) == HIGH;
  packet["estop_active"] = digitalRead(PC10) == HIGH;
  packet["charger_present"] = digitalRead(PC9) == LOW;
  const bool dip8On = digitalRead(PA15) == LOW;
  const bool dip9On = digitalRead(PB4) == LOW;
  const uint32_t left = leftEdges, right = rightEdges;
  packet["dip8_on"] = dip8On;
  packet["diag_only"] = agv::kDiagnosticOnly;
  packet["enc_l_a_edges"] = left;
  packet["enc_r_a_edges"] = right;
  packet["motion_trial"] = agv::motionName(motion.state);
  packet["motion_reason"] = motion.reason;
  JsonObject diag = packet["i2c_diag"].to<JsonObject>();
  sampleTof(packet["tof_mm"].to<JsonArray>(), diag, now);
  sampleRfid(packet, now);
  sampleImu(packet, diag);
  sampleQmc(packet, diag);
  samplePack(packet, diag);
  JsonArray inaChannels = diag["ina_ch"].to<JsonArray>();
  diag["ina41"] = sampleRailMonitor(0x41, packet["ina3221_0x41_v"].to<JsonArray>(),
                                  packet["ina3221_0x41_ma"].to<JsonArray>(), inaChannels);
  diag["ina42"] = sampleRailMonitor(0x42, packet["ina3221_0x42_v"].to<JsonArray>(),
                                  packet["ina3221_0x42_ma"].to<JsonArray>(), inaChannels);
  sampleBoardAddresses(diag);
  if (agv::kDiagnosticOnly || agv::sensorDiagnosticsSelected(dip8On, dip9On)) {
    sensorDiagnostics.observe(irRaw, left, right);
    JsonObject sensors = packet["sensor_diag"].to<JsonObject>();
    sensors["ir_led_out"] = digitalRead(kIrLedEnable) == HIGH;
    const uint8_t valid = calibration.validMask();
    sensors["ir_cal_ready"] = valid == 0xFF;
    sensors["ir_cal_mask"] = valid;
    sensors["ir_cal_input"] = (calibration.haveWhite ? 1 : 0) | (calibration.haveBlack ? 2 : 0);
    sensors["rfid_version"] = rfidVersion;
    JsonArray minimum = sensors["ir_min"].to<JsonArray>();
    JsonArray maximum = sensors["ir_max"].to<JsonArray>();
    for (uint8_t i = 0; i < agv::kIrCount; ++i) {
      minimum.add(sensorDiagnostics.irMin[i]);
      maximum.add(sensorDiagnostics.irMax[i]);
    }
    JsonArray edges = sensors["enc_delta"].to<JsonArray>();
    edges.add(sensorDiagnostics.leftDelta);
    edges.add(sensorDiagnostics.rightDelta);

    JsonObject detail = sensors["detail"].to<JsonObject>();
    detail["t_ms"] = now;
    if (periodMs) detail["dt_ms"] = periodMs;
    else detail["dt_ms"] = nullptr;
    detail["ir_valid"] = valid;
    detail["ir_low"] = sensorDiagnostics.irLow;
    detail["ir_high"] = sensorDiagnostics.irHigh;
    JsonArray normalized = detail["ir_permille"].to<JsonArray>();
    for (uint8_t i = 0; i < agv::kIrCount; ++i) {
      if (valid & (1u << i)) normalized.add(int(calibration.darkness(i, irRaw[i]) * 1000 + 0.5f));
      else normalized.add(nullptr);
    }
    detail["enc_b"] = (digitalRead(PA1) == HIGH ? 1 : 0) | (digitalRead(PC7) == HIGH ? 2 : 0);
  }
  char line[1024];
  JsonObject sensors = packet["sensor_diag"].as<JsonObject>();
  if (measureJson(packet) >= sizeof(line) - 1 && !sensors.isNull()) {
    sensors.remove("ir_min");
    sensors.remove("ir_max");
    sensors["ir_extrema_omitted"] = true;
  }
  if (measureJson(packet) >= sizeof(line) - 1 && !sensors.isNull()) {
    sensors.remove("detail");
    sensors["detail_omitted"] = true;
  }
  // Pertahankan bit kalibrasi IR walaupun statistik opsional atau pemindaian I²C tidak muat.
  if (measureJson(packet) >= sizeof(line) - 1) {
    diag.remove("board_ack");
    diag.remove("board_scan_ok");
  }
  if (packet.overflowed() || measureJson(packet) >= sizeof(line) - 1) return;
  const size_t length = serializeJson(packet, line, sizeof(line));
  telemetryPort.write(reinterpret_cast<const uint8_t *>(line), length);
  telemetryPort.write('\n');
}
}  // namespace

void setup() {
  for (const auto pin : kWheelPins) {
    pinMode(pin, OUTPUT);
    digitalWrite(pin, LOW);
  }
  pinMode(PC10, INPUT_PULLUP);
  pinMode(PC11, INPUT);
  pinMode(PC9, INPUT);
  pinMode(PA15, INPUT_PULLUP);
  pinMode(PB4, INPUT_PULLUP);
  pinMode(PA4, INPUT);
  pinMode(PA7, INPUT);
  pinMode(kEncoderLeftA, INPUT);
  pinMode(kEncoderRightA, INPUT);
  pinMode(PA1, INPUT);  // Kanal B hanya diamati saat diagnostik.
  pinMode(PC7, INPUT);
  attachInterrupt(digitalPinToInterrupt(kEncoderLeftA), countLeft, CHANGE);
  attachInterrupt(digitalPinToInterrupt(kEncoderRightA), countRight, CHANGE);
  pinMode(kIrLedEnable, OUTPUT);
  digitalWrite(kIrLedEnable, HIGH);
  analogReadResolution(12);
  analogWriteResolution(8);
  analogWriteFrequency(1000);
  telemetryPort.begin(115200);
  pinMode(kTcaReset, OUTPUT_OPEN_DRAIN);
  resetTofMux();
  boardI2c.begin();
  boardI2c.setClock(100000);
  tofI2c.begin();
  tofI2c.setClock(100000);
  SPI.setMISO(PB14);
  SPI.setMOSI(PB15);
  SPI.setSCLK(PB13);
  SPI.begin();
  probeRfid();
  lastProbe = millis();
}

void loop() {
  if (agv::kDiagnosticOnly) {
    holdWheelOutputsLow();
  } else if (!agv::sensorDiagnosticsSelected(digitalRead(PA15) == LOW, digitalRead(PB4) == LOW)) {
    sensorDiagnostics.reset();
  }
  serviceManualDrive(millis());
  serviceMotionConsole();
  const uint32_t now = millis();
  serviceManualDrive(now);
  if (manualDrive.direction()) return;
  if (motion.active()) {
    serviceLineMotion(now);
    return;
  }
  if (now - lastProbe >= kProbeMs) {
    lastProbe = now;
    probeRfid();
  }
  if (now - lastSample >= kSampleMs) {
    const uint32_t periodMs = sampled ? now - lastSample : 0;
    lastSample = now;
    sampled = true;
    sendSample(now, periodMs);
  }
}
