# AGV Link — Utilitas Flash, Provisioning & Uji Host

Folder ini berisi skrip operasional dan unit test sisi host yang dipromosikan untuk alur deployment firmware AGV melalui Galaxy A33 (Termux + USB OTG) dan ESP32-S3 FlashBridge.

## Struktur

- `scripts/` — Utilitas pemaketan, flashing, provisioning USB, dan layanan kontrol/uji meja:
  - `agv_batch.py` & `agv_flash.py`: pemaketan rilis ber-SHA-256 (`prepare`) dan flashing ESP32-S3 serta STM32 melalui protokol `FlashBridge` (`run` / `probe` / `flash`).
  - `agv_application_update_h2.py` & `pa11_update.py`: pembaruan aplikasi via bootloader Stage 0/Stage 1 dan jalur RAM2.
  - `provision_usb.py`: provisioning konfigurasi Wi-Fi ke ESP32-S3 lewat USB CDC JSON.
  - `manual_drive.py`, `agent.py`, `server.py`, `dashboard.html`: utilitas kendali dan pemantauan uji meja.
  - `build*.py` & `package_operasional_agv.py`: pembangun image Stage 0/Stage 1 dan paket operasional.
- `tests/` — Unit test Python/C++/JS sisi host (tanpa memerlukan perangkat keras fisik).

## Ringkasan Alur Flash dari Galaxy A33 (Termux)

1. Putus VMOT secara fisik dan pastikan E-stop aktif sebelum memulai sesi flashing.
2. Sambungkan HP ke port USB native ESP32-S3 melalui kabel OTG.
3. Siapkan paket rilis dari laptop:
   ```powershell
   python tools/agv-link/scripts/agv_batch.py prepare release-spec.json agv-release.zip --upload '<USER>@<PHONE_IP>:'
   ```
4. Verifikasi dan jalankan di Termux:
   ```bash
   python agv_batch.py run agv-release.zip --check
   sudo "$PREFIX/bin/python" agv_batch.py run agv-release.zip --port /dev/ttyACM0
   ```
5. Untuk target STM32F103 dengan jumper manual, gunakan `--manual-boot` pada `agv_flash.py`. Untuk STM32F401 via ESP32 UART, pastikan `TXD CH340` sudah diisolasi secara fisik dari `PA10` terlebih dahulu.
