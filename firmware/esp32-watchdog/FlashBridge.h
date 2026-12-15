#pragma once

#include <Arduino.h>
#include <ArduinoJson.h>
#include <driver/gpio.h>
#include <driver/uart.h>
#include <esp_rom_gpio.h>
#include <soc/gpio_sig_map.h>
#include <string.h>

namespace agv {
struct FlashTarget {
  uart_port_t uart;
  int tx;
  int boot0;
  int reset;
  bool txAllowed;
  const bool *uartStarted;

  bool automatic() const { return boot0 >= 0 && reset >= 0 && boot0 != reset; }
};

// Commands arrive as USB CDC JSON lines. Only the selected USART switches to 8E1.
class FlashBridge {
 public:
  FlashBridge(FlashTarget f103, FlashTarget f401) : f103_(f103), f401_(f401) {}

  bool active() const { return target_ != nullptr; }

  bool owns(uart_port_t uart) const { return target_ && target_->uart == uart; }

  void begin() const {
    configureControls(f103_);
    configureControls(f401_);
  }

  void expire() {
    if (target_ && millis() - lastCommand_ >= 15000) close(false);
  }

  bool handle(const char *command, const char *id, const JsonDocument &request, bool wifiBusy) {
    if (strncmp(command, "fw_", 3) != 0) return false;
    if (strcmp(command, "fw_status") == 0) {
      reply(id, "agv-flash-1");
    } else if (strcmp(command, "fw_open") == 0) {
      open(id, request, wifiBusy);
    } else if (!target_ || strcmp(request["session"] | "", session_) != 0) {
      reply(id, "no_session");
    } else {
      lastCommand_ = millis();
      if (strcmp(command, "fw_io") == 0) {
        exchange(id, request);
      } else if (strcmp(command, "fw_close") == 0) {
        const bool run = request["run"] | false;
        const bool restored = close(run);
        reply(id, restored ? "ok" : "uart_error");
      } else {
        reply(id, "invalid");
      }
    }
    return true;
  }

 private:
  static constexpr size_t kMaxWrite = 258;
  static constexpr size_t kMaxRead = 256;
  FlashTarget f103_;
  FlashTarget f401_;
  const FlashTarget *target_ = nullptr;
  char session_[17]{};
  uint32_t lastCommand_ = 0;
  bool automatic_ = false;

  static void reply(const char *id, const char *result) {
    Serial.printf("AGV_FLASH %s %s\n", id, result);
  }

  static int hexDigit(char ch) {
    if (ch >= '0' && ch <= '9') return ch - '0';
    if (ch >= 'a' && ch <= 'f') return ch - 'a' + 10;
    return -1;
  }

  static void configureControls(const FlashTarget &target) {
    if (!target.txAllowed || !target.automatic()) return;
    gpio_config_t config{};
    config.pin_bit_mask = (1ULL << target.boot0) | (1ULL << target.reset);
    config.mode = GPIO_MODE_INPUT;
    gpio_config(&config);
  }

  static void detachTx(int tx) {
    const auto pin = static_cast<gpio_num_t>(tx);
    esp_rom_gpio_connect_out_signal(tx, SIG_GPIO_OUT_IDX, false, false);
    gpio_set_direction(pin, GPIO_MODE_INPUT);
  }

  static void resetTarget(const FlashTarget &target, bool enterRom) {
    const auto reset = static_cast<gpio_num_t>(target.reset);
    const auto boot0 = static_cast<gpio_num_t>(target.boot0);
    gpio_set_level(reset, 0);
    gpio_set_direction(reset, GPIO_MODE_OUTPUT_OD);
    if (enterRom) {
      gpio_set_level(boot0, 1);
      gpio_set_direction(boot0, GPIO_MODE_OUTPUT);
    } else {
      gpio_set_direction(boot0, GPIO_MODE_INPUT);
    }
    delay(20);
    gpio_set_direction(reset, GPIO_MODE_INPUT);
    delay(80);
    gpio_set_direction(boot0, GPIO_MODE_INPUT);
  }

  void open(const char *id, const JsonDocument &request, bool wifiBusy) {
    if (target_ || wifiBusy) {
      reply(id, "busy");
      return;
    }
    const char *name = request["target"] | "";
    const FlashTarget *selected = nullptr;
    if (strcmp(name, "stm32f103") == 0) selected = &f103_;
    if (strcmp(name, "stm32f401") == 0) selected = &f401_;
    if (!selected) {
      reply(id, "invalid_target");
      return;
    }
    if (!selected->txAllowed) {
      reply(id, "tx_not_isolated");
      return;
    }
    const bool manual = request["manual"] | false;
    if (!manual && !selected->automatic()) {
      reply(id, "boot_pins_unset");
      return;
    }
    const auto port = selected->uart;
    if (!*selected->uartStarted || uart_set_parity(port, UART_PARITY_EVEN) != ESP_OK) {
      reply(id, "uart_error");
      return;
    }
    if (uart_set_pin(port, selected->tx, UART_PIN_NO_CHANGE,
                     UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE) != ESP_OK) {
      detachTx(selected->tx);
      uart_set_parity(port, UART_PARITY_DISABLE);
      reply(id, "uart_error");
      return;
    }
    if (!manual) resetTarget(*selected, true);
    uart_flush_input(port);
    target_ = selected;
    automatic_ = !manual;
    memcpy(session_, id, sizeof(session_));
    lastCommand_ = millis();
    reply(id, session_);
  }

  void exchange(const char *id, const JsonDocument &request) const {
    const JsonString data = request["data"].as<JsonString>();
    const int length = request["length"] | -1;
    if (!data.c_str() || data.size() > 2 * kMaxWrite || data.size() % 2 ||
        length < 0 || length > static_cast<int>(kMaxRead)) {
      reply(id, "invalid");
      return;
    }
    uint8_t bytes[kMaxWrite];
    const size_t writeCount = data.size() / 2;
    for (size_t i = 0; i < writeCount; ++i) {
      const int hi = hexDigit(data.c_str()[i * 2]);
      const int lo = hexDigit(data.c_str()[i * 2 + 1]);
      if (hi < 0 || lo < 0) {
        reply(id, "invalid");
        return;
      }
      bytes[i] = static_cast<uint8_t>(hi * 16 + lo);
    }
    const auto port = target_->uart;
    if (writeCount && uart_write_bytes(port, bytes, writeCount) != static_cast<int>(writeCount)) {
      reply(id, "uart_error");
      return;
    }
    const int count = length ? uart_read_bytes(port, bytes, length, pdMS_TO_TICKS(100)) : 0;
    if (count < 0) {
      reply(id, "uart_error");
      return;
    }
    static constexpr char digits[] = "0123456789abcdef";
    char result[5 + 2 * kMaxRead] = "data";
    for (int i = 0; i < count; ++i) {
      result[4 + i * 2] = digits[bytes[i] >> 4];
      result[5 + i * 2] = digits[bytes[i] & 15];
    }
    reply(id, result);
  }

  bool close(bool run) {
    const auto &selected = *target_;
    uart_wait_tx_done(selected.uart, pdMS_TO_TICKS(100));
    detachTx(selected.tx);
    const bool restored = uart_set_parity(selected.uart, UART_PARITY_DISABLE) == ESP_OK;
    uart_flush_input(selected.uart);
    if (run && automatic_ && restored) resetTarget(selected, false);
    target_ = nullptr;
    return restored;
  }
};
}  // namespace agv
