*Kelompok 1 · Dokumentasi pembuatan · Repository v0.1*

# Struktur Repository AGV

> Snapshot 7 Oktober 2026.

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
| `firmware/stm32/` | Project PlatformIO untuk Black Pill (board `blackpill_f411ce`, upload lewat ST-Link). Motor, encoder, sensor, safety. |
| `firmware/esp32/` | Project PlatformIO untuk ESP32-S3 (board `esp32-s3-devkitc-1`). Jembatan USB CDC ↔ UART, heartbeat, SAFE_OK, MQTT alarm, LED, tombol HP. |
| `firmware/shared/` | Library yang dipakai kedua firmware: parser frame, CRC16, konstanta protokol. Dihubungkan ke kedua project lewat `lib_extra_dirs` di `platformio.ini`, sehingga format frame tidak pernah ditulis dua kali. |
| `hp-agent/` | Program Python di HP. `src/`: state machine, routing, mission, klien MQTT, serial. `config/`: parameter dan alamat broker. `service/`: auto-start saat boot (Termux:Boot). `scripts/`: deploy ke HP lewat SSH. |
| `server/backend/` | FastAPI: modul MES, modul SCADA, bridge MQTT, WebSocket, perhitungan KPI. |
| `server/frontend/` | Vue + Tailwind + shadcn: halaman SCADA dan MES. |
| `server/infra/` | Docker Compose untuk Mosquitto, MongoDB, dan Redis (opsional), plus konfigurasi akun dan ACL broker. Satu perintah untuk menyalakan seluruh server, baik di laptop maupun server rumah. |
| `tools/agv-sim/` | Simulator AGV yang mematuhi kontrak MQTT, supaya backend dan frontend bisa diuji tanpa AGV fisik. |
| `tools/teleop/` | Script laptop untuk fase 1: kendali keyboard dan logging telemetry ke CSV. |
| `tools/calibration/` | Script kalibrasi: array IR, scale factor gyro, load cell, diameter roda. |
| `tools/codegen/` | Menghasilkan header C (firmware) dan modul Python/TypeScript (HP, backend, frontend) dari `contracts/`, supaya enum dan frame tidak diketik ulang secara manual di empat bahasa. |
| `hardware/` | `cad/`: file 3D print dan gambar chassis. `pcb/`: layout dot matrix dan foto hasil rakit. `arena/`: file cetak spanduk dan posisi tag RFID. `bom/`: daftar komponen dan catatan pembelian. |
| `tests/` | Satu folder per fase, dan di dalamnya satu folder per tes (T1–T8, C1–C5, N1–N13, S1–S14): prosedur, log CSV, dan hasil. `traceability/`: matriks requirement ↔ tes (VER-05). |
| `docs/` | Ekspor dokumen ini (HTML dan MD: requirement, desain, komponen, elektronik, kontrak, perilaku, prosedur, timeline), prosedur operasional, datasheet, dan `decisions/`: catatan singkat setiap keputusan penting beserta alasannya, misalnya kenapa bumper di hardware atau kenapa Black Pill tanpa USB. |

## Aturan di README.md

- **Video bukti tes jangan di-commit.** File video membuat repository membengkak dengan cepat. Simpan di Google Drive dan tulis link-nya di log tes.
- **Framework PlatformIO adalah keputusan lead.** Untuk STM32, pilihannya Arduino (STM32duino, lebih cepat dimulai, tapi encoder mode dan ADC DMA tetap butuh akses HAL langsung) atau STM32Cube (HAL penuh, lebih rapi untuk timer dan DMA). Untuk ESP32-S3, Arduino sudah cukup untuk USB CDC dan MQTT; ESP-IDF memberi kontrol lebih, tapi butuh waktu belajar lebih lama.
- **Perubahan di `contracts/` lewat pull request** yang disetujui lead dan menaikkan nomor versi. Pull request yang sama juga harus memperbarui kode yang memakai kontrak itu.
