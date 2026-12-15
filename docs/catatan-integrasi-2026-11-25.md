> Catatan tahap integrasi sebelumnya. Versi gabungan terbaru dan panduan pemilih arena ada di **README-KOLABORASI.md**.

# Integrasi eksplorasi RFID, AI dan MES — 25 November 2026

Paket ini ditumpuk pada root `docs-agv-kelompok1` yang sudah ada. Sumber frontend memakai pembaruan Naive UI, Motion, Vue Flow, ECharts dan xterm yang diberikan sebelumnya. Backend dan Unity mengikuti arsip AGV terbaru yang dilampirkan, dengan kontrak tambahan v1.3.0. Tidak mengubah akun/ACL broker yang sudah ada, geometri, PID normal, atau acuan Performance.

Kode sudah diterapkan pada proyek Unity yang terhubung saat pengujian. Jika memakai ZIP pada salinan proyek lain: buat cadangan, ekstrak isi folder `docs-agv-kelompok1` ke root proyek yang sama, buka Unity dan tunggu kompilasi, lalu jalankan **Tools → AGV → Build Arena & Robot** dan simpan scene. Periksa kembali konfigurasi broker/prefix setelah builder dijalankan. Paket ini pembaruan sumber, bukan proyek Unity mandiri; aset dan scene asli tetap diperlukan.

## Setup Windows

Baca `server/native/README.md`, pasang Mosquitto dan MongoDB Community Windows, lalu jalankan:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\server\native\Start-AGV-Native.ps1
```

UI: <http://localhost:5173>. Health backend: <http://127.0.0.1:8000/api/health>. Data pengambilan sungguhan memerlukan `db_mode=mongo` dan `mqtt_connected=true`. Akun engineer pengembangan: `engineer1 / engineer123`. Pilih sumber **Simulator**.

## Yang terintegrasi

- Eksplorasi topologi dari peta kosong: putar memindai cabang IR, ikuti garis dengan PID, identifikasi UID RFID, ukur jarak dari encoder, simpan arah IMU dan hubungan node. Identitas penemuan `N001` dan seterusnya tidak diambil dari nama marker arena.
- Satu pose awal/alignment tetap diperlukan untuk menetapkan kerangka koordinat. Peta kosong berarti konektivitas dan node lain belum diketahui; bukan klaim SLAM tanpa acuan awal.
- `PhysicalArenaMap` menjaga arena dan geometri IR tetap utuh ketika peta pengetahuan robot berubah. Koreksi heading yang membutuhkan arah peta lama dinonaktifkan khusus selama eksplorasi.
- Loop ditutup berdasarkan UID yang sudah pernah dibaca. Robot mencari frontier melalui graf hasil pengamatan, lalu kembali ke UID awal setelah semua cabang terjangkau selesai.
- Perintah `explore_start`/`explore_stop`, event `exploration_progress`, grafik hasil belajar dan ekspor JSON di SCADA. Mulai eksplorasi memerlukan engineer, Semi-Otomatis, pose sah, RFID terbaca, tanpa payload/misi/antrean.
- Hasil lengkap disimpan ke `Application.persistentDataPath/learned-map.json` dan event backend ketika MQTT tersedia. Saat tersambung kembali, laporan terakhir diterbitkan ulang. Peran stasiun harus ditinjau sebelum peta dipakai untuk produksi; peta navigasi sebelumnya dipulihkan setelah eksplorasi.
- Setelah eksplorasi lengkap, engineer memasangkan UID hasil penemuan ke identitas/peran stasiun melalui tabel peninjauan di SCADA. Simpan draf lalu terbitkan saat robot diam dan tanpa misi. Peta aktif baru berganti setelah ack versi/hash yang cocok. Penerbitan dari simulator dibatasi ke mode pengganti `agv/1` dan ditolak saat AGV fisik online; `sim/1` tidak boleh mengganti peta bersama.
- Semua rute dan siaran edge memakai topologi peta aktif. Riwayat edge lama tetap disimpan, tetapi edge yang tidak ada pada peta baru tidak ikut dihitung atau ditampilkan kembali.
- ETA misi: regresi Ridge dilatih pada residual terhadap baseline yang dibekukan saat dispatch. Minimal 30 misi, pembagian train/test kronologis. Hanya aktif bila MAE data uji lebih kecil dari baseline; masukan di luar rentang data latih kembali memakai baseline.
- Rekomendasi rute dan misi baru dapat memakai prediksi yang lolos evaluasi. Unity memvalidasi jalur rekomendasi terhadap topologi serta blokir lokal sebelum pengantaran dimulai.
- Proyeksi work order: satu AGV, antrean transport, reposisi dan kapasitas proses per stasiun. Durasi proses belum diketahui menghasilkan `null`, bukan angka buatan. Waktu selesai absolut menunggu AGV online dan tidak berhenti karena fault/pause.
- Model kondisi: kovariansi shrinkage/Mahalanobis dari sampel FOLLOW_LINE yang secara eksplisit diberi label normal oleh engineer. Skor penyimpangan dan fitur penyebab ditampilkan di SCADA. Tidak membuat diagnosis kerusakan atau mengambil alih interlock.
- Data/model real dan sim terpisah. Model simulator tidak digunakan pada AGV fisik. Blok `ml.anomaly_score` firmware tetap diteruskan apa adanya; skor model backend tersedia pada `/api/intelligence`.
- Ekspor dataset misi dan telemetri, pelabelan normal, pelatihan/evaluasi, serta audit operasi engineer.

## Validasi

Hasil uji dan peta yang benar-benar ditemukan ada di `validation/`. Uji pemetaan menggunakan probe geometri offline, karena layanan MQTT/backend/frontend pada PC Unity belum berjalan saat pengujian. Probe hanya menonaktifkan jembatan MQTT pada sesi uji; interlock MQTT produksi tetap aktif.

Tiga pengulangan pemetaan, termasuk satu sesudah scene dibangun ulang, menghasilkan 9 UID dan 12 edge. Ketiganya selesai pada tick 127566 dengan graph JSON identik. Persiapan 200 FixedUpdate tick setelah set_pose. Hasil dibandingkan dengan arena setelah uji: semua edge cocok, galat posisi node maksimum 3,159 mm dan galat panjang edge maksimum 0,0614 cm. Berkas hasil belajar tersimpan dan robot kembali ke node A dengan pose valid.

Perbandingan dengan probe S6b yang sama kini menghasilkan A→C 19,480 s dan A→E 23,440 s, dengan digest seluruh sampel pose identik terhadap baseline S6b. A→E diulang pada timeScale 2 dan 8 dengan hasil identik. Angka navigasi langsung 19,470/23,430 s berasal dari batas pengukuran berbeda: tidak mencakup dua tick penutup siklus misi S6b. Acuan KPI tidak diubah.

Bug kestabilan beban diperbaiki: evaluasi `isWeightStable` kini memakai waktu dan tick fisika. Sebelumnya render frame yang jarang dapat menunda LOADING walau 200 tick persiapan sudah lewat. Probe geometri offline ditandai eksplisit dan tidak dianggap sebagai uji koneksi MQTT. RFID fallback juga membaca geometri fisik, bukan daftar node yang sudah diketahui robot.

Backend: 50 tes lulus dengan `MQTT_MOCK=1 USE_MONGOMOCK=1 python -m pytest -q server/backend/tests`, termasuk peninjauan peta, draf/publish/ack, proteksi sumber, dan edge lama. Frontend: 8 tes lulus; pemeriksaan TypeScript dan `npm run build` lulus. Build masih memberi peringatan ukuran chunk dependensi UI/chart. Tampilan panel baru belum diuji secara visual di browser pada sesi ini. Unity: kompilasi 0 error; scene dibangun ulang, disimpan dan dibuka kembali dengan konfigurasi MQTT sebelumnya dipertahankan.

Peta hasil pengamatan yang sudah diberi identitas diuji melalui handler penerimaan peta Unity: versi 2 dimuat tanpa mengubah arena fisik. Navigasi A→C dan A→I serta siklus misi A→I dengan konfirmasi muat/bongkar pada peta tersebut selesai, pose tetap valid. Ini pengujian handler langsung, bukan bukti pengiriman melalui broker. Pengulangan eksplorasi sesudah perbaikan kembali menghasilkan 9 node dan 12 edge dengan graph JSON identik. Bumper kiri dan kanan masing-masing memicu FAULT/BUMPER dengan sisi yang tepat.

## Batas saat ini

- Penemuan cabang ideal memerlukan garis terpisah secara sudut; pengelompokan cabang memakai toleransi 25°. Arena uji 3×3 sudah divalidasi; geometri persimpangan lain perlu diuji.
- Panjang pencarian node dibatasi 10 m per segmen; kehilangan garis dan penanda tanpa RFID mengakhiri eksplorasi dengan status tidak lengkap. Halangan menghentikan eksplorasi agar operator dapat memeriksa kondisi.
- Model fisik belum dilatih, dan firmware STM32/Android/ONNX belum disediakan. Simulator tidak diberi noise atau gangguan acak untuk membuat dataset tampak nyata.
- Prediksi output produksi, prediksi energi terlatih, serta diagnosis jenis kerusakan memerlukan data tambahan dan tidak diklaim tersedia pada tahap ini.
- Layanan native dan alur MQTT langsung perlu diuji sesudah prasyarat Windows terpasang; pengujian backend memakai database mock terisolasi, bukan database produksi.
