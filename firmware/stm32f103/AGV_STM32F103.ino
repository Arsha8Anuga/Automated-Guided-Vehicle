#include <Arduino.h>
#include "HousekeepingDiagnostics.h"

#if !defined(ARDUINO_ARCH_STM32)
#error "Pilih Generic STM32F103 sesuai varian Blue Pill yang terpasang."
#endif

namespace {
HardwareSerial telemetryPort(PA10, PA9);  // RX, TX. Sketch hanya mengirim.

constexpr uint32_t kMuxSelect[] = {PA5, PA7, PB1, PB15};  // S0–S3
constexpr uint32_t kMuxAdc = PA4;
constexpr uint32_t kVbatSense = PA0;
constexpr uint32_t kVmotInputSense = PA1;
constexpr uint32_t kNtcDriver = PA2;
constexpr uint32_t kNtcBattery = PA3;
constexpr uint32_t kUsTrig = PB0;
constexpr uint32_t kUsEcho = PA8;
constexpr uint32_t kHxDout = PB13;
constexpr uint32_t kHxSck = PB12;
constexpr uint32_t kSampleMs = 500;
constexpr uint32_t kHxPollMs = 10;
uint32_t sequence = 0;
uint32_t lastHxPoll = 0;
agv::LoadHistory load;

void sendMux(agv::AdcLimits &limits) {
  for (uint8_t channel = 0; channel < 16; ++channel) {
    for (uint8_t bit = 0; bit < 4; ++bit) {
      digitalWrite(kMuxSelect[bit], channel & (1u << bit) ? HIGH : LOW);
    }
    delay(1);
    analogRead(kMuxAdc);
    if (channel) telemetryPort.write(',');
    const uint16_t raw = analogRead(kMuxAdc);
    telemetryPort.print(raw);
    limits.observe(channel, raw);
  }
}

unsigned long echoTimeUs() {
  digitalWrite(kUsTrig, LOW);
  delayMicroseconds(2);
  digitalWrite(kUsTrig, HIGH);
  delayMicroseconds(12);
  digitalWrite(kUsTrig, LOW);
  return pulseIn(kUsEcho, HIGH, agv::kEchoTimeoutUs);
}

void sendUltrasonic() {
  const bool echoHigh = digitalRead(kUsEcho) == HIGH;
  const unsigned long echo = echoHigh ? 0 : echoTimeUs();
  const auto reading = agv::evaluateEcho(echoHigh, echo);

  telemetryPort.print(",\"ultrasonic_mm\":");
  if (reading.mm) telemetryPort.print(reading.mm);
  else telemetryPort.print("null");
  telemetryPort.print(",\"ultrasonic_echo_us\":");
  if (echo) telemetryPort.print(echo);
  else telemetryPort.print("null");
  telemetryPort.print(",\"ultrasonic_status\":\"");
  telemetryPort.print(reading.status);
  telemetryPort.write('"');
}

void pollHx711(uint32_t now) {
  if (now - lastHxPoll < kHxPollMs) return;
  lastHxPoll = now;

  // Pulsa clock harus pendek agar HX711 tidak masuk power-down.
  noInterrupts();
  if (digitalRead(kHxDout) != LOW) {
    interrupts();
    return;
  }
  uint32_t bits = 0;
  for (uint8_t i = 0; i < 24; ++i) {
    digitalWrite(kHxSck, HIGH);
    delayMicroseconds(1);
    bits = (bits << 1) | (digitalRead(kHxDout) == HIGH ? 1u : 0u);
    digitalWrite(kHxSck, LOW);
    delayMicroseconds(1);
  }
  // Pulsa ke-25 memilih kanal A, gain 128, dan melepaskan DOUT ke HIGH.
  digitalWrite(kHxSck, HIGH);
  delayMicroseconds(1);
  digitalWrite(kHxSck, LOW);
  delayMicroseconds(1);
  const bool released = digitalRead(kHxDout) == HIGH;
  interrupts();

  load.record(now, agv::evaluateLoad(bits, released));
}

void sendLoadCell(uint32_t now) {
  telemetryPort.print(",\"load_raw\":");
  if (load.valid(now)) telemetryPort.print(load.last.raw);
  else telemetryPort.print("null");
  telemetryPort.print(",\"load_status\":\"");
  telemetryPort.print(load.age(now) >= agv::kHxStaleMs ? "no_ready" : load.last.status);
  telemetryPort.print("\",\"load_age_ms\":");
  if (load.sampled) telemetryPort.print(load.age(now));
  else telemetryPort.print("null");
}

void sendSample(uint32_t now, uint32_t periodMs) {
  agv::AdcLimits ntcLimits, muxLimits;
  const uint16_t ntcDriver = analogRead(kNtcDriver);
  const uint16_t ntcBattery = analogRead(kNtcBattery);
  ntcLimits.observe(0, ntcDriver);
  ntcLimits.observe(1, ntcBattery);
  telemetryPort.print("{\"board\":\"f103\",\"seq\":");
  telemetryPort.print(sequence++);
  telemetryPort.print(",\"ntc_raw\":[");
  telemetryPort.print(ntcDriver);
  telemetryPort.write(',');
  telemetryPort.print(ntcBattery);
  telemetryPort.print("],\"mux_raw\":[");
  sendMux(muxLimits);
  telemetryPort.write(']');
  sendUltrasonic();
  const uint32_t loadTime = millis();
  sendLoadCell(loadTime);
  telemetryPort.print(",\"sensor_diag\":{\"vbat_adc\":");
  telemetryPort.print(analogRead(kVbatSense));
  telemetryPort.print(",\"vmot_input_adc\":");
  telemetryPort.print(analogRead(kVmotInputSense));
  telemetryPort.print(",\"ntc_low\":");
  telemetryPort.print(ntcLimits.low);
  telemetryPort.print(",\"ntc_high\":");
  telemetryPort.print(ntcLimits.high);
  telemetryPort.print(",\"mux_low\":");
  telemetryPort.print(muxLimits.low);
  telemetryPort.print(",\"mux_high\":");
  telemetryPort.print(muxLimits.high);
  telemetryPort.print(",\"t_ms\":");
  telemetryPort.print(now);
  telemetryPort.print(",\"dt_ms\":");
  if (periodMs) telemetryPort.print(periodMs);
  else telemetryPort.print("null");
  telemetryPort.print(",\"hx_health\":\"");
  telemetryPort.print(load.health(loadTime));
  telemetryPort.print("\",\"hx_last_status\":");
  if (load.sampled) {
    telemetryPort.write('"');
    telemetryPort.print(load.last.status);
    telemetryPort.write('"');
  } else {
    telemetryPort.print("null");
  }
  telemetryPort.write('}');
  telemetryPort.print("}\n");
}
}  // namespace

void setup() {
  telemetryPort.begin(115200);
  analogReadResolution(12);
  for (const auto pin : kMuxSelect) {
    pinMode(pin, OUTPUT);
    digitalWrite(pin, LOW);
  }
  pinMode(kUsTrig, OUTPUT);
  digitalWrite(kUsTrig, LOW);
  pinMode(kUsEcho, INPUT_PULLDOWN);
  pinMode(kHxSck, OUTPUT);
  digitalWrite(kHxSck, LOW);
  pinMode(kHxDout, INPUT_PULLUP);
  load.sampledAt = millis();
}

void loop() {
  static uint32_t lastSample = 0;
  static bool sampled = false;
  const uint32_t now = millis();
  pollHx711(now);
  if (now - lastSample >= kSampleMs) {
    const uint32_t periodMs = sampled ? now - lastSample : 0;
    lastSample = now;
    sampled = true;
    sendSample(now, periodMs);
  }
}
