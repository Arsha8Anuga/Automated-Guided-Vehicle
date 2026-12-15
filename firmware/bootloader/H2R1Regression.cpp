#include "H2R1Session.h"
#include <cassert>
#include <cstdio>
#include <cstring>
#include <map>

using namespace h2r1;

struct Registers {
    std::map<uint32_t, uint32_t> words;
    uint32_t cycles = 0, blockedAddress = 0;
    unsigned rtcWrites = 0;
    bool holdClock = false, holdDMA = false, holdDBP = false;
    uint32_t read(uint32_t address) { return words[address]; }
    void write(uint32_t address, uint32_t value) {
        if (address == bkp18 || address == bkp19) ++rtcWrites;
        if (address == blockedAddress) return;
        if (address == rcc && !holdClock) {
            value = (value & ~((1u << 25) | 2u)) | ((value & 1u) << 1) |
                ((value & (1u << 24)) << 1);
        }
        if (address == rcc + 8) value = (value & ~12u) | ((value & 3u) << 2);
        if (address == stream && holdDMA) value |= 1u;
        if (address == dma + 0x0c) words[dma + 4] &= ~value;
        if (address == pwr && holdDBP) value &= ~dbp;
        words[address] = value;
    }
    uint32_t now() { cycles += 100; return cycles; }
    void barrier() {}
};

void testRegisters() {
    Registers hw;
    hw.words[pwr + 4] = 1u << 14;
    assert(clock84(hw));
    assert((hw.read(rcc + 8) & 12u) == 8u);
    assert((hw.read(pwr) & (3u << 14)) == (2u << 14));
    assert(hw.read(flash) == 2u);
    Registers stuck;
    stuck.holdClock = true;
    assert(!clock84(stuck));

    captureClocks(hw);
    assert(!armDMA(hw, 0x20001000u, 50));
    hw.words[gpioa + 0x10] = 1u << 11;
    assert(armDMA(hw, 0x20001000u, 50));
    assert(hw.read(stream + 8) == tim + 0x40);
    assert(hw.read(stream + 12) == 0x20001000u);
    assert((hw.read(stream) >> 25) == 6u);
    hw.words[stream + 4] = 41;
    hw.words[dma + 4] = 0x08;
    const Capture failed = finishCapture(hw, false);
    assert(failed.count(50) == 9 && failed.flags == 8 && failed.fault(50));
    assert(!(hw.read(stream) & 1u));
    assert(armDMA(hw, 0x20001000u, 50));
    assert(hw.read(dma + 4) == 0);
    hw.holdDMA = true;
    assert(!finishCapture(hw, false).stopped);
}

void testCaptureAccounting() {
    SessionHealth health;
    constexpr uint32_t capacity = 50;
    assert(health.observe({35, 0x10, true, false, true, true}, capacity) == Frame::Decode);
    assert(health.dmaErrors == 0 && health.decodeErrors == 0);
    assert(health.lastCount == 15 && health.lastFlags == 0x10);
    health.decodeFailure(); // Decoder menolak CRC/framing setelah capture valid.
    assert(health.observe({4, 0, true, false, false, true}, capacity) == Frame::Invalid);
    assert(health.decodeErrors == 2 && health.allowBegin());
    assert(health.observe({50, 0, true, false, false, true}, capacity) == Frame::Idle);
    assert(health.lastCount == 46 && health.decodeErrors == 2);

    for (Capture bad : {Capture{39, 1, true, false, true, true},
                        Capture{39, 4, true, false, true, true},
                        Capture{39, 8, true, false, true, true},
                        Capture{40, 0, true, true, true, true},
                        Capture{51, 0, true, false, false, true},
                        Capture{50, 0, false, false, false, true}}) {
        SessionHealth fault;
        assert(fault.observe(bad, capacity) == Frame::DmaError);
        assert(fault.dmaErrors == 1 && fault.decodeErrors == 0 && !fault.allowBegin());
        assert(fault.lastCount == bad.count(capacity) && fault.lastFlags == bad.flags);
        assert(fault.lastOvercapture == bad.overcapture);
    }
}

void testSessionClose() {
    SessionHealth health;
    unsigned arms = 0, acks = 0, clears = 0;
    auto goodArm = [&] { ++arms; return true; };
    auto badArm = [&] { ++arms; return false; };
    auto ack = [&] { ++acks; };
    auto clear = [&] { ++clears; return true; };
    assert(health.rearmAndAck(goodArm, ack) && arms == 1 && acks == 1);
    assert(!health.rearmAndAck(badArm, ack) && arms == 2 && acks == 1);
    assert(health.dmaErrors == 1 && !health.allowBegin());
    assert(!health.rearmAndAck(goodArm, ack) && arms == 2);
    assert(health.close(true, true, clear) == Close::DmaError && clears == 0);

    health = {};
    assert(health.close(false, true, clear) == Close::Incomplete && clears == 0);
    assert(health.close(true, false, clear) == Close::FlashError && clears == 0);
    assert(health.close(true, true, clear) == Close::Complete && clears == 1);
    auto failedClear = [&] { ++clears; return false; };
    assert(health.close(true, true, failedClear) == Close::HealthError && clears == 2);
    assert(health.healthFault && !health.allowBegin());
    assert(health.close(true, true, clear) == Close::HealthError && clears == 2);
    assert(std::strcmp(closeLine(Close::HealthError), "RAM2 S1 ERR HEALTH") == 0);
    assert(std::strcmp(closeLine(Close::DmaError), "RAM2 S1 ERR DMA") == 0);
    assert(std::strcmp(closeLine(Close::Incomplete), "RAM2 S1 ERR INCOMPLETE") == 0);
    assert(std::strcmp(closeLine(Close::Complete), "RAM2 S1 CLOSED") == 0);
}

void testBackupWords() {
    Registers hw;
    assert(healthClear(hw) && hw.rtcWrites == 0);
    assert(healthWrite(hw, {pending, ~pending}));
    assert(!(hw.read(pwr) & dbp));
    assert(healthClear(hw));
    assert(hw.read(bkp18) == 0 && hw.read(bkp19) == 0);
    assert(healthWrite(hw, {42, 7}));
    const auto writes = hw.rtcWrites;
    assert(!healthClear(hw) && hw.rtcWrites == writes);
    hw.words[bkp18] = pending;
    hw.words[bkp19] = ~pending;
    hw.blockedAddress = bkp19;
    assert(!healthClear(hw));
    assert(hw.read(bkp18) == 0 && hw.read(bkp19) == ~pending);
    assert(!healthClear(hw)); // Marker parsial tidak dihapus diam-diam.
    hw.holdDBP = true;
    assert(!healthClear(hw));
    hw.holdDBP = false;
    hw.words[pwr] |= dbp;
    HealthWords words;
    assert(healthRead(hw, words) && (hw.read(pwr) & dbp));
    assert(hw.read(rcc + 0x70u) == 0); // BDCR tidak disentuh.
}

int main() {
    testRegisters();
    testCaptureAccounting();
    testSessionClose();
    testBackupWords();
    std::puts("H2-R1 PASS register clock/DMA; counters FE/DME/TE/CC4OF/NDTR; decoder; re-arm/ACK; close; RTC DBP/partial/foreign");
}
