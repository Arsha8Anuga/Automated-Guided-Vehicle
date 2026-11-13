*Kelompok 1 · Dokumentasi pembuatan · Repository v0.2*

# Struktur Repository AGV

> Revisi 13 November 2026, dari snapshot 7 Oktober. Perubahan: firmware F401 dan F103 (bukan Black Pill F411), simulator Unity di `unity-sim/`, dan `.gitignore` wajib.

Semua kode, kontrak, hardware, tes, dan dokumen disimpan di **satu repository (monorepo)**. Alasannya: kontrak protokol dan semua yang memakainya (firmware, HP agent, backend, frontend) ikut berubah dalam satu commit. Kalau dipisah ke banyak repository, cepat atau lambat ada bagian yang masih memakai kontrak versi lama tanpa ada yang sadar.

## Pohon folder

```
agv-kelompok1/
├── README.md
├── contracts/
│   ├── enums/
│   ├── mqtt/
│   ├── serial/
│   ├── api/
│   └── maps/
├── firmware/
│   ├── stm32/
│   │   ├── src/
│   │   ├── include/
│   │   ├── lib/
│   │   └── test/
│   ├── stm32-housekeeping/
│   ├── esp32/
│   │   ├── src/
│   │   ├── include/
│   │   ├── lib/
│   │   └── test/
│   └── shared/
├── hp-agent/
│   ├── src/
│   ├── config/
│   ├── service/
│   ├── scripts/
│   └── tests/
├── server/
│   ├── backend/
│   ├── frontend/
│   └── infra/
├── unity-sim/
├── tools/
│   ├── agv-sim/
│   ├── teleop/
│   ├── calibration/
│   └── codegen/
├── hardware/
│   ├── cad/
│   ├── pcb/
│   ├── arena/
│   └── bom/
├── tests/
│   ├── phase1/
│   ├── phase2/
│   ├── phase3/
│   └── traceability/
└── docs/
    ├── requirement/
    ├── behavior/
    ├── electronics/
    ├── procedures/
    ├── decisions/
    └── datasheets/
```

## Fungsi tiap folder

| Folder | Isinya untuk apa |
|---|---|
| `contracts/` | **Sumber kebenaran semua interface.** `enums/`: state, mode, kode alarm, jenis perintah. `mqtt/`: skema JSON dan contoh payload tiap topik. `serial/`: definisi frame HP ↔ ESP32 ↔ STM32. `api/`: snapshot OpenAPI dari FastAPI. `maps/`: file peta per versi. Hanya lead yang menyetujui perubahan di sini. |
| `firmware/stm32/` | Project PlatformIO untuk STM32F401RET6 (board generik `genericSTM32F401RE`, upload lewat ST-Link atau bootloader UART lewat ESP32). Motor, encoder, IR, ToF, RFID, IMU, INA, safety. |
| `firmware/stm32-housekeeping/` | Project PlatformIO untuk Blue Pill STM32F103C6T6 (board `bluepill_f103c6`). Sense tegangan, NTC, kipas, LED status, HX711, HC-SR04P, pemeriksa tegangan CD74HC4067. |
| `firmware/esp32/` | Project PlatformIO untuk ESP32-S3 (board `esp32-s3-devkitc-1`). Jembatan USB CDC ↔ UART, hub UART ke F401 dan F103, watchdog dan flash keduanya (NRST, BOOT0), heartbeat, SAFE_OK, MQTT alarm, tombol power dan volume-down HP. |
| `firmware/shared/` | Library yang dipakai ketiga firmware: parser frame, CRC16, konstanta protokol. Dihubungkan ke kedua project lewat `lib_extra_dirs` di `platformio.ini`, sehingga format frame tidak pernah ditulis dua kali. |
| `hp-agent/` | Program Python di HP. `src/`: state machine, routing, mission, klien MQTT, serial. `config/`: parameter dan alamat broker. `service/`: auto-start saat boot (Termux:Boot). `scripts/`: deploy ke HP lewat SSH. |
| `server/backend/` | FastAPI: modul MES, modul SCADA, bridge MQTT, WebSocket, perhitungan KPI. |
| `server/frontend/` | Vue + Tailwind + shadcn: halaman SCADA dan MES. |
| `server/infra/` | Docker Compose untuk Mosquitto, MongoDB, dan Redis (opsional), plus konfigurasi akun dan ACL broker. Satu perintah untuk menyalakan seluruh server, baik di laptop maupun server rumah. |
| `unity-sim/` | Simulator Unity: acuan teoretis tanpa noise dan pengganti AGV saat AGV fisik belum ada (kontrak bagian 7 dan 13). Hanya `Assets/`, `Packages/`, dan `ProjectSettings/` yang di-commit. |
| `tools/agv-sim/` | Simulator ringan (Python) yang mematuhi kontrak MQTT, untuk tes otomatis backend tanpa Unity. |
| `tools/teleop/` | Script laptop untuk fase 1: kendali keyboard dan logging telemetry ke CSV. |
| `tools/calibration/` | Script kalibrasi: array IR, scale factor gyro, load cell, diameter roda. |
| `tools/codegen/` | Menghasilkan header C (firmware) dan modul Python/TypeScript (HP, backend, frontend) dari `contracts/`, supaya enum dan frame tidak diketik ulang secara manual di empat bahasa. |
| `hardware/` | `cad/`: file 3D print dan gambar chassis. `pcb/`: layout dot matrix dan foto hasil rakit. `arena/`: file cetak spanduk dan posisi tag RFID. `bom/`: daftar komponen dan catatan pembelian. |
| `tests/` | Satu folder per fase, dan di dalamnya satu folder per tes (T1–T8, C1–C5, N1–N13, S1–S14): prosedur, log CSV, dan hasil. `traceability/`: matriks requirement ↔ tes (VER-05). |
| `docs/` | Ekspor dokumen ini (HTML dan MD: requirement, desain, komponen, elektronik, kontrak, perilaku, prosedur, timeline), prosedur operasional, datasheet, dan `decisions/`: catatan singkat setiap keputusan penting beserta alasannya, misalnya kenapa bumper di hardware, kenapa housekeeping dipisah ke F103, atau kenapa N20 butuh rail 6 V. |

## Aturan di README.md

- **`.gitignore` wajib** sebelum commit pertama: `unity-sim/Library/`, `unity-sim/Logs/`, `unity-sim/Temp/`, `unity-sim/UserSettings/`, `__pycache__/`, `.pytest_cache/`, `node_modules/`, `dist/`, `.venv/`, `.pio/`. Folder `Library/` Unity saja bisa puluhan MB dan dibuat ulang otomatis.
- **Video bukti tes jangan di-commit.** File video membuat repository membengkak dengan cepat. Simpan di Google Drive dan tulis link-nya di log tes.
- **Framework PlatformIO adalah keputusan lead.** Untuk STM32, pilihannya Arduino (STM32duino, lebih cepat dimulai, tapi encoder mode dan ADC DMA tetap butuh akses HAL langsung) atau STM32Cube (HAL penuh, lebih rapi untuk timer dan DMA). Untuk ESP32-S3, Arduino sudah cukup untuk USB CDC dan MQTT; ESP-IDF memberi kontrol lebih, tapi butuh waktu belajar lebih lama.
- **Perubahan di `contracts/` lewat pull request** yang disetujui lead dan menaikkan nomor versi. Pull request yang sama juga harus memperbarui kode yang memakai kontrak itu.
