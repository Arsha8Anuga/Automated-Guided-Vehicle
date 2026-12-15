# AGV / One — Frontend SCADA dan MES

Dashboard Vue 3 untuk proyek AGV Kelompok 1. Tema hitam, abu-abu, dan biru tersedia dalam dark mode dan light mode. Preferensi tema disimpan di browser.

## Memasang pembaruan

Salin folder `server/frontend` dari paket ini ke folder yang sama di proyek AGV. Setelah menimpa berkas, jalankan ulang instalasi dependensi, termasuk bila `node_modules` dari versi lama sudah ada:

```powershell
cd server/frontend
npm ci
npm run dev
```

Backend tetap dijalankan seperti sebelumnya pada port 8000. Frontend memakai port 5173, dengan proxy `/api` dan `/ws` menuju backend lokal. Skrip `start_server.ps1` proyek tetap dapat dipakai setelah `npm ci` selesai.

Untuk membangun hasil produksi:

```powershell
npm run build
npm run preview
```

`npm run preview` digunakan untuk memeriksa hasil build. Untuk operasional, reverse proxy harus meneruskan `/api` dan `/ws` ke backend. Autentikasi JWT, validasi perintah, dan sumber data tetap mengikuti server proyek.

## Komponen dan library

| Kebutuhan | Library | Versi terpasang |
|---|---|---|
| Framework | Vue | 3.5.45, masih dalam rentang Vue 3 proyek |
| Komponen, form, tabel, modal, drawer, switch, progress | Naive UI | 2.45.3 |
| Animasi halaman dan kartu | Motion for Vue (`motion-v`) | 2.13.0 |
| Grafik data aktual | ECharts / Vue ECharts | 6.1.0 / 8.3.2 |
| Peta interaktif, pan, zoom, edge selection | Vue Flow | 1.48.2 |
| Console log | xterm.js / FitAddon | 6.0.0 / 0.11.0 |
| Ikon | Lucide Vue | 1.77.0 |
| Font lokal | Fontsource Inter / JetBrains Mono | 5.3.0 |

Komponen antarmuka menggunakan library; CSS kustom mengatur tata letak, token warna, dan tampilan node/penanda AGV yang khusus untuk arena. Dependensi dan font dipaketkan melalui npm, tanpa CDN. `package-lock.json` menyimpan versi yang diuji.

Referensi dokumentasi: [Naive UI](https://www.naiveui.com/), [Motion for Vue](https://motion.dev/docs/vue), [Vue Flow](https://vueflow.dev/), [xterm.js](https://xtermjs.org/), [Vue ECharts](https://github.com/ecomfe/vue-echarts).

## SCADA

- Ringkasan kecepatan, baterai, muatan, dan alarm.
- Peta indoor menggunakan node, edge, dan koordinat dari peta aktif. Orientasi tetap 0° ke +X, +90° ke +Y. Posisi AGV hanya ditampilkan ketika `pose_valid` dan koordinatnya dilaporkan.
- Rute aktif biru, edge terblokir dibedakan dari jalur terbuka. Klik edge untuk melihat detail, memblokir, atau membuka jalur sesuai peran. Perubahan edge tetap berlaku pada arena bersama sesuai API proyek.
- Mulai/resume, pause, stop, keputusan saat semua jalur terhalang, konfirmasi loading/unloading, dan Auto-Station.
- Drawer pengaturan berisi set pose, antrean semi-otomatis, parameter O/S/A, serta diagnostik IR, encoder, IMU, tegangan sel, arus rail, dan firmware.
- Kontrol manual tetap memakai deadman 10 Hz. Melepas tombol, kehilangan fokus, menyembunyikan tab, berganti sumber/peran/mode, atau meninggalkan halaman menghentikan pengiriman gerak dan mengirim kecepatan nol ke sumber asal. Keyboard tidak mengambil alih input form, pilihan library, modal, atau console.

## Console AGV

Console adalah pembaca pesan AGV melalui WebSocket backend yang sudah ada. Console tidak menjalankan shell atau perintah terminal pada AGV.

Pesan yang ditampilkan meliputi `event`, `alarm`, `status`, `conn`, `supervisor`, `cmd_ack`, respons pengiriman perintah, dan ringkasan `telemetry`. Pesan `log` juga dapat ditampilkan jika backend kelak mengirim envelope tersebut; pembaruan ini tidak menambahkan topik MQTT baru atau penerusan stdout firmware.

- Filter level DEBUG/INFO/WARN/ERROR dan pencarian pesan/perangkat/payload.
- Jeda tampilan; penerimaan pesan di buffer tetap berjalan.
- Auto-scroll, tampilan JSON, bersihkan sesi lokal, dan unduh hasil filter sebagai NDJSON.
- Buffer maksimal 1000 entri **per sumber**, dan 180 sampel grafik per sumber.
- Ringkasan telemetri console dibatasi 1 Hz. Grafik memakai sampel yang diterima dari WebSocket, tanpa data buatan.
- Riwayat console hanya berlaku selama sesi halaman browser; memuat ulang halaman menghapus buffer. Menghapus buffer tidak menghapus catatan server.
- Karakter kontrol di payload dibersihkan sebelum dirender di terminal.

## MES

- Kartu OEE, unit selesai, work order aktif, dan laju produksi.
- Grafik waktu siklus aktual dibandingkan `theory_eta_s`, serta grafik energi misi yang selesai.
- Indeks OEE dan faktor Availability, Performance, Quality mengikuti nilai backend. Nilai `null` tampil sebagai `—`.
- Kartu stasiun A/C/G/I dan konfirmasi proses C/G.
- Buat draft/release work order, detail progres per unit dan langkah proses, pembatalan dengan konfirmasi, pengiriman langsung, pencarian, pagination, dan ekspor CSV.
- Data nyata dan simulasi dipisah. Respons fetch yang terlambat dari sumber sebelumnya tidak menimpa data sumber baru.

## Verifikasi

```powershell
npm test
npx vue-tsc --noEmit
npm run build
```

Delapan tes frontend mencakup pemisahan sumber, level log, kapasitas buffer, sanitasi terminal, sampel null, penolakan pesan socket lama, status pending tanpa perubahan state optimistis, penghentian manual ke sumber asal, dan race respons fetch.

Pengujian backend dari akar proyek:

```powershell
$env:MQTT_MOCK="1"
$env:USE_MONGOMOCK="1"
python -m pytest -q server/backend/tests
```

Hasil pembaruan: 8 tes frontend lulus, 24 tes backend lulus, pemeriksaan TypeScript dan build produksi lulus. Uji browser memakai backend terisolasi dengan MongoDB/MQTT mock: tema dark/light, telemetri, peta bergerak, console/pencarian, membuat draft, release work order, dan pergantian grafik. Simulator Unity serta AGV fisik tidak diubah atau diuji melalui paket UI ini.
