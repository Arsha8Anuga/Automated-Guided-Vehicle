# Stage 1 High-Speed Loader V0 — build-only qualification

## Memory contract
- STM32F401RET6, 512 KiB flash / 96 KiB SRAM.
- Sector 0: existing RAM1 loader, 0x08000000..0x08003FFF. No migration, no writes by Stage1.
- Sector 1: legacy 12-byte application metadata (magic 0x31475641, size, CRC32).
- Sectors 2–6: application, 0x08008000..0x0805FFFF (352 KiB).
- Sector 7: future Stage1 at 0x08060000. Reserve final 32 bytes, 0x0807FFE0..0x0807FFFF, for future Stage0-validated descriptor. Descriptor is NOT implemented or written yet.
- Stage1 cannot coexist with current scratch image. Current scratch image remains intact (CRC AB80CC82); no physical deployment.

## Runtime design
Stage0 future contract: reset-like privileged MSP context, interrupts disabled, no outstanding DMA, HSI available, validate Stage1 descriptor and vectors before jump. Stage1 startup initializes .data/.bss, board_init sets VTOR to linked image_vectors and drives motor enable/PWM outputs low. PA10 remains input; PA11 receives commands, PA9 transmits. HSI PLL 84 MHz, APB1 /2, APB2 /1; VDD 2.7–3.6 V required for configured flash latency, clock configuration is not yet hardware-qualified. Flash caches disabled. DMA TIM1_CH4 / DMA2 stream4 channel6, binary frames 921600 bps, ACK after readback, same-session duplicates compared before ACK. Stop DMA before writes.
Control command: RAM2 S1 VERSION; RAM2 S1 BEGIN <nonzero-session> <size-decimal> <crc32-decimal> <initial-SP-decimal> <reset-vector-decimal>. Host must verify full image/hash before issuing BEGIN; bridge support for this command is not yet implemented. This is a development transport, not an authenticated firmware update.
BEGIN validates manifest/vector ranges. Erase metadata sector1 and check entire sector blank before erasing affected application sectors 2–6. Never erase or program sector0 or sector7; stage1 board flash functions restrict ranges. CRC sector0 and sector7 before/after operations. FINISH checks vectors, full flash CRC, protected CRC and lock, writes size/CRC then magic last; rechecks metadata. No automatic jump; future Stage0 must independently validate application before executing. No full A/B rollback. Interrupted app update requires restart with Stage1 or RAM1 fallback. Torn metadata and actual reset/power interruption remain hardware tests, not proven.
Session state volatile; recovery R1 journal/readback semantics need host integration for the production application slot. 40s bounded data session, 2s idle receive timeout, same-bank flash stalls may prevent software timeout enforcement while BUSY. Production design needs watchdog/recovery validation, signed manifests, and independent SWD/ROM recovery before sector0 migration.

## Build and tests
Run on laptop with LLVM tools: python test/build_stage1.py (use --clang / --clangxx / --objcopy paths if needed). MCP laptop build function currently targets 0x08008000 only; this qualification cross-compiled offline on A33 using Clang 21.1.8 and LLD. Outputs ~/agv-inbox/stage1-build/Stage1-RAM2-V0.{elf,bin,map} and manifest.json. No flashing.
BIN 7040 bytes, CRC BBF740B7, SHA256 7c6346fd08ef4d166b086aa6ea13c863c2cb593889200f098b7fa6bb44ef7be0.
ELF SHA256 5d7158fa84af2eed9e70bedd8e3325f5799c7545b29caa1515f958a26df99d00.
Vector base 0x08060000, stack 0x20018000, Thumb reset 0x08060201, 128 vector entries, 23456 static RAM bytes; 74848 bytes stack/headroom. ELF load segments all within sector7 or SRAM; ELF/BIN load bytes checked.
Stage1UpdateTest.cpp: actual production file 54336 B / 54 blocks, CRC 05AEF19F, 54 writes, one simulated commit, bad size/vector/sequence/session/CRC/early finish rejected, duplicate no rewrite/commit.
Stage1DecoderTest.cpp: 600 decoded simulated frames at three bit-clock scales and jitter, 200 unique blocks, 21 duplicates, CRC 81B344CB.
No hardware claim for Stage1 clock, DMA, flash/metadata programming or handoff.

## Readback optimization (separate read-only action)
test/uji_pa11_ram2_recovery_r1_readback2.py filters wrong session and block within original deadline rather than immediately requesting again. Offline stale response test passed. Hardware --query: 131072 B, 128 requests, 87.998 s, 1489.49 B/s, zero stale/retry/timeout/CRC errors. Snapshot SHA256 a5ad929a348cfd1b538a2008208dd5014b68e596cb9812a3cc9041379a5129d9 identical to prior verified snapshot. Journal VERIFIED, 82 events, 2 erase authorizations unchanged. Protected CRC DB7A2A63. One clean run does not prove original transport root cause.
