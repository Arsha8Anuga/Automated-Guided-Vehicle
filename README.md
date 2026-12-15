> Versi gabungan 25 November 2026: baca [catatan kolaborasi](docs/catatan-kolaborasi-2026-11-25.md) dan [catatan integrasi](docs/catatan-integrasi-2026-11-25.md) untuk fitur arena baru, alur pemetaan, dan hasil uji.

# AGV Kelompok 1 — Monorepo Digital Twin, SCADA & MES

Monorepo ini menyimpan seluruh **kontrak protokol (Single Source of Truth)**, **firmware mikrokontroler** (ESP32-S3, STM32F401, STM32F103, bootloader Stage 0/1), desain **hardware** (skematik KiCad & layout perfboard), simulator **Unity 3D Digital Twin**, layanan **Server (FastAPI + MongoDB + Mosquitto MQTT)**, antarmuka **Vue 3 SCADA/MES**, serta kakas deployment dan pengujian untuk sistem **Automated Guided Vehicle (AGV) Kelompok 1**.

---

## 1. Arsitektur Sistem

Sistem dirancang dengan pemisahan tanggung jawab berlapis. **Frontend tidak pernah terhubung langsung ke broker MQTT** (IF-15); seluruh autentikasi, validasi perintah berdasarkan mode/state/kelas parameter, dan pencatatan audit terpusat di backend FastAPI.

```mermaid
flowchart LR
  subgraph SIM["AGV / Digital Twin Layer"]
    UNITY["Unity 3D Digital Twin<br>(HP Agent + ESP32 + STM32 Sim)"]
  end

  subgraph INFRA["Broker & Data Layer"]
    MQ["Mosquitto MQTT Broker"]
    DB[("MongoDB")]
    RD[("Redis (Opsional)")]
  end

  subgraph BACKEND["FastAPI Backend"]
    BR["MQTT Bridge"]
    MES["Modul MES<br>(WO, FIFO Queue, ETA, OEE)"]
    SCADA["Modul SCADA<br>(Command Validator, Edge & Map Sync)"]
    WS["WebSocket Hub (/ws)"]
  end

  subgraph FRONTEND["Browser Client"]
    UI_SCADA["Vue 3 · Halaman SCADA"]
    UI_MES["Vue 3 · Halaman MES"]
  end

  UNITY <-->|"MQTT (14 Topik, QoS 0/1; prefix agv/1 atau sim/1)"| MQ
  MQ <--> BR
  BR <--> MES
  BR <--> SCADA
  MES <--> DB
  SCADA <--> DB
  SCADA -.-> RD
  MES --> WS
  SCADA --> WS
  WS -->|"WebSocket Push (≤ 5 Hz)"| UI_SCADA
  WS -->|"WebSocket Push"| UI_MES
  UI_SCADA -->|"REST /api/*"| SCADA
  UI_MES -->|"REST /api/mes/*"| MES
```

### Peran Tiap Komponen
1. **Unity 3D Digital Twin (`unity-sim/`)**: Mensimulasikan fisika AGV differential drive (jejak ≤ 300 × 300 mm), sensor garis IR, pembaca RFID di 9 node, deteksi halangan ToF/ultrasonik, load cell payload, serta tiga state machine berlapis (**HP Agent**, **STM32**, dan **ESP32 Supervisor**) yang berkomunikasi penuh lewat kontrak MQTT.
2. **Mosquitto MQTT Broker (`server/infra/`)**: Menjembatani komunikasi asinkron 14 topik antara AGV/Simulator dan Backend dengan dukungan QoS 0/1, retained message (`agv/1/status`, `arena/edges`, `arena/map`), serta Last Will and Testament (`agv/1/conn/hp`, `agv/1/conn/esp`).
3. **FastAPI + MongoDB (`server/backend/`)**:
   - **Modul SCADA**: Menyimpan snapshot real-time AGV, mengelola siklus hidup alarm, menyinkronkan versi peta (`arena/map`) & blokir edge (`arena/edges`), memvalidasi perintah operator/engineer, dan mencatat `audit_log`.
   - **Modul MES**: Mengelola template proses (`PRODUK-STD`: `A -> C -> G -> I`), Work Order (WO), antrean mission FIFO, estimasi waktu tiba (ETA) dengan kalibrasi EWMA, serta perhitungan KPI dan OEE ($A \times P \times Q$).
4. **Vue 3 SCADA/MES (`server/frontend/`)**: Aplikasi web reaktif berbasis REST API (`/api`) dan WebSocket (`/ws`) untuk visualisasi peta live Grid 3×3, panel telemetri, kontrol mode (`AUTO`, `SEMI_AUTO`, `MANUAL`, `MAINTENANCE`), manajemen Work Order, dan dasbor OEE.

---

## 2. Struktur Direktori Monorepo

```text
docs-agv-kelompok1/
├── README.md
├── AGENTS.md
├── contracts/                  # Single Source of Truth (SSoT) seluruh antarmuka
│   ├── enums/                  # Mode, state, status mission/WO, alarm, command
│   ├── maps/                   # Peta arena (map_v1.json, map_v2.json)
│   ├── mqtt/                   # Kontrak topik MQTT beserta arah, QoS, retain, payload
│   └── params/                 # Parameter perilaku (kelas O, S, A) beserta default
├── firmware/                   # Source code firmware & bootloader AGV fisik
│   ├── esp32-watchdog/         # ESP32-S3 Watchdog, USB CDC↔UART FlashBridge & Wi-Fi sync
│   ├── stm32f401/              # STM32F401RET6 kendali gerak IR-PID, ToF, encoder, RFID
│   ├── stm32f103/              # STM32F103C6T6 co-processor housekeeping
│   └── bootloader/             # Bootloader Stage 0/Stage 1, RAM2 recovery & docs desain
├── hardware/                   # Desain perangkat keras
│   ├── schematics/             # Proyek KiCad (AGV_MES, AGV_MES_skematik, Custom Symbols)
│   └── perfboard/              # Layout JSON perakitan papan perfboard (Board A–D, Strip IR)
├── server/
│   ├── backend/                # FastAPI (MQTT bridge, REST API, WebSocket hub, MES & SCADA)
│   ├── frontend/               # Vue 3 + TypeScript + Tailwind (Halaman SCADA & MES)
│   ├── infra/                  # Docker Compose (Mosquitto, MongoDB, Redis) & ACL broker
│   └── native/                 # Skrip peluncur native Windows (Start-AGV-Native.ps1)
├── unity-sim/                  # Proyek Unity 3D Digital Twin AGV & Arena
├── tools/
│   ├── agv-link/               # Utilitas flash/provisioning Termux/A33 & host unit test
│   └── codegen/                # Generator kode kontrak
├── tests/                      # Pengujian bertahap dan matriks ketertelusuran (VER-05)
├── validation/                 # Hasil uji validasi integrasi & kolaborasi
└── docs/                       # Dokumentasi R&D, panduan uji jalan, dan catatan diagnostik
```

### Setup Firmware (`firmware/esp32-watchdog/Config.h`)

Sebelum membuild `AGV_ESP32_Watchdog.ino`, sesuaikan `kServerUrl` dan `kDeviceToken` di `firmware/esp32-watchdog/Config.h` (gunakan `Config.example.h` sebagai acuan) tanpa meng-commit kredensial ke Git. Pertahankan `kF401FlashTxIsolated = false` dan `kF401DriveTxIsolated = false` hingga jalur `TXD CH340` pada papan fisik dipastikan terisolasi dari `PA10`.

---

## 3. Aturan Kontrak & Tata Kelola Repository

- **Single Source of Truth (`contracts/`)**: Dilarang mendefinisikan ulang nilai enum, struktur peta, daftar topik MQTT, atau nilai default parameter secara hardcode di luar `contracts/`. Setiap perubahan kontrak wajib memperbarui versi kontrak dan diikuti pembaruan di seluruh konsumen.
- **Sinkronisasi Peta & Edge**: Backend adalah pemilik tunggal `arena/map` dan `arena/edges`. AGV wajib memvalidasi `map_version` sebelum menerima mission baru (IF-21).
- **Idempotensi Perintah**: Setiap perintah pada `agv/1/cmd` membawa `cmd_id` unik; perintah dengan `cmd_id` duplikat tidak dieksekusi ulang (IF-22).
- **Bukti Pengujian**: File video pengujian tidak disimpan di dalam Git; simpan di penyimpanan eksternal dan cantumkan tautannya pada log di `tests/`.

---

## 4. Kontrak v1.1 dan Pemisahan Data Nyata / Simulasi

Kontrak di `contracts/` sekarang **versi 1.1.0** (salinan identik ada di `unity-sim/Assets/StreamingAssets/contracts/`; keduanya wajib diubah bersamaan).

- **Sumber data (`source`)**: setiap pesan dan setiap dokumen yang disimpan backend (telemetry, event, alarm, log state, mission, Work Order) membawa `source` = `"real"` (AGV fisik) atau `"sim"` (simulator Unity). KPI dihitung per `source` dan **tidak pernah dicampur**.
- **Prefix topik simulator**: `agv/1/...` saat Unity menggantikan AGV fisik yang belum ada, `sim/1/...` saat AGV fisik juga berjalan. Backend berlangganan keduanya. Pesan dianggap `sim` bila topiknya berprefix `sim/1` **atau** payload-nya membawa `"source": "sim"`.
- **Akun broker**: `backend`, `hp`, `esp32`, dan `sim` (`sim123`). ACL: `sim` hanya boleh baca-tulis di `sim/#` dan baca `arena/#`. Akibatnya, Unity dengan akun `sim` harus memakai prefix `sim/1`; untuk menggantikan AGV fisik di `agv/1`, pakai akun `hp`. Prefix dan akun diatur di komponen `AGVMqttBridge` (field `topicPrefix`, `mqttUsername`, `mqttPassword`).
- **Arena bersama**: blokir edge (`arena/edges`), aktivasi peta, dan draf peta hanya diubah oleh pesan di prefix `agv/1`. Simulator di `sim/1` tidak bisa memblokir edge atau mengganti peta AGV fisik.
- **Snapshot AGV = laporan AGV**: backend tidak lagi mengubah state/mode/`ready`/`pose_valid` saat perintah dikirim. Perintah dicatat `pending` sampai `cmd/ack`; tampilan berubah setelah AGV mengirim `status`/`telemetry`. Sebelum ada pesan, snapshot berstatus `UNKNOWN`/offline dengan nilai terukur `null`.

### API yang berubah

| Endpoint | Perubahan |
|---|---|
| `GET /api/health` | Baru, tanpa autentikasi. Berisi `db_mode` (`"mongo"` / `"mock"`), `mqtt_mode`, `mqtt_connected`, `contract_version`. `db_mode: "mock"` berarti data hanya di memori dan hilang saat restart. |
| `GET /api/agv/1` | AGV nyata. Simulator: `GET /api/agv/1?source=sim`. |
| `POST /api/agv/1/commands?source=real\|sim` | Balasan berstatus `pending` (bukan `accepted`); tidak lagi berisi `dispatched_mission_id`. |
| `GET /api/alarms`, `/api/mes/missions`, `/api/mes/work-orders`, `/api/mes/kpi`, `/api/mes/insights`, `/api/map/sync-status` | Menerima `?source=real\|sim` (default `real`). |
| `POST /api/mes/work-orders`, `POST /api/mes/missions` | Body menerima `source` (default `real`); `payload_max_g` default 1000 g (usulan OPEN-18). |
| `GET /api/mes/kpi` | `availability`, `performance`, `quality`, `oee`, `utilization` bernilai `null` bila belum ada data. Performance memakai ETA teori tetap (`theory_eta_s`), bukan ETA EWMA. |
| `WS /ws` | Wajib `?token=<jwt>`; opsional `&source=real\|sim` untuk isi `snapshot` pertama. Pesan siaran membawa `data.source`. |
| Dokumen alarm | `source` = sumber data (`real`/`sim`); komponen pengirim pindah ke field `origin`. |

---

## 5. Menjalankan dan Variabel Environment

### Peluncuran Cepat (Windows)

- **Via Docker (`start_server.ps1` / `start_server.bat`)**: menjalankan Mosquitto + MongoDB via `server/infra/docker-compose.yml`, menyiapkan `.venv` backend pada port `8000`, dan menjalankan frontend Vite pada port `5173`.
- **Tanpa Docker (`server/native/Start-AGV-Native.ps1`)**: baca [server/native/README.md](server/native/README.md) untuk menjalankan Mosquitto dan MongoDB Community Windows secara native.

```bash
# Infrastruktur (Mosquitto + MongoDB)
cd server/infra && docker compose up -d

# Backend
cd server/backend && pip install -r requirements.txt
JWT_SECRET="ganti-dengan-rahasia-panjang" uvicorn main:app --host 0.0.0.0 --port 8000

# Frontend
cd server/frontend && npm install && npm run dev

# Uji backend (tanpa broker/MongoDB)
MQTT_MOCK=1 USE_MONGOMOCK=1 python -m pytest -q server/backend/tests

# Uji frontend & typecheck
cd server/frontend && npm test && npx vue-tsc --noEmit
```

| Variabel | Default | Keterangan |
|---|---|---|
| `JWT_SECRET` | *(tidak ada)* | Rahasia tanda tangan JWT. Bila kosong, backend membuat rahasia acak per proses dan mencatat peringatan; semua token tidak berlaku setelah restart. |
| `JWT_EXPIRE_SECONDS` | `86400` | Masa berlaku token. |
| `CORS_ORIGINS` | `http://localhost:5173` | Daftar origin yang diizinkan, dipisah koma. |
| `MONGO_URI` | `mongodb://localhost:27017` | Alamat MongoDB. Bila tidak terhubung, backend jatuh ke `mongomock` dengan peringatan keras (cek `/api/health`). |
| `MONGO_DB_NAME` | `agv_kelompok1` | Nama database. |
| `USE_MONGOMOCK` | `0` | `1` = pakai database di memori (hanya untuk uji). |
| `MQTT_HOST` / `MQTT_PORT` | `localhost` / `1883` | Alamat broker Mosquitto. |
| `MQTT_USERNAME` / `MQTT_PASSWORD` | `backend` / `backend123` | Akun broker backend. |
| `MQTT_MOCK` | `0` | `1` = tanpa koneksi broker (hanya untuk uji). |

Setelah mengubah `acl.conf` atau daftar akun, jalankan ulang kontainer Mosquitto (`docker compose up -d --force-recreate mosquitto`). Database yang sudah terisi parameter v1.0 dimigrasikan otomatis saat backend start: default baru dipakai, dan nilai aktif ikut berubah hanya bila belum pernah diubah operator.

---

## 6. Perubahan 13 Nov

Mengikuti `docs/revisi-2026-11-13.md` dan dokumen `docs/` hasil revisi.

- **Hardware yang tercermin di kode**: motor N20 6 V 71 rpm, roda Ø60 mm; 3 ToF VL53L0X di depan; bumper micro switch depan/kiri/kanan (tanpa bumper belakang); tanpa servo radar, VL6180X, dan sensor limit tray. Rail motor 6 V dari XL4015 (OPEN-17 diputuskan), jadi tidak ada parameter `pwm_duty_max`.
- **Kontrak v1.1**: `v_max` 0,15 · `v_edge` 0,12 · `v_approach` 0,06 · `v_manual_max` 0,10 m/s (edge 100 cm = 8,33 s teori); state `CHARGING`; alarm `CHARGER_CONNECTED` (INFO); alarm `BUMPER` membawa `data.side` (`FRONT`/`LEFT`/`RIGHT`/`UNKNOWN`); `TURN_AREA_BLOCKED` dihapus; `TRAY_LIMIT` ditandai tidak dipakai; telemetry membawa `source` dan blok `power`; `payload_max_g` 1000 g (usulan OPEN-18, belum final).
- **Backend**: jalan pintas password dihapus; KPI kosong = `null`; Performance memakai acuan teori tetap; tidak ada perubahan state sebelum AGV melapor; snapshot awal `UNKNOWN`/offline; data dipisah per `source`; `JWT_SECRET` dari environment; token di `/ws`; CORS dibatasi; `/api/health`; `map/ack` memeriksa `sha256` dan hanya berlaku untuk peta yang sudah diterbitkan.
- **Mosquitto**: baris `readwrite agv/1/#` pada akun `hp` dan `esp32` dihapus supaya aturan rinci berlaku; akun `sim` ditambahkan.
- **Frontend**: pilihan sumber data (AGV Nyata / Simulasi) dengan label "DATA SIMULASI"; KPI tanpa data tampil "—" dan "belum ada data"; tampilan offline; nilai yang belum dilaporkan tampil "—".
- **Unity**: acuan teoretis tanpa noise; kecepatan dari `default_params.json`; radar sapuan putar dihapus dan diganti bumper depan/kiri/kanan; putar di tempat 0,5 rad/s; prefix topik dan akun broker bisa diatur; setiap payload membawa `"source": "sim"`. `wheelTrackM` masih nilai sementara dan harus diukur dari sasis jadi.
- **Unity, perbaikan bug** (`unity-sim/Assets/Scripts/`): `activeMission` tidak lagi diserialisasi (dulu `ready` tidak pernah true saat mulai); `start` dan `set_mode` tidak lagi membuat pose valid tanpa `set_pose`; `set_mode` ditolak saat bergerak (FR-40); `set_pose` ditolak saat bergerak/FAULT dan untuk node tak dikenal; `stop`/`pause`/`resume` melanjutkan putar dan putar balik dengan benar; `cancel_mission` di tengah edge menyelesaikan edge sampai node dan tidak lagi keluar dari FAULT/E_STOP; reroute baterai rendah tidak melewati hop pertama; `s_cm`/pose telemetry benar saat segmen dimulai di tengah edge; `confirm_loaded` otomatis menaruh 800 g (dulu 1500 g = overweight); alarm `MAP_MISMATCH` dipulihkan saat peta dimuat; peta dari `arena/map` mempertahankan UID RFID dan blokir edge; cache `cmd_id` dibatasi; klien MQTT mendeteksi koneksi setengah-mati.
- **Unity, yang perlu dilakukan di Editor**: buka proyek dan pastikan kompilasi bersih (skrip belum bisa dikompilasi di luar Unity); jalankan ulang `AGVSceneBuilder` bila ingin visual roda Ø60 mm dan bumper samping; isi `wheelTrackM` setelah sasis diukur.
- **Repo**: `.gitignore` ditambahkan. `docs/dokumen-agv.html` diganti terpisah.
