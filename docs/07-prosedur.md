*Kelompok 1 · Dokumentasi pembuatan · Prosedur v0.2*

# Prosedur Operasional AGV

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/Sy7hQo4mH4MDZhQQbMeKEQ> (belum diperbarui). Perubahan: SOP-01 memakai PSU 24 V + modul CC/CV, E-stop berupa saklar DPDT, uji bumper per sisi, batas payload, dan tabel alarm.

Langkah baku untuk menyiapkan, menjalankan, menangani masalah, dan mematikan AGV beserta sistem MES/SCADA. Berlaku untuk pengujian maupun demo. Langkah yang menyangkut keselamatan tidak boleh dilewati walaupun sedang terburu-buru.

## 00 · Peran dan aturan dasar

**Operator**

Menjalankan SCADA dan MES: membuat work order, mengonfirmasi loading, memberi keputusan, me-reset fault.

**Petugas stasiun**

Memuat dan menurunkan barang di stasiun. Hanya masuk arena di stasiun (ENV-14).

**Penjaga E-stop**

Wajib ada di setiap pengujian fase 1 dan 2: berdiri di tepi arena, tangan bebas, tugas tunggal menekan E-stop bila perlu. E-stop berupa saklar rocker DPDT merah (SR-30): "menekan E-stop" berarti memindahkan saklar ke posisi berhenti.

**Engineer**

Satu-satunya yang boleh memakai mode MAINTENANCE, mengubah parameter safety, menerbitkan peta, dan meng-update firmware.

### Arti lampu dan bunyi AGV

| Tanda                | Arti                                                          | Boleh mendekat?                       |
|----------------------|---------------------------------------------------------------|---------------------------------------|
| Hijau                | Siap atau sedang berjalan                                     | Tidak, kecuali penjaga E-stop         |
| Kuning               | Menunggu, loading/unloading (motor terkunci), atau peringatan | Ya, di stasiun saat loading/unloading |
| Merah                | Fault atau E-stop                                             | Ya, setelah dipastikan motor mati     |
| Bunyi buzzer singkat | AGV akan mulai bergerak                                       | Menjauh dari jalur                    |

**Aturan tetap:**

jangan pernah menyentuh atau menahan AGV saat lampu hijau. Jangan menekan E-stop sebagai cara biasa menghentikan AGV; gunakan Pause atau Stop dari SCADA. E-stop hanya untuk keadaan darurat dan uji E-stop.

## SOP-01 · Penanganan dan pengisian baterai

Oleh **engineer atau anggota yang ditunjuk**

Kapan **setiap kali baterai di bawah 40% atau sehari sebelum demo**

1.  AGV diam. Saklar utama boleh ON (mengisi sambil menyala diizinkan saat AGV diam atau di bench); firmware mengunci motor selama charger tercolok (`CHARGING`).
2.  Periksa pack secara visual: tidak ada sel penyok, bungkus robek, kabel terkelupas, atau bau.
3.  Letakkan AGV atau pack di permukaan yang tidak mudah terbakar, jauh dari kertas dan kardus lepas.
4.  Charger = **PSU 24 V 30 A berlabel "HANYA CHARGER"** + modul step-down CC/CV 300 W, disetel **CV 14,4 V** (13,8 V untuk sesi bench panjang) dan **CC 1,5–3 A**. Setelan CC diuji dulu dengan beban dummy. Terminal 220 V PSU tertutup dan arde tersambung. Fuse 3 A di PSU → modul dan modul → port charge.
5.  Urutan: nyalakan PSU dan pastikan keluaran modul 14,4 V **lebih dulu**, baru colok ke port charge XT30. Saat selesai: cabut XT30 dari AGV **lebih dulu**, baru matikan PSU.
6.  Jangan tinggalkan pengisian tanpa pengawas. Pantau suhu baterai di SCADA dan raba pack setiap 30 menit; hentikan bila di atas ±45 °C.
7.  Penuh bila tegangan 14,4 V dan arus charge (INA3221 #1 ch1) turun di bawah ±0,6 A. Balancing BMS pasif hanya bekerja di ujung pengisian.
8.  Seminggu sekali: periksa tegangan tiap sel (SCADA, dari pemeriksa tegangan F103, atau multimeter). Selisih lebih dari 50 mV saat penuh berarti balancing perlu dicek.
9.  Penyimpanan lebih dari seminggu: simpan di sekitar 50–60% (±13,1–13,2 V saat istirahat).

Jangan pernah mencolokkan charger ke port USB HP. HP diberi daya dari rail AGV, bukan dari baterainya sendiri. **PSU 12 V 3,3 A berlabel "BENCH" tidak pernah disambung paralel ke pack** dan tidak dipakai untuk uji di lantai atau stall.

## SOP-02 · Persiapan arena

Oleh **dua orang**

Waktu **±30–45 menit**

1.  Bersihkan lantai, gelar permukaan arena, rekatkan seluruh tepinya ke lantai. Pastikan tidak ada lipatan atau gelembung (ENV-05).
2.  Periksa lakban di setiap node dan belokan: tidak terkelupas, lebar seragam. Ganti yang rusak.
3.  Periksa tag RFID di bawah titik setiap node masih di tempatnya.
4.  Letakkan rak dan meja stasiun minimal 30 cm dari garis tengah jalur ke samping dan 40 cm dari node ujung (ENV-08, ENV-09). Tidak ada benda di dalam arena.
5.  Nyalakan router, letakkan di samping arena setinggi 1–1,5 m.
6.  Bila arena baru dipindah ke ruangan lain: jalankan kalibrasi arah magnet (SOP-06, `learn_node`) dan terbitkan peta baru (ENV-13).
7.  Siapkan benda uji standar (kotak gelap, benda mengkilap, botol bening, tiang kecil, benda rendah) di luar arena.

## SOP-03 · Menyalakan sistem

Oleh **operator + engineer**

Urutan **server dulu, lalu AGV**

### Server

1.  Nyalakan laptop/server, jalankan `docker compose up` di `server/infra` (broker, database).
2.  Jalankan backend dan frontend; buka SCADA di browser dan login.
3.  Periksa SCADA menampilkan peta aktif dan status broker tersambung.

### AGV

1.  **Matikan saklar E-stop** (posisi berhenti) sebelum menyalakan apa pun. AGV dinyalakan dalam keadaan motor terputus.
2.  Letakkan AGV di node A (home), menghadap edge A-B, di atas garis.
3.  Cek visual: roda dan caster bebas, kabel tidak menjuntai, bumper depan, kiri, dan kanan bisa bergerak, sensor depan tidak tertutup.
4.  Saklar utama **ON**. Nyalakan rail lewat DIP: sensor dan ToF (DIP 2, 3) dulu, lalu HP (DIP 4). MCU dan ESP32 selalu menyala. **Sebelum motor N20 disambung, ukur keluaran XL4015 #1 (`VMOT_6V`) dan pastikan 6,0–6,5 V.**
5.  Tunggu HP menyala dan agent berjalan (maksimal 90 detik). Di SCADA, status koneksi HP dan ESP32 harus **online**.
6.  Periksa di SCADA: tidak ada alarm selain `E_STOP` dan `POSE_UNKNOWN`; versi peta AGV sama dengan versi aktif.
7.  Kembalikan saklar E-stop ke posisi jalan, lalu operator menekan **Reset Fault** di SCADA.
8.  Operator mengatur pose: node A, menghadap A-B (`set_pose`). State berubah menjadi `IDLE`.
9.  Lanjutkan ke SOP-04 sebelum memindah mode ke AUTO.

## SOP-04 · Pemeriksaan pra-operasi

Oleh **operator + penjaga E-stop**

Kapan **setiap kali sistem dinyalakan**

1.  **Baterai** di atas tingkat peringatan (lebih dari 30%).
2.  **Suhu** driver dan baterai normal di SCADA.
3.  **Uji E-stop:** mode MANUAL, gerakkan AGV pelan, tekan E-stop. AGV harus berhenti, lampu merah, SCADA menampilkan `E_STOP`. Lepas dan reset.
4.  **Uji bumper:** saat AGV bergerak pelan, tekan bumper depan, kiri, dan kanan bergantian. AGV berhenti setiap kali dan SCADA menampilkan `BUMPER` dengan sisi yang benar.
5.  **Uji sensor depan:** letakkan kotak gelap 30 cm di depan AGV di jalur; AGV tidak boleh bergerak maju.
6.  **Lampu dan buzzer** menyala sesuai state.
7.  **Load cell:** tray kosong terbaca 0 ± 20 g; bila tidak, tare.
8.  Kalau satu saja gagal: **jangan masuk mode AUTO**. Catat dan perbaiki dulu.

## SOP-05 · Operasi normal (mode AUTO)

Oleh **operator + petugas stasiun**

### Menjalankan produksi

1.  Pindah mode ke **AUTO** (AGV harus diam dan pose valid).
2.  Di MES, buat work order: pilih template proses, isi jumlah unit, lalu **Release**.
3.  Pantau antrean mission dan peta SCADA. Jangan memberi perintah gerak manual selama mode AUTO.

### Loading di stasiun

1.  Tunggu AGV **berhenti penuh** dan lampu **kuning** (motor terkunci).
2.  Letakkan barang di tengah tray, di dalam bibir, maksimal sesuai PR-12 (usulan 1 kg). Lepaskan tangan.
3.  Tunggu berat stabil di SCADA (maksimal 2 detik), lalu operator menekan **Konfirmasi loaded**.
4.  Petugas mundur dari jalur sebelum buzzer berbunyi.

### Unloading di stasiun

1.  Tunggu lampu kuning, ambil barang dari tray.
2.  Operator menekan **Konfirmasi unloaded** setelah berat kembali ke nol.
3.  Di stasiun proses (C, G): setelah proses selesai, operator menekan **Proses selesai** di MES agar langkah berikutnya dibuat.

Bila barang terasa terlalu berat atau AGV menolak berangkat dengan alarm `OVERWEIGHT`, kurangi beban. Jangan menaikkan batas berat dari SCADA.

## SOP-06 · Mode Manual, Semi-Auto, dan Maintenance

Semua perpindahan mode **hanya saat AGV diam** (FR-40)

### Manual

1.  Hentikan AGV dengan Pause atau Stop, pindah mode ke MANUAL.
2.  Kendalikan dari SCADA; tombol harus ditahan terus (deadman). Melepas tombol menghentikan AGV.
3.  Sebelum kembali ke AUTO: letakkan AGV di sebuah node, set pose, baru pindah mode.

### Semi-Auto (pengujian)

1.  Pindah mode ke SEMI_AUTO, isi antrean node di SCADA (setiap pasangan node harus edge yang ada).
2.  Bila AGV berhenti karena halangan, operator memutuskan; tidak ada reroute otomatis.

### Maintenance (engineer)

1.  Login sebagai engineer, pindah mode ke MAINTENANCE.
2.  Ubah parameter safety hanya dengan alasan tertulis; semua perubahan tercatat otomatis di audit log.
3.  **Kalibrasi node** (`learn_node`): bawa AGV ke setiap node dengan mode manual, kirim perintah, periksa UID dan heading masuk ke draf peta. Setelah semua node selesai, terbitkan draf dan tunggu peta tersinkron (status SCADA "sinkron").
4.  Kembalikan parameter ke nilai default sebelum keluar dari MAINTENANCE, kecuali perubahan itu memang disengaja dan sudah disetujui.

## SOP-07 · Respons alarm dan fault

### Langkah umum setelah fault

1.  Baca kode alarm di SCADA. Jangan langsung menekan Reset.
2.  Temukan dan hilangkan penyebabnya (tabel di bawah).
3.  Pastikan area sekitar AGV bersih dan tidak ada orang di jalur.
4.  Tekan **Reset Fault**. Bila AGV sempat dipindah, set pose ulang.
5.  Pilih tindakan mission: lanjutkan, kembali ke node terdekat, atau batalkan (FR-36).

| Alarm                        | Kemungkinan penyebab                                     | Tindakan                                                                             |
|------------------------------|----------------------------------------------------------|--------------------------------------------------------------------------------------|
| E_STOP                       | E-stop ditekan                                           | Cari tahu siapa dan kenapa menekan; lepas tombol; reset                              |
| CMD_TIMEOUT                  | Perintah dari HP berhenti datang (agent hang, kabel USB) | Cek status HP dan kabel; restart agent bila perlu; reset                             |
| HP_HEARTBEAT_LOST            | HP mati, hang, atau kabel USB lepas                      | Tunggu ESP32 mencoba menyalakan ulang (±60 s + 90 s); bila gagal, nyalakan HP manual |
| STM_HANG                     | STM32 reset berulang atau macet                          | Matikan dan nyalakan rail logika; bila berulang, hentikan dan laporkan ke engineer   |
| SCADA_LINK_LOST              | Router mati, server mati, Wi-Fi HP lemah                 | Cek router dan server; dekatkan router; reset setelah status online                  |
| OBSTACLE                     | Benda di jalur                                           | Singkirkan benda; AGV lanjut sendiri bila hilang sebelum waktu tunggu habis          |
| NO_ROUTE                     | Semua jalur ke tujuan terblokir                          | Buka edge yang sudah bebas, atau pilih keputusan: tunggu, kembali, batal, manual     |
| BUMPER                       | AGV menyentuh sesuatu (sisi: depan, kiri, kanan)         | Periksa apa yang tersentuh di sisi itu dan kerusakan; bebaskan bumper; reset         |
| PAYLOAD_LOST                 | Barang bergeser atau jatuh                               | Hentikan, rapikan atau ambil barang; periksa alas karet; reset                       |
| OVERWEIGHT                   | Barang melebihi batas PR-12                              | Kurangi beban                                                                        |
| CHARGER_CONNECTED            | Perintah gerak saat charger tercolok                     | Cabut charger (SOP-01 langkah 5), lalu ulangi perintah                               |
| LINE_LOST                    | Lakban rusak, AGV keluar jalur, permukaan kotor          | Perbaiki lakban; letakkan AGV di node terdekat; set pose; reset                      |
| RFID_MISMATCH / POSE_UNKNOWN | AGV dipindah atau tag bergeser                           | Letakkan di node, set pose; periksa tag                                              |
| ENCODER_MISMATCH             | Roda selip atau kabel encoder lepas                      | Periksa roda, lantai licin, konektor encoder                                         |
| MOTOR_OVERCURRENT            | Roda tertahan atau motor macet                           | Bebaskan roda; cek ada benda tersangkut; tunggu dingin                               |
| SENSOR_FAULT                 | Sensor tidak merespons (kabel I²C, TCA9548A, F103)       | Jangan jalankan AUTO; periksa konektor; restart rail sensor                          |
| TEMP_WARN / TEMP_CRIT        | Kipas mati, ruangan panas, beban berat terus-menerus     | Hentikan, biarkan dingin; periksa kipas dan ventilasi                                |
| BATTERY_WARN / LOW / CRIT    | Baterai menipis                                          | Selesaikan mission; isi atau tukar baterai (SOP-01)                                  |
| LIFTED                       | AGV diangkat                                             | Letakkan kembali di node; set pose                                                   |
| MAP_MISMATCH                 | Peta di HP berbeda dari versi aktif                      | Tunggu sinkronisasi; bila ditolak, perbaiki peta dan terbitkan ulang                 |

## SOP-08 · Keadaan darurat

### AGV bergerak tidak terkendali, menabrak, atau membahayakan orang

1.  **Tekan E-stop** di AGV. Bila tidak terjangkau, tekan Stop di SCADA.
2.  Jauhkan orang dari AGV, lalu matikan saklar utama.
3.  Jangan menyalakan ulang sebelum penyebabnya ditemukan dan dicatat.

### Asap, bau terbakar, atau baterai panas

1.  Tekan E-stop, matikan saklar utama.
2.  Bila aman disentuh, cabut konektor baterai (XT60). Bila pack panas atau berasap, **jangan disentuh**.
3.  Jauhkan benda mudah terbakar (kardus, kertas) dan orang dari AGV; buka ventilasi ruangan.
4.  Bila ada api: gunakan APAR serbuk kering atau CO₂ yang ada di ruangan, dan beri tahu dosen atau petugas lab.
5.  Pack yang pernah panas berlebih atau menggembung tidak boleh dipakai lagi.

Keselamatan orang lebih penting dari AGV, data, atau demo. Tidak ada langkah di halaman ini yang membenarkan menahan AGV dengan tangan.

## SOP-09 · Mematikan sistem

1.  Selesaikan atau batalkan mission aktif; tunggu antrean kosong.
2.  Bawa AGV ke node A (home), pindah mode ke MANUAL.
3.  Kirim perintah shutdown HP dari SCADA dan tunggu HP mati (status HP offline). Jangan langsung memutus daya HP.
4.  Tekan E-stop, matikan rail lewat DIP, lalu saklar utama OFF.
5.  Di server: ekspor atau cadangkan log hari itu bila ada pengujian, lalu hentikan layanan.
6.  Isi baterai bila di bawah 40% (SOP-01). Lepas dan simpan arena bila tidak dipakai besok (hindari lembap).

## SOP-10 · Update firmware dan software

Oleh **engineer / lead software**

Tidak boleh **pada hari demo** kecuali memperbaiki bug yang menghalangi demo

1.  Kode sudah di-merge ke branch utama dan lolos review; catat versi (tag Git).
2.  Simpan binary versi sebelumnya untuk rollback.
3.  AGV dalam keadaan E-stop ditekan dan roda diangkat.
4.  STM32: flash lewat ST-Link (`pio run -t upload`). ESP32: flash lewat USB. HP agent: deploy lewat skrip SSH, lalu restart service.
5.  Setelah flash STM32, wajib uji regresi singkat: T1 (bench), T5 (perintah hilang), dan T6 (E-stop) sebelum AGV menyentuh lantai.
6.  Periksa versi baru muncul di status SCADA (`fw`).
7.  Peta tidak di-update lewat prosedur ini; gunakan alur penerbitan peta (SOP-06).

## SOP-11 · Pengujian dan pencatatan bukti

1.  Ambil prosedur tes dari `tests/`, siapkan benda uji dan alat ukur.
2.  Catat di log: ID tes, tanggal, nomor percobaan, versi firmware/software, permukaan uji, payload.
3.  Rekam video untuk tes yang mewajibkannya; tampilkan jam di layar laptop di awal video.
4.  Simpan log CSV di repository, video di Google Drive, tulis link-nya di log.
5.  Tes safety harus lulus semua pengulangan; bila ada perbaikan, ulangi semua percobaan (VER-02).
6.  Perbarui matriks keterlacakan setelah setiap sesi.

## SOP-12 · Hari demo

### H-1

1.  Isi baterai penuh. Jalankan gladi lengkap (S14) dari awal sampai akhir di arena.
2.  Bekukan kode: tidak ada perubahan setelah gladi yang lolos.
3.  Siapkan cadangan: fuse, lakban, tag RFID, kabel USB, charger, ST-Link, satu set modul kritis bila ada (ESP32, driver), dan laptop yang bisa menjalankan server tanpa internet.
4.  Cetak SOP-03, SOP-07, dan SOP-08.

### Hari H

1.  Datang lebih awal untuk SOP-02 (arena) dan pengukuran sinyal Wi-Fi di sembilan node.
2.  Bila ruangan berbeda dari tempat latihan: kalibrasi arah magnet dan terbitkan peta.
3.  SOP-03 dan SOP-04, lalu satu mission percobaan sebelum dosen datang.
4.  Tetapkan siapa operator, petugas stasiun, dan penjaga E-stop. Satu orang khusus menjelaskan ke dosen supaya operator tetap fokus.
