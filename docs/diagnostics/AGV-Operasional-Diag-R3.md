# AGV Operasional — kandidat diagnostik R3

6 Desember 2026 WIB · **Build dan pengujian offline lulus untuk kandidat sensor. Acceptance hardware dan gerak belum diotorisasi.**

Kandidat R3 adalah aplikasi diagnostik untuk pengujian lewat dashboard meja. F401 memakai kunci gerak saat kompilasi, tetap aktif pada semua posisi DIP. Pemeriksaan scope dan kontinuitas harness menjadi bagian acceptance sebelum operasi fisik. Infrastruktur H2-R1, artefak bootloader, gate ESP32, flash bridge, layout dan shared lock V2 tetap di jalur agent infrastruktur. Sesi R3 hanya memakai source, kompilator, fixture host dan koneksi loopback.

## Perubahan aplikasi

| Lokasi | Perubahan dan bukti yang diharapkan |
| --- | --- |
| F401 `SensorDiagnostics.h` dan sketch | `kDiagnosticOnly=true` menetapkan kandidat diagnostik. Jalur JOG dan GO menolak perintah. Kedua jalur penulisan PWM kembali ke GPIO rendah dan `permit` selalu false. PB5 diturunkan sebelum output PWM. Pembacaan sensor diagnostik dan `diag_only:true` tersedia tanpa kombinasi DIP khusus. `CAL WHITE` dan `CAL BLACK` masih memerlukan DIP 9 ON dan akses console yang disetujui operator. |
| F401 IR | `ir_cal_input` menyimpan bit putih dan hitam yang telah disampel. `ir_cal_mask` menyimpan bit kanal yang memenuhi kontras minimal 200 ADC. Mask dan status dasar diprioritaskan jika frame mendekati kapasitas. Dashboard menampilkan raw, permille ketika tersedia, belum dikalibrasi, atau kontras kurang per kanal. |
| F401 INA | Mask CH1–CH3 tersedia ketika register konfigurasi dapat dibaca, termasuk mode nonkontinu. Kanal yang dinonaktifkan atau tipe pengukuran nonkontinu menghasilkan nilai null. Tegangan atau arus yang benar-benar terukur nol tetap dipertahankan sebagai nol. |
| F103 HX711 | Status dan stamp dari R2 diverifikasi lagi dengan konversi valid, DOUT tertahan, saturasi dan data kedaluwarsa. API lama tetap melaporkan `load_status`. Dashboard memprioritaskan `hx_health` untuk membedakan belum ada konversi, galat, dan umur ≥750 ms. |
| F103 ultrasonik | Pulsa ECHO nol atau ≥25.000 µs diperlakukan sebagai timeout sebelum konversi. ECHO sudah HIGH saat sebelum trigger, pulsa terlalu pendek, dan jarak di luar 20–4.000 mm punya status tersendiri. Nilai invalid dikirim null. Pembacaan memakai kecepatan suara referensi firmware, sehingga kalibrasi fixture masih diperlukan. |
| `test/dashboard.html` | Menampilkan status frame valid, UART invalid, menunggu frame, gateway offline, dan data kedaluwarsa. Umur frame UART di ESP32 ditambah umur snapshot di server. Nilai lama disembunyikan saat umur gabungan ≥3.000 ms atau gateway putus. Tombol arm terkunci saat F401 melaporkan mode diagnostik. |

## Integrasi offline

| Jalur | Yang diuji | Status |
| --- | --- | --- |
| F401 → ESP32 → server uji → dashboard sensor | Sketch F401 aktual dijalankan dengan Arduino/I²C/SPI tiruan dan ArduinoJson 7.4.2. Parser `UartFeed` dari source ESP32 yang ada dikompilasi pada host. Uji frame utuh, frame salah board, frame terlalu panjang, expiry dan permit false. Snapshot fresh dan stale diteruskan melalui HTTP ke `/api/state`. Pemeriksaan Node menjalankan logika render dashboard. | **PASS offline** |
| F103 → ESP32/server uji → dashboard sensor | Sketch F103 aktual pada stub Arduino menghasilkan ADC, ECHO dan HX711. Payload lolos loopback server HTTP. Cakupan parser ESP32 dan batas ukuran ada pada fixture F401 serta pemeriksaan ukuran frame F103. | **PASS offline** |
| A33 → server uji | Fungsi `sync()` dari agent A33 dipakai lewat HTTP loopback. Server mengembalikan status HP online kepada pengirim ESP32 fixture. | **PASS offline**, perangkat dan jaringan nyata belum diuji |
| MQTT → backend SCADA | Broker aMQTT loopback, subscriber Paho dari backend aktual, Mongo mock dan akses API SCADA terautentikasi. Payload kontrak v1.4.0 pada `sim/1/telemetry` masuk ke Mongo/API dengan source `sim`, dan snapshot `real` tetap tanpa data fixture. | **PASS software**, broker dan ACL deployment belum diuji |
| Unity dan motion | Unity sengaja dimatikan. Acuan source `AGVKinematics.cs`, `EncoderModel.cs` dan `Odometry.cs`. Fixture menguji kuadratur bertanda, transisi A/B invalid, kinematika lurus/mundur, belok di tempat serta PI roda dengan anti-windup. | **PASS model offline**, runtime Unity dan gerak fisik belum diuji |

**Checkpoint handoff.** Telemetri diagnostik R3 menggunakan UART STM32 → ESP32 → server HTTP uji → `test/dashboard.html`. A33 mengirim heartbeat HTTP secara paralel. MQTT SCADA adalah jalur produksi terpisah pada source yang diaudit. Firmware ESP32 dan agent A33 saat ini belum meneruskan payload diagnostik itu ke MQTT. Uji MQTT memakai payload kontrak simulasi dan tidak memasukkan data diagnostik sebagai `source=real`. Backend dan Vue produksi tidak dipakai untuk acceptance sensor R3.

## Artefak dan validasi build

| Target | Folder di `test/firmware/` | Ukuran BIN / CRC32 | Alamat |
| --- | --- | --- | --- |
| F401RET6 | `AGV_STM32F401/build/pa11/6e172f703c3b4a018c2c58633b9d6a41/` | 50332 byte · `C97E7401` | Basis dan VTOR `0x08008000`. Akhir image eksklusif `0x0801449C`; batas slot `0x08060000`. |
| F103C6TX | `AGV_STM32F103/build/operasional/ade256b3e740408e8ce82bf55597e1a7/` | 17932 byte · `0FCCFC3B` | Basis `0x08000000`. Akhir image eksklusif `0x0800460C`; batas target `0x08008000`. |

Untuk F401, build PA11 memeriksa segmen ELF, vektor, Reset_Handler, penetapan VTOR pada SystemInit, dan kesamaan BIN hasil ekstraksi ELF. Pemeriksaan tambahan memakai kriteria `validSize` dan `validVectors` dari `test/src/Stage1Update.h` dan memastikan image berakhir sebelum Stage1 di 0x08060000. Kompatibilitas ini adalah kompatibilitas format image offline. Identitas Stage1 terpasang dan hasil commit/jump perlu dinilai jalur H2-R1. Peringatan deklarasi arsitektur MFRC522 masih muncul. Untuk F103, checksum Intel HEX, SHA-256/CRC32 setelah rekonstruksi BIN dan dua word vektor cocok. Varian target C6TX berasal dari baseline dan perlu dicocokkan dengan perangkat fisik.

Gunakan `test/AGV-Operasional-Diag-R3-manifest.json` untuk verifikasi BIN, ELF, HEX dan source kandidat. Saat agent infrastruktur menyiapkan paket setelah persetujuan operator, packager yang ada dapat memeriksa hash dan vektor dengan manifest ini. Contoh dari root workspace, tanpa akses perangkat:

```powershell
python .\test\package_operasional_agv.py --manifest .\test\AGV-Operasional-Diag-R3-manifest.json --output AGV-Operasional-Diag-R3-candidate.zip
```

## Acceptance fisik sensor

Selesaikan handoff H2-R1 dan minta otorisasi operator yang sesuai sebelum menjalankan prosedur ini. Gunakan sumber logika stabil, VMOT terputus secara fisik, DIP 6 OFF, roda bebas gerak dan tidak ada pekerjaan flash/debug bersamaan. Rekam versi build, SHA-256 kedua aplikasi, konfigurasi DIP, alat ukur, waktu sampel dan hasil per kasus. Di dashboard uji pilih sumber **Fisik** dan cek identitas gateway. Syarat awal penerimaan adalah F401 melaporkan `diag_only:true`, tombol arm terkunci, data kedua board mengalir, serta PB5 dan empat input PWM driver terukur rendah sejak aplikasi aktif. Pengambilan jejak saat power-up dan saat status koneksi berubah diperlukan sebelum menyatakan kunci hardware lulus.

| Sensor atau input | Uji fisik dan kriteria penerimaan |
| --- | --- |
| IR1–8 C J2, PA6, DIP 10 | Dengan fixture putih/hitam pada ketinggian sensor yang sama, rekam raw seluruh kanal melalui dashboard. Verifikasi catu dan emisi IR serta level PA6/DIP 10. Bila console aplikasi telah disetujui, lakukan CAL kedua permukaan saat DIP 9 ON. Periksa `ir_cal_input=3`, kontras hitam dikurangi putih ≥200 ADC per kanal, dan normalisasi meningkat saat garis hitam masuk. Fokus pada IR2/IR4. Lakukan satu uji dengan kontras kurang dan periksa kanal diberi status invalid. |
| TCA9548A dan VL53L0X CH0/CH1/CH2 C J3–J5 | Konfirmasi 0x70 merespons dan tiap cabang 0x29 dipetakan ke kiri, tengah dan kanan sesuai harness. Pakai target tetap pada beberapa jarak yang diukur, termasuk di dua sisi 350 mm. Uji tiap cabang secara terpisah, catat `ok`, NACK, timeout atau luar rentang sesuai skenario. Jangan simpulkan adanya cutout motor dari sampel ini. |
| MPU gyro/aksel dan QMC | Konfirmasi alamat dan ID di dashboard. Rekam beberapa orientasi statis dan putaran yang arah/sudutnya diketahui. Tanda dan respons sumbu harus konsisten. Uji cabut/pasang hanya setelah mematikan rail yang relevan, lalu cek galat komunikasi dan pemulihan. Catat bias/skalanya untuk kalibrasi lanjutan. |
| INA226 dan INA3221 0x41/0x42 | Cocokkan alamat, mask dan penamaan CH1–3 dengan A/B1 revisi aktual. Bandingkan tegangan/arus tiap kanal terhadap meter saat rel bertegangan, tanpa beban dan dengan beban referensi. Kanal yang dimatikan harus tampil dinonaktifkan. Kanal aktif dengan arus nol harus tetap menampilkan nol. Rekam polaritas dan perbedaan terhadap meter. |
| RC522 RFID | Rekam versi pembaca dan UID dari dua tag yang telah diketahui, lepaskan tag lalu periksa umur UID terakhir bertambah. UID terakhir diperlakukan sebagai riwayat. Cocokkan UID saat pengulangan dan ukur jendela pembacaan dengan posisi antena terpasang. |
| Encoder kiri dan kanan | Dengan VMOT terisolasi, putar satu roda secara manual. Tepi A hanya boleh bertambah pada sisi yang diputar. Rekam A dan B dengan scope atau logic analyzer untuk dua arah dan satu putaran penuh. Level B dashboard merupakan snapshot, sehingga fase/CPR diambil dari alat ukur. |
| Bumper, E-stop, charger dan DIP | Ubah satu input tiap kali. Cek PC11, tap PA4/PA7, PC10, PC9 dan status DIP 8. Konfirmasi level DIP 6 dan enable driver dengan alat ukur. Ulangi pada kombinasi DIP yang sebelumnya mengizinkan bench. PB5 dan output PWM harus tetap rendah selama kandidat diagnostik. |
| HC-SR04P di F103 | Gunakan target tetap dalam rentang 20–4.000 mm dan bandingkan jarak/periode ECHO dengan alat ukur. Uji tanpa echo dan dengan ECHO tertahan HIGH pada fixture yang sesuai level listrik. Timeout, pulsa invalid dan di luar rentang harus tampil berbeda, dengan jarak null. |
| HX711 di F103 | Rekam kondisi tanpa beban dan beberapa beban acuan. Cek arah perubahan raw, repeatability, status konversi dan umur. Uji jalur DOUT sesuai fixture saat daya terisolasi lalu ulangi pembacaan untuk melihat `no_ready`, galat DOUT atau saturasi, dan pemulihan. Saat konversi terhenti setelah pernah valid, tunggu ≥750 ms dan periksa dashboard menampilkan kedaluwarsa tanpa nilai lama. |
| NTC, VBAT, VMOT dan analog mux F103 | Cocokkan PA0/PA1, NTC PA2/PA3, dan MUX PA4 dengan tabel Board D R2. Bandingkan raw per kanal terhadap multimeter, uji kedua NTC terpisah, dan verifikasi C12–14 yang memang GND. Ambang ADC dekat rail bersifat diagnostik. Catat pembagi, referensi ADC dan konversi yang belum dikalibrasi. |
| A33, ESP32 dan dashboard | Rekam interval UART, `age_ms`/umur snapshot dan kesalahan frame. Setelah diberi izin, uji penghentian aliran telemetri lewat kondisi yang disetujui tanpa membuka CDC di sesi ini. Dashboard harus membedakan UART invalid, data kedaluwarsa dan koneksi gateway offline. Kembalikan data dan lihat frame fresh lagi. |

Setiap baris acceptance berstatus **HARDWARE UNVERIFIED** sampai observasi serta bukti pengukuran dicatat. Scope bootstrap aplikasi, firmware aktual pada ESP32 dan kompatibilitas jalur RX fisik F401 berada di handoff infrastruktur.

## Rencana uji motion berikutnya

Empat fixture baru menetapkan tanda kuadratur dan satuan PI/odometri, memakai geometri nominal saja. CPR 5880 berlaku untuk model kuadratur Unity, sedangkan penghitung aktif di F401 masih memakai tepi A. Sebelum membawa kontrol roda ke firmware gerak terpisah, ukur tanda dan CPR fisik per roda, lalu cocokkan velocity estimate, saturasi dan waktu respons. Test `LineMotion` yang ada sudah menutup koreksi garis, salah UID, interlock dan timeout control loop. Rute A→C, A→E, putar balik, NODE_CREEP dan RFID belum dinilai pada simulator runtime ataupun hardware. Validasi tersebut memakai build gerak terpisah setelah hasil sensor dan persyaratan interlock diterima.
