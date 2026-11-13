# Panduan Uji Integrasi End-to-End (E2E) & Matriks Keterlacakan — AGV Kelompok 1

Dokumen ini berisi panduan langkah demi langkah untuk menjalankan seluruh ekosistem **AGV Hybrid Line-Follower & Node-Graph Navigation** (Eclipse Mosquitto + MongoDB + FastAPI Backend + Vue 3 SCADA/MES Web App + Unity 3D Digital Twin) serta memverifikasi skenario pengujian wajib Fase 3 sesuai Bagian 3, 4, 6, 7, 8, 9, 10, 11, dan 12 pada [`docs/dokumen-agv.html`](../../docs/dokumen-agv.html).

---

## 1. Persiapan & Menjalankan Sistem Lengkap

### 1.1. Menjalankan Infrastruktur, Backend, dan Frontend (1-Klik)
Dari root repositori (`agv-kelompok1/`), klik ganda **`start_server.bat`** atau jalankan lewat PowerShell:
```powershell
.\start_server.ps1
```
Skrip ini secara otomatis:
1. Menjalankan `docker compose up -d` di `server/infra/` untuk menyalakan **Eclipse Mosquitto** (`127.0.0.1:1883`) dan **MongoDB** (`127.0.0.1:27017`) serta menunggu kedua port siap.
2. Membuat/mengaktifkan virtual environment Python di `server/backend/.venv`, menginstal `requirements.txt`, melakukan *seeding* kontrak awal (`map_v1.json`, 12 edge, 17 parameter kelas `O`/`S`/`A`, template `PRODUK-STD`, dan 3 akun RBAC), lalu menjalankan **FastAPI + Uvicorn** di `http://localhost:8000`.
3. Menjalankan **Vue 3 + Vite Dev Server** di `http://localhost:5173`.

> **Untuk mematikan seluruh layanan setelah pengujian selesai:**
> ```powershell
> .\stop_server.ps1
> ```

### 1.2. Membuka & Men-generate Simulasi 3D di Unity Editor
1. Buka proyek **`unity-sim/`** menggunakan Unity Editor.
2. Pada menu bar atas Unity, klik **`Tools -> AGV -> Build Arena & Robot`**.
   - Editor tool akan men-generate secara prosedural lantai arena `2.80 × 2.80 m`, 12 garis lakban hitam (`19 mm`), 9 penanda node (`A`–`I`) beserta UID RFID virtual, 4 rak stasiun (`A`, `C`, `G`, `I`), robot **`AGV_1`** lengkap dengan roda differential drive, sensor garis 8-channel, ToF depan/putar, load cell, lampu LED keliling, serta **`AGVSystemManager`** (`MapLoader`, `ObstacleManager`, `DijkstraRouter`, `SimpleMqttClient`, `AGVMqttBridge`, `AGVRuntimeHUD`).
3. Tekan tombol **▶ Play** di Unity Editor.
   - Panel HUD Debug di sudut kiri atas layar Game akan menampilkan status koneksi MQTT: **`ONLINE (127.0.0.1:1883)`** dengan akun yang diatur di `AGVMqttBridge` (bawaan `sim`/`sim123`; akun `sim` hanya diizinkan ACL di prefix `sim/1`, untuk prefix `agv/1` pakai `hp`/`hp123`). Di web, pilih sumber data **Simulasi** untuk melihat data Unity.
4. Buka browser ke **`http://localhost:5173/scada`**.
   - Gunakan tombol login cepat di kanan atas untuk memilih peran **`operator1`** (`operator123`) atau **`engineer1`** (`engineer123`).

---

## 2. Skenario Pengujian Wajib Fase 3 (End-to-End)

### Skenario S1 — Mission End-to-End (`PRODUK-STD`: A → C → G → I) & Perhitungan OEE
**Tujuan:** Memvalidasi alur penuh eksekusi Work Order 5 langkah (`1: transport A→C`, `2: process C`, `3: transport C→G`, `4: process G`, `5: transport G→I`), jabat tangan muat/bongkar stasiun, serta pembaruan metrik KPI & OEE real-time.

| Langkah | Aksi Penguji | Lokasi UI | Hasil / Kriteria Lulus yang Diverifikasi |
| :--- | :--- | :--- | :--- |
| **1** | Pastikan AGV berada di Node `A` menghadap edge `A-B`. Jika state `POSE_UNKNOWN`, pilih Node `A`, Facing Edge `A-B`, lalu klik **`Set Pose`**. | Web `/scada` | Badge validitas pose berubah menjadi **`POSE VALID`** (hijau), state AGV menjadi **`IDLE`**, dan lampu LED robot di Unity berwarna **Hijau**. |
| **2** | Pastikan mode aktif adalah **`AUTO`**. | Web `/scada` | Tombol mode **`AUTO`** aktif; indikator `Ready` menyala. |
| **3** | Buka halaman **`/mes`**, buat Work Order baru dengan Template **`PRODUK-STD`**, Jumlah Unit = **`1`**, Batas Beban = **`1000 g`**, lalu klik **`+ Buat Work Order (DRAFT)`**. | Web `/mes` | Work Order baru (mis. `WO-0001`) muncul di tabel dengan status **`DRAFT`**. |
| **4** | Klik tombol **`🚀 Release WO`** pada `WO-0001`. | Web `/mes` | Status WO berubah ke **`IN_PROGRESS`**, 1 unit (`WO-0001-U1`) dibuat dengan 5 langkah, dan **Mission Langkah 1 (`A → C`)** otomatis berstatus **`DISPATCHED` / `ACCEPTED`**. |
| **5** | Amati pergerakan AGV di Node `A` (`LOADING`). Di Unity HUD bagian *Load Cell Tray*, klik **`+ Muat 500g`** (atau langsung klik **`✔ Konfirmasi Muat Selesai`** di `/scada`). | Unity HUD & Web `/scada` | Berat muatan terbaca `>= 50 g` stabil selama `1.5 s`. Setelah dikonfirmasi, state AGV berubah ke **`MOVING (FOLLOW_LINE)`** menelusuri rute **`A → B → C`**, lampu LED **Hijau**, dan ikon robot di peta SVG `/scada` bergerak mulus sepanjang garis `A-B-C`. |
| **6** | Tunggu AGV tiba di Stasiun **`C`** (Proses 1). State AGV berubah menjadi **`AT_STATION (UNLOADING)`** dan lampu LED **Kuning**. Klik **`0g (Kosong)`** di Unity HUD lalu klik **`✔ Konfirmasi Bongkar Selesai`** di `/scada`. | Unity HUD & Web `/scada` | Mission 1 (`A → C`) berstatus **`COMPLETED`**. Pada halaman `/mes`, Langkah 1 selesai dan Langkah 2 (**Proses Stasiun C**) otomatis berstatus **`WAITING_PROCESS`**. |
| **7** | Pada halaman **`/mes`**, klik tombol **`✔ Selesaikan Proses di Stasiun C`** pada banner kuning unit `WO-0001-U1`. | Web `/mes` | Langkah 2 selesai (`COMPLETED`), dan sistem otomatis menerbitkan **Mission Langkah 3 (`C → G`)** ke AGV! |
| **8** | Di Stasiun `C` (`LOADING`), muat beban `500g` dan klik **`✔ Konfirmasi Muat Selesai`** di `/scada`. Setelah AGV tiba di Stasiun **`G`** (Proses 2), kosongkan beban dan klik **`✔ Konfirmasi Bongkar Selesai`**. | Unity HUD & Web `/scada` | Mission 2 (`C → G`) berstatus **`COMPLETED`**, dan Langkah 4 (**Proses Stasiun G**) berstatus **`WAITING_PROCESS`**. |
| **9** | Di halaman **`/mes`**, klik **`✔ Selesaikan Proses di Stasiun G`**. Lakukan konfirmasi muat di Stasiun `G` dan konfirmasi bongkar saat AGV tiba di Stasiun **`I`** (Gudang Jadi). | Web `/mes` & `/scada` | Mission 3 (`G → I`) **`COMPLETED`**, Unit `WO-0001-U1` **`COMPLETED`**, dan Work Order `WO-0001` otomatis **`COMPLETED`**. |
| **10** | Periksa kartu **KPI Operasional & OEE** di bagian atas halaman **`/mes`**. | Web `/mes` | Nilai **`CT_m`** (Cycle Time), **`LT_u`** (Lead Time Unit), **`R_p`** (Laju Produksi), **`U`** (Utilisasi), serta **`A × P × Q = OEE`** terhitung dan tampil lebih besar dari `0%`. |

---

### Skenario S2 & S3 — Deteksi Halangan 12 Detik, Putar Balik 180°, Blokir Edge Otomatis, & Rerouting Dijkstra
**Tujuan:** Memvalidasi perilaku keselamatan sensor ToF depan (`obstacle_zone_cm = 25 cm`), waktu tunggu halangan sementara (`obstacle_wait_s = 12 s`), manuver putar balik 180° kembali ke node asal (`RETURNING`), pelaporan `edge_blocked_detected` dengan *exponential backoff* ($T_n = \min(T_0 \cdot 2^{n-1}, T_{\max})$), dan pencarian rute alternatif otomatis (`A-D-E-B-C`).

| Langkah | Aksi Penguji | Lokasi UI | Hasil / Kriteria Lulus yang Diverifikasi |
| :--- | :--- | :--- | :--- |
| **1** | Pastikan AGV berada di Node `A` dan mulai Mission baru dari `A` menuju `C` (rute awal: `A → B → C`). | Web `/mes` & `/scada` | Setelah `confirm_loaded` di Node `A`, AGV mulai bergerak di atas edge **`A-B`** (`MOVING / FOLLOW_LINE`). |
| **2** | Saat AGV sedang berjalan di paruh pertama edge **`A-B`**, pada Unity HUD bagian *Spawn Halangan Edge*, klik tombol **`[A-B]`** untuk memunculkan kotak halangan fisik di tengah edge `A-B`. | Unity HUD | Begitu jarak ToF depan `<= 25 cm`:<br>1. AGV segera mengerem halus hingga berhenti penuh.<br>2. State AGV berubah menjadi **`WAIT_OBSTACLE`** dan lampu LED berubah **Kuning**.<br>3. Alarm **`OBSTACLE`** (`WARNING`) muncul di tabel alarm `/scada`. |
| **3** | Biarkan kotak halangan tetap berada di edge `A-B` hingga penghitung waktu tunggu mencapai **`12.0 detik`** (`obstacle_wait_s`). | Unity HUD & Web `/scada` | Setelah 12 detik halangan tidak menyingkir:<br>1. AGV melakukan *zero-radius turn* **180°** di tempat (`TURNING`) lalu kembali ke Node **`A`** dengan substate **`RETURNING`**.<br>2. AGV mengirim event **`edge_blocked_detected`** untuk edge **`A-B`**. |
| **4** | Amati perubahan warna edge `A-B` dan garis rute aktif pada Peta Arena SVG di `/scada`. | Web `/scada` | 1. Edge **`A-B`** pada peta SVG berubah menjadi **Oranye putus-putus** (`source: DETECTED`, `repeat_count: 1`, `backoff: 30s`).<br>2. Setibanya kembali di Node **`A`**, router Dijkstra AGV menghitung ulang rute terpendek yang menghindari `A-B` dan memilih **`A → D → E → B → C`**.<br>3. AGV mengirim event `reroute` dan melanjutkan perjalanan melalui `A-D-E-B-C` hingga tiba di Stasiun `C`! |

---

### Skenario S8 & S9 — Emergency Stop (E-Stop), Alarm Kritis, Reset Fault, & Pemulihan Pose (`set_pose`)
**Tujuan:** Memvalidasi penghentian darurat perangkat keras (`E_STOP`), penguncian state keselamatan (`SR-09`, `SR-10`), serta prosedur pemulihan wajib pasca-gangguan (`Reset Fault` → `POSE_UNKNOWN` → `set_pose` → `IDLE` sesuai `FR-32..FR-34`).

| Langkah | Aksi Penguji | Lokasi UI | Hasil / Kriteria Lulus yang Diverifikasi |
| :--- | :--- | :--- | :--- |
| **1** | Saat AGV sedang bergerak di atas edge (state `MOVING`), klik tombol merah **`TEKAN E-STOP FISIK`** pada Unity HUD. | Unity HUD | 1. Motor penggerak berhenti seketika (`v_mms = 0`, `w_mrads = 0`).<br>2. State AGV berubah ke **`E_STOP`** (`stm_state = ESTOP`, `pose_valid = false`).<br>3. Lampu LED keliling robot di Unity menyala **Merah**.<br>4. Alarm kritis **`E_STOP`** (`CRITICAL`) muncul di `/scada`. |
| **2** | Coba klik tombol **`🔄 Reset Fault`** di `/scada` **selama tombol E-Stop fisik di Unity masih tertekan**. | Web `/scada` | Backend menolak perintah dengan pesan error HTTP 400: *"Tidak dapat reset_fault selama tombol E-Stop masih tertekan (state E_STOP)"*. |
| **3** | Di Unity HUD, klik tombol **`LEPAS E-STOP (AKTIF)`** untuk melepas pengunci tombol jamur E-Stop fisik. | Unity HUD & Web `/scada` | State AGV beralih dari `E_STOP` ke **`SAFE_STOP`** (`stm_state = LOCKED`, `pose_valid = false`), alarm aktif `E_STOP` berubah menjadi `CLEARED`, namun AGV **tetap diam dan tidak bergerak sendiri** (`SR-10`). |
| **4** | Pada halaman `/scada`, klik tombol **`Acknowledge`** pada baris alarm `E_STOP`, lalu klik tombol **`🔄 Reset Fault`**. | Web `/scada` | Karena AGV berhenti di luar pusat node (`pose_valid == false`), state AGV beralih ke **`POSE_UNKNOWN`** dan muncul alarm **`POSE_UNKNOWN`** (`WARNING`). Mode `AUTO` menolak eksekusi jalan sebelum pose dikonfirmasi ulang. |
| **5** | Pada panel **Inisialisasi Pose** di `/scada`, pilih Node tempat AGV diletakkan (misal **`A`**) dan Facing Edge **`A-B`**, lalu klik **`Set Pose`**. | Web `/scada` & Unity 3D | 1. Robot di Unity ditempatkan tepat di pusat Node `A` menghadap `A-B` dan membaca UID RFID Node `A` (`04A10001`).<br>2. State beralih `VERIFY_POSE` → **`IDLE`**, `pose_valid = true`, alarm `POSE_UNKNOWN` bersih, dan lampu LED kembali **Hijau**. |

---

## 3. Matriks Keterlacakan Kebutuhan (Requirements Traceability Matrix)

Tabel berikut memetakan kebutuhan fungsional (`FR`), keselamatan (`SR`), performa (`PR`), antarmuka (`IF`), lingkungan (`ENV`), dan batasan desain (`CON`) pada dokumen spesifikasi ke implementasi kode sumber dan pengujian otomatisnya:

| Kode Kebutuhan | Deskripsi Singkat | Kontrak (`contracts/`) | Backend Python (`server/backend/`) | Frontend Vue (`server/frontend/`) | Simulasi Unity C# (`unity-sim/Assets/`) | Pengujian / Verifikasi |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **ENV-01..ENV-09, CON-03** | Arena `280×280 cm`, grid 9 node (`A`–`I`), 12 edge `100 cm`, lakban hitam `19 mm`, margin aman `40 cm`, dimensi AGV `30×20×30 cm` | `maps/map_v1.json` | `database.py` (seeding peta & 12 edge) | `components/ArenaMapSvg.vue` | `Core/MapLoader.cs`, `Environment/ArenaBuilder.cs`, `AGV/AGVKinematics.cs` | Menu `Tools -> AGV -> Build Arena & Robot` |
| **ENV-04, FR-15, FR-16** | Routing graf Dijkstra dengan 3 aturan *tie-break* berurutan (panjang, jumlah belokan, urutan leksikografis ID node) | `maps/map_v1.json` | `kpi_calculator.py` (`find_shortest_route`) | `components/ArenaMapSvg.vue` (sorot rute aktif) | `Navigation/DijkstraRouter.cs` (`FindShortestRoute`) | `test_mes_scada.py`, Skenario S1 & S3 |
| **FR-04, FR-04a, SR-18** | Validasi beban muat (`>= 50 g` stabil `1.5 s`), batas beban `1000 g` (`OVERWEIGHT`, usulan OPEN-18), dan deteksi muatan jatuh (`PAYLOAD_LOST` → `FAULT`) | `params/default_params.json`, `enums/enums.json` | `mqtt_bridge.py` (`_handle_telemetry`, `_handle_event`, `_handle_alarm`) | `views/ScadaView.vue` (badge Load Cell & konfirmasi stasiun) | `AGV/AGVSensors.cs`, `AGV/AGVStateMachine.cs` (`EvaluatePayloadSafetyLogic`) | Skenario S1 |
| **FR-17..FR-19, PR-16, SR-27** | Deteksi halangan depan ToF (`>= 20 cm`, default `25 cm`), bumper depan/kiri/kanan (alarm `BUMPER` + `data.side`; radar sapuan putar dihapus 13 Nov), tunggu `12 s` → putar 180° → `RETURNING` → reroute | `params/default_params.json` | `mqtt_bridge.py` (`handle_edge_blocked_detected`) | `views/ScadaView.vue`, `components/ArenaMapSvg.vue` | `Environment/ObstacleManager.cs`, `AGV/AGVSensors.cs`, `AGV/AGVStateMachine.cs` | Skenario S2 & S3 |
| **FR-20, FR-24, FR-25, FR-25a, FR-26** | Blokir edge oleh operator (biasa & mendesak) vs deteksi halangan dengan *exponential backoff* $T_n = \min(T_0 \cdot 2^{n-1}, T_{\max})$ & kunci permanen $N_{\text{repeat}} = 3$ | `mqtt/topics.json` (`arena/edges`) | `mqtt_bridge.py`, `kpi_calculator.py`, `scada_service.py` | `components/ArenaMapSvg.vue` (modal klik edge) | `Navigation/DijkstraRouter.cs`, `Network/AGVMqttBridge.cs` | `test_mes_scada.py::test_edge_exponential_backoff_and_operator_override` |
| **FR-27** | State `WAIT_DECISION` saat `NO_ROUTE` dengan 3 pilihan operator (`WAIT`, `RETURN_ORIGIN`, `CANCEL`) | `enums/enums.json` (`decision_choices`) | `scada_service.py` (`send_command`) | `views/ScadaView.vue` (banner `WAIT_DECISION`) | `AGV/AGVStateMachine.cs` (`ApplyOperatorDecision`) | `test_mes_scada.py` |
| **FR-28, SR-35, SR-36** | Tata kelola 17 parameter perilaku 3 kelas (`O`, `S`, `A`): kelas `S` hanya oleh `engineer` saat mode `MAINTENANCE`, kelas `A` *read-only* | `params/default_params.json` | `scada_service.py` (`update_single_param`) | `views/ScadaView.vue` (editor parameter 3 kolom) | `Core/MapLoader.cs`, `AGV/AGVStateMachine.cs` (`ApplyRuntimeParameter`) | `test_mes_scada.py::test_parameter_class_enforcement_and_command_idempotency` |
| **FR-32..FR-34, FR-40, SR-09, SR-10** | Penghentian darurat `E_STOP`, larangan ganti mode saat bergerak, dan pemulihan wajib `Reset Fault` → `POSE_UNKNOWN` → `set_pose` → `IDLE` | `enums/enums.json` | `scada_service.py` (`send_command`) | `views/ScadaView.vue` | `AGV/AGVKinematics.cs`, `AGV/AGVStateMachine.cs` | Skenario S8 & S9 |
| **FR-37** | Manajemen baterai 3 tingkat: `< 30%` (`BATTERY_WARN`), `<= 20%` (`BATTERY_LOW` tolak mission baru), `<= 10%` (`BATTERY_CRIT` → `LOW_BATTERY`) | `enums/enums.json` (`battery_levels`) | `mqtt_bridge.py`, `mes_service.py` | `views/ScadaView.vue` | `AGV/AGVSensors.cs`, `AGV/AGVStateMachine.cs` (`EvaluateBatteryThreeTierLogic`) | Slider SoC Baterai di Unity HUD |
| **FR-50..FR-54, FR-12** | Mode `SEMI_AUTO` (`queue_set`, `queue_append`, `queue_clear` dengan validasi ketetanggaan edge) & mode `MANUAL` deadman `10 Hz` | `enums/enums.json` (`cmd_types`) | `scada_service.py` (`_validate_semi_auto_nodes`) | `views/ScadaView.vue` | `AGV/AGVStateMachine.cs` | `test_mes_scada.py::test_semi_auto_queue_and_manual_vel_validation` |
| **FR-55..FR-64, Bagian 10 & 11** | Work Order `PRODUK-STD` 5 langkah, antrean FIFO 1 mission aktif, konfirmasi proses stasiun C & G, perhitungan ETA EWMA ($\alpha=0.3$), KPI & OEE ($A \times P \times Q$) | `enums/enums.json` | `mes_service.py`, `kpi_calculator.py` | `views/MesView.vue` | `AGV/AGVStateMachine.cs`, `Network/AGVMqttBridge.cs` | `test_mes_scada.py::test_work_order_end_to_end_and_kpi_oee`, Skenario S1 |
| **IF-14..IF-23, Bagian 7 & 9b** | Kontrak 13 topik MQTT (`agv/1/*`, `arena/*`), autentikasi ACL Mosquitto (`backend`, `hp`, `esp32`, `sim`), idempotensi `cmd_id`, & sinkronisasi `map_version` SHA-256 | `mqtt/topics.json` | `mqtt_bridge.py`, `scada_service.py`, `infra/mosquitto/acl.conf` | `services/api.ts` (WebSocket `/ws` + REST `/api/...`) | `Network/SimpleMqttClient.cs`, `Network/AGVMqttBridge.cs` | `test_mes_scada.py::test_map_draft_publish_and_sync_ack` |
