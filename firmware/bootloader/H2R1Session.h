#pragma once
#include "H2R1Hardware.h"

namespace h2r1 {
enum class Close { Complete, Incomplete, DmaError, FlashError, HealthError };
enum class Frame { Idle, Decode, Invalid, DmaError };

struct SessionHealth {
    uint32_t dmaErrors = 0, decodeErrors = 0, lastFlags = 0, lastCount = 0;
    bool lastOvercapture = false, dmaFault = false, healthFault = false;

    bool allowBegin() const { return !dmaFault && !healthFault; }
    void dmaFailure() {
        if (dmaErrors != UINT32_MAX) ++dmaErrors;
        dmaFault = true;
    }
    void decodeFailure() { if (decodeErrors != UINT32_MAX) ++decodeErrors; }

    Frame observe(Capture capture, uint32_t capacity) {
        const uint32_t count = capture.count(capacity);
        const bool fault = capture.fault(capacity);
        if (count || capture.flags || fault) {
            lastFlags = capture.flags;
            lastCount = count;
            lastOvercapture = capture.overcapture;
        }
        if (fault) {
            dmaFailure();
            return Frame::DmaError;
        }
        if (!count && capture.high) return Frame::Idle;
        if (capture.idle && count && count < capacity && capture.high) return Frame::Decode;
        decodeFailure();
        return Frame::Invalid;
    }

    template<class Arm, class Send> bool rearmAndAck(Arm arm, Send send) {
        if (dmaFault) return false;
        if (!arm()) {
            dmaFailure();
            return false;
        }
        send();
        return true;
    }

    template<class Clear> Close close(bool committed, bool locked, Clear clear) {
        if (dmaFault) return Close::DmaError;
        if (!locked) return Close::FlashError;
        if (!committed) return Close::Incomplete;
        if (healthFault || !clear()) {
            healthFault = true;
            return Close::HealthError;
        }
        return Close::Complete;
    }
};

inline const char *closeLine(Close close) {
    switch (close) {
        case Close::Complete: return "RAM2 S1 CLOSED";
        case Close::Incomplete: return "RAM2 S1 ERR INCOMPLETE";
        case Close::DmaError: return "RAM2 S1 ERR DMA";
        case Close::FlashError: return "RAM2 S1 ERR FLASH";
        case Close::HealthError: return "RAM2 S1 ERR HEALTH";
    }
    return "RAM2 S1 ERR CLOSE";
}
}
