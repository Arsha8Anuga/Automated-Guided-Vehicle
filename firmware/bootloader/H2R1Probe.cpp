#include "H2R1Hardware.h"
#include "Stage1Protocol.h"
#include <stddef.h>

using namespace h2r1;
namespace {
constexpr uint32_t edgeCapacity = ram2::kMaxEdges + 1;
constexpr uint32_t readyMagic = 0x48325231u;
constexpr uint32_t rtcConsent = 0x52544331u;
enum Result : uint32_t { Ok = 1, Refused, ClockError, DmaError, NoFrame, DecodeError, RtcError, UartError };
}

// ABI word 32-bit untuk debugger. Publikasikan request setelah command/arg/key.
struct ProbeMailbox {
    uint32_t magic, abi, request, command, arg, key, done, result;
    uint32_t clockOk, rccCr, pllCfgr, cfgr, pwrCr, pwrCsr, flashAcr, rccBdcr;
    uint32_t cpuCycles, gpioaOdr, gpiobOdr, rx, armCr, armPar, armM0ar, armNdtr;
    uint32_t stopCr, remaining, flags, count, overcapture, frameIdle, decodeError, decodedCrc;
    uint32_t rtc18, rtc19, flashCr, flashSr, rtcReadOk, active, txBrr, decodedSession;
    uint32_t decodedSequence, decodedType, decodedBitQ16, decodedHeaderOk;
};
static_assert(sizeof(ProbeMailbox) == 44 * sizeof(uint32_t));
extern "C" {
extern const uint32_t image_vectors[];
volatile ProbeMailbox h2r1_mailbox;
void *memcpy(void *d, const void *s, size_t n) {
    auto *dst = static_cast<uint8_t *>(d);
    auto *src = static_cast<const uint8_t *>(s);
    while (n--) *dst++ = *src++;
    return d;
}
void *memset(void *d, int v, size_t n) {
    auto *p = static_cast<uint8_t *>(d);
    while (n--) *p++ = uint8_t(v);
    return d;
}
void __aeabi_memcpy(void *d, const void *s, size_t n) { memcpy(d, s, n); }
void __aeabi_memcpy4(void *d, const void *s, size_t n) { memcpy(d, s, n); }
void __aeabi_memclr(void *d, size_t n) { memset(d, 0, n); }
void __aeabi_memclr4(void *d, size_t n) { memset(d, 0, n); }
}

namespace {
Mmio hw;
alignas(4) volatile uint16_t edges[edgeCapacity];
uint8_t decoded[ram2::kFrame];
auto &out = h2r1_mailbox;
bool dmaLatched;

void pinsLow(uint32_t port, uint32_t pins) {
    hw.write(port + 0x18u, pins << 16);
    bits(hw, port + 0x04u, pins, 0);
    for (unsigned pin = 0; pin < 16; ++pin)
        if (pins & (1u << pin)) bits(hw, port, 3u << (2u * pin), 1u << (2u * pin));
}

void initPins() {
    bits(hw, rcc + 0x30u, 3u, 3u);
    (void)hw.read(rcc + 0x30u);
    pinsLow(gpioa, (1u << 2) | (1u << 3));
    pinsLow(gpiob, (1u << 5) | (1u << 8) | (1u << 9));
    rxInput(hw);
    bits(hw, gpioa + 0x0cu, 3u << 22, 1u << 22);
    bits(hw, rcc + 0x44u, 1u << 4, 1u << 4);
    (void)hw.read(rcc + 0x44u);
    bits(hw, gpioa + 0x24u, 15u << 4, 7u << 4);
    bits(hw, gpioa, 3u << 18, 2u << 18);
    hw.write(usart + 12, 0);
    hw.write(usart + 16, 0);
    hw.write(usart + 20, 0);
}

void sampleRegisters() {
    out.rccCr = hw.read(rcc);
    out.pllCfgr = hw.read(rcc + 4);
    out.cfgr = hw.read(rcc + 8);
    out.pwrCr = hw.read(pwr);
    out.pwrCsr = hw.read(pwr + 4);
    out.flashAcr = hw.read(flash);
    out.rccBdcr = hw.read(rcc + 0x70u);
    out.cpuCycles = hw.now();
    out.gpioaOdr = hw.read(gpioa + 0x14u);
    out.gpiobOdr = hw.read(gpiob + 0x14u);
    out.rx = rxHigh(hw);
    out.flashCr = hw.read(flash + 0x10u);
    out.flashSr = hw.read(flash + 0x0cu);
}

bool sampleRtc() {
    HealthWords words;
    const bool ok = healthRead(hw, words);
    out.rtcReadOk = ok;
    if (ok) { out.rtc18 = words.first; out.rtc19 = words.second; }
    return ok;
}

Result captureFrame(uint32_t rate) {
    if (!out.clockOk) return ClockError;
    if (rate != 2400u && rate != 921600u) return Refused;
    if (dmaLatched) return DmaError;
    out.decodedHeaderOk = 0;
    out.decodedCrc = 0;
    out.decodeError = UINT32_MAX;
    captureClocks(hw);
    const bool armed = armDMA(hw, uint32_t(reinterpret_cast<uintptr_t>(edges)), edgeCapacity);
    out.armCr = hw.read(stream);
    out.armPar = hw.read(stream + 8);
    out.armM0ar = hw.read(stream + 12);
    out.armNdtr = hw.read(stream + 4);
    out.active = armed;
    const uint32_t idleCycles = rate == 2400u ? cpu/200u : cpu/5000u;
    const Capture capture = armed ? receive(hw, edgeCapacity, cpu*2u, idleCycles) : finishCapture(hw, false);
    out.active = 0;
    out.stopCr = hw.read(stream);
    out.remaining = capture.remaining;
    out.flags = capture.flags;
    out.count = capture.count(edgeCapacity);
    out.overcapture = capture.overcapture;
    out.frameIdle = capture.idle;
    rxInput(hw);
    if (!armed || capture.fault(edgeCapacity)) { dmaLatched = true; return DmaError; }
    if (!out.count && capture.high) return NoFrame;
    if (!capture.idle || !capture.high || out.count >= edgeCapacity) return DecodeError;
    // 2400 bps dipakai untuk burst pendek guna mengukur tepi. Frame penuh di 921600 bps.
    if (rate == 2400u) return Ok;
    const auto frame = ram2::decode(edges, out.count, cpu, rate, decoded);
    out.decodeError = frame.error;
    if (frame.error != ram2::OK) return DecodeError;
    const uint8_t *header = decoded + ram2::kTraining;
    if (ram2::get32(header) != ram2::kMagic) return DecodeError;
    out.decodedCrc = ram2::crc32(decoded, sizeof(decoded));
    out.decodedSession = ram2::get32(header + 4);
    out.decodedSequence = ram2::get32(header + 8);
    out.decodedType = ram2::get32(header + 12);
    out.decodedBitQ16 = frame.bitQ16;
    out.decodedHeaderOk = 1;
    return Ok;
}

Result transmit(uint32_t rate) {
    if (!out.clockOk) return ClockError;
    if (rate != 2400u && rate != 921600u) return Refused;
    const uint32_t divisor = (cpu + rate/2u) / rate;
    hw.write(usart + 12, 0);
    hw.write(usart + 8, divisor);
    hw.write(usart + 12, (1u << 13) | (1u << 3));
    const bool ready = waitMask(hw, usart, 1u << 6, 1u << 6);
    out.txBrr = hw.read(usart + 8);
    if (!ready) return UartError;
    for (unsigned i = 0; i < 32; ++i) {
        if (!waitMask(hw, usart, 1u << 7, 1u << 7)) return UartError;
        hw.write(usart + 4, 0x55);
    }
    return waitMask(hw, usart, 1u << 6, 1u << 6) ? Ok : UartError;
}

Result dispatch(uint32_t command, uint32_t arg, uint32_t key) {
    switch (command) {
        case 1: return out.clockOk ? Ok : ClockError;
        case 2: return captureFrame(arg);
        case 3: return transmit(arg);
        case 4: return sampleRtc() ? Ok : RtcError;
        case 5:
            if (key != rtcConsent || !sampleRtc() || out.rtc18 || out.rtc19) return Refused;
            return healthWrite(hw, {pending, ~pending}) ? Ok : RtcError;
        case 6:
            if (key != rtcConsent) return Refused;
            return healthClear(hw) ? Ok : RtcError;
        default: return Refused;
    }
}
}

extern "C" void firmware_main() {
    if ((hw.read(0xe0042000u) & 0xfffu) != 0x433u ||
        (hw.read(0x1fff7a20u) >> 16) != 512u ||
        (hw.read(flash + 0x0cu) & (1u << 16)) ||
        !(hw.read(flash + 0x10u) & (1u << 31))) for (;;) {}
    hw.write(0xe000ed08u, uint32_t(reinterpret_cast<uintptr_t>(image_vectors)));
    initPins();
    bits(hw, 0xe000edfcu, 1u << 24, 1u << 24);
    hw.write(0xe0001004u, 0);
    bits(hw, 0xe0001000u, 1u, 1u);
    out.clockOk = clock84(hw);
    sampleRegisters();
    out.abi = 1;
    hw.barrier();
    out.magic = readyMagic;
    for (;;) {
        const uint32_t request = out.request;
        if (!request || request == out.done) continue;
        const uint32_t key = out.key;
        out.key = 0;
        const uint32_t command = out.command;
        out.result = dispatch(command, out.arg, key);
        if (command == 5 || command == 6) sampleRtc();
        sampleRegisters();
        hw.barrier();
        out.done = request;
    }
}
