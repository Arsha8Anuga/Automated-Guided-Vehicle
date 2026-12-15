#include <ArduinoJson.h>
#include <algorithm>
#include <atomic>
#include <cassert>
#include <cstring>
#include <iostream>
#include <iterator>
#include <string>

using uart_port_t = int;
struct uart_config_t {
  int baud_rate, data_bits, parity, stop_bits, flow_ctrl, source_clk;
};
constexpr int UART_DATA_8_BITS = 0, UART_PARITY_DISABLE = 0, UART_STOP_BITS_1 = 0;
constexpr int UART_HW_FLOWCTRL_DISABLE = 0, UART_SCLK_DEFAULT = 0;
constexpr int ESP_OK = 0, UART_PIN_NO_CHANGE = -1;
constexpr size_t kMaxFrame = 1024;
constexpr uint32_t kUartStaleMs = 3000;

int uart_param_config(int, const uart_config_t *) { return ESP_OK; }
int uart_set_pin(int, int, int, int, int) { return ESP_OK; }
int uart_driver_install(int, int, int, int, void *, int) { return ESP_OK; }
std::string uartBytes;
size_t uartOffset = 0;
int uart_read_bytes(int, uint8_t *out, size_t size, int) {
  const size_t amount = std::min(size, uartBytes.size() - uartOffset);
  std::memcpy(out, uartBytes.data() + uartOffset, amount);
  uartOffset += amount;
  return static_cast<int>(amount);
}
uint32_t millis() { return 120; }

struct RelayFixture { void observe(const char *, uint32_t) {} } driveRelay;
std::atomic<uint32_t> lastMotionPermit{0};
std::atomic<bool> motionCutout{false};

#include "ESP32_UartFeed.h"

int main() {
  uartBytes.assign(std::istreambuf_iterator<char>(std::cin), {});
  uartBytes += "{\"board\":\"f103\",\"seq\":1}\n";
  uartBytes += std::string(1200, 'x') + "\n";
  UartFeed feed(1, 18, "f401");
  feed.begin();
  feed.read();
  assert(feed.started && feed.valid == 2 && feed.invalid == 2);
  assert(!feed.motionRequest && lastMotionPermit == 0);

  JsonDocument report;
  feed.report(report.to<JsonObject>(), millis() + 200);
  serializeJson(report, std::cout);
  std::cout << '\n';
  feed.report(report.to<JsonObject>(), millis() + kUartStaleMs);
  serializeJson(report, std::cout);
  std::cout << '\n';
}
