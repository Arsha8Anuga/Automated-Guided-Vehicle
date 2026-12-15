# AGENTS.md — AGV Kelompok 1

Panduan untuk agen AI (Codex, Claude Code, dll.) yang bekerja di repo ini. Baca seluruh file ini sebelum mengubah apa pun.

## Proyek

AGV (Automated Guided Vehicle) tugas kelompok, terintegrasi dengan MES dan SCADA. Tenggat demo ±23 November 2026. Yang dinilai dosen terutama **data yang tampil di MES**.

| Folder | Isi |
|---|---|
| `contracts/` | Sumber kebenaran tunggal: enum, parameter, topik MQTT, peta. Salinan identik wajib ada di `unity-sim/Assets/StreamingAssets/contracts/` |
| `firmware/` | Source code firmware (`esp32-watchdog/`, `stm32f401/`, `stm32f103/`) dan bootloader Stage 0/1 (`bootloader/`) |
| `hardware/` | Skematik KiCad (`schematics/`) dan layout perfboard JSON (`perfboard/`) |
| `unity-sim/` | Simulator Unity 6 (ProjectSettings: 6000.3.28f1). Salinan kontrak ada di `unity-sim/Assets/StreamingAssets/contracts/` |
| `server/backend/` | FastAPI + MongoDB + MQTT (MES dan SCADA). Tes di `server/backend/tests/` |
| `server/frontend/` | Vue 3 + TypeScript + Tailwind (dasbor SCADA dan MES) |
| `server/infra/` | docker-compose, Mosquitto (ACL dan akun) |
| `server/native/` | Peluncur native Windows (`Start-AGV-Native.ps1`) |
| `tools/agv-link/` | Utilitas flash/provisioning via A33 + FlashBridge dan host unit test (`scripts/`, `tests/`) |
| `validation/` | Hasil uji kolaborasi, peta penemuan, dan catatan validasi (`validation/KOLABORASI.md`) |
| `docs/` | Dokumen R&D revisi (`docs/revisi-2026-11-13.md`), catatan integrasi/kolaborasi, panduan uji fisik (`docs/panduan-uji-jalan-fisik.md`), dan `docs/diagnostics/` |
| `docs/spesifikasi-simulator-v2.md` | **Pekerjaan Unity:** model 3D (base 300 × 200 mm), rantai IR → PID → motor → encoder, dan rencana ML. Baca sebelum mengubah simulator |

Bahasa: komentar, teks UI, dan dokumen dalam Bahasa Indonesia. Pertahankan gaya itu.

## Keputusan final (jangan diubah tanpa persetujuan tim)

- **Motor:** N20 (JGA12-N20) 6 V 71 rpm + encoder, roda **Ø60 mm** (`wheelDiameterM` = 0.060). Rail motor 6,0–6,5 V dari XL4015 terpisah, jadi **tidak ada** parameter `pwm_duty_max`.
- **Geometri (17 Nov):** `wheelTrackM` = 0.216 m (TODO: ganti dengan hasil ukur sasis), `ir_offset_cm` = 10 cm, lebar zona bumper = 252 mm.
- **Render pipeline:** URP 17.0.4.
- **Kecepatan:** `v_max` 0.15, `v_edge` 0.12, `v_approach` 0.06, `v_manual_max` 0.10 m/s. Kecepatan putar 0.5 rad/s. Waktu teori per edge 100 cm ≈ 8,3 s.
- **Sensor:** 3 VL53L0X **hanya di depan**. Bumper micro switch **depan, kiri, kanan** (tidak ada bumper belakang; OPEN-20 masih terbuka). **Tidak ada** servo radar, PCA9685, VL6180X, atau sensor batas tray. HC-SR04P ada pada AGV fisik sebagai interlock lokal F103; tidak masuk telemetri dan tidak disimulasikan.
- **Alarm:** `BUMPER` membawa `data.side` ∈ `FRONT`/`LEFT`/`RIGHT`/`UNKNOWN`. `TURN_AREA_BLOCKED` dihapus. `TRAY_LIMIT` deprecated. State `CHARGING` dan alarm `CHARGER_CONNECTED` ada di kontrak.
- **Payload maksimum:** 1000 g (usulan OPEN-18, dipakai sebagai default).
- **Unity = acuan teoretis TANPA noise.** AGV fisik = data nyata. Jangan pernah menambahkan noise, selip, atau gangguan acak ke simulator.
- **Identitas data:** setiap pesan membawa `source`: `"real"` atau `"sim"`. Backend memisahkan data per `source` dan tidak pernah mencampurnya di KPI.
- **Topik dan akun broker:**
  - Unity menggantikan AGV yang belum ada → prefix `agv/1`, akun `hp`/`hp123`.
  - Unity sebagai pembanding saat AGV fisik jalan → prefix `sim/1`, akun `sim`/`sim123`.
  - `AGVMqttBridge.Awake()` otomatis memakai `hp` bila prefix bukan `sim/` dan akun masih bawaan. Jangan hapus logika ini; tanpa itu broker menolak publish secara diam-diam.
- **Semua shunt R005** (relevan untuk resolusi arus di telemetri: kirim `rails_a` dengan 0.01 A).

## Aturan yang tidak boleh dilanggar

1. **Status AGV hanya dari AGV.** Backend tidak boleh mengubah `state`, `mode`, `pose_valid`, atau `ready` sebelum AGV mengirim ack/status. Perintah dicatat `pending`.
2. **`start` tidak pernah membuat pose valid.** Pose hanya valid lewat `set_pose` atau RFID node.
3. **KPI kosong = `null`**, bukan 1.0. Acuan Performance adalah waktu **teori tetap**, bukan ETA yang dikalibrasi EWMA dari waktu aktual.
4. **Kedua salinan kontrak harus identik.** Setiap perubahan di `contracts/` disalin ke `unity-sim/Assets/StreamingAssets/contracts/`, dan sebaliknya.
5. **Jangan commit** `unity-sim/Library/`, `Logs/`, `Temp/`, `UserSettings/`, `node_modules/`, `dist/`, `__pycache__/` (lihat `.gitignore`).
6. Perubahan sekecil mungkin. Jangan menulis ulang modul utuh atau memformat ulang kode yang tidak disentuh.

## Verifikasi (wajib sebelum menyatakan selesai)

**Backend** (23 tes lulus, 0 xfail per 17 Nov 2026):

```
MQTT_MOCK=1 USE_MONGOMOCK=1 python -m pytest -q server/backend/tests
```

**Frontend:**

```
cd server/frontend && npm install && npx vue-tsc --noEmit && npm run build
```

Catatan: `server/frontend/dist/` adalah build lama dan tidak cocok dengan backend baru. Build ulang sebelum dipakai.

**Unity (terverifikasi 17 Nov 2026):** kompilasi 0 error; scene dibangun ulang dan disimpan. `set_pose` menghasilkan ready, A→C berjalan 0.12 m/s, LED URP beremisi, bumper kiri/kanan mengirim sisi yang benar. S6b: A→C 19.480 s, A→E 23.440 s (tanpa load/unload), belok 90° 3.960 s, 180° 7.095 s. Ulangan A→E identik.

- **Determinisme uji:** misi dimulai tepat N = 200 tick FixedUpdate setelah `set_pose`; jangan memakai penantian berbasis waktu frame.
- **Catatan terbuka estimator bias IMU:** residual koreksi heading dibagi interval sejak koreksi sebelumnya, termasuk waktu diam. Di simulator, residual pertama (~0,06°) berasal dari resolusi array IR, bukan bias gyro. Gerbang koreksi perlu disetel ulang memakai data AGV fisik (lihat spesifikasi simulator v2, S5).

Langkah verifikasi ulang:

1. Buka proyek di Unity 6000.3.28f1 sesuai ProjectSettings, tunggu kompilasi, dan baca **semua** error dan warning di Console. Perbaiki error kompilasi lebih dulu sebelum fitur apa pun.
2. Jalankan ulang `AGVSceneBuilder` dari menu Editor lalu simpan `Coba.unity` agar geometri terbaru terserialisasi ke scene.
3. Masuk Play Mode dan cek:
   - AGV `ready` setelah `set_pose`.
   - Mission A→C berjalan dengan kecepatan 0.12 m/s.
   - Obstacle samping memicu `BUMPER` dengan sisi yang benar.

Bila tersedia MCP Unity (paket resmi Unity AI Assistant, atau komunitas seperti CoplayDev `unity-mcp` / CoderGamester `mcp-unity`), gunakan untuk membaca Console, menjalankan Test Runner, dan memeriksa hierarchy, alih-alih menebak.

## Perubahan 13 November (sudah dikerjakan)

Detail lengkap ada di `README.md` bagian "Perubahan 13 Nov". Ringkasnya:

- **Unity:**
  - Roda 0.060 dan kecepatan dari parameter.
  - Bumper depan/kiri/kanan; radar putar dihapus.
  - Prefix dan akun bisa diatur; `source: "sim"`.
  - ±18 bug state machine, kinematika, MQTT, dan pemuatan peta.
- **Backend:**
  - Jalan pintas password dihapus.
  - KPI `null` dan acuan Performance tetap.
  - Tidak ada state optimistis.
  - Data dipisah per `source`.
  - `JWT_SECRET` dari env, token di `/ws`, CORS dari env, `/api/health`.
  - Cek `sha256` di map ack.
- **Infra:** ACL Mosquitto diperbaiki; akun `sim` ditambahkan.
- **Frontend:** KPI `null`, pilihan real/sim dengan badge "DATA SIMULASI", token di WebSocket.

## Masih terbuka (tanyakan tim, jangan diputuskan sendiri)

| Topik | Pertanyaan |
|---|---|
| OPEN-18 | Massa total dan payload maksimum (usulan ≤ 2,5 kg dan 1 kg) |
| OPEN-20 | Bumper belakang; AGV boleh mundur 5 cm |
| OPEN-21 | Arus per motor (dua kanal INA3221) |
| `stop` | Sekarang bisa dilanjutkan dengan `resume`; dokumen menyebut `stop` membatalkan gerak. Perlu keputusan tim |
| `wheelTrackM` | 0.216 m; TODO ganti dengan hasil ukur sasis |
| Baterai di Unity | Model arus 0.8 A diam / 2.2 A jalan belum sesuai N20 (TODO) |
| Rute B→D | Tie-break melewati stasiun A (temuan 23 Okt) belum diselesaikan |

## Gaya kerja yang diharapkan

- Jelaskan setiap bug yang diperbaiki dalam satu baris: file dan alasannya.
- Jangan mengarang fakta hardware di luar dokumen ini dan `docs/`.
- Bila spesifikasi bertentangan dengan kode, ikuti `contracts/` dan `docs/05-kontrak-protokol.md`, lalu laporkan pertentangannya.
