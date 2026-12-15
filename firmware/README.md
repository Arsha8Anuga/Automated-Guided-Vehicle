# Firmware AGV Kelompok 1

Folder ini berisi source code firmware untuk tiga mikrokontroler pada AGV fisik serta bootloader pemulihan/pembaruan Stage 0 & Stage 1 untuk STM32F401.

## Target & Struktur

| Folder | Target MCU | Peran |
|---|---|---|
| `esp32-watchdog/` | ESP32-S3 (`esp32-s3-devkitc-1`) | Watchdog, jembatan USB CDC ↔ UART ke F401/F103, flash bridge, status RGB, dan sinkronisasi HTTP/Wi-Fi. |
| `stm32f401/` | STM32F401RET6 (Board C) | Kontrol gerak garis (IR ADC, PID, PWM motor), ToF VL53L0X, encoder, RFID RC522, serta interlock keselamatan. |
| `stm32f103/` | STM32F103C6T6 (Board D) | Co-processor *housekeeping* (diagnostik sensor pendukung, pembacaan tegangan/suhu/arus). |
| `bootloader/` | STM32F401RET6 | Bootloader Stage 0/Stage 1, protokol RAM2 recovery, dan dokumentasi desain di `bootloader/docs/`. |

## Konfigurasi & Interlock Keselamatan

1. Sebelum mengompilasi `esp32-watchdog/AGV_ESP32_Watchdog.ino`, salin `Config.example.h` ke `Config.h` (atau sesuaikan nilainya secara lokal tanpa meng-commit rahasia):
   - Isi `kServerUrl` dengan alamat server lokal yang sesuai.
   - Isi `kDeviceToken` dengan token perangkat (jangan pernah commit token atau kredensial Wi-Fi ke Git).
2. **Interlock CH340 (`kF401FlashTxIsolated` & `kF401DriveTxIsolated`)**:
   - Pada Board C, `ESP32 GPIO17` dan `TXD CH340` berbagi pin `F401 PA10`.
   - Pertahankan kedua flag bernilai `false` sampai jalur `TXD CH340` diisolasi secara fisik dan diverifikasi (level 3,3 V, kontinuitas, `BOOT0`/`NRST`).
3. **Opsi Build Arduino ESP32-S3**:
   - **USB CDC On Boot**: `Enabled`
   - **USB Mode**: `Hardware CDC and JTAG`
   - Gunakan VMOT terputus secara fisik dan E-stop aktif selama uji meja maupun proses flashing.
