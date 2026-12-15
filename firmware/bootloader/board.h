#pragma once
#include "layout.h"

void board_init(void);
uint32_t ticks(void);
char *wire_poll(void);
void wire_send(const char *text);
void wire_ack(uint32_t offset);
bool target_supported(void);
bool flash_erase(unsigned sector);
bool flash_write(uint32_t address, const void *data, size_t size);
const volatile uint8_t *flash_read(uint32_t address);
void boot_application(uint32_t stack, uint32_t entry) __attribute__((noreturn));
