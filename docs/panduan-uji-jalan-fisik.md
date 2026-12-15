# Uji jalan satu segmen AGV fisik

Target **STM32F401RET6 Board C R8.4** dan ESP32-S3 pendamping. F401 mengkalibrasi delapan IR, mengikuti garis menggunakan PID, lalu berhenti setelah mendeteksi penanda lebar dan UID RC522 tujuan. Mode ini untuk uji meja dan uji jalur lurus terkendali. `AT_NODE` di sini berarti marker dan UID sudah terkonfirmasi. Posisi tepat poros terhadap pusat node masih memerlukan pengukuran jarak dudukan sensor serta kalibrasi fisik.

## Pasang

Salin tiga file kode dari arsip ke jalur proyek yang tertera di dalam ZIP. Sketch ESP32 menggunakan `Config.h`, `FlashBridge.h`, `WifiSetup.h`, dan `StatusRgb.h` yang sudah ada di repo. Untuk F401 gunakan Arduino STM32, ArduinoJson 7, Pololu VL53L0X dan MFRC522. Untuk ESP32 gunakan Arduino ESP32 3.x, ArduinoJson 7, opsi USB native CDC dan Hardware CDC/JTAG yang sudah dipakai proyek. Jalankan **Verify** untuk masing-masing sketch, lalu upload secara manual dengan metode yang bekerja pada papanmu. Upload ESP32 dari metode biasa dengan partisi yang sesuai perangkatmu.

| Firmware | Peran |
|---|---|
| `AGV_STM32F401.ino` dan `LineMotion.h` | ADC IR, konsol kalibrasi, kontrol PWM kiri/kanan, pemeriksaan ToF, encoder dan RFID, serta interlock. |
| `AGV_ESP32_Watchdog.ino` | `SAFE_OK` GPIO8 berosilasi hanya selama heartbeat F401 segar dan telemetri F103 tersedia. Izin padam saat heartbeat kedaluwarsa, saat flash bridge aktif, atau jika F103 offline. Saat satu segmen sedang berjalan, polling HTTP ditunda agar UART dan pengaman tetap dilayani. |

## Uji meja dengan VMOT terputus

1. Buka konsol UART1 F401 pada **115200 baud**, dengan line ending **Newline**. Sambungkan TXD adaptor ke PA10, RXD adaptor ke PA9, dan GND bersama. Gunakan level 3,3 V. Tutup sesi flash bridge sewaktu menggunakan konsol. `DIP 10 ON` mengaktifkan emitter IR.
2. Set **DIP 8 OFF, DIP 9 ON**. Posisikan seluruh strip di atas putih dengan ketinggian operasional, ketik `CAL WHITE`. Ulangi di atas hitam matte dengan `CAL BLACK`. Hasil dicetak per kanal. Antara putih dan hitam diperlukan kontras **minimal 200 hitungan ADC di setiap kanal**. Periksa khusus IR2 dan IR4 bila gagal. Kalibrasi disimpan di RAM sampai reset.
3. Letakkan kartu RFID tujuan di node pilihanmu. Gunakan nilai `rfid_uid` dari frame F401 untuk mengenalinya. Posisikan AGV pada garis sesudah penanda node awal, sebelum node tujuan. Bentuk penanda node mendeteksi minimal enam kanal hitam. Periksa format UID tujuan tanpa spasi dan pastikan berbeda dari UID node awal.
4. Set **DIP 8 ON, DIP 9 OFF**. Gunakan `GO <UID>` dengan UID tujuan sebenarnya. Dengan VMOT masih terputus, periksa arah output PWM dan `EN_STM` serta bahwa **E-stop, bumper, status charger, hilang heartbeat, dan `STOP`** mematikan izin motor. `STATUS` membaca status uji terakhir. Jika kontrol berhenti karena encoder tidak bergerak saat VMOT terputus, itu perilaku yang diharapkan.

## Uji bergerak

Uji arah roda dulu dengan roda terangkat, motor dan pengaman diawasi operator. Set **DIP 6 ON** hanya setelah uji interlock dengan VMOT terputus lulus dan kau siap menguji gerak. Kedua roda diasumsikan bergerak maju melalui jalur RPWM (`PB8` kiri, `PA2` kanan). Untuk uji di lantai pilih satu segmen lurus terkendali, dengan akses fisik ke E-stop. Ketiga ToF wajib memberi data valid dan objek harus lebih jauh dari 350 mm. Jika kanal kiri atau kanan masih gagal, firmware menahan izin jalan. Indikasi **Charger terdeteksi** juga harus dibereskan sebelum menghidupkan motor. Pertahankan rangkaian AND hardware serta E-stop dan bumper sesuai wiring.

| Hasil konsol | Arti |
|---|---|
| `AT_NODE` / `target_uid` | Marker dan UID tujuan cocok, PWM dan `EN_STM` dimatikan. |
| `line_lost` | Garis tidak cukup terlihat. PWM langsung nol saat garis hilang dan sesi dibatalkan jika hilang berlanjut. |
| `uid_timeout` / `wrong_uid` | Marker terlihat, tetapi UID tidak terkonfirmasi atau berbeda dari tujuan. |
| `obstacle_or_tof_lost` | Jarak kembali tidak aman, respons bus gagal atau sampel kedaluwarsa. |
| `encoder_no_motion` | Salah satu encoder tidak berubah selama uji. Periksa suplai dan gate motor, arah dan sambungan encoder. |

Setelah stop, sesi berikutnya memerlukan `GO <UID>` baru. Parameter awal PID adalah `Kp=32`, `Ki=8`, `Kd=1.2` untuk error yang dinormalisasi. Ini nilai awal uji, dengan koreksi PWM terbatas dan mode approach lebih pelan. Kecepatan dan jarak berhenti perlu diukur dan disetel pada AGV fisik.

## Verifikasi

Pengujian C++ host memeriksa kalibrasi IR, arah koreksi PID, marker dan UID yang cocok, UID berbeda, timeout, kehilangan garis, interlock, dan masa berlaku gate ESP32. Toolchain Arduino MCU, timebase hardware, pengaman listrik aktual, serta jarak berhenti di lantai perlu diverifikasi pada build dan board fisik.
