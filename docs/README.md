# Dokumen R&D AGV Kelompok 1

> Revisi 13 November 2026, dari snapshot 7 Oktober. File Markdown ini adalah sumber yang berlaku untuk folder `docs/` di repository. Halaman interaktif di claude.ai dan `dokumen-agv.html` masih versi 7 Oktober dan belum diperbarui.

| No | Dokumen | Isi |
|---|---|---|
| 01 | [Requirement](01-requirement.md) | Keputusan terbuka, scope, batasan, kebutuhan fungsional, performa, safety, lingkungan, interface, verifikasi; status persetujuan per butir |
| 02 | [Desain arena dan AGV](02-desain-arena-agv.md) | Peta grid 9 node, alternatif peta beserta ukurannya, konsep tata letak AGV tiga tampak, referensi desain |
| 03 | [Komponen](03-komponen.md) | Daftar material, fungsi, alternatif, kekurangan alternatif, kata kunci pencarian |
| 04 | [Elektronik](04-elektronik.md) | Diagram blok, alokasi pin F401, F103, dan ESP32, peta I²C, kanal arus, pemeriksa tegangan, DIP switch, rantai bumper, panduan diagram daya |
| 05 | [Kontrak protokol](05-kontrak-protokol.md) | Arsitektur, alur SCADA dan MES, enum, MQTT, REST/WebSocket, format dan sinkronisasi peta, MongoDB, KPI, frame serial |
| 06 | [Perilaku](06-perilaku.md) | Mode, state machine HP/STM32/ESP32, alur mission, halangan, startup, baterai, parameter |
| 07 | [Prosedur operasional](07-prosedur.md) | Peran, arti lampu, SOP-01 sampai SOP-12, respons alarm |
| 08 | [Struktur repository](08-struktur-repository.md) | Pohon folder monorepo dan fungsi tiap folder |
| 09 | [Timeline dan pembagian tugas](09-timeline-tugas.md) | Tenggat baru, gate, Gantt, paket tugas P0–P8, aturan potong scope, checkpoint |

Diagram ditulis sebagai blok kode `mermaid` dan rumus sebagai `$$ … $$`; keduanya tampil langsung di GitHub dan GitLab. Gambar ada di folder `assets/` dan mengikuti tema terang atau gelap sistem.

## Revisi 13 November 2026

### Keputusan yang dicatat

| Tanggal | Keputusan |
|---|---|
| 23 Okt | 151 butir requirement berstatus "Belum direview" sudah disetujui tim di luar dokumen. Di revisi ini statusnya diubah menjadi Disetujui |
| 23–28 Okt | STM32F401RET6 (sudah ada) menggantikan Black Pill F411; IR langsung ke ADC; Blue Pill F103 sebagai co-processor housekeeping; tanpa GPIO expander |
| 23–28 Okt | Charger: PSU 24 V 30 A + modul CC/CV 300 W (CV 14,4 V, CC 1,5–3 A); port charge di sisi beban shunt VBAT; motor dikunci saat charger tercolok |
| 26–30 Okt | Pengukuran arus: INA226 (VBAT) + 2× INA3221; LED status 8 buah lewat ULN2803; DIP switch 12 posisi; CD74HC4067 sebagai pemeriksa tegangan di F103, termasuk tegangan per sel |
| 13 Nov | Motor N20 (JGA12-N20) 6 V 71 rpm + encoder, roda Ø60 mm |
| 13 Nov | ToF hanya 3× VL53L0X di depan; sisi kiri dan kanan dijaga bumper micro switch |
| 13 Nov | Tidak memakai servo MG90S, PCA9685, VL53L0X radar samping, dan VL6180X |
| 13 Nov | Semua shunt R005 |
| 13 Nov | Dua XL4015: #1 rail motor VMOT_6V 6,0–6,5 V setelah relay, #2 +5V_AKT (OPEN-17 disetujui) |
| 13 Nov | Unity = data teoretis tanpa noise; AGV fisik = data nyata. Unity dijadikan digital twin bila sempat |

### Masih terbuka (Requirement, Bagian 0)

| ID | Pertanyaan |
|---|---|
| OPEN-18 | Massa total dan payload maksimum (usulan ≤ 2,5 kg dan 1 kg) |
| OPEN-19 | Kecepatan (usulan `v_max` 0,15, `v_edge` 0,12, `v_approach` 0,06, `v_manual_max` 0,10 m/s) |
| OPEN-20 | Bumper belakang dan identifikasi sisi bumper |
| OPEN-21 | Arus per motor lewat dua kanal INA3221 |

### Yang berubah per dokumen

- **01 Requirement:** OPEN-06, OPEN-07 diberi catatan keputusan; OPEN-17 sampai OPEN-21 baru. Butir yang isinya berubah (31 butir) berstatus "Perlu disetujui ulang", antara lain PR-01, PR-02, PR-12, PR-13, PR-27, FR-16, FR-50, SR-10, SR-16, SR-27, SR-30, SR-35, IF-04, IF-05, T2, T4–T6, N7–N9. Perhitungan PR-06, PR-13, PR-16, dan PR-28 diulang.
- **02 Desain:** massa, roda, bumper samping, tanpa radar dan VL6180X. Gambar konsep tiga tampak belum diperbarui.
- **03 Komponen:** ditulis ulang mengikuti daftar belanja 30 Oktober dan keputusan 13 November.
- **04 Elektronik:** ditulis ulang: alokasi pin F401, F103, ESP32 (draf, validasi di CubeMX), peta I²C baru, kanal arus, pemeriksa tegangan, DIP switch, rantai bumper. Gambar diagram blok belum diperbarui; diagram mermaid di dokumen menggantikannya.
- **05 Kontrak:** v1.1. State `CHARGING`, alarm `CHARGER_CONNECTED`, `BUMPER` dengan sisi, `TURN_AREA_BLOCKED` dihapus, `source` dan `power` di telemetry, topik simulator `sim/1`, KPI Performance dengan acuan tetap dan `null` untuk data kosong, frame serial F103.
- **06 Perilaku:** kecepatan, `CHARGING`, putar hanya di node, pengawasan F103 oleh ESP32.
- **07 Prosedur:** SOP-01 charger baru, E-stop saklar DPDT, uji bumper per sisi, batas payload, tabel alarm.
- **08 Repository:** firmware F401 dan F103, `unity-sim/`, `.gitignore` wajib.
- **09 Timeline:** tenggat ±23 November, gate baru G1′–G3′, jalur cadangan dengan Unity.

### Belum diperbarui

- `dokumen-agv.html` dan halaman interaktif di claude.ai (masih 7 Oktober).
- `assets/elektronik-diagram-blok.svg` dan `assets/konsep-agv-tiga-tampak.svg`.
- Alokasi pin belum divalidasi di STM32CubeMX. Di board F401, cek apakah PC6/PC7 tersambung ke tombol/LED onboard (dipakai untuk encoder kanan).
