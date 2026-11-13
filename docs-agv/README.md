# Dokumen R&D AGV Kelompok 1

> Snapshot 7 Oktober 2026. Sumber utama tetap halaman interaktif di claude.ai; file Markdown ini adalah ekspor untuk folder `docs/` di repository.

| No | Dokumen | Isi |
|---|---|---|
| 01 | [Requirement](01-requirement.md) | Keputusan terbuka, scope, batasan, kebutuhan fungsional, performa, safety, lingkungan, interface, verifikasi; status persetujuan per butir |
| 02 | [Desain arena dan AGV](02-desain-arena-agv.md) | Peta grid 9 node, alternatif peta beserta ukurannya, konsep tata letak AGV tiga tampak, referensi desain |
| 03 | [Komponen](03-komponen.md) | Daftar material, fungsi, alternatif, kekurangan alternatif, kata kunci pencarian |
| 04 | [Elektronik](04-elektronik.md) | Diagram blok, alokasi pin STM32 dan ESP32, peta I²C, kanal mux, panduan diagram daya dan wiring |
| 05 | [Kontrak protokol](05-kontrak-protokol.md) | Arsitektur, alur SCADA dan MES, enum, MQTT, REST/WebSocket, format dan sinkronisasi peta, MongoDB, KPI, frame serial |
| 06 | [Perilaku](06-perilaku.md) | Mode, state machine HP/STM32/ESP32, alur mission, halangan, startup, baterai, parameter |
| 07 | [Prosedur operasional](07-prosedur.md) | Peran, arti lampu, SOP-01 sampai SOP-12, respons alarm |
| 08 | [Struktur repository](08-struktur-repository.md) | Pohon folder monorepo dan fungsi tiap folder |
| 09 | [Timeline dan pembagian tugas](09-timeline-tugas.md) | Gate, Gantt, paket tugas P0–P8, aturan potong scope, checkpoint |

Diagram ditulis sebagai blok kode `mermaid` dan rumus sebagai `$$ … $$`; keduanya tampil langsung di GitHub dan GitLab. Gambar ada di folder `assets/` dan mengikuti tema terang atau gelap sistem.
