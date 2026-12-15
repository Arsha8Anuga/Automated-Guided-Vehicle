# Stage0–Stage1 Integration V1 — OFFLINE ONLY

Status: BUILD_PASS_NOT_DEPLOYED. No serial port, hardware reset, flash erase/program or option-byte access was performed during this task. Existing F401 RAM2_R1_V1 and ESP32 R1_V1 remain installed. VMOT must be physically isolated before future hardware qualification.

## Components and memory map
- Stage0 V2 existing 5344-byte build, sector0, 0x08000000, CRC A096CE3D, not deployed.
- Stage1 V1 new 8900-byte image, sector7, 0x08060000, CRC 5C6A9984, SHA256 3e29e9e4a86c5725968a21b1edb7bb74f427b55e4fbcc2901653ecc9866749b4. Descriptor V1 32 bytes at 0x0807FFE0, CRC BE73B3E3; offline reference full sector CRC C910971A. Descriptor format compatible with Stage0 V2.
- Installer V1 67960 bytes, linked as temporary application at 0x08008000, CRC 5FE76CD2, SHA256 344329c89332ae449ddf083c484647cfeebb36578fc7a2539ec9fde774d2a59c. Carries exact approved Stage1 image/descriptor and original 54336-byte scratch production image for recognition. This installer replaces the active application slot IF installed in future; it is not itself a stage0/1 loader. Its flash driver allows sector7 only, no sector0–6 write or erase.
- ESP32 Application Update Bridge V1 324032 bytes, SHA256 5a9a2fc041a6e4daa004c6693cf69b0b6ad41356afb211179b6422307169ee02. Build used standard GetID target, restored original source and binary (verified).
- Stage1 uses 921600 bps RAM2 data, 2400 bps control; installer uses 2400 bps command channel and local flash programming. ESP32 USB2 chunk 512, application RAM2 block 1024. Bridge deliberately limited to 128 KiB image buffer (PSRAM disabled in current Arduino build) although application slot is 352 KiB.

## Stage1 installation
Stage1Installer.h/.c implements classification and commit-last using exact known payload bytes. Target commands: RAM1 I7 VERSION, RAM1 I7 STATUS, RAM1 I7 INSTALL <live-sector-CRC-decimal> <protected-sector0–6-CRC-decimal> <mode>. Mode1 recognizes only original known scratch; mode2 recognizes only blank or exact known prefix of programming order. Already COMPLETE returns success without erase, foreign/torn unrecognizable contents refused. Descriptor body bytes 4..31 are written after full image readback; four magic bytes at offset0 written last. Verify flash locked, protected CRC unchanged, exact reference image/descriptor, Stage0 validator. Bridge wraps I7 STATUS and I7 INSTALL. These commands are future deployment interfaces, NOT invoked. Before future use preserve full R1 sector snapshot and confirm live UID/prior CRC; explicit operator authorization required. Initial installer app installation itself needs RAM1 upload or separately qualified programming path; current production/scratch copies retained.

## Application slot update
Stage1LoaderV1.cpp uses shared Stage1Transaction.h for prior boot/loader/slot CRC, self-descriptor validation, metadata invalidation before any app erase, targeted sector erase (1–6 only), block readback, full application CRC, size/CRC metadata then magic last, independent Stage0 metadata validator. Bridge S1 ENTER performs explicit reset and RAM1 STAGE1 handoff, requires deployed Stage0 V2. S1 STATUS <size> queries UID, boot/loader/slot CRC, app valid, self-valid, magic, size, metadata CRC, actual image CRC, vectors and lock. S1 FILE <session> <size> <crc> <sp> <entry> <boot> <loader> <slot> receives/validates complete USB file BEFORE target erase. Same-session DATA retry maximum three attempts, final FINISH not blindly replayed. Host query after uncertain final commit decides complete or explicit restart. No automatic application jump or motor enable.
agv_application_update_v1.py requires explicit --hardware for serial and --confirm-update plus --authorize-slot-crc for writes. User-approved image SHA, target UID, protected CRCs required. Journal atomic replace+file/parent fsync, records PREPARED, ERASE_AUTHORIZED, ERASED, WRITING, VERIFYING, UNCERTAIN, VERIFIED; verifies session and sequence. Recovery reads actual status, never trusts last ACK alone, refuses foreign valid application, requires explicit live slot CRC authorization for incomplete restart. Verified image uses actual CRC and metadata/vectors, not full byte-export; CRC32 not cryptographic authenticity. No durable MCU resume or A/B rollback; incomplete app restart begins from erase. Journal is an audit aid, not independent cryptographic ownership proof.

## Actual offline tests (A33, Clang)
BRIDGE OFFLINE PASS usb_chunks=107 duplicate=1 corrupt=1 ram2_data=54 finish=1 bytes=54336 crc=05AEF19F frames_exported=55
I7 INTEGRATION PASS cases=14 controlled_cuts=11 restarts=9 quarantine=1 lost_commit_ack=1 stage1_crc=C910971A
APP INTEGRATION PASS bridge_frames=55 bytes=54336 crc=05AEF19F metadata_cuts=14 erase_faults=3 restart_after_block18=1 duplicate_data_finish=1 protected_unchanged=1
APP JOURNAL OFFLINE PASS cases=9 durable_reload=1 precommit_interruption=1 partial_restart=1 uncertain_commit_no_erase=1 authorization_refusals=1

Reproduce on A33 in ~/agv-inbox (no root/serial required):
clang++ -std=c++17 -O2 -Wall -Wextra -Werror AppUpdateBridgeTest.cpp -o app-bridge-test
./app-bridge-test F401-AGV-Produksi-PA11.bin app-integration.frames
clang -std=c11 -O2 -Wall -Wextra -Werror -c Stage0Policy.c -o stage0-integration-policy.o
clang -std=c11 -O2 -Wall -Wextra -Werror -c Stage1Installer.c -o stage1-integration-installer.o
clang++ -std=c++17 -O2 -Wall -Wextra -Werror Stage0Stage1IntegrationTest.cpp stage0-integration-policy.o stage1-integration-installer.o -o stage0-stage1-integration-test
./stage0-stage1-integration-test stage0-build/Stage0-Recovery-V2.bin stage1-v1-build/Stage1-RAM2-V1.bin stage1-v1-build/Stage1-Descriptor-V1.bin F401-AGV-Produksi-PA11.bin app-integration.frames
python test_application_journal_v1.py F401-AGV-Produksi-PA11.bin

## Deployment gates (NOT authorized here)
Physical hardware and power-loss behavior of Stage0/1, installer flash driver, clock/VTOR/handoff and ESP32 new bridge not tested. Offline flash simulator models interrupted erase and byte-prefix programming, not real analog brownout/torn cells. Independent SWD or ROM bootloader rescue MUST be verified before any sector0 migration; preserve current backup, sector7 snapshot and approved application BIN. Stage1 can be installed while legacy Stage0 is still present, but legacy Stage0 cannot hand off to Stage1. Installation test must precede Stage0 migration. No signatures/secure boot; application and installer are development protocols; no production release claim. Review real flash error/timeout and protection behavior, then conduct bench qualification only with VMOT disconnected and stable supply.
