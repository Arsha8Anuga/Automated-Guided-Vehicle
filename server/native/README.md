# Setup langsung di Windows

1. Pasang **Eclipse Mosquitto Windows x64** dari <https://mosquitto.org/download/>. Pilih direktori standar `C:\Program Files\mosquitto`. Untuk skrip ini cukup binarinya; broker dijalankan sebagai proses biasa.
2. Pasang **MongoDB Community Server** Windows dari <https://www.mongodb.com/try/download/community>. Versi 7 atau 8 dapat dipakai dengan backend ini. Compass opsional. Service MongoDB boleh digunakan; skrip memakai service yang sudah aktif atau menjalankan `mongod.exe` ketika port belum terpakai.
3. Gunakan Node.js/npm dan uv yang tersedia saat setup MCP. Buka PowerShell pada root `docs-agv-kelompok1` lalu jalankan:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\server\native\Start-AGV-Native.ps1
```

`ExecutionPolicy Bypass` hanya berlaku untuk proses PowerShell ini, tidak mengubah kebijakan Windows secara permanen.

Untuk instalasi Mosquitto di direktori lain:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\server\native\Start-AGV-Native.ps1 -MosquittoDir 'D:\Tools\mosquitto'
```

Untuk menyalakan **broker saja** sesudah Mosquitto terpasang:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\server\native\Start-AGV-Native.ps1 -BrokerOnly
```

## Layanan dan akun

| Layanan | Alamat |
|---|---|
| MQTT | `127.0.0.1:1883` |
| MongoDB | `127.0.0.1:27017` |
| Backend | <http://127.0.0.1:8000/api/health> |
| Frontend | <http://localhost:5173> |

Skrip membuat **konfigurasi native terpisah** di `%LOCALAPPDATA%\AGVProject`, menyalin ACL proyek, dan memakai akun pengembangan yang sama: `backend/backend123`, `hp/hp123`, `esp32/esp32123`, `sim/sim123`. Password file yang sudah ada tidak ditimpa. Konfigurasi dan akun broker lama tidak diedit.

Jika port sudah aktif, skrip memakai layanan yang tersedia tanpa menghentikannya. Pastikan layanan itu memang layanan proyek AGV. Semua proses native ini lokal; tidak perlu port forwarding untuk Unity, backend dan browser pada PC yang sama.

Pada halaman health, pastikan `db_mode` adalah `mongo`, `mqtt_mode` adalah `broker` dan `mqtt_connected` bernilai `true`. Jangan mengumpulkan dataset pada database mock, karena data hilang saat restart.

## Memakai integrasi

1. Di UI, login `engineer1 / engineer123` dan pilih sumber **Simulator**.
2. Masuk Play Mode Unity. Pastikan status MQTT terhubung.
3. Set pose awal pada RFID yang nyata terbaca dan pilih **Semi-Otomatis**, tanpa muatan/misi/antrean.
4. Di SCADA, pilih **Mulai eksplorasi**. Grafik hasil belajar memakai ID `N001`, `N002`, dan seterusnya berdasarkan urutan penemuan UID.
5. Tunggu status **COMPLETED**. Tombol berhenti mengakhiri eksplorasi pada node. Interlock tetap dapat menghentikan robot lebih dahulu.
6. Di tabel **Tinjau identitas dan peran node**, pasangkan setiap UID ke identitas arena yang sesuai. Peran stasiun mengikuti identitas yang dipilih. Simpan draf hasil peninjauan, lalu terbitkan saat robot diam dan tanpa misi. Peta navigasi sebelumnya tetap dipakai sampai AGV mengonfirmasi versi dan hash peta baru. Peta bersama hanya dapat diaktifkan oleh simulator pengganti pada prefix `agv/1`; penerbitan ditolak jika AGV fisik online. Simulator pembanding `sim/1` tetap dapat menyimpan draf dan ekspor tanpa mengganti peta bersama. Sebelum berpindah ke AGV fisik, terbitkan peta dengan UID RFID fisik yang sudah ditinjau.
7. Untuk menjalankan work order, kembali ke mode **Otomatis**. MES memakai baseline ketika data pelatihan belum cukup. Prediksi tanggal selesai juga menunggu AGV online serta riwayat durasi proses stasiun.
8. Rekam minimal 30 misi selesai. Engineer dapat mengekspor dataset serta melatih/evaluasi regresi. Model hanya aktif jika MAE pada bagian data yang lebih baru lebih kecil dari baseline.
9. Untuk model kondisi, tinjau periode gerak normal terlebih dahulu, tandai rentangnya, lalu latih. Skor adalah penyimpangan dari kondisi normal yang dipelajari, bukan diagnosis kerusakan.

Model/data simulator selalu terpisah dari AGV fisik. Model yang dilatih pada simulator tidak digunakan untuk data fisik. Model STM32/Android dan data fisik tidak termasuk paket ini karena firmware/model terlatih belum tersedia.
