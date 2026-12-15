#pragma once

#include <Arduino.h>
#include <WiFiUdp.h>
#include <driver/gpio.h>
#include <driver/uart.h>
#include <esp_random.h>
#include <esp_rom_gpio.h>
#include <mbedtls/md.h>
#include <soc/gpio_sig_map.h>
#include <stdio.h>
#include <string.h>

namespace agv {

class DriveRelay {
 public:
  DriveRelay(uart_port_t port, int tx, const char *key, bool isolated)
      : port_(port), tx_(tx), key_(key), enabled_(isolated && validKey(key)) {}

  bool moving() const { return direction_ != '0'; }

  void observe(const char *line, uint32_t now) {
    if (!open_ || strncmp(line, "# JOG ", 6) != 0) return;
    unsigned long ticket;
    char status[12]{};
    if (sscanf(line + 6, "%lu %11[A-Z]", &ticket, status) != 2) return;
    if (strcmp(status, "READY") && strcmp(status, "MOVING") && strcmp(status, "RELEASE")
        && strcmp(status, "INTERLOCK") && strcmp(status, "LINE")) return;
    boardTicket_ = ticket;
    boardAt_ = now;
    haveBoard_ = true;
    memcpy(boardStatus_, status, sizeof(status));
  }

  void suspend() {
    if (!open_) return;
    neutral();
    uart_wait_tx_done(port_, 2);
    esp_rom_gpio_connect_out_signal(tx_, SIG_GPIO_OUT_IDX, false, false);
    gpio_set_direction(static_cast<gpio_num_t>(tx_), GPIO_MODE_INPUT);
    udp_.stop();
    open_ = haveBoard_ = haveRadio_ = false;
  }

  void service(uint32_t now, bool available, bool f103Ready) {
    if (!enabled_ || !available) {
      suspend();
      return;
    }
    if (!open_) {
      if (openedBefore_ && now - openAttempt_ < 1000) return;
      openedBefore_ = true;
      openAttempt_ = now;
      if (!udp_.begin(4017)) return;
      if (uart_set_pin(port_, tx_, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE, UART_PIN_NO_CHANGE) != ESP_OK) {
        udp_.stop();
        return;
      }
      open_ = true;
      sendUart("JOG 0\n");
      lastProbe_ = now - 45;
    }
    if (moving() && (now - renewedAt_ >= 175 || !f103Ready || !freshBoard(now)
                     || (strcmp(boardStatus_, "MOVING") && strcmp(boardStatus_, "READY")))) {
      neutral();
      needsNeutral_ = true;
    }
    // Utamakan perintah yang memakai tiket terakhir sebelum mengirim probe baru.
    for (int i = 0; i < 4 && udp_.parsePacket() > 0; ++i) readPacket(millis(), f103Ready);
    if (now - lastProbe_ >= 45) {
      lastProbe_ = now;
      sendUart("JOG P\n");
    }
  }

 private:
  static bool validKey(const char *key) {
    return strlen(key) == 64 && strspn(key, "0123456789abcdef") == 64;
  }

  bool digest(const char *message, char (&hex)[65]) const {
    uint8_t hash[32];
    const auto *algorithm = mbedtls_md_info_from_type(MBEDTLS_MD_SHA256);
    if (!algorithm || mbedtls_md_hmac(algorithm, reinterpret_cast<const uint8_t *>(key_), 64,
        reinterpret_cast<const uint8_t *>(message), strlen(message), hash) != 0) return false;
    const char digits[] = "0123456789abcdef";
    for (unsigned i = 0; i < sizeof(hash); ++i) {
      hex[2 * i] = digits[hash[i] >> 4];
      hex[2 * i + 1] = digits[hash[i] & 15];
    }
    hex[64] = '\0';
    return true;
  }

  bool authentic(const char *payload, const char *signature) const {
    char expected[65];
    if (strlen(signature) != 64 || !digest(payload, expected)) return false;
    uint8_t difference = 0;
    for (unsigned i = 0; i < 64; ++i) difference |= expected[i] ^ signature[i];
    return difference == 0;
  }

  bool freshBoard(uint32_t now) const { return haveBoard_ && now - boardAt_ < 110; }

  const char *status(uint32_t now, bool f103Ready) const {
    if (!f103Ready) return "WAIT_F103";
    if (!haveBoard_ || now - boardAt_ >= 450) return "WAIT_UART";
    if (needsNeutral_) return "RELEASE";
    return boardStatus_;
  }

  bool sendUart(const char *line) const {
    const size_t size = strlen(line);
    return uart_write_bytes(port_, line, size) == static_cast<int>(size);
  }

  void neutral() {
    if (moving() || (haveBoard_ && strcmp(boardStatus_, "RELEASE") == 0)) sendUart("JOG 0\n");
    direction_ = '0';
    usedBoard_ = true;
  }

  void replyToProbe(const char *nonce, uint32_t now, bool f103Ready) {
    snprintf(radioTicket_, sizeof(radioTicket_), "%08lx%08lx",
             static_cast<unsigned long>(esp_random()), static_cast<unsigned long>(esp_random()));
    radioIp_ = udp_.remoteIP();
    radioPort_ = udp_.remotePort();
    radioAt_ = now;
    haveRadio_ = true;
    char payload[64], signature[65], reply[130];
    snprintf(payload, sizeof(payload), "R %s %s %s", nonce, radioTicket_, status(now, f103Ready));
    if (!digest(payload, signature)) return;
    snprintf(reply, sizeof(reply), "%s %s", payload, signature);
    if (udp_.beginPacket(radioIp_, radioPort_)) {
      udp_.write(reinterpret_cast<const uint8_t *>(reply), strlen(reply));
      udp_.endPacket();
    }
  }

  void readPacket(uint32_t now, bool f103Ready) {
    char payload[132];
    const int count = udp_.read(reinterpret_cast<uint8_t *>(payload), sizeof(payload) - 1);
    if (udp_.available()) {
      while (udp_.available() && udp_.read(reinterpret_cast<uint8_t *>(payload), sizeof(payload)) > 0) {}
      return;
    }
    if (count <= 0 || memchr(payload, '\0', count)) return;
    payload[count] = '\0';
    char *separator = strrchr(payload, ' ');
    if (!separator) return;
    *separator = '\0';
    if (!authentic(payload, separator + 1)) return;
    if (strncmp(payload, "Q ", 2) == 0 && strlen(payload) == 18
        && strspn(payload + 2, "0123456789abcdef") == 16) {
      replyToProbe(payload + 2, now, f103Ready);
      return;
    }
    if (strncmp(payload, "M ", 2) != 0 || strlen(payload) != 20 || payload[18] != ' '
        || !haveRadio_ || now - radioAt_ >= 150 || udp_.remoteIP() != radioIp_
        || udp_.remotePort() != radioPort_ || memcmp(payload + 2, radioTicket_, 16)) return;
    haveRadio_ = false;
    const char direction = payload[19];
    if (direction == '0' || direction == 'X') {
      neutral();
      needsNeutral_ = direction == 'X';
      return;
    }
    if (!strchr("WASD", direction) || !f103Ready || !freshBoard(now) || needsNeutral_
        || (strcmp(boardStatus_, "READY") && strcmp(boardStatus_, "MOVING"))
        || (usedBoard_ && boardTicket_ == lastBoardTicket_)) return;
    if (moving() && direction != direction_) {
      neutral();
      needsNeutral_ = true;
      return;
    }
    char line[24];
    snprintf(line, sizeof(line), "JOG %lu %c\n", static_cast<unsigned long>(boardTicket_), direction);
    if (sendUart(line)) {
      lastBoardTicket_ = boardTicket_;
      usedBoard_ = true;
      renewedAt_ = now;
      direction_ = direction;
    }
  }

  uart_port_t port_;
  int tx_;
  const char *key_;
  bool enabled_;
  WiFiUDP udp_;
  IPAddress radioIp_;
  uint16_t radioPort_ = 0;
  uint32_t radioAt_ = 0, boardAt_ = 0, boardTicket_ = 0, lastBoardTicket_ = 0;
  uint32_t openAttempt_ = 0, lastProbe_ = 0, renewedAt_ = 0;
  char boardStatus_[12]{}, radioTicket_[17]{}, direction_ = '0';
  bool openedBefore_ = false, open_ = false, haveBoard_ = false, haveRadio_ = false;
  bool needsNeutral_ = false, usedBoard_ = false;
};

}  // namespace agv
