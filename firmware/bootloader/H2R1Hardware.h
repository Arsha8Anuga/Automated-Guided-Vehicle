#pragma once
#include <stdint.h>

namespace h2r1 {
constexpr uint32_t cpu = 84000000u;
constexpr uint32_t rcc = 0x40023800u, flash = 0x40023c00u, pwr = 0x40007000u;
constexpr uint32_t gpioa = 0x40020000u, gpiob = 0x40020400u, usart = 0x40011000u;
constexpr uint32_t tim = 0x40010000u, dma = 0x40026400u, stream = dma + 0x70u;
constexpr uint32_t bkp18 = 0x40002898u, bkp19 = 0x4000289cu;
constexpr uint32_t pending = 0x53314832u, dbp = 1u << 8;
constexpr uint32_t dmaFlags = 0x3du, dmaErrorFlags = 0x0du, overcaptureFlag = 1u << 12;

struct Mmio {
    static volatile uint32_t &word(uint32_t addr) {
        return *reinterpret_cast<volatile uint32_t *>(uintptr_t(addr));
    }
    uint32_t read(uint32_t addr) const { return word(addr); }
    void write(uint32_t addr, uint32_t value) const { word(addr) = value; }
    uint32_t now() const { return read(0xe0001004u); }
    void barrier() const { asm volatile("dsb" ::: "memory"); }
};

template<class IO> void bits(IO &io, uint32_t addr, uint32_t mask, uint32_t value) {
    io.write(addr, (io.read(addr) & ~mask) | value);
}

template<class IO> bool waitMask(IO &io, uint32_t addr, uint32_t mask, uint32_t wanted,
                                 uint32_t attempts = 2000000u) {
    while (attempts--) if ((io.read(addr) & mask) == wanted) return true;
    return false;
}

template<class IO> bool clock84(IO &io) {
    bits(io, rcc, 1u, 1u);
    if (!waitMask(io, rcc, 2u, 2u)) return false;
    bits(io, rcc + 8, 3u, 0);
    if (!waitMask(io, rcc + 8, 12u, 0)) return false;
    bits(io, rcc, 1u << 24, 0);
    if (!waitMask(io, rcc, 1u << 25, 0)) return false;
    bits(io, rcc + 0x40u, 1u << 28, 1u << 28);
    (void)io.read(rcc + 0x40u);
    bits(io, pwr, 3u << 14, 2u << 14);
    // Dua wait state memerlukan VDD 2,7–3,6 V pada 84 MHz.
    io.write(flash, 2u);
    if (!waitMask(io, flash, 7u, 2u)) return false;
    io.write(rcc + 4, 16u | (336u << 6) | (1u << 16) | (7u << 24));
    bits(io, rcc + 8, (15u << 4) | (7u << 10) | (7u << 13), 4u << 10);
    bits(io, rcc, 1u << 24, 1u << 24);
    if (!waitMask(io, rcc, 1u << 25, 1u << 25)) return false;
    if (!waitMask(io, pwr + 4, 1u << 14, 1u << 14)) return false;
    bits(io, rcc + 8, 3u, 2u);
    return waitMask(io, rcc + 8, 12u, 8u);
}

template<class IO> void captureClocks(IO &io) {
    bits(io, rcc + 0x44u, 1u, 1u);
    bits(io, rcc + 0x30u, 1u << 22, 1u << 22);
    (void)io.read(rcc + 0x30u);
    (void)io.read(rcc + 0x44u);
}

template<class IO> bool rxHigh(IO &io) { return (io.read(gpioa + 0x10u) & (1u << 11)) != 0; }
template<class IO> void rxInput(IO &io) { bits(io, gpioa, 3u << 22, 0); }

template<class IO> bool stopDMA(IO &io) {
    io.write(tim + 0x0cu, 0);
    io.write(tim + 0x20u, 0);
    io.write(tim, 0);
    bits(io, stream, 1u, 0);
    const bool stopped = waitMask(io, stream, 1u, 0);
    io.barrier();
    return stopped;
}

template<class IO> bool armDMA(IO &io, uint32_t edgeAddress, uint32_t capacity) {
    if (!rxHigh(io) || !stopDMA(io)) return false;
    io.write(dma + 0x0cu, dmaFlags);
    io.write(tim + 0x28u, 0);
    io.write(tim + 0x2cu, 0xffffu);
    io.write(tim + 0x24u, 0);
    io.write(tim + 0x1cu, 1u << 8);
    io.write(tim + 0x14u, 1u);
    io.write(tim + 0x10u, 0);
    bits(io, gpioa + 0x24u, 15u << 12, 1u << 12);
    bits(io, gpioa, 3u << 22, 2u << 22);
    io.write(stream + 8, tim + 0x40u);
    io.write(stream + 12, edgeAddress);
    io.write(stream + 4, capacity);
    io.write(stream + 20, 0);
    io.write(stream, (6u << 25) | (3u << 16) | (1u << 13) | (1u << 11) | (1u << 10));
    bits(io, stream, 1u, 1u);
    io.write(tim + 0x20u, (1u << 12) | (1u << 13) | (1u << 15));
    io.write(tim + 0x0cu, 1u << 12);
    io.write(tim, 1u);
    return (io.read(stream) & 1u) && io.read(stream + 4) == capacity;
}

struct Capture {
    uint32_t remaining, flags;
    bool stopped, overcapture, idle, high;
    bool fault(uint32_t capacity) const {
        return !stopped || remaining > capacity || overcapture || (flags & dmaErrorFlags);
    }
    uint32_t count(uint32_t capacity) const {
        return remaining <= capacity ? capacity - remaining : 0;
    }
};

template<class IO> Capture finishCapture(IO &io, bool idle) {
    const bool stopped = stopDMA(io);
    return {io.read(stream + 4), io.read(dma + 4) & dmaFlags, stopped,
            (io.read(tim + 0x10u) & overcaptureFlag) != 0, idle, rxHigh(io)};
}

template<class IO> Capture receive(IO &io, uint32_t capacity, uint32_t timeout,
                                   uint32_t idleCycles = cpu / 5000u) {
    const uint32_t start = io.now();
    uint32_t last = start, first = start, previous = capacity;
    bool active = false, idle = false;
    for (uint32_t now = start; now - start < timeout; now = io.now()) {
        const uint32_t remaining = io.read(stream + 4);
        if (remaining != previous) {
            if (!active) first = now;
            active = true;
            previous = remaining;
            last = now;
        }
        if (!remaining || remaining > capacity || (io.read(dma + 4) & dmaErrorFlags)) break;
        if (active && now - last > idleCycles) { idle = true; break; }
        if (active && now - first > cpu / 25u) break;
    }
    return finishCapture(io, idle);
}

struct HealthWords { uint32_t first, second; };
template<class IO> bool backupAccess(IO &io, bool &wasOpen) {
    bits(io, rcc + 0x40u, 1u << 28, 1u << 28);
    (void)io.read(rcc + 0x40u);
    wasOpen = (io.read(pwr) & dbp) != 0;
    bits(io, pwr, dbp, dbp);
    if (waitMask(io, pwr, dbp, dbp, 100000u)) return true;
    if (!wasOpen) bits(io, pwr, dbp, 0);
    return false;
}

template<class IO> bool healthRead(IO &io, HealthWords &words) {
    bool wasOpen;
    if (!backupAccess(io, wasOpen)) return false;
    words = {io.read(bkp18), io.read(bkp19)};
    if (!wasOpen) bits(io, pwr, dbp, 0);
    return wasOpen || waitMask(io, pwr, dbp, 0, 100000u);
}

template<class IO> bool healthWrite(IO &io, HealthWords words) {
    bool wasOpen;
    if (!backupAccess(io, wasOpen)) return false;
    io.write(bkp18, words.first);
    io.write(bkp19, words.second);
    const bool verified = io.read(bkp18) == words.first && io.read(bkp19) == words.second;
    if (!wasOpen) bits(io, pwr, dbp, 0);
    const bool restored = wasOpen || waitMask(io, pwr, dbp, 0, 100000u);
    return verified && restored;
}

template<class IO> bool healthClear(IO &io) {
    HealthWords words;
    if (!healthRead(io, words)) return false;
    if (!words.first && !words.second) return true;
    if (words.first != pending || words.second != ~pending) return false;
    return healthWrite(io, {0, 0});
}
}
