#include <Arduino.h>
#include <ArduinoJson.h>
#include <HTTPClient.h>
#include <Preferences.h>
#include <WiFi.h>
#include <driver/uart.h>
#include <driver/gpio.h>
#include <esp_timer.h>
#include <esp_random.h>
#include <esp_wifi.h>
#include <freertos/FreeRTOS.h>
#include <freertos/task.h>
#include <atomic>
#include <stdio.h>
#include <string.h>
#include <utility>

#include "Config.h"
#include "DriveRelay.h"
#include "FlashBridge.h"
#include "Pa11Bridge.h"
#include "StatusRgb.h"

#if !defined(CONFIG_IDF_TARGET_ESP32S3)
#error "Pilih ESP32S3 Dev Module atau varian DevKitC-1 ESP32-S3."
#endif
#if ARDUINO_USB_CDC_ON_BOOT != 1 || ARDUINO_USB_MODE != 1
#error "Aktifkan USB CDC On Boot dan pilih USB Mode: Hardware CDC and JTAG."
#endif

namespace {
constexpr int kSafePulsePin = 8;
constexpr uint32_t kMotionLeaseMs = 160;
std::atomic<uint32_t> lastMotionPermit{0};
std::atomic<bool> motionCutout{false};
esp_timer_handle_t motionTimer = nullptr;
bool motionTimerReady = false;

uint32_t permitClockMs() { return static_cast<uint32_t>(esp_timer_get_time() / 1000) | 1u; }

void pulseMotionGate(void *) {
  static bool high = false;
  const uint32_t permittedAt = lastMotionPermit.load();
  const bool expired = permittedAt && permitClockMs() - permittedAt > kMotionLeaseMs;
  if (expired) motionCutout.store(true);
  const bool allow = permittedAt && !expired && !motionCutout.load();
  high = allow && !high;
  gpio_set_level(static_cast<gpio_num_t>(kSafePulsePin), high);
}
constexpr int kSetupButtonPin = 0;  // Tombol BOOT bawaan DevKitC-1.
constexpr int kF401Rx = 18;
constexpr int kF401Tx = 17;
constexpr int kF401Pa11Tx = 1;
constexpr int kF103Rx = 5;
constexpr int kF103Tx = 4;
constexpr uint32_t kPollMs = 1000;
constexpr uint32_t kWifiRetryMs = 8000;
constexpr uint32_t kSetupConnectTimeoutMs = 25000;
constexpr uint32_t kUartStaleMs = 3000;
constexpr uint32_t kF103GateStaleMs = 1300;
constexpr size_t kMaxFrame = 1024;
constexpr char kPhoneOnlineHeader[] = "X-AGV-Phone-Online";
#if defined(PIN_RGB_LED)
constexpr int kDefaultRgbPin = PIN_RGB_LED;
#elif defined(RGB_BUILTIN)
constexpr int kDefaultRgbPin = RGB_BUILTIN;
#else
constexpr int kDefaultRgbPin = 48;
#endif
constexpr uint8_t kRgbPin = kRgbPinOverride < 0 ? kDefaultRgbPin : kRgbPinOverride;
static_assert(kRgbPinOverride == -1 || kRgbPinOverride == 38 || kRgbPinOverride == 48,
              "Pin RGB DevKitC-1 adalah GPIO38 atau GPIO48.");
static_assert(kRgbLevel > 0, "Intensitas RGB harus lebih dari nol.");

constexpr bool flashControlPinAllowed(int pin) {
  return pin == -1 || (pin >= 0 && pin < GPIO_NUM_MAX && GPIO_IS_VALID_OUTPUT_GPIO(pin) && pin != kRgbPin &&
      pin != kSafePulsePin && pin != kSetupButtonPin && pin != kF401Rx &&
      pin != kF401Tx && pin != kF401Pa11Tx && pin != kF103Rx && pin != kF103Tx && pin != 19 && pin != 20);
}

constexpr bool differentOrUnset(int a, int b) { return a == -1 || b == -1 || a != b; }
static_assert(flashControlPinAllowed(kF103Boot0) && flashControlPinAllowed(kF103Reset) &&
              flashControlPinAllowed(kF401Boot0) && flashControlPinAllowed(kF401Reset),
              "GPIO BOOT0/NRST harus valid dan tidak dipakai oleh UART, USB, SAFE atau RGB.");
static_assert(differentOrUnset(kF103Boot0, kF103Reset) &&
              differentOrUnset(kF103Boot0, kF401Boot0) &&
              differentOrUnset(kF103Boot0, kF401Reset) &&
              differentOrUnset(kF103Reset, kF401Boot0) &&
              differentOrUnset(kF103Reset, kF401Reset) &&
              differentOrUnset(kF401Boot0, kF401Reset), "Gunakan GPIO kontrol yang berbeda.");

agv::DriveRelay driveRelay(UART_NUM_1, kF401Tx, kDriveKey, kF401DriveTxIsolated);

struct UartFeed {
  uart_port_t port;
  int rxPin;
  const char *board;
  bool started = false;
  bool discarding = false;
  uint32_t lastReceived = 0;
  uint32_t valid = 0;
  uint32_t invalid = 0;
  bool motionRequest = false;
  uint32_t motionReceived = 0;
  size_t used = 0;
  char text[kMaxFrame] = {};
  JsonDocument latest;

  UartFeed(uart_port_t number, int rx, const char *name)
      : port(number), rxPin(rx), board(name) {}

  void begin() {
    uart_config_t config{};
    config.baud_rate = 115200;
    config.data_bits = UART_DATA_8_BITS;
    config.parity = UART_PARITY_DISABLE;
    config.stop_bits = UART_STOP_BITS_1;
    config.flow_ctrl = UART_HW_FLOWCTRL_DISABLE;
    config.source_clk = UART_SCLK_DEFAULT;
    if (uart_param_config(port, &config) != ESP_OK) return;
    if (uart_set_pin(port, UART_PIN_NO_CHANGE, rxPin,
                     UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE) != ESP_OK) return;
    started = uart_driver_install(port, 8192, 0, 0, nullptr, 0) == ESP_OK;
  }

  void finishLine() {
    if (discarding) {
      ++invalid;
    } else if (used && text[0] == '#') {
      text[used] = '\0';
      if (strcmp(board, "f401") == 0) driveRelay.observe(text, millis());
    } else if (used) {
      text[used] = '\0';
      JsonDocument frame;
      const auto error = deserializeJson(frame, text, DeserializationOption::NestingLimit(5));
      const char *source = frame["board"] | "";
      if (error || strcmp(source, board) != 0 || !frame["seq"].is<uint32_t>()) {
        ++invalid;
      } else if (strcmp(board, "f401") == 0 &&
                 strcmp(frame["kind"] | "", "motion_trial") == 0 && frame["permit"].is<bool>()) {
        motionRequest = frame["permit"].as<bool>();
        motionReceived = millis();
        // Tangkap STOP walau di buffer yang sama sudah ada heartbeat berikutnya.
        if (!motionRequest) {
          lastMotionPermit.store(0);
          motionCutout.store(false);
        }
      } else {
        latest = std::move(frame);
        ++valid;
        lastReceived = millis();
      }
    }
    used = 0;
    discarding = false;
  }

  void read() {
    if (!started) return;
    uint8_t chunk[256];
    for (size_t batch = 0; batch < 32; ++batch) {
      const int length = uart_read_bytes(port, chunk, sizeof(chunk), 0);
      if (length <= 0) break;
      for (int i = 0; i < length; ++i) {
        const char character = static_cast<char>(chunk[i]);
        if (character == '\n') {
          finishLine();
        } else if (character != '\r' && !discarding) {
          if (character == '\0' || used >= sizeof(text) - 1) {
            discarding = true;
          } else {
            text[used++] = character;
          }
        }
      }
    }
  }

  bool fresh(uint32_t now) const {
    return valid && now - lastReceived < kUartStaleMs;
  }

  void report(JsonObject output, uint32_t now) const {
    output["uart_started"] = started;
    output["valid_frames"] = valid;
    output["bad_frames"] = invalid;
    output["age_ms"] = nullptr;
    output["data"] = nullptr;
    if (valid) output["age_ms"] = now - lastReceived;
    if (fresh(now)) output["data"].set(latest.as<JsonObjectConst>());
  }
};

UartFeed f401(UART_NUM_1, kF401Rx, "f401");
UartFeed f103(UART_NUM_2, kF103Rx, "f103");

bool motionRequestedNow(uint32_t now) {
  return f401.motionRequest && now - f401.motionReceived <= 120;
}

void updateMotionGate(uint32_t now, bool available) {
  if (motionTimerReady && available && motionRequestedNow(now) && f103.valid
      && now - f103.lastReceived <= kF103GateStaleMs) {
    if (!motionCutout.load()) lastMotionPermit.store(f401.motionReceived | 1u);
  } else {
    lastMotionPermit.store(0);
    if (f401.motionRequest) motionCutout.store(true);
  }
}
agv::FlashBridge flashBridge(
    {f103.port, kF103Tx, kF103Boot0, kF103Reset, true, &f103.started},
    {f401.port, kF401Tx, kF401Boot0, kF401Reset, kF401FlashTxIsolated, &f401.started});
agv::Pa11Bridge pa11Bridge(f401.port, kF401Pa11Tx, kF401Reset);
char boot[17];
String lastCommandId;
const char *lastStatus = "";
const char *lastDetail = "";
bool ackPending = false;
uint32_t lastPoll = 0;
uint32_t lastWifiRetry = 0;
agv::ServerLink serverLink = agv::ServerLink::Waiting;
bool hpOnline = false;
agv::WifiSetup wifiSetup = agv::WifiSetup::Off;
std::atomic<bool> wifiSetupRequested{false};
std::atomic<agv::LinkStatus> linkStatus{agv::LinkStatus::Wifi};
TaskHandle_t rgbTask = nullptr;

void animateRgb(void *) {
  agv::LinkStatus previousStatus = linkStatus.load();
  uint32_t statusStarted = millis();
  uint32_t testStarted = 0;
  bool testing = false;
  agv::SetupButton setupButton;
  agv::Rgb previousColor{255, 255, 255};
  while (true) {
    const bool testRequested = ulTaskNotifyTake(pdTRUE, pdMS_TO_TICKS(20)) > 0;
    const uint32_t now = millis();
    if (setupButton.sample(digitalRead(kSetupButtonPin) == LOW, now)) {
      wifiSetupRequested.store(true);
    }
    if (testRequested) {
      testStarted = now;
      testing = true;
    }
    if (testing && now - testStarted >= agv::kRgbTestMs) {
      testing = false;
      statusStarted = now;
    }
    const auto status = linkStatus.load();
    if (status != previousStatus) {
      previousStatus = status;
      statusStarted = now;
    }
    const agv::Rgb color = testing ? agv::testColor(now - testStarted, kRgbLevel)
                                   : agv::statusColor(status, now - statusStarted, kRgbLevel);
    if (color != previousColor) {
      rgbLedWrite(kRgbPin, color.red, color.green, color.blue);
      previousColor = color;
    }
  }
}

void updateLinkStatus(bool wifi) {
  const uint32_t now = millis();
  linkStatus.store(agv::getLinkStatus(wifiSetup, wifi, serverLink,
                                     f401.fresh(now), f103.fresh(now), hpOnline));
}

struct WifiProfile {
  char ssid[33];
  char password[64];
};

Preferences profiles;
bool profilesReady = false;
wifi_config_t lastGoodNetwork{};
WifiProfile pendingNetwork{};
std::atomic<uint32_t> ipEvents{0};
uint32_t ipEventsBeforeSetup = 0;
uint32_t setupStarted = 0;
char pendingId[17]{};
char usbLine[768]{};
size_t usbUsed = 0;
bool usbDiscarding = false;

wifi_config_t stationConfig(const WifiProfile &profile) {
  wifi_config_t config{};
  const size_t ssidLength = strnlen(profile.ssid, sizeof(config.sta.ssid));
  const size_t passwordLength = strnlen(profile.password, sizeof(config.sta.password) - 1);
  memcpy(config.sta.ssid, profile.ssid, ssidLength);
  memcpy(config.sta.password, profile.password, passwordLength);
  return config;
}

void onWifiEvent(arduino_event_id_t event) {
  if (event == ARDUINO_EVENT_WIFI_STA_GOT_IP) ++ipEvents;
}

void startNetwork() {
  WiFi.onEvent(onWifiEvent);
  WiFi.persistent(true);
  WiFi.mode(WIFI_STA);
  WiFi.setAutoReconnect(false);
  esp_wifi_get_config(WIFI_IF_STA, &lastGoodNetwork);  // Profil dari firmware lama.
  if (esp_wifi_set_storage(WIFI_STORAGE_RAM) != ESP_OK) {
    wifiSetup = agv::WifiSetup::Failed;
    return;
  }

  profilesReady = profiles.begin("agv-wifi");
  WifiProfile saved{};
  if (profilesReady && profiles.getBytesLength("profile") == sizeof(saved) &&
      profiles.getBytes("profile", &saved, sizeof(saved)) == sizeof(saved) && saved.ssid[0]) {
    lastGoodNetwork = stationConfig(saved);
  }
  if (!lastGoodNetwork.sta.ssid[0]) {
    wifiSetup = agv::WifiSetup::Waiting;
    return;
  }
  if (esp_wifi_set_config(WIFI_IF_STA, &lastGoodNetwork) != ESP_OK) {
    wifiSetup = agv::WifiSetup::Failed;
  } else {
    esp_wifi_connect();
  }
}

void usbReply(const char *id, const char *result) {
  Serial.printf("AGV_WIFI %s %s\n", id, result);
}

void finishWifiSetup(const char *result) {
  usbReply(pendingId, result);
  pendingNetwork = {};
  pendingId[0] = '\0';
}

void failWifiSetup(const char *result) {
  esp_wifi_disconnect();
  esp_wifi_set_config(WIFI_IF_STA, &lastGoodNetwork);
  wifiSetup = agv::WifiSetup::Failed;
  finishWifiSetup(result);
}

bool handlePa11Line(const char *line) {
  if (pa11Bridge.probe(line)) return true;
  if (!agv::Pa11Bridge::serviceCommand(line)) return false;
  const bool busy = flashBridge.active() || wifiSetup == agv::WifiSetup::Connecting
      || motionRequestedNow(millis()) || driveRelay.moving();
  if (busy || !f401.started || pa11Bridge.uartUnavailable()) {
    Serial.println("RAM2 FILE ERR BRIDGE_BUSY_OR_UNAVAILABLE");
    return true;
  }
  if (!pa11Bridge.active()) {
    lastMotionPermit.store(0);
    motionCutout.store(true);
    driveRelay.suspend();
    f401.lastReceived = millis() - kUartStaleMs;
    f401.motionRequest = false;
    f401.used = 0;
    f401.discarding = false;
  }
  if (!pa11Bridge.start(line)) Serial.println("RAM2 FILE ERR BRIDGE_UNAVAILABLE");
  return true;
}

void handleUsbLine() {
  JsonDocument request;
  if (deserializeJson(request, usbLine, usbUsed, DeserializationOption::NestingLimit(2))) return;
  const JsonString id = request["id"].as<JsonString>();
  if (id.size() != 16 || strspn(id.c_str(), "0123456789abcdef") != 16) return;
  const char *command = request["command"] | "";
  if (strcmp(command, "fw_runtime") == 0) {
    if (flashBridge.active() || pa11Bridge.active()) {
      Serial.printf("AGV_FLASH %s busy\n", id.c_str());
      return;
    }
    const char *target = request["target"] | "";
    const UartFeed *feed = strcmp(target, "stm32f103") == 0 ? &f103 :
                           strcmp(target, "stm32f401") == 0 ? &f401 : nullptr;
    if (feed) {
      Serial.printf("AGV_FLASH %s count:%lu\n", id.c_str(),
                    static_cast<unsigned long>(feed->valid));
    } else {
      Serial.printf("AGV_FLASH %s invalid_target\n", id.c_str());
    }
    return;
  }
  const bool flashBusy = pa11Bridge.active() || wifiSetup == agv::WifiSetup::Connecting
      || motionRequestedNow(millis()) || driveRelay.moving();
  if (strcmp(command, "fw_open") == 0 && !flashBusy) driveRelay.suspend();
  if (flashBridge.handle(command, id.c_str(), request, flashBusy)) return;
  if (flashBridge.active() || pa11Bridge.active()) {
    usbReply(id.c_str(), "busy");
    return;
  }
  if (wifiSetup == agv::WifiSetup::Connecting) {
    usbReply(id.c_str(), "busy");
    return;
  }
  if (wifiSetup == agv::WifiSetup::Off) {
    usbReply(id.c_str(), "locked");
    return;
  }
  if (strcmp(command, "status") == 0) {
    usbReply(id.c_str(), "ready");
    return;
  }
  if (strcmp(command, "wifi") != 0) {
    usbReply(id.c_str(), "invalid");
    return;
  }

  const JsonString ssid = request["ssid"].as<JsonString>();
  const JsonString password = request["password"].as<JsonString>();
  if (!ssid.c_str() || !password.c_str() || ssid.size() == 0 || ssid.size() > 32 ||
      password.size() > 63 || (password.size() && password.size() < 8) ||
      strlen(ssid.c_str()) != ssid.size() || strlen(password.c_str()) != password.size()) {
    usbReply(id.c_str(), "invalid");
    return;
  }
  if (!profilesReady || esp_wifi_set_storage(WIFI_STORAGE_RAM) != ESP_OK) {
    wifiSetup = agv::WifiSetup::Failed;
    usbReply(id.c_str(), "storage_error");
    return;
  }

  memcpy(pendingId, id.c_str(), id.size());
  memcpy(pendingNetwork.ssid, ssid.c_str(), ssid.size());
  memcpy(pendingNetwork.password, password.c_str(), password.size());
  wifi_config_t candidate = stationConfig(pendingNetwork);
  esp_wifi_disconnect();
  ipEventsBeforeSetup = ipEvents.load();
  if (esp_wifi_set_config(WIFI_IF_STA, &candidate) != ESP_OK || esp_wifi_connect() != ESP_OK) {
    failWifiSetup("connect_error");
    return;
  }
  setupStarted = millis();
  wifiSetup = agv::WifiSetup::Connecting;
}

void serviceWifiSetup() {
  if (wifiSetupRequested.exchange(false) && wifiSetup != agv::WifiSetup::Connecting) {
    wifiSetup = agv::WifiSetup::Waiting;
  }
  for (size_t count = 0; count < sizeof(usbLine) && !pa11Bridge.processing() && Serial.available(); ++count) {
    const int character = Serial.read();
    if (character < 0) break;
    if (character == '\n') {
      bool handledPa11 = false;
      if (!usbDiscarding && usbUsed) {
        usbLine[usbUsed] = '\0';
        handledPa11 = handlePa11Line(usbLine);
        if (!handledPa11) handleUsbLine();
      }
      memset(usbLine, 0, usbUsed);
      usbUsed = 0;
      usbDiscarding = false;
      if (handledPa11) break;
    } else if (character != '\r' && !usbDiscarding) {
      if (character == 0 || usbUsed == sizeof(usbLine) - 1) {
        usbDiscarding = true;
      } else {
        usbLine[usbUsed++] = static_cast<char>(character);
      }
    }
  }
  if (wifiSetup != agv::WifiSetup::Connecting) return;
  if (ipEvents.load() != ipEventsBeforeSetup && WiFi.status() == WL_CONNECTED &&
      WiFi.SSID() == pendingNetwork.ssid) {
    if (profiles.putBytes("profile", &pendingNetwork, sizeof(pendingNetwork)) != sizeof(pendingNetwork)) {
      failWifiSetup("storage_error");
      return;
    }
    lastGoodNetwork = stationConfig(pendingNetwork);
    wifiSetup = agv::WifiSetup::Off;
    finishWifiSetup("connected");
  } else if (millis() - setupStarted >= kSetupConnectTimeoutMs) {
    failWifiSetup("wifi_timeout");
  }
}

void acceptCommand(const String &line) {
  if (line.length() > 42 || line.indexOf(' ') != 16) return;
  const String commandId = line.substring(0, 16);
  for (int i = 0; i < 16; ++i) {
    if (strchr("0123456789abcdef", commandId[i]) == nullptr) return;
  }
  if (commandId != lastCommandId) {
    const String action = line.substring(17);
    lastCommandId = commandId;
    lastStatus = "ok";
    if (action == "PING") {
      lastDetail = "PONG";
    } else if (action == "SNAPSHOT") {
      lastDetail = "Telemetri saat ACK tersimpan di log.";
    } else if (action == "RGB_TEST" && rgbTask) {
      xTaskNotifyGive(rgbTask);
      lastDetail = "Urutan merah–hijau–biru dimulai. Amati LED pada ESP32.";
    } else if (action == "RGB_TEST") {
      lastStatus = "error";
      lastDetail = "Tugas indikator RGB gagal dimulai.";
    } else {
      lastStatus = "error";
      lastDetail = "Perintah tidak didukung ESP32.";
    }
  }
  ackPending = true;
}

void syncWithServer() {
  JsonDocument request;
  request["boot"] = boot;
  JsonObject telemetry = request["telemetry"].to<JsonObject>();
  const uint32_t now = millis();
  telemetry["uptime_s"] = now / 1000;
  telemetry["rssi_dbm"] = WiFi.RSSI();
  telemetry["ssid"] = WiFi.SSID();
  telemetry["rgb_status"] = agv::statusCode(linkStatus.load());
  telemetry["rgb_task_ok"] = rgbTask != nullptr;
  f401.report(telemetry["f401"].to<JsonObject>(), now);
  f103.report(telemetry["f103"].to<JsonObject>(), now);
  if (ackPending) {
    JsonObject ack = request["ack"].to<JsonObject>();
    ack["id"] = lastCommandId;
    ack["status"] = lastStatus;
    ack["detail"] = lastDetail;
  }

  String payload;
  serializeJson(request, payload);
  WiFiClient client;
  HTTPClient http;
  const String endpoint = String(kServerUrl) + "/api/device/esp32/sync";
  serverLink = agv::ServerLink::Waiting;
  hpOnline = false;
  if (!http.begin(client, endpoint)) return;
  http.setConnectTimeout(800);
  http.setTimeout(1100);
  http.addHeader("Content-Type", "application/json");
  http.addHeader("Authorization", String("Bearer ") + kDeviceToken);
  const char *headers[] = {kPhoneOnlineHeader};
  http.collectHeaders(headers, 1);
  const int status = http.POST(payload);
  if (status == HTTP_CODE_UNAUTHORIZED) {
    serverLink = agv::ServerLink::Unauthorized;
  } else if (status == HTTP_CODE_OK) {
    const int size = http.getSize();
    if (size > 0 && size <= 64) {
      String line = http.getString();
      if (line.length() == static_cast<size_t>(size)) {
        serverLink = agv::ServerLink::Online;
        hpOnline = http.header(kPhoneOnlineHeader) == "1";
        ackPending = false;
        line.trim();
        if (!line.isEmpty()) acceptCommand(line);
      }
    }
  }
  http.end();
}
}  // namespace

void setup() {
  pinMode(kSafePulsePin, OUTPUT);
  digitalWrite(kSafePulsePin, LOW);
  esp_timer_create_args_t timerArgs{};
  timerArgs.callback = pulseMotionGate;
  timerArgs.name = "safe_motion";
  timerArgs.skip_unhandled_events = true;
  motionTimerReady = esp_timer_create(&timerArgs, &motionTimer) == ESP_OK &&
                     esp_timer_start_periodic(motionTimer, 500) == ESP_OK;
  const size_t usbRxCapacity = Serial.setRxBufferSize(4096);
  Serial.begin(115200);
  pinMode(kSetupButtonPin, INPUT_PULLUP);
  xTaskCreate(animateRgb, "agv-rgb", 4096, nullptr, 1, &rgbTask);
  pinMode(kF401Tx, INPUT);  // F401 PA10 juga mendapat TXD CH340.
  pinMode(kF103Tx, INPUT);
  f401.begin();
  f103.begin();
  flashBridge.begin();
  pa11Bridge.begin(usbRxCapacity);
  snprintf(boot, sizeof(boot), "%08lx%08lx",
           static_cast<unsigned long>(esp_random()), static_cast<unsigned long>(esp_random()));
  startNetwork();
}

void loop() {
  flashBridge.expire();
  pa11Bridge.expire();
  serviceWifiSetup();
  for (UartFeed *feed : {&f401, &f103}) {
    if (flashBridge.owns(feed->port) ||
        (feed == &f401 && (pa11Bridge.active() || pa11Bridge.uartUnavailable()))) {
      feed->used = 0;
      feed->discarding = false;
    } else {
      feed->read();
    }
  }
  if (flashBridge.active()) {
    updateMotionGate(millis(), false);
    delay(2);
    return;
  }
  const uint32_t now = millis();
  const bool hasNetwork = wifiSetup == agv::WifiSetup::Off;
  const bool wifi = WiFi.status() == WL_CONNECTED;
  if (!pa11Bridge.blocksMotion()) {
    driveRelay.service(now, hasNetwork && wifi && f401.started && motionTimerReady,
                       f103.valid && now - f103.lastReceived <= kF103GateStaleMs);
  }
  updateMotionGate(now, hasNetwork && !pa11Bridge.blocksMotion());
  // Utamakan UART/gate dari HTTP yang bisa memblokir saat motor diizinkan.
  if (motionRequestedNow(now) || driveRelay.moving()) {
    delay(2);
    return;
  }
  if (!wifi) {
    serverLink = agv::ServerLink::Waiting;
    hpOnline = false;
  }
  updateLinkStatus(wifi);
  if (hasNetwork && wifi) {
    if (now - lastPoll >= kPollMs) {
      lastPoll = now;
      syncWithServer();
      updateLinkStatus(WiFi.status() == WL_CONNECTED);
    }
  } else if (hasNetwork && now - lastWifiRetry >= kWifiRetryMs) {
    lastWifiRetry = now;
    WiFi.reconnect();
  }
  delay(2);
}
