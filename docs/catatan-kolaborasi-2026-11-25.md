# Gabungan kode AGV — 25 November 2026

Versi ini menggabungkan `AGV Anugrah(2).zip` dari rekan dengan integrasi eksplorasi, AI, SCADA/MES dan perbaikan terakhir. Kontrak tambahan: **1.4.0**. Versi Unity pada ProjectSettings: **6000.3.28f1**. Nilai geometri, motor, PID normal, akun MQTT dan acuan Performance tetap.

## Fitur yang digabungkan

- Kontribusi rekan: preset arena 3×3, cabang 7 node, loop 10 node, generator custom 4–16 node dengan 3–6 stasiun; visual lantai/garis/RFID/rak runtime; kamera yang menyesuaikan batas arena; tampilan peta Vue Flow dan MES dengan stasiun dinamis.
- Integrasi sebelumnya: penemuan cabang melalui putaran IR nyata, UID RFID, encoder dan IMU; frontier dan loop closure berdasarkan pengamatan; peninjauan identitas/peran; peta PENDING yang menunggu konfirmasi AGV; prediksi operasional, model kondisi, ekspor dataset dan console xterm; Naive UI, Motion serta dark/light hitam–abu–biru.
- Tambahan penyambungan: panel pemilih arena di SCADA, sesi konfigurasi dunia yang terpisah dari peta produksi, pelaporan `terrain_loaded`, pemulihan konfigurasi saat tersambung kembali, template MES dari peran stasiun setelah aktivasi peta, dan pemisahan data pelatihan berdasarkan sumber serta versi peta.

## Penyelesaian benturan

1. Hanya satu pengendali eksplorasi yang aktif: `AGVExploration`. Pengendali alternatif rekan mengisi posisi/peran dari marker dunia dan menyetel Transform pada akhir gerak. Bagian tersebut digantikan pengamatan sensor/odometri yang sudah diuji. Peta dunia tetap tersedia pada lapisan konstruksi dan sensor.
2. Pemilihan arena menghasilkan **REQUESTED**, kemudian **LOADED** setelah laporan Unity. Backend tidak mengubah state/mode/pose/ready AGV sendiri. Unity menempatkan skenario baru dengan pose tidak sah dan meminta penetapan RFID awal; misi produksi dikunci sampai peninjauan peta selesai.
3. Draf hasil pengamatan memuat koordinat terukur. Peran MES diwarisi dari identitas yang ditinjau engineer. Peta menjadi ACTIVE hanya setelah ack versi/hash yang cocok. `sim/1` tidak boleh mengaktifkan peta bersama atau mengganti konfigurasi AGV fisik.
4. Pergantian arena tidak menghapus riwayat edge dan KPI. Topologi aktif menyaring edge lama. Data/model real dan sim tetap terpisah; data dari peta lama tidak dilatih ulang sebagai peta baru.
5. API lama rekan `/api/map/explore/start` dan `/stop` menjadi alias ke perintah eksplorasi normal yang tetap pending sampai laporan AGV. Status EXPLORING tambahan dan jalur gerak kedua tidak diperlukan.
6. Pengujian rekan yang mengharapkan aktivasi optimistis diganti pengujian sesi dunia, ack dan peninjauan yang sesuai aturan proyek. Sumber input rekan tetap utuh pada ZIP asal.

## Memakai hasil gabungan

1. Gunakan root `docs-agv-kelompok1` dalam ZIP. Untuk proyek lama, buat cadangan dan timpa berkas sumber yang sesuai. Cache, build, node_modules dan metadata git tidak disertakan.
2. Buka Unity sesuai ProjectSettings, tunggu kompilasi, jalankan **Tools → AGV → Build Arena & Robot**, simpan scene dan periksa konfigurasi broker/prefix. Berkas scene asli tetap menjadi dasar arena default.
3. Setup Windows tersedia di `server/native/README.md`. Jalankan frontend/backend sesudah prasyaratnya terpasang.
4. Pilih sumber **Simulator** dan login engineer. Di SCADA buka **Arena simulator**, pilih preset/custom lalu **Siapkan arena**. Tunggu LOADED.
5. Tetapkan RFID awal dan arah hadap, pilih Semi-Otomatis, lalu mulai eksplorasi pada panel **Eksplorasi & kondisi robot**. Robot memulai pengetahuan dari pengamatan UID awal; konfigurasi dunia tidak diberikan ke pengambil keputusan eksplorasi.
6. Setelah COMPLETED, tinjau pasangan UID–identitas–peran dan simpan draf. Terbitkan saat robot diam dan tanpa misi, dalam mode simulator pengganti `agv/1`, dengan AGV fisik offline. Tunggu konfirmasi pemuatan.
7. Pilih Otomatis dan jalankan work order. `PRODUK-STD` mengikuti urutan gudang bahan → proses bernomor → gudang jadi pada peta yang sudah dikonfirmasi.

## Pengujian dan batas

Hasil pengujian khusus gabungan ada di `validation/collab*.json` dan ringkasannya di `validation/KOLABORASI.md`. Pengujian backend memakai Mongo mock dan MQTT mock; pengujian Unity memakai probe diagnostik offline. Ini tidak menggantikan uji pengiriman langsung melalui broker dan MongoDB nyata.

Model AI fisik masih memerlukan data nyata. Tidak ada noise atau gangguan acak yang ditambahkan ke simulator. Generator memvalidasi graf terhubung, UID unik, panjang/geometri, jalur ortogonal dan persimpangan yang mempunyai node. Preset cabang/loop dan custom 8 node diuji dalam Unity; kombinasi custom lain diuji pada validasi generator dan memerlukan uji gerak untuk arena yang dipakai.

Pemeriksaan visual browser pada panel baru belum dilakukan dalam sesi ini. TypeScript, build frontend dan pengujian otomatis tetap dijalankan. Peringatan ukuran chunk dependensi serta penggunaan API FindObjectOfType lama masih tercatat terpisah dari error kompilasi.
