#pragma once
#include "layout.h"
#define S1_BASE 0x08060000u
#define S1_END 0x08080000u
#define S1_DESC 0x0807FFE0u
#define S1_CAP (S1_DESC-S1_BASE)
#define S1_MAGIC 0x31475453u /* STG1 */
#define S1_FORMAT 1u
#define S1_VECTOR_BYTES 512u
typedef enum {BOOT_WAIT,BOOT_RAM1,BOOT_APP,BOOT_STAGE1} BootDecision;
typedef enum {REQUEST_AUTO,REQUEST_RAM1,REQUEST_STAGE1} BootRequest;
uint32_t s0_crc(const volatile uint8_t *data,uint32_t size);
bool s0_app_vectors(const volatile uint8_t *app,uint32_t size);
bool s0_app_valid(const volatile uint8_t *app,const volatile uint8_t *meta);
bool s0_stage1_valid(const volatile uint8_t *image,const volatile uint8_t *descriptor);
BootDecision s0_decide(bool supported,bool app,bool stage1,BootRequest request,bool expired);
