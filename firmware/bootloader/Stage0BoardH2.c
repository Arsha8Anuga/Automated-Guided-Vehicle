#include "board.h"

#define REG(addr) (*(volatile uint32_t *)(uintptr_t)(addr))
#define RCC_AHB1ENR REG(0x40023830u)
#define RCC_APB2ENR REG(0x40023844u)
#define GPIOA 0x40020000u
#define GPIOB 0x40020400u
#define GPIO_MODE(port) REG((port) + 0x00u)
#define GPIO_TYPE(port) REG((port) + 0x04u)
#define GPIO_PULL(port) REG((port) + 0x0Cu)
#define GPIO_IN(port)   REG((port) + 0x10u)
#define GPIO_SET(port)  REG((port) + 0x18u)
#define GPIO_AFH(port)  REG((port) + 0x24u)
#define USART_SR  REG(0x40011000u)
#define USART_DR  REG(0x40011004u)
#define USART_BRR REG(0x40011008u)
#define USART_CR1 REG(0x4001100Cu)
#define USART_CR2 REG(0x40011010u)
#define USART_CR3 REG(0x40011014u)
#define VTOR REG(0xE000ED08u)
#define DWT_CTRL REG(0xE0001000u)
#define CYCLES   REG(0xE0001004u)
#define FLASH_KEY REG(0x40023C04u)
#define FLASH_SR  REG(0x40023C0Cu)
#define FLASH_CR  REG(0x40023C10u)
#define FLASH_ERR 0x1F2u
#define FLASH_BUSY (1u << 16)
#define FLASH_LOCK (1u << 31)
#define HSI_HZ 16000000u
#define BIT_CYCLES ((HSI_HZ + 1200u) / 2400u)

extern const uint32_t image_vectors[];
extern void jump_on_reset(uint32_t stack, uint32_t entry) __attribute__((noreturn));
static bool rx_idle;
static bool discard_line;
static unsigned line_used;
static uint32_t last_byte;
static char line[64];

static void pin_mode(uint32_t port, unsigned pin, unsigned mode) {
    const unsigned shift = 2u * pin;
    GPIO_MODE(port) = (GPIO_MODE(port) & ~(3u << shift)) | (mode << shift);
}

static void pin_low(uint32_t port, unsigned pin) {
    GPIO_SET(port) = 1u << (pin + 16u);
    GPIO_TYPE(port) &= ~(1u << pin);
    pin_mode(port, pin, 1);
}

void board_init(void) {
    VTOR = (uintptr_t)image_vectors;
    /* Keep flash caches disabled during fallback writes and readback. Reset starts with caches off. */
    REG(0x40023C00u) &= ~((1u<<8)|(1u<<9)|(1u<<10));
    REG(0x40023C00u) |= (1u<<11)|(1u<<12);
    REG(0x40023C00u) &= ~((1u<<11)|(1u<<12));
    RCC_AHB1ENR |= 3u;
    RCC_APB2ENR |= 1u << 4;
    (void)RCC_APB2ENR;

    // Tahan PWM dan EN_STM rendah selama firmware uji berjalan.
    pin_low(GPIOA, 2);
    pin_low(GPIOA, 3);
    pin_low(GPIOB, 5);
    pin_low(GPIOB, 8);
    pin_low(GPIOB, 9);

    pin_mode(GPIOA, 10, 0);  // CH340 tetap pada PA10.
    pin_mode(GPIOA, 11, 0);
    GPIO_PULL(GPIOA) = (GPIO_PULL(GPIOA) & ~(3u << 22)) | (1u << 22);
    GPIO_AFH(GPIOA) = (GPIO_AFH(GPIOA) & ~(15u << 4)) | (7u << 4);
    pin_mode(GPIOA, 9, 2);
    USART_CR1 = 0;
    USART_CR2 = 0;
    USART_CR3 = 0;
    USART_BRR = BIT_CYCLES;
    USART_CR1 = (1u << 13) | (1u << 3);
    REG(0xE000EDFCu) |= 1u << 24;
    rx_idle=false;discard_line=false;line_used=0;last_byte=0;
    CYCLES = 0;
    DWT_CTRL |= 1u;
}

uint32_t ticks(void) { return CYCLES; }

static bool rx_high(void) { return (GPIO_IN(GPIOA) & (1u << 11)) != 0; }

static void wait_cycles(uint32_t start, uint32_t cycles) {
    while (ticks() - start < cycles) {}
}

static int sample_byte(void) {
    if (rx_high()) {
        rx_idle = true;
        return -1;
    }
    if (!rx_idle) return -1;
    rx_idle = false;
    const uint32_t start = ticks();
    wait_cycles(start, BIT_CYCLES / 2u);
    if (rx_high()) {
        rx_idle = true;
        return -2;
    }
    unsigned data = 0;
    for (unsigned bit = 0; bit < 8; ++bit) {
        wait_cycles(start, BIT_CYCLES * (bit + 1u) + BIT_CYCLES / 2u);
        if (rx_high()) data |= 1u << bit;
    }
    wait_cycles(start, BIT_CYCLES * 9u + BIT_CYCLES / 2u);
    rx_idle = rx_high();
    return rx_idle ? (int)data : -2;
}

char *wire_poll(void) {
    const int byte = sample_byte();
    if (byte == -1) return NULL;
    const uint32_t now = ticks();
    if (now - last_byte > HSI_HZ / 8u) {
        line_used = 0;
        discard_line = false;
    }
    last_byte = now;
    if (byte == '\r') return NULL;
    if (byte == '\n') {
        line[line_used] = '\0';
        const bool complete = !discard_line && line_used != 0;
        line_used = 0;
        discard_line = false;
        return complete ? line : NULL;
    }
    if (byte < 32 || byte > 126 || line_used == sizeof(line) - 1) {
        discard_line = true;
    } else if (!discard_line) {
        line[line_used++] = (char)byte;
    }
    return NULL;
}

static void tx_char(char value) {
    while ((USART_SR & (1u << 7)) == 0) {}
    USART_DR = (uint8_t)value;
}

static void tx_text(const char *text) {
    while (*text) tx_char(*text++);
}

static void tx_end(void) {
    tx_char('\n');
    while ((USART_SR & (1u << 6)) == 0) {}
}

void wire_send(const char *text) {
    tx_text(text);
    tx_end();
}

void wire_ack(uint32_t offset) {
    char digits[10];
    unsigned used = 0;
    do {
        digits[used++] = '0' + offset % 10u;
        offset /= 10u;
    } while (offset != 0);
    tx_text("RAM1 ACK ");
    while (used != 0) tx_char(digits[--used]);
    tx_end();
}

bool target_supported(void) {
    return (REG(0xE0042000u) & 0xFFFu) == 0x433u &&
           *(const volatile uint16_t *)(uintptr_t)0x1FFF7A22u == 512u;
}

/* Copied by reset handler as part of .data; all code executed while BSY is in SRAM. */
#define RAMCODE __attribute__((section(".ramcode"),noinline))
static bool flash_fault;
static RAMCODE bool flash_wait(void) {
    const uint32_t start=CYCLES;
    while(FLASH_SR & FLASH_BUSY) {
        if(CYCLES-start>HSI_HZ*20u){flash_fault=true;return false;}
    }
    return !(FLASH_SR&FLASH_ERR);
}
static bool flash_begin(void){
    if(flash_fault||(FLASH_SR&FLASH_BUSY)||!(FLASH_CR&FLASH_LOCK)) {flash_fault=true;return false;}
    FLASH_SR=FLASH_ERR|1u;
    FLASH_KEY=0x45670123u;FLASH_KEY=0xCDEF89ABu;
    if(FLASH_CR&FLASH_LOCK){flash_fault=true;return false;}
    return true;
}
static RAMCODE bool flash_end(bool ok){
    if(FLASH_SR&FLASH_BUSY){
        flash_fault=true;
        /* No fetch from busy bank; await hardware idle before lock. External
           recovery/power intervention required if the controller never clears. */
        while(FLASH_SR&FLASH_BUSY){}
        ok=false;
    }
    FLASH_CR=FLASH_LOCK;
    if(!ok||!(FLASH_CR&FLASH_LOCK))flash_fault=true;
    return !flash_fault;
}
static RAMCODE bool erase_ram(unsigned sector){
    FLASH_CR=(sector<<3)|(1u<<1);
    FLASH_CR|=1u<<16;
    return flash_end(flash_wait());
}
static RAMCODE bool write_ram(uint32_t address,const uint8_t*from,size_t size){
    volatile uint8_t*to=(volatile uint8_t*)(uintptr_t)address;
    bool ok=true;
    for(size_t i=0;i<size;++i){
        uint8_t value=from[i];
        if(to[i]==value)continue;
        if(to[i]!=255u){ok=false;break;}
        FLASH_CR=1u;to[i]=value;
        if(!flash_wait()||to[i]!=value){ok=false;break;}
    }
    return flash_end(ok);
}
bool hard_flash_ok(void){return !flash_fault&&!(FLASH_SR&FLASH_BUSY)&&(FLASH_CR&FLASH_LOCK)!=0;}

bool flash_erase(unsigned sector){if(sector<1u||sector>6u||VTOR!=BOOT_BASE||!target_supported()||!flash_begin())return false;return erase_ram(sector);}
const volatile uint8_t*flash_read(uint32_t address){return (const volatile uint8_t*)(uintptr_t)address;}
bool flash_write(uint32_t address,const void*data,size_t size){
 if(!size||!(((address>=META_BASE&&address<META_BASE+sizeof(ImageInfo)&&size<=META_BASE+sizeof(ImageInfo)-address)||(address>=APP_BASE&&address<APP_END&&size<=APP_END-address)))||!target_supported())return false;
 if(VTOR!=BOOT_BASE)return false;
 // Source may live in flash (installer package); stage at most 256 bytes BEFORE unlock.
 const uint8_t*p=(const uint8_t*)data;
 while(size){uint8_t temp[256];size_t n=size<sizeof(temp)?size:sizeof(temp);for(size_t i=0;i<n;++i)temp[i]=p[i];
 if(!flash_begin()||!write_ram(address,temp,n))return false;
 address+=n;p+=n;size-=n;}
 return true;
}
void boot_application(uint32_t stack, uint32_t entry) {
    USART_CR1 = 0;
    REG(0xE000E010u) = 0;
    for (size_t index = 0; index < 3u; ++index) {
        REG(0xE000E180u + 4u * index) = 0xFFFFFFFFu;
        REG(0xE000E280u + 4u * index) = 0xFFFFFFFFu;
    }
    VTOR = APP_BASE;
    jump_on_reset(stack, entry);
}
extern void stage0_jump(uint32_t stack,uint32_t entry,uint32_t app) __attribute__((noreturn));
bool stage0_flash_locked(void){
    return hard_flash_ok();
}
void stage0_handoff(uint32_t base,uint32_t stack,uint32_t entry,bool app){
    __asm volatile("cpsid i":::"memory");
    USART_CR1=0;
    REG(0xE000E010u)=0;
    REG(0xE000E014u)=0;
    REG(0xE000E018u)=0;
    for(unsigned i=0;i<3u;++i){
        REG(0xE000E180u+4u*i)=0xffffffffu;
        REG(0xE000E280u+4u*i)=0xffffffffu;
    }
    REG(0xE000ED04u)=(1u<<25)|(1u<<27); // clear pending SysTick/PendSV
    VTOR=base;
    __asm volatile("dsb\nisb":::"memory");
    stage0_jump(stack,entry,app?1u:0u);
}
