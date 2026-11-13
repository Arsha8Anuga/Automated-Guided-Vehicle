*Kelompok 1 · Rencana kerja · 7 Okt – ±23 Nov 2026 (revisi 13 Nov)*

# Timeline AGV Kelompok 1

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/57gbXuLbKxjkhZfvWuXp8B> (belum diperbarui). Kolom penanggung jawab diisi di halaman interaktif; pada snapshot ini belum ada nama yang tersimpan.

## Revisi 13 November: tenggat baru

Pada 9 November dosen menetapkan tenggat dua minggu, jadi demo sekitar **23 November** (pastikan tanggal pastinya). Yang terutama dinilai adalah **data yang tampil di MES**, bukan cara AGV dibangun. Minggu 7–8 rencana awal praktis hilang, sehingga aturan "G2 terlambat" di bawah berlaku sekarang: **semua butir "Sebaiknya" dicoret kecuali yang sudah jalan**, dan bonus tidak dikerjakan.

| Gate baru | Target | Kriteria lulus |
|---|---|---|
| G1′ · Min 16 Nov | Dasar hidup | Kontrak v1.1 di `contracts/`; perbaikan backend prioritas 1–5 (lihat `revisi-2026-11-13` di proyek); MES dan SCADA berjalan terhadap Unity dengan label `sim`; XL4015 #1 (`VMOT_6V`) disetel dan diukur; N20 bergerak di bench (T1, T5, T6 dasar) |
| G2′ · Kam 20 Nov | Satu mission nyata | Line following dan node di arena karton; satu mission MES → AGV → selesai end-to-end (S1) dengan data `real` di MES |
| G3′ · Sab 22 Nov | Gladi | Skenario demo lolos; data MES dari AGV fisik, dan bila belum stabil, dari Unity dengan label `sim` yang jelas |
| ±23 Nov | Demo | Kode dibekukan H-1 |

**Jalur cadangan:** bila AGV fisik belum siap di G2′, demo memakai Unity sebagai pengganti AGV (prefix `agv/1`, `source: "sim"`). Data simulasi tetap ditampilkan sebagai simulasi, bukan sebagai data produksi. Bila AGV fisik siap, tampilkan grafik waktu tempuh teori (Unity) lawan nyata per edge di MES.

Rencana delapan minggu di bawah dipertahankan sebagai catatan.

Delapan minggu dari rencana alat sampai demo, dibagi menjadi sembilan paket tugas. Isi penanggung jawab di setiap paket; satu orang boleh memegang beberapa paket selama bebannya tidak berat di minggu yang sama. Gate adalah titik cek: bila sebuah gate terlewat, scope dipotong menurut aturan di bagian bawah, bukan jam tidur.

## Gate

| Gate            | Target                    | Kriteria lulus                                                                                                         |
|-----------------|---------------------------|------------------------------------------------------------------------------------------------------------------------|
| G0 · Min 11 Okt | Rencana alat beres        | Semua dokumen disetujui, komponen wajib dipesan, repository dan kontrak v1 siap, simulator AGV bisa jalan.             |
| G1 · Min 1 Nov  | Fase 1 lulus              | T1–T8 dan C1–C5: AGV bergerak akurat dan aman dari laptop dan lewat HP. Backend dan SCADA berjalan terhadap simulator. |
| G2 · Min 15 Nov | Semua yang wajib berjalan | Fase 2 lulus dan mission MES → AGV → selesai berjalan end-to-end di arena (S1, S5, S8, S9, S10).                       |
| G3 · Min 22 Nov | Gladi pertama             | Skenario demo lengkap (S14) lolos; fitur "sebaiknya" sudah masuk atau sudah resmi dicoret.                             |
| Akhir Nov       | Demo                      | Kode dibekukan H-1. Minggu terakhir untuk perbaikan, bonus (bila G3 lolos), laporan, dan ekspor dokumen.               |

Pertemuan mata kuliah dua minggu sekali: tampilkan hasil gate terdekat. Checkpoint internal setiap minggu (usulan: Minggu malam, 30 menit) untuk mencocokkan progres dengan gate.

## Gantt

```mermaid
gantt
  dateFormat  YYYY-MM-DD
  axisFormat  %d %b
  todayMarker off
  section Rencana
  Dokumen, BOM, repo, kontrak v1      :done_r, 2026-10-07, 5d
  G0                                  :milestone, 2026-10-11, 0d
  section Hardware
  Uji sel, rakit pack, power           :hw1, 2026-10-12, 10d
  Base plate, bracket, caster          :hw2, 2026-10-12, 12d
  PCB kontrol dan sensor               :hw3, 2026-10-14, 14d
  Arena karton (pengembangan)          :hw4, 2026-10-26, 4d
  Casing, tray, load cell              :hw5, 2026-10-26, 12d
  Arena spanduk final                  :hw6, 2026-11-16, 4d
  section Firmware
  Motor, encoder, PID di devboard      :fw1, 2026-10-12, 10d
  Frame serial, timeout, safety        :fw2, 2026-10-19, 10d
  Sensor halangan, IR, RFID, load cell :fw3, 2026-10-26, 14d
  section HP agent
  Skeleton, serial, MQTT               :hp1, 2026-10-12, 10d
  Routing, state machine (simulator)   :hp2, 2026-10-22, 14d
  Di AGV nyata                         :hp3, 2026-11-02, 14d
  section Server
  Simulator AGV                        :sv0, 2026-10-07, 8d
  Backend, bridge, WebSocket           :sv1, 2026-10-12, 14d
  SCADA                                :sv2, 2026-10-14, 21d
  MES, dispatcher, KPI                 :sv3, 2026-10-19, 21d
  section Pengujian
  Fase 1 (T, C, M)                     :ts1, 2026-10-24, 9d
  G1                                   :milestone, 2026-11-01, 0d
  Fase 2 (N)                           :ts2, 2026-11-02, 10d
  Integrasi dan S1                     :ts3, 2026-11-09, 7d
  G2                                   :milestone, 2026-11-15, 0d
  Fitur sebaiknya, uji sistem          :ts4, 2026-11-16, 7d
  G3 gladi                             :milestone, 2026-11-22, 0d
  Buffer, bonus, laporan, demo         :ts5, 2026-11-23, 8d
  
```

## Paket tugas

Angka di kolom M1–M8 adalah beban paket di minggu itu. Nama penanggung jawab diisi di halaman interaktif.

| Paket | Isi                                                                                                | Penanggung jawab | M1  | M2  | M3  | M4  | M5  | M6  | M7  | M8  |
|-------|----------------------------------------------------------------------------------------------------|------------------|-----|-----|-----|-----|-----|-----|-----|-----|
| P0    | Lead: arsitektur, kontrak, review, integrasi, keputusan gate                                       | —                | 3   | 2   | 2   | 2   | 2   | 3   | 3   | 2   |
| P1    | Mekanik dan arena: base plate, bracket 3D print, caster pegas, casing kardus, tray, arena          | —                | 1   | 3   | 2   | 3   | 1   | 1   | 2   | –   |
| P2    | Daya dan wiring: uji sel, pack, BMS, fuse, relay E-stop, rail, DIP-MOSFET, diagram daya            | —                | 2   | 3   | 3   | 1   | –   | –   | –   | –   |
| P3    | Elektronik dan PCB dot matrix: board kontrol, board sensor, konektor, level shifter, rantai enable | —                | 1   | 2   | 3   | 3   | 1   | –   | –   | –   |
| P4    | Firmware STM32 dan ESP32: motor, PID, encoder, frame, timeout, sensor, alarm                       | —                | 1   | 3   | 3   | 3   | 3   | 2   | 1   | 1   |
| P5    | HP agent: state machine, routing, mission, MQTT, serial, deploy                                    | —                | 1   | 2   | 2   | 3   | 3   | 3   | 2   | 1   |
| P6    | Simulator AGV dan backend: FastAPI, MongoDB, bridge MQTT, WebSocket, dispatcher, KPI               | —                | 3   | 3   | 2   | 2   | 2   | 2   | 2   | 1   |
| P7    | Frontend Vue: SCADA (peta, kontrol, alarm) dan MES (work order, antrean, KPI)                      | —                | –   | 2   | 3   | 3   | 3   | 2   | 2   | 1   |
| P8    | Uji, dokumentasi, laporan: prosedur tes, log, traceability, ekspor HTML/MD, slide demo             | —                | 1   | –   | 1   | 3   | 2   | 2   | 3   | 3   |

Angka = beban per minggu: 3 berat (fokus utama minggu itu), 2 sedang, 1 ringan, – tidak ada. M1 = 7–11 Okt, M2 = 12–18 Okt, M3 = 19–25 Okt, M4 = 26 Okt–1 Nov, M5 = 2–8 Nov, M6 = 9–15 Nov, M7 = 16–22 Nov, M8 = 23–30 Nov.

## Jalur kritis

1.  Komponen datang (target M2 awal). Pesan hari ini juga untuk yang wajib.
2.  Pack baterai dan motor terpasang → firmware motor di AGV → **G1**.
3.  Arena + IR + RFID → line following dan node → HP agent di AGV nyata → **G2**.

Jalur software (simulator, backend, SCADA, MES) **tidak** di jalur kritis selama kontrak dipatuhi; ia berjalan paralel terhadap simulator dan baru bertemu hardware di M6.

## Aturan bila gate terlewat

- **G1 terlambat lebih dari 3 hari:** coret semua bonus; Semi-Auto dan reroute otomatis turun ke "bila sempat".
- **G2 terlambat:** coret semua "sebaiknya" kecuali yang sudah jalan; minggu 7 hanya untuk menstabilkan yang wajib.
- **G3 gagal:** tidak ada fitur baru sama sekali; minggu 8 hanya perbaikan dan gladi ulang.
- Keputusan memotong scope diambil di checkpoint mingguan dan dicatat di `docs/decisions/`.

## Saran penumpukan (5 orang)

- **Lead:** P0 + inti safety firmware di P4 + review P5.
- **Hardware:** P1 + P2, lalu P8 mulai M5.
- **Elektronik/firmware:** P3 + P4 (driver dan sensor).
- **Software 1:** P5 + simulator + backend.
- **Software 2:** frontend P7, lalu P8 dokumentasi.

Dengan 4 orang: gabungkan P1+P2+P3 ke satu orang di M2–M4 dengan bantuan lead, dan pindahkan P8 ke software 2.

## Checkpoint mingguan (30 menit)

1.  Status setiap paket terhadap gate berikutnya: hijau, kuning, merah.
2.  Hambatan yang butuh orang lain (contoh: firmware menunggu PCB).
3.  Keputusan scope bila ada paket merah.
4.  Perbarui isian penanggung jawab bila ada pemindahan tugas.
