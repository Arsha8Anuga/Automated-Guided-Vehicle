#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define BOOT_BASE 0x08000000u
#define META_BASE 0x08004000u
#define APP_BASE  0x08008000u
#define APP_END   0x08060000u
#define RAM_BASE  0x20000000u
#define RAM_END   0x20018000u
#define IMAGE_MAGIC 0x31475641u

typedef struct {
    uint32_t magic;
    uint32_t bytes;
    uint32_t crc;
} ImageInfo;

static inline bool image_size_valid(uint32_t size) {
    return size >= 8u && size <= APP_END - APP_BASE;
}
