# Hasil validasi 25 November 2026

| Pemeriksaan | Hasil |
|---|---|
| Backend pytest (MQTT_MOCK=1, USE_MONGOMOCK=1) | 50 lulus |
| Frontend node test | 8 lulus |
| Pemeriksaan TypeScript / build Vite | Lulus; peringatan ukuran chunk UI/chart |
| Unity kompilasi | 0 error |
| Scene Coba | Dibangun ulang, disimpan dan dibuka kembali; 0 missing script |
| Eksplorasi dari peta kosong | 3 kali awal + 1 sesudah perbaikan; 9 node, 12 edge, graph JSON identik |
| Durasi eksplorasi | 127566 FixedUpdate tick, termasuk 200 tick persiapan |
| Hasil setelah eksplorasi | Node A, pose valid, peta disimpan ke disk |
| Misi S6b A→C | 19,480 s; digest pose identik dengan baseline |
| Misi S6b A→E | 23,440 s; digest identik pada timeScale 2 dan 8 |
| Navigasi langsung | A→C 19,470 s; A→E 23,430 s; batas pengukuran tidak mencakup dua tick penutup misi |
| Bumper kiri dan kanan | LEFT/RIGHT, FAULT, alarm BUMPER |
| Peta yang sudah ditinjau | Handler penerimaan memuat v2; navigasi A→C/A→I dan siklus misi muat→antar→bongkar A→I selesai dengan pose valid |
| RFID tanpa marker arena | UID C tetap terbaca ketika C belum ada pada peta pengetahuan robot |

`empty-map-validation.json` memuat hasil tiga pengulangan dan `learned-map-example.json` memuat peta hasil penemuan. Peta arena dipakai untuk membandingkan hasil setelah uji, tidak diberikan ke pengambil keputusan eksplorasi. Satu pose awal tetap diperlukan sebagai acuan koordinat.

Probe geometri menonaktifkan AGVMqttBridge hanya pada sesi diagnostik dan menggantikan sinyal koneksi. Ini tidak menguji broker dan tidak menghapus interlock MQTT produksi. Mosquitto/MongoDB belum terpasang pada PC Unity; alur Unity → MQTT → backend → UI belum diuji langsung. Panel UI baru belum diperiksa secara visual di browser pada sesi ini.

`repair-validation.json` memuat pengulangan S6b, sedangkan `post-fix-exploration.json` merekam hasil pemetaan sesudah perbaikan sensor. Perbandingan terhadap baseline dilakukan dengan input/probe yang sama. Selisih 0,010 s berasal dari membandingkan jendela navigasi langsung dengan siklus misi yang memiliki dua tick penutup; pengulangan S6b menghasilkan digest pose identik. Kestabilan payload kini diperbarui pada tick fisika, sehingga LOADING tidak lagi menunggu frame render.

Tes backend baru memakai peta hasil probe untuk memeriksa peninjauan UID/peran, penolakan graf tidak lengkap/rusak, draf yang tidak mengubah peta aktif, PENDING yang menunggu hash ack, perlindungan simulator/fisik, serta penghilangan edge lama dari rute dan siaran aktif. Riwayat edge lama tetap disimpan.

Model ETA dan kondisi fisik belum dilatih. Tes pelatihan memakai fixture terisolasi untuk memeriksa prosedur evaluasi dan pemisahan sumber, bukan bukti akurasi pada AGV nyata. Acuan Performance tetap.
