#include "board.h"
#include "loader.h"
#include "Stage0Policy.h"
#include "BootHealthH2.h"
extern bool stage0_flash_locked(void);
extern void stage0_handoff(uint32_t base, uint32_t stack, uint32_t entry, bool app) __attribute__((noreturn));

#define BLOCK_MAX 16u
#define BOOT_WINDOW 80000000u  // Lima detik dengan HSI 16 MHz.

typedef enum { WAITING, RECEIVING, FAILED, COMPLETE } UpdateState;
static UpdateState state;
static uint32_t bytes_expected;
static uint32_t checksum_expected;
static uint32_t bytes_written;

static bool same(const char *a, const char *b) {
    while (*a && *a == *b) { ++a; ++b; }
    return *a == *b;
}

static char *field(char **rest) {
    char *start = *rest;
    while (**rest && **rest != ' ') ++*rest;
    if (**rest == ' ') *(*rest)++ = '\0';
    return start;
}

static int hex_digit(char value) {
    if (value >= '0' && value <= '9') return value - '0';
    if (value >= 'A' && value <= 'F') return value - 'A' + 10;
    if (value >= 'a' && value <= 'f') return value - 'a' + 10;
    return -1;
}

static bool number(const char *text, unsigned base, unsigned limit, uint32_t *out) {
    uint32_t result = 0;
    unsigned count = 0;
    while (*text) {
        const int digit = hex_digit(*text++);
        if (digit < 0 || (unsigned)digit >= base || ++count > limit) return false;
        result = result * base + (unsigned)digit;
    }
    if (count == 0 || (base == 16u && count != limit)) return false;
    *out = result;
    return true;
}

static bool app_vectors_valid(uint32_t size) {
    return s0_app_vectors(flash_read(APP_BASE),size);
}
bool app_valid(void) {
    return s0_app_valid(flash_read(APP_BASE),flash_read(META_BASE));
}
static bool stage1_valid(void) {
    return s0_stage1_valid(flash_read(S1_BASE),flash_read(S1_DESC));
}

static void begin_update(char *args) {
    static const uint32_t starts[] = {APP_BASE, 0x0800C000u, 0x08010000u, 0x08020000u, 0x08040000u};
    const char *length = field(&args);
    const char *crc = field(&args);
    uint32_t size, expected;
    if (*args || !number(length, 10, 6, &size) || !image_size_valid(size) ||
        !number(crc, 16, 8, &expected)) {
        wire_send("RAM1 ERR BEGIN");
        return;
    }

    state = FAILED;
    wire_send("RAM1 ACK BEGIN");
    // Hilangkan penanda valid sebelum menyentuh sektor aplikasi.
    if (!target_supported() || !flash_erase(1)) return;
    const volatile uint32_t *meta = (const volatile uint32_t *)flash_read(META_BASE);
    // Erase must invalidate the whole metadata sector before application writes.
    for (unsigned i=0;i<0x4000u/4u;++i) if(meta[i]!=UINT32_MAX)return;
    for (unsigned i = 0; i < sizeof(starts) / sizeof(starts[0]); ++i) {
        if (starts[i] >= APP_BASE + size) break;
        if (!flash_erase(i + 2u)) return;
    }
    bytes_expected = size;
    checksum_expected = expected;
    bytes_written = 0;
    state = RECEIVING;
}

static void write_block(char *args) {
    if (state != RECEIVING) {
        wire_send("RAM1 ERR STATE");
        return;
    }
    const char *offset_text = field(&args);
    const char *hex = field(&args);
    uint32_t offset;
    if (*args || !number(offset_text, 10, 6, &offset) || offset != bytes_written) {
        wire_send("RAM1 ERR OFFSET");
        return;
    }
    uint8_t block[BLOCK_MAX];
    size_t length = 0;
    while (*hex) {
        if (length == BLOCK_MAX || hex[1] == '\0') {
            wire_send("RAM1 ERR DATA");
            return;
        }
        const int high = hex_digit(*hex++);
        const int low = hex_digit(*hex++);
        if (high < 0 || low < 0) {
            wire_send("RAM1 ERR DATA");
            return;
        }
        block[length++] = (uint8_t)((high << 4) | low);
    }
    if (length == 0 || length > bytes_expected - bytes_written) {
        wire_send("RAM1 ERR DATA");
        return;
    }
    if (!flash_write(APP_BASE + offset, block, length)) {
        state = FAILED;
        wire_send("RAM1 ERR WRITE");
        return;
    }
    bytes_written += (uint32_t)length;
    wire_ack(bytes_written);
}

static void finalize(void) {
    if (state != RECEIVING || bytes_written != bytes_expected) {
        wire_send("RAM1 ERR INCOMPLETE");
        return;
    }
    state = FAILED;
    if (!app_vectors_valid(bytes_expected) ||
        s0_crc(flash_read(APP_BASE), bytes_expected) != checksum_expected) {
        wire_send("RAM1 ERR VERIFY");
        return;
    }
    const ImageInfo info = {IMAGE_MAGIC, bytes_expected, checksum_expected};
    if (!flash_write(META_BASE + sizeof(info.magic), &info.bytes, sizeof(info) - sizeof(info.magic)) ||
        !flash_write(META_BASE, &info.magic, sizeof(info.magic)) || !app_valid()) {
        wire_send("RAM1 ERR COMMIT");
        return;
    }
    state = COMPLETE;
    wire_send("RAM1 COMMITTED");
}

void loader_command(char *line) {
    if (!same(field(&line), "RAM1")) return;
    const char *verb = field(&line);
    if (same(verb, "HELLO") && !*line) {
        wire_send("RAM1 BOOT PA11");
    } else if (same(verb, "BEGIN")) {
        begin_update(line);
    } else if (same(verb, "STATUS") && !*line) {
        static const char *const status[] = {"RAM1 IDLE", "RAM1 READY", "RAM1 ERR FLASH", "RAM1 COMMITTED"};
        wire_send(status[state]);
    } else if (same(verb, "DATA")) {
        write_block(line);
    } else if (same(verb, "END") && !*line) {
        finalize();
    } else {
        wire_send("RAM1 ERR COMMAND");
    }
}

#ifndef BOOT_TEST
static void handoff(BootDecision d) {
    if (d != BOOT_APP && d != BOOT_STAGE1) return;
    if (!stage0_flash_locked()) return;
    const uint32_t base=d==BOOT_APP?APP_BASE:S1_BASE;
    const volatile uint32_t *v=(const volatile uint32_t *)flash_read(base);
    stage0_handoff(base,v[0],v[1],d==BOOT_APP);
}
void firmware_main(void) {
    board_init();
    if (!target_supported()) {
        for (;;) if(wire_poll())wire_send("RAM1 ERR TARGET");
    }
    // Reset-like context, HSI 16MHz. Preserve the legacy five-second HELLO window.
    const uint32_t boot_start=ticks();
    bool stay=false;
    for (;;) {
        char *line=wire_poll();
        if(line) {
            if(same(line,"RAM1 HELLO"))stay=true;
            if(stay){loader_command(line);continue;}
            if(same(line,"RAM1 STAGE1")){
                const bool valid=stage0_flash_locked()&&stage1_valid();
                BootDecision d=s0_decide(true,false,valid,REQUEST_STAGE1,false);
                if(d==BOOT_STAGE1&&health_mark()){wire_send("RAM1 STAGE1 READY");handoff(d);}
                stay=true;wire_send("RAM1 ERR STAGE1");continue;
            }
            if(same(line,"RAM1 S0 VERSION"))wire_send("RAM1 S0 H2");
        }
        if(!stay&&ticks()-boot_start>=BOOT_WINDOW){
            bool locked=stage0_flash_locked();
            bool app=locked&&app_valid();
            uint32_t a=1,b=1;
            bool stage1=locked&&!app&&health_read(&a,&b)&&health_auto_stage1(a,b)&&stage1_valid()&&health_mark();
            BootDecision d=s0_decide(true,app,stage1,REQUEST_AUTO,true);
            handoff(d);
            stay=true;
        }
    }
}
#endif
