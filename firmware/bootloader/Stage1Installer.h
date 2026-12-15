#pragma once
#include "Stage0Policy.h"
typedef enum {I7_FOREIGN=0,I7_SCRATCH=1,I7_BLANK=2,I7_PREFIX=3,I7_COMPLETE=4} I7State;
typedef struct {
 const uint8_t *image,*descriptor,*scratch;
 uint32_t image_size,scratch_size;
} I7Package;
typedef struct {
 void *context;
 const volatile uint8_t *(*read)(void*,uint32_t);
 bool (*locked)(void*);
 bool (*erase7)(void*);
 bool (*write7)(void*,uint32_t,const uint8_t*,uint32_t);
} I7IO;
bool i7_package_valid(const I7Package*);
I7State i7_classify(const volatile uint8_t*,const I7Package*);
bool i7_install(I7IO*,const I7Package*,uint32_t prior,uint32_t protected_crc,uint32_t mode);
