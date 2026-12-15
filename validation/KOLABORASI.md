# Validasi gabungan — 25 November 2026

Sumber: perubahan rekan pada `AGV Anugrah(2).zip`, digabung dengan integrasi eksplorasi/AI dan perbaikan terakhir. Berkas validasi lain yang tidak berawalan `collab` adalah catatan pengujian sebelum gabungan ini.

| Pemeriksaan | Hasil |
| --- | --- |
| Backend, Mongo mock dan MQTT mock | 65 tes lulus |
| Frontend | 8 tes lulus; TypeScript dan Vite build lulus |
| Kompilasi Unity | 0 error; peringatan API FindObjectOfType lama |
| Scene setelah builder, simpan dan buka ulang | 0 missing script, 9 node, 12 edge, dekor pabrik aktif |
| Preset cabang, eksplorasi dari UID awal | COMPLETED, 7 node / 6 edge; galat posisi maksimum 2,849 mm |
| Preset loop, eksplorasi dari UID awal | COMPLETED, 10 node / 13 edge; galat posisi maksimum 4,417 mm |
| Custom 8 node / 4 stasiun | COMPLETED, 8 node / 9 edge; galat posisi maksimum 4,397 mm |
| Generator custom | 98 kombinasi jumlah node/stasiun dan opsi loop lolos validasi |
| Produksi sebelum review | Misi dan navigasi ditolak dengan TERRAIN_REVIEW_REQUIRED |
| Dunia baru sebelum penetapan pose | pose_valid=false, ready=false |
| Custom setelah review dan pemuatan peta | Siklus C1→C8 (C1–C2–C5–C8), COMPLETED, 6.635 tick / 33,175 s |
| Baseline misi A→C, 0,12 m/s | 3.896 tick / 19,480 s; digest identik dengan C_BASE sebelum gabungan |
| Baseline misi A→E, 0,12 m/s | 4.688 tick / 23,440 s; digest identik dengan C_ROUTE_AE sebelum gabungan |
| Kontak bumper kiri | LEFT, FAULT, v=0 |
| Kontak bumper kanan | RIGHT, FAULT, v=0 |

Jumlah tick misi diukur oleh probe siklus misi S6b. Persiapan memakai tepat 200 tick FixedUpdate. Hasil 23,440 s adalah baseline proyek saat ini, bukan penggantian angka 23,970 s pada catatan tahap lama.

Perbandingan graf dan galat di berkas `collab*.json` dilakukan sesudah pengujian oleh pemeriksa. Pengendali eksplorasi tidak menerima adjacency atau identitas/peran dari graf tersebut; node yang belum ditinjau beridentitas N001 dan seterusnya, tipe junction dan peran kosong. Identitas stasiun baru dipetakan saat review. RFID, IR, encoder dan IMU tetap menjadi masukan eksplorasi.

Peninjauan API menguji autentikasi, pembatasan real/sim, ack dunia, eksplorasi, review, versi/hash aktivasi, pemulihan sesi, pemisahan dataset, graf invalid, dan set_pose pada ID arena baru. Perintah set_pose tetap pending sampai laporan AGV.

Uji Unity memakai probe offline Editor dan pemanggilan handler MQTT langsung; transport melalui Mosquitto nyata dan persistensi MongoDB nyata belum diuji. Tidak ada layanan tersebut yang dipasang atau diubah pada tahap ini. Pemeriksaan visual browser panel baru belum dilakukan. Model AI untuk robot fisik masih membutuhkan data nyata; keluaran tanpa data tidak dipresentasikan sebagai model terlatih.

Peringatan pengujian mencakup deprecation Starlette/httpx, kunci JWT pengembangan yang pendek, API Unity lama dan ukuran chunk frontend. Itu tetap perlu diperhatikan saat menyiapkan deployment; hasil lulus di atas tidak menyatakan lingkungan produksi siap.

Pengaturan Unity dan scene pada paket diambil dari proyek PC sesudah validasi, sehingga konversi Editor 6000.3.28f1 yang sudah berjalan dipertahankan. Cadangan berkas yang ditimpa ada di folder `AGVCollaborationBackup-20261125` pada PC.
