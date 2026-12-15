*Kelompok 1 · Software · Kontrak v1.1 (draf untuk disetujui lead)*

# Kontrak Protokol AGV

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/1RA4qdXBfwKDNawe7vCCEW> (belum diperbarui).

**Perubahan v1.1** (naikkan `contract_version` di `contracts/` ke `1.1.0`; nilai yang bergantung pada OPEN-18 sampai OPEN-21 masih usulan):

| Bagian | Perubahan |
|---|---|
| Arsitektur | ESP32 menjadi hub UART bintang ke STM32F401 dan STM32F103 (housekeeping) |
| 6 · Enum | State `CHARGING`; alarm `CHARGER_CONNECTED`; `BUMPER` membawa `data.side`; `TURN_AREA_BLOCKED` dihapus; `TRAY_LIMIT` tidak dipakai (FR-16 ditunda) |
| 7 · MQTT | Field `source` dan blok `power` di telemetry; topik simulator `sim/1/...` dengan akun broker `sim`; `payload_max_g` 1000 |
| 11 · KPI | Performance memakai acuan tetap, bukan ETA yang dikalibrasi dari waktu aktual; data kosong = `null`, bukan 1,0; kecepatan baru di ETA teori |
| 12 · Serial | Frame `HOUSEKEEP` (F103) dan `POWER` (arus INA); `PAYLOAD` dari F103 |
| 13 · Simulator | Simulator Unity sebagai acuan teoretis dan pengganti AGV |

Arsitektur garis besar, alur SCADA, alur MES, dan semua kontrak antar-bagian: MQTT, REST/WebSocket, enum bersama, format peta, koleksi MongoDB, dan frame serial. Setiap tim boleh mulai membangun bagiannya sekarang terhadap kontrak ini, memakai simulator AGV bila hardware belum siap. Perubahan kontrak hanya lewat lead software dan menaikkan nomor versi.

## 1 · Arsitektur garis besar

Satu backend FastAPI berisi modul MES dan SCADA, satu aplikasi Vue dengan halaman MES dan SCADA. **Frontend tidak pernah terhubung ke MQTT secara langsung**; semua lewat backend. Dengan begitu autentikasi, validasi perintah, dan pencatatan ada di satu tempat (IF-15).

```mermaid
flowchart LR
  subgraph AGV["AGV"]
    STM["STM32F401<br>real-time"] <-->|"frame serial"| ESP["ESP32-S3<br>hub + supervisor"]
    F103["STM32F103<br>housekeeping"] <-->|"frame serial"| ESP
    ESP <-->|"USB CDC"| HP["HP agent<br>(Python)"]
  end
  subgraph SRV["Server"]
    MQ["Mosquitto<br>broker"]
    subgraph API["FastAPI"]
      BR["MQTT bridge"]
      MES["Modul MES"]
      SC["Modul SCADA"]
      WS["WebSocket hub"]
    end
    DB[("MongoDB")]
    RD[("Redis<br>opsional")]
  end
  subgraph CL["Browser"]
    V1["Vue · halaman SCADA"]
    V2["Vue · halaman MES"]
  end
  HP <-->|"MQTT"| MQ
  ESP -->|"MQTT status/alarm"| MQ
  MQ <--> BR
  BR --> MES
  BR --> SC
  MES --> DB
  SC --> DB
  SC -.-> RD
  SC --> WS
  MES --> WS
  WS -->|"WebSocket"| V1
  WS --> V2
  V1 -->|"REST"| SC
  V2 -->|"REST"| MES
  
```

**Peran tiap lapisan**

STM32 bergerak dan menjaga safety. ESP32 mengawasi dan menjadi jalur alarm cadangan. HP agent menjalankan mission, routing, dan state machine. Backend menjadi satu-satunya sumber kebenaran untuk order, mission, status edge, dan peta.

**Redis: kapan perlu**

Tidak wajib di awal. Jalankan FastAPI dengan satu worker dan simpan snapshot status terakhir di memori. Tambahkan Redis bila memakai lebih dari satu worker: untuk snapshot status bersama (`agv:1:state`), daftar alarm aktif, dan pub/sub ke WebSocket. Kontrak di halaman ini tidak berubah.

## 2 · Skenario proses

MES butuh cerita produksi. Empat stasiun sudut arena diberi peran, dan setiap unit produk melewati rangkaian langkah yang didefinisikan di **template proses**. MES mengubah langkah transport menjadi mission AGV; langkah proses diselesaikan operator di stasiun.

| Node          | Peran              | Keterangan                           |
|---------------|--------------------|--------------------------------------|
| A             | Gudang bahan baku  | Asal semua unit; home AGV            |
| C             | Stasiun proses 1   | Operator menekan "proses selesai"    |
| G             | Stasiun proses 2   | Operator menekan "proses selesai"    |
| I             | Gudang barang jadi | Unit selesai saat diturunkan di sini |
| B, D, E, F, H | Persimpangan       | Hanya untuk lewat                    |

Template contoh `PRODUK-STD`: transport A→C, proses di C, transport C→G, proses di G, transport G→I. Satu work order berjumlah *n* unit menghasilkan *n* rangkaian langkah. Template disimpan di database, jadi skenario lain bisa ditambah tanpa mengubah kode.

## 3 · Alur SCADA

SCADA adalah lapisan supervisi: menampilkan keadaan AGV secara langsung dan meneruskan perintah operator setelah divalidasi.

```mermaid
flowchart TD
  subgraph IN["Data masuk (MQTT → bridge)"]
    T["telemetry 5–10 Hz"] --> SNAP["Perbarui snapshot AGV"]
    S["status (retained)"] --> SNAP
    E["event"] --> LOG["Simpan ke events"]
    AL["alarm"] --> ALM["Kelola alarm aktif"]
    CN["conn hp/esp (LWT)"] --> LINK["Status koneksi"]
  end
  SNAP --> PUSH["Kirim ke WebSocket (maks 5 Hz)"]
  LOG --> PUSH
  ALM --> PUSH
  LINK --> PUSH
  PUSH --> UI["Tampilan SCADA: peta, state, baterai, payload, antrean, alarm"]

  subgraph CMD["Perintah operator"]
    OP["Operator menekan tombol"] --> V{"Validasi:<br>peran, mode, state AGV,<br>kelas parameter"}
    V -->|"ditolak"| RJ["Tampilkan alasan"]
    V -->|"lolos"| PUB["Publish agv/1/cmd<br>dengan cmd_id"]
    PUB --> W{"cmd/ack dalam 2 s?"}
    W -->|"accepted / done"| OK["Tampilkan hasil, catat audit"]
    W -->|"rejected"| RJ
    W -->|"timeout"| TO["Tandai tidak terkonfirmasi,<br>alarm komunikasi"]
  end
  UI --> OP
  
```

### Layar SCADA minimum

- **Peta live:** 9 node, 12 edge, posisi AGV terinterpolasi (FR-14), edge terblokir berwarna dengan sumbernya (operator atau deteksi), node tujuan dan rute aktif.
- **Panel AGV:** state, mode, mission aktif dan langkahnya, kecepatan, baterai (persen dan tingkat), berat payload, suhu, status koneksi HP dan ESP32, RSSI.
- **Alarm:** daftar aktif dengan tingkat keparahan, tombol acknowledge, riwayat.
- **Kontrol:** Start, Pause, Resume, Stop, Reset Fault, ganti mode, set pose, blokir/buka edge (biasa dan mendesak), keputusan saat tidak ada rute (FR-27), konfirmasi loading dan unloading.
- **Semi-Auto:** editor antrean node (FR-52 sampai FR-57).
- **Manual:** joystick/keyboard dengan deadman; perintah dikirim 10 Hz, berhenti bila tombol dilepas.
- **Maintenance:** editor parameter per kelas (FR-28) dengan log perubahan.

## 4 · Alur MES

MES adalah lapisan eksekusi produksi: mengelola order, memecahnya menjadi langkah, mengirim langkah transport sebagai mission, melacak progres, dan menghitung KPI.

```mermaid
flowchart TD
  WO["Work order dibuat<br>(template, jumlah unit)"] --> REL["Release"]
  REL --> GEN["Buat langkah per unit<br>dari template"]
  GEN --> NEXT{"Langkah berikut unit"}
  NEXT -->|"transport"| MQ2["Masuk antrean mission (FIFO)"]
  NEXT -->|"proses"| PR["Tunggu operator<br>'proses selesai'"]
  PR --> NEXT
  MQ2 --> RDY{"AGV Ready,<br>mode AUTO,<br>tidak ada mission aktif?"}
  RDY -->|"belum"| MQ2
  RDY -->|"ya"| DSP["Dispatch: publish agv/1/mission"]
  DSP --> ACC{"Diterima AGV?"}
  ACC -->|"rejected"| FAIL["Mission FAILED,<br>catat alasan"]
  ACC -->|"accepted + rute"| ETA["Hitung ETA dari statistik edge"]
  ETA --> TRK["Lacak mission/status:<br>TO_PICKUP → LOADING →<br>TO_DROPOFF → UNLOADING"]
  TRK --> RES{"Hasil"}
  RES -->|"COMPLETED"| UPD["Tandai langkah selesai,<br>perbarui statistik edge"]
  RES -->|"FAILED / CANCELLED"| FAIL
  FAIL --> DEC{"Keputusan operator"}
  DEC -->|"ulangi"| MQ2
  DEC -->|"tutup"| CLS["Unit dibatalkan"]
  UPD --> NEXT
  UPD --> DONE{"Semua unit selesai?"}
  DONE -->|"ya"| WOC["Work order COMPLETED"]
  WOC --> KPI["Perbarui KPI"]
  UPD --> KPI
  
```

### Layar MES minimum

- **Work order:** buat, release, batal; progres per unit dan per langkah.
- **Antrean mission:** urutan FIFO, status, ETA, alasan gagal.
- **Stasiun:** daftar langkah proses yang menunggu konfirmasi di C dan G (WIP per stasiun).
- **KPI:** cycle time, lead time, throughput, utilisasi, OEE (bagian 11), dengan filter rentang waktu.
- **Riwayat:** semua mission dengan timeline tahap, berat payload, halangan, dan rerouting (FR-42).

## 5 · Satu mission utuh

```mermaid
sequenceDiagram
  autonumber
  participant MES as Backend MES
  participant MQ as Broker
  participant HP as HP agent
  participant MCU as ESP32/STM32
  participant OP as Operator (SCADA)
  MES->>MQ: agv/1/mission (mission_id, A → C)
  MQ->>HP: mission
  HP->>MQ: mission/status ACCEPTED (rute)
  MQ->>MES: ACCEPTED → hitung ETA
  HP->>MCU: perintah gerak ke node A
  HP->>MQ: mission/status TO_PICKUP
  MCU-->>HP: tiba di node A (RFID + garis)
  HP->>MQ: mission/status LOADING
  OP->>MES: konfirmasi loaded (berat stabil)
  MES->>MQ: agv/1/cmd confirm_loaded
  MQ->>HP: cmd
  HP->>MQ: cmd/ack done
  HP->>MCU: perintah gerak ke node C
  HP->>MQ: mission/status TO_DROPOFF
  MCU-->>HP: tiba di node C
  HP->>MQ: mission/status UNLOADING
  HP->>MQ: event payload_removed (berat turun)
  HP->>MQ: mission/status COMPLETED
  MQ->>MES: COMPLETED → langkah selesai, KPI
  
```

## 6 · Enum bersama

Didefinisikan sekali (IF-20) dalam satu file, misalnya `contracts/enums.json`, lalu dibaca oleh backend (Python), frontend (TypeScript), dan HP agent. Nilai string huruf besar, tidak boleh diganti angka.

**Mode**

`AUTO` · `SEMI_AUTO` · `MANUAL` · `MAINTENANCE`

**Tingkat alarm**

`INFO` · `WARNING` · `CRITICAL`

### State AGV

`BOOT` · `POSE_UNKNOWN` · `VERIFY_POSE` · `IDLE` · `MOVING` · `AT_STATION` · `WAIT_OBSTACLE` · `WAIT_DECISION` · `PAUSED` · `SAFE_STOP` · `E_STOP` · `FAULT` · `LOW_BATTERY` · `CHARGING`

`CHARGING` (v1.1): charger tercolok (`CHG_DET`); firmware mengunci motor. Keluar dari `CHARGING` ke `IDLE` (pose tetap valid) setelah charger dicabut.

Field `substate`: `EDGE_CHECK` `FOLLOW_LINE` `APPROACH_NODE` `AT_NODE` `TURNING` `RETURNING` `MANUAL_DRIVE` `LOADING` `UNLOADING`, atau `null`.

State STM32 (dikirim di frame `TELEM`, diteruskan di telemetry sebagai `stm_state`): `INIT` `DISABLED` `RUN` `RAMP_STOP` `LOCKED` `FAULT` `ESTOP`. State ESP32 (di `agv/1/supervisor`): `STARTUP` `NORMAL` `HP_LOST` `STM_LOST` `HP_RESTART`.

Diagram transisi lengkap dan aturannya ada di halaman [Perilaku AGV Kelompok 1](https://claude.ai/artifact/1orJt1Gm15WhpxyUWvcBpF). Bila ada perbedaan, halaman itu yang berlaku untuk nama dan transisi state.

### Status mission

`CREATED` · `QUEUED` · `DISPATCHED` · `ACCEPTED` · `TO_PICKUP` · `LOADING` · `TO_DROPOFF` · `UNLOADING` · `WAIT_DECISION` · `COMPLETED` · `FAILED` · `CANCELLED`

Status work order: `DRAFT` `RELEASED` `IN_PROGRESS` `COMPLETED` `CANCELLED`.

### Kode alarm

| Kode                                      | Tingkat                      | Sumber     | Requirement  |
|-------------------------------------------|------------------------------|------------|--------------|
| E_STOP                                    | CRITICAL                     | STM32      | SR-10        |
| CMD_TIMEOUT                               | CRITICAL                     | STM32      | SR-11        |
| HP_HEARTBEAT_LOST                         | CRITICAL                     | ESP32      | SR-12        |
| STM_HANG                                  | CRITICAL                     | ESP32      | SR-13        |
| OBSTACLE                                  | WARNING                      | STM32      | SR-15        |
| BUMPER (`data.side`: `FRONT` · `LEFT` · `RIGHT` · `UNKNOWN`) | CRITICAL | STM32 | SR-16, SR-27 |
| TRAY_LIMIT                                | CRITICAL                     | STM32      | SR-17 (tidak dipakai, FR-16 ditunda) |
| OVERWEIGHT                                | WARNING                      | STM32      | SR-18        |
| BATTERY_WARN / BATTERY_LOW / BATTERY_CRIT | WARNING / WARNING / CRITICAL | STM32      | SR-19        |
| MOTOR_OVERCURRENT                         | CRITICAL                     | STM32      | SR-20        |
| TEMP_WARN / TEMP_CRIT                     | WARNING / CRITICAL           | STM32      | SR-21        |
| SENSOR_FAULT                              | CRITICAL                     | STM32      | SR-22        |
| ENCODER_MISMATCH                          | CRITICAL                     | STM32      | SR-23        |
| LINE_LOST                                 | CRITICAL                     | STM32      | SR-24        |
| RFID_MISMATCH                             | WARNING                      | HP         | SR-25        |
| LIFTED                                    | CRITICAL                     | STM32      | SR-26        |
| SCADA_LINK_LOST                           | CRITICAL                     | HP / ESP32 | SR-29        |
| NO_ROUTE                                  | WARNING                      | HP         | FR-21        |
| MAP_MISMATCH                              | WARNING                      | Backend    | IF-21        |
| PAYLOAD_LOST                              | CRITICAL                     | STM32      | FR-04a       |
| POSE_UNKNOWN                              | WARNING                      | HP         | FR-32, FR-34 |
| CHARGER_CONNECTED                         | INFO                         | STM32      | Keputusan 28 Okt (motor dikunci saat mengisi) |

### Jenis perintah (`cmd.type`)

| Type                                   | Args                                                                         | Syarat                                                                      |
|----------------------------------------|------------------------------------------------------------------------------|-----------------------------------------------------------------------------|
| start                                  | {}                                                                           | Mode AUTO, AGV IDLE                                                         |
| pause                                  | {}                                                                           | AGV bergerak                                                                |
| resume                                 | {}                                                                           | AGV PAUSED                                                                  |
| stop                                   | {}                                                                           | Kapan saja; deselerasi terkontrol                                           |
| reset_fault                            | {}                                                                           | AGV FAULT, E-stop sudah dilepas                                             |
| set_mode                               | { mode }                                                                     | AGV diam (FR-40)                                                            |
| set_pose                               | { node, facing_edge }                                                        | AGV diam; mode bukan AUTO berjalan                                          |
| confirm_loaded                         | { mission_id }                                                               | Status LOADING, berat stabil                                                |
| confirm_unloaded                       | { mission_id }                                                               | Status UNLOADING                                                            |
| decision                               | { mission_id, choice: WAIT \| RETURN_ORIGIN \| CANCEL_STAY \| MANUAL }       | Status WAIT_DECISION (FR-27)                                                |
| cancel_mission                         | { mission_id, follow_up: UNLOAD_AT \| NEAREST_NODE \| RETURN_ORIGIN, node? } | Mission aktif (FR-38)                                                       |
| queue_set / queue_append / queue_clear | { nodes: \[...\] }                                                           | Mode SEMI_AUTO (FR-52 sampai FR-55)                                         |
| manual_vel                             | { v_mms, w_mrads }                                                           | Mode MANUAL; dikirim 10 Hz, deadman 300 ms                                  |
| shutdown_hp                            | {}                                                                           | AGV diam, mode MANUAL; HP mematikan diri secara terkontrol (SOP-09)         |
| learn_node                             | { node }                                                                     | Mode MAINTENANCE, AGV diam di node tersebut; hasil lewat event node_learned |
| set_param                              | { key, value }                                                               | Kelas operasional: operator; kelas safety: engineer + MAINTENANCE (FR-28)   |

## 7 · Kontrak MQTT

Semua payload JSON dengan amplop yang sama. Waktu dalam epoch milidetik UTC. `seq` naik per pengirim per topik. Hanya backend, HP agent, ESP32, dan simulator Unity (`sim`) yang punya akun di broker (IF-15).

``` code
{ "v": 1, "ts": 1791371400123, "seq": 4182, "src": "hp", ...isi }
```

### Daftar topik

| Topik                          | Arah           | QoS | Retain | Frekuensi           | Isi                                                                                              |
|--------------------------------|----------------|-----|--------|---------------------|--------------------------------------------------------------------------------------------------|
| agv/1/telemetry                | AGV → server   | 0   | tidak  | 5–10 Hz             | Pose, kecepatan, baterai, payload, suhu, rute                                                    |
| agv/1/status                   | AGV → server   | 1   | ya     | saat berubah + 1 Hz | State, mode, ready, alarm aktif, versi                                                           |
| agv/1/conn/hp · agv/1/conn/esp | AGV → server   | 1   | ya     | LWT                 | online / offline                                                                                 |
| agv/1/supervisor               | ESP32 → server | 1   | tidak  | 1 Hz                | hp_alive, stm_alive, safe_ok, v_baterai                                                          |
| agv/1/event                    | AGV → server   | 1   | tidak  | saat terjadi        | node_reached, rfid_read, edge_blocked_detected, payload_removed, reroute, pose_set, node_learned |
| agv/1/alarm                    | AGV → server   | 1   | tidak  | saat berubah        | Alarm aktif / pulih                                                                              |
| agv/1/mission                  | server → AGV   | 1   | tidak  | saat dispatch       | Mission baru                                                                                     |
| agv/1/mission/status           | AGV → server   | 1   | tidak  | saat berubah        | Status dan rute mission                                                                          |
| agv/1/cmd                      | server → AGV   | 1   | tidak  | saat perintah       | Perintah operator                                                                                |
| agv/1/cmd/ack                  | AGV → server   | 1   | tidak  | per perintah        | accepted / rejected / done                                                                       |
| arena/edges                    | server → AGV   | 1   | ya     | saat berubah        | Status blokir semua edge                                                                         |
| arena/map                      | server → AGV   | 1   | ya     | saat versi baru     | Peta lengkap + map_version + sha256 (bagian 9b)                                                  |
| agv/1/map/ack                  | AGV → server   | 1   | tidak  | per versi peta      | LOADED / REJECTED + alasan                                                                       |

**Topik simulator (v1.1).** Prefix topik simulator Unity diatur dari konfigurasi: `agv/1` saat simulator menggantikan AGV yang belum ada, `sim/1` saat AGV fisik juga berjalan. Simulator memakai akun `sim` yang hanya boleh membaca dan menulis di bawah `sim/#`, ditambah membaca `arena/#`. Setiap pesan membawa `source`: `"real"` atau `"sim"`. Backend menyimpan `source` di setiap dokumen, menghitung KPI per `source`, dan dasbor memberi label jelas bila data berasal dari simulasi. Data dari dua sumber tidak pernah dicampur.

**Satu sumber kebenaran untuk edge.**

Backend memegang `arena/edges`. HP agent melaporkan halangan terdeteksi lewat `event` `edge_blocked_detected`; backend menggabungkannya dengan blokir operator, lalu mem-publish ulang `arena/edges`. HP agent selalu routing berdasarkan topik itu.

### Contoh payload

**agv/1/telemetry**

``` code
{
  "v":1,"ts":1791371400123,"seq":4182,"src":"hp","source":"real",
  "state":"MOVING","substate":"FOLLOW_LINE","stm_state":"RUN","mode":"AUTO",
  "mission_id":"M-0007","step":"TO_DROPOFF",
  "pose":{"node":null,"edge":["B","C"],"s_cm":42.5,
          "x_cm":182.5,"y_cm":40.0,"theta_deg":0.0},
  "vel":{"v_mms":120,"w_mrads":0},
  "battery":{"soc":0.78,"v":13.18,"i_a":0.92,"level":"OK"},
  "power":{"vbat_v":13.18,"ibat_a":0.92,
           "cells_v":[3.29,3.30,3.28,3.31],
           "rails_a":{"vmot_l":0.21,"vmot_r":0.19,"v5":0.35,"v5_esp":0.12,
                      "v3v3":0.08,"vhp":0.60,"chg":0.0}},
  "payload":{"present":true,"weight_g":840},
  "temp_c":{"driver":41.2,"battery":33.0},
  "route":["B","C"],"rssi_dbm":-58
}
```

Blok `power` (v1.1) opsional bagi penerima lama; `battery.v` dan `battery.i_a` dipertahankan. Arus dari shunt R005 dikirim dengan resolusi 0,01 A. `vmot_l`/`vmot_r` bergantung OPEN-21; bila ditolak, kirim `vmot` gabungan.

**agv/1/status**

(retained)

``` code
{
  "v":1,"ts":1791371399000,"seq":91,"src":"hp",
  "state":"MOVING","mode":"AUTO","ready":false,
  "pose_valid":true,"map_version":3,
  "active_alarms":["BATTERY_WARN"],
  "fw":{"stm":"0.4.1","esp":"0.3.0","hp":"0.5.2"}
}
```

**agv/1/mission**

(server → AGV)

``` code
{
  "v":1,"ts":1791371300000,"seq":12,"src":"mes",
  "mission_id":"M-0007","wo_id":"WO-002","unit":1,
  "from":"A","to":"C","payload_max_g":1000,
  "map_version":3
}
```

**agv/1/mission/status**

``` code
{
  "v":1,"ts":1791371301500,"seq":55,"src":"hp",
  "mission_id":"M-0007","status":"ACCEPTED",
  "route":["A","B","C"],"reason":null
}
```

**agv/1/cmd**

dan

**agv/1/cmd/ack**

``` code
{ "v":1,"ts":1791371500000,"seq":30,"src":"scada",
  "cmd_id":"C-01HF8","type":"pause","args":{},
  "by":"operator1" }

{ "v":1,"ts":1791371500180,"seq":77,"src":"hp",
  "cmd_id":"C-01HF8","result":"done","reason":null }
```

**agv/1/alarm**

``` code
{
  "v":1,"ts":1791371600000,"seq":8,"src":"stm",
  "alarm_id":"A-000123","code":"OBSTACLE",
  "severity":"WARNING","active":true,
  "data":{"edge":["E","H"],"distance_cm":28}
}
```

### Aturan

- HP agent dan ESP32 masing-masing memasang **Last Will** di `agv/1/conn/hp` dan `agv/1/conn/esp` dengan isi `"offline"`, lalu publish `"online"` (retained) setelah tersambung. Keep-alive 2 s.
- Perintah dengan `cmd_id` yang sudah pernah diterima tidak dijalankan lagi, hanya dibalas ulang hasil sebelumnya (IF-22).
- AGV menolak mission bila `map_version` berbeda dari peta yang dimuat (IF-21).
- Telemetry boleh hilang (QoS 0); status, event, alarm, mission, dan perintah tidak (QoS 1).

## 8 · REST + WebSocket (backend ↔ frontend)

Prefiks `/api`. Autentikasi JWT dengan tiga peran: `viewer`, `operator`, `engineer` (boleh mode Maintenance dan parameter safety). Semua aksi operator dicatat di `audit_log`.

| Metode     | Endpoint                                    | Kegunaan                                           | Peran                      |
|------------|---------------------------------------------|----------------------------------------------------|----------------------------|
| POST       | /api/auth/login                             | Masuk, dapat JWT                                   | semua                      |
| GET        | /api/agv/1                                  | Snapshot status AGV                                | viewer                     |
| POST       | /api/agv/1/commands                         | Kirim perintah, balas cmd_id                       | operator                   |
| GET        | /api/alarms?active=true                     | Daftar alarm                                       | viewer                     |
| POST       | /api/alarms/{id}/ack                        | Acknowledge alarm                                  | operator                   |
| GET · PUT  | /api/edges · /api/edges/{id}                | Status dan blokir edge                             | viewer · operator          |
| GET · PUT  | /api/params                                 | Parameter per kelas                                | viewer · operator/engineer |
| GET        | /api/map · /api/map/sync-status             | Peta aktif; versi aktif vs versi di AGV            | viewer                     |
| GET · PUT  | /api/map/drafts                             | Edit draf peta (termasuk hasil learn_node)         | engineer                   |
| POST       | /api/map/drafts/{id}/publish                | Terbitkan draf sebagai versi baru                  | engineer                   |
| GET · POST | /api/mes/templates                          | Template proses                                    | viewer · engineer          |
| GET · POST | /api/mes/work-orders                        | Daftar dan buat work order                         | viewer · operator          |
| POST       | /api/mes/work-orders/{id}/release · /cancel | Release atau batalkan                              | operator                   |
| POST       | /api/mes/steps/{id}/complete                | Operator menyelesaikan langkah proses di stasiun   | operator                   |
| GET · POST | /api/mes/missions                           | Antrean dan riwayat; transport manual              | viewer · operator          |
| POST       | /api/mes/missions/{id}/cancel               | Batalkan dengan tindakan lanjutan                  | operator                   |
| GET        | /api/mes/kpi?from=&to=                      | KPI rentang waktu                                  | viewer                     |
| GET        | /api/mes/edge-stats                         | Rata-rata waktu tempuh per edge                    | viewer                     |
| GET        | /api/mes/insights                           | Anomali dan perbandingan ETA (bonus, FR-62, FR-63) | viewer                     |

### WebSocket `/ws`

Satu koneksi per browser. Server mengirim pesan dengan amplop `{"type": ..., "data": ...}`. Saat tersambung, server langsung mengirim `snapshot` lengkap, lalu perubahan.

`snapshot` · `telemetry` · `status` · `conn` · `alarm` · `event` · `mission` · `work_order` · `edges` · `cmd_ack` · `kpi` · `insight`

``` code
{ "type": "cmd_ack", "data": { "cmd_id": "C-01HF8", "result": "done", "reason": null } }
```

## 9 · Format peta

Satuan cm, asal di sudut kiri bawah permukaan arena, sumbu x ke kanan, y ke atas, sudut dalam derajat dengan 0° = arah +x dan positif berlawanan jarum jam (IF-23). Edge dua arah; `heading_deg` adalah arah dari `a` ke `b`.

``` code
{
  "map_version": 1,
  "units": "cm",
  "origin": "kiri-bawah",
  "nodes": [
    { "id": "A", "x": 40, "y": 40, "type": "station", "role": "gudang_bahan", "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "B", "x": 140, "y": 40, "type": "tee", "role": null, "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "C", "x": 240, "y": 40, "type": "station", "role": "proses_1", "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "D", "x": 40, "y": 140, "type": "tee", "role": null, "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "E", "x": 140, "y": 140, "type": "cross", "role": null, "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "F", "x": 240, "y": 140, "type": "tee", "role": null, "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "G", "x": 40, "y": 240, "type": "station", "role": "proses_2", "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "H", "x": 140, "y": 240, "type": "tee", "role": null, "rfid_uid": "TBD", "mag_heading_deg": null },
    { "id": "I", "x": 240, "y": 240, "type": "station", "role": "gudang_jadi", "rfid_uid": "TBD", "mag_heading_deg": null }
  ],
  "edges": [
    { "id": "A-B", "a": "A", "b": "B", "length_cm": 100, "heading_deg": 0 },
    { "id": "B-C", "a": "B", "b": "C", "length_cm": 100, "heading_deg": 0 },
    { "id": "D-E", "a": "D", "b": "E", "length_cm": 100, "heading_deg": 0 },
    { "id": "E-F", "a": "E", "b": "F", "length_cm": 100, "heading_deg": 0 },
    { "id": "G-H", "a": "G", "b": "H", "length_cm": 100, "heading_deg": 0 },
    { "id": "H-I", "a": "H", "b": "I", "length_cm": 100, "heading_deg": 0 },
    { "id": "A-D", "a": "A", "b": "D", "length_cm": 100, "heading_deg": 90 },
    { "id": "D-G", "a": "D", "b": "G", "length_cm": 100, "heading_deg": 90 },
    { "id": "B-E", "a": "B", "b": "E", "length_cm": 100, "heading_deg": 90 },
    { "id": "E-H", "a": "E", "b": "H", "length_cm": 100, "heading_deg": 90 },
    { "id": "C-F", "a": "C", "b": "F", "length_cm": 100, "heading_deg": 90 },
    { "id": "F-I", "a": "F", "b": "I", "length_cm": 100, "heading_deg": 90 }
  ]
}
```

## 9b · Sinkronisasi peta HP ↔ SCADA

HP (untuk routing dan verifikasi node) dan SCADA (untuk menggambar posisi AGV) harus memakai peta yang persis sama. Aturannya: **backend adalah pemilik peta**, setiap versi peta tidak pernah diubah setelah diterbitkan, dan sebuah versi baru dianggap aktif hanya setelah HP mengonfirmasi sudah memuatnya.

```mermaid
sequenceDiagram
  autonumber
  participant ENG as Engineer (SCADA)
  participant BE as Backend
  participant MQ as Broker
  participant HP as HP agent
  ENG->>BE: PUT /api/map/drafts (edit node, edge, peran)
  ENG->>BE: POST /api/map/drafts/{id}/publish
  BE->>BE: validasi, beri map_version baru + sha256
  BE->>MQ: arena/map (retained) status PENDING
  MQ->>HP: peta baru
  HP->>HP: validasi skema, graf terhubung, RFID unik, sha256
  alt AGV sedang menjalankan mission
    HP->>HP: tunda, muat setelah IDLE
  end
  HP->>MQ: agv/1/map/ack (map_version, sha256, LOADED)
  MQ->>BE: ack
  BE->>BE: tandai versi AKTIF, reset arena/edges ke versi ini
  BE->>MQ: arena/edges (map_version baru)
  BE-->>ENG: WebSocket: peta sinkron
  
```

### Aturan sinkronisasi

1.  **Versi dan sidik jari.** Setiap peta punya `map_version` (naik terus) dan `sha256` dari JSON kanonik (kunci terurut, tanpa spasi). Dua pihak dianggap sinkron bila keduanya sama.
2.  **HP menyimpan salinan lokal** peta terakhir yang berhasil dimuat. Saat boot, HP memakai salinan itu lalu membandingkan dengan `arena/map` yang retained. Bila berbeda, HP memuat yang baru (saat IDLE) dan mengirim ack.
3.  **Peta tidak pernah diganti di tengah mission.** HP menunda pemuatan sampai IDLE; selama itu status tetap melaporkan `map_version` lama.
4.  **Penolakan eksplisit.** Bila validasi gagal, HP mengirim ack `REJECTED` dengan alasan, tetap memakai peta lama, dan backend membatalkan penerbitan versi itu.
5.  **Dispatch dikunci saat tidak sinkron.** MES tidak mengirim mission bila `map_version` di status AGV berbeda dari versi aktif (IF-21). SCADA menampilkan banner "Peta tidak sinkron" dan alarm `MAP_MISMATCH`.
6.  **Status edge terikat ke versi peta.** `arena/edges` membawa `map_version`; HP mengabaikan status edge dari versi lain. Saat versi berganti, blokir dari deteksi direset, sedangkan blokir operator dibawa bila ID edge masih ada.
7.  **SCADA menggambar dari JSON yang sama.** Peta di layar dirender dari versi aktif di backend, bukan digambar manual, sehingga posisi AGV (koordinat dari telemetry) selalu jatuh di tempat yang benar.

### Data kalibrasi dari AGV ke peta

UID RFID dan arah magnet setiap node hanya bisa diukur oleh AGV di arena. Alurnya kebalikan dari di atas: di mode `MAINTENANCE`, engineer memberi perintah `learn_node` saat AGV berada di sebuah node; HP membaca UID dan heading lalu mengirim event `node_learned`; backend mengisinya ke **draf** peta, bukan ke versi aktif. Setelah semua node terisi, engineer menerbitkan draf itu sebagai versi baru melalui alur di atas.

**arena/map**

(retained)

``` code
{
  "v":1,"ts":1791372000000,"seq":3,"src":"backend",
  "map_version":4,
  "sha256":"9f2c…e1",
  "state":"PENDING",
  "map":{ ...isi format bagian 9... }
}
```

**agv/1/map/ack**

``` code
{
  "v":1,"ts":1791372001200,"seq":61,"src":"hp",
  "map_version":4,"sha256":"9f2c…e1",
  "result":"LOADED","reason":null
}
```

## 10 · Koleksi MongoDB

| Koleksi       | Isi utama                                                                                                                                                                                                                        | Index / catatan                                |
|---------------|----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|------------------------------------------------|
| templates     | nama, langkah \[{type: transport\|process, from, to \| station}\]                                                                                                                                                                | unik per nama                                  |
| work_orders   | template, qty, status, released_at, completed_at                                                                                                                                                                                 | status, released_at                            |
| units         | wo_id, index, langkah dan statusnya, waktu tiap langkah                                                                                                                                                                          | wo_id                                          |
| missions      | mission_id, wo_id, unit, from, to, status, route, eta, timeline status, berat loading/unloading, halangan, reroute, agregat operasional (arus rata-rata/puncak per motor, suhu maks, energi, waktu per edge, baterai awal/akhir) | status + created_at; dasar FR-42, FR-64        |
| insights      | hasil deteksi anomali dan prediksi ETA (bonus): jenis, objek (motor, edge), nilai, skor, waktu                                                                                                                                   | ts; FR-62, FR-63                               |
| events        | dari agv/1/event                                                                                                                                                                                                                 | ts; TTL 30 hari                                |
| alarms        | alarm_id, code, severity, active, raised_at, cleared_at, ack_by                                                                                                                                                                  | active                                         |
| agv_state_log | perubahan state dan mode dengan waktu                                                                                                                                                                                            | ts; dasar availability dan utilisasi           |
| telemetry     | telemetry di-downsample ke 1 Hz                                                                                                                                                                                                  | time-series collection, TTL 7 hari             |
| edges         | status blokir, sumber, jumlah blokir berulang, statistik waktu tempuh                                                                                                                                                            | id edge                                        |
| params        | key, value, kelas, batas                                                                                                                                                                                                         | key                                            |
| maps          | map_version, sha256, isi peta, state (DRAFT, PENDING, ACTIVE, REJECTED, RETIRED), acked_at                                                                                                                                       | map_version; versi tidak diubah setelah terbit |
| audit_log     | siapa, aksi, data, waktu                                                                                                                                                                                                         | ts; termasuk perubahan parameter (SR-36)       |
| users         | username, hash password, peran                                                                                                                                                                                                   | username                                       |

## 11 · KPI MES

Dihitung dari `missions`, `units`, dan `agv_state_log` pada rentang waktu yang dipilih. Rumus ini mengikuti konsep mata kuliah MES: cycle time, lead time, production rate, utilisasi, dan OEE.

**Cycle time mission**

$$
CT_m = t_{\text{completed}} - t_{\text{dispatched}}
$$

Lama AGV mengerjakan satu mission, termasuk loading dan unloading.

**Lead time unit**

$$
LT_u = t_{\text{unit selesai}} - t_{\text{WO released}}
$$

Termasuk antre, transport, dan proses di stasiun.

**Waktu antre**

$$
Q_m = t_{\text{dispatched}} - t_{\text{queued}}
$$

Selisih lead time dan cycle time; menunjukkan kapasitas AGV kurang atau tidak.

**Production rate**

$$
R_p = \frac{N_{\text{unit selesai}}}{T_{\text{periode}}}\ \text{(unit/jam)}
$$

**Utilisasi**

$$
U = \frac{\sum CT_m}{T_{\text{tersedia}}}
$$

T tersedia: AGV online dan bukan MAINTENANCE.

**Availability**

$$
A = \frac{T_{\text{tersedia}} - T_{\text{FAULT, SAFE\_STOP, E\_STOP}}}{T_{\text{tersedia}}}
$$

**Performance**

$$
P = \min\!\left(1,\ \frac{\sum \hat{t}_m}{\sum t_m}\right)
$$

t̂ = ETA **teori** dengan parameter tetap (atau waktu simulasi Unity per edge bila tersedia), t = waktu aktual.

ETA yang dikalibrasi EWMA dari waktu aktual tetap dipakai untuk perkiraan di MES (FR-59), tetapi **tidak** sebagai acuan Performance. Kalau acuannya belajar dari waktu aktual, P mendekati 1 dengan sendirinya dan tidak mengukur apa-apa.

**Data kosong.** A, P, Q, dan OEE bernilai `null` ("belum ada data") bila tidak ada waktu tersedia atau mission yang dievaluasi. Jangan mengembalikan 1,0.

**Quality**

$$
Q = \frac{N_{\text{mission tanpa insiden}}}{N_{\text{mission selesai}} + N_{\text{mission gagal}}}
$$

Insiden: PAYLOAD_LOST, BUMPER, atau gagal.

**OEE AGV**

$$
OEE = A \times P \times Q
$$

### ETA default dan kalibrasi

Selama statistik edge belum cukup, ETA dihitung dari teori memakai parameter perilaku, lalu perlahan digantikan oleh waktu nyata.

**ETA teori satu mission**

$$
\hat{t}_m = \sum_{e \in \text{rute}} \frac{\ell_e}{v_{\text{edge}}} + n_{\text{node}}\,\Delta t_{\text{approach}} + n_{90}\,t_{90} + n_{180}\,t_{180} + t_{\text{load}} + t_{\text{unload}}
$$

v_edge = 0,12 m/s (usulan OPEN-19); n_node = jumlah node yang dilalui termasuk tujuan.

**Tambahan waktu melambat di node**

$$
\Delta t_{\text{approach}} = d_{\text{app}}\left(\frac{1}{v_{\text{app}}} - \frac{1}{v_{\text{edge}}}\right) = 0{,}15\left(\frac{1}{0{,}06} - \frac{1}{0{,}12}\right) = 1{,}25\ \text{s}
$$

**Waktu putar**

$$
t_{90} \approx \frac{\pi/2}{\omega} \approx 3{,}1\ \text{s},\qquad t_{180} \approx 6{,}3\ \text{s}
$$

ω = 0,5 rad/s (FR-50). Tidak ada waktu pindai: area sapuan tidak dipindai sebelum putar (OPEN-07).

**Default loading dan unloading**

$$
t_{\text{load}} = t_{\text{unload}} = 20\ \text{s}
$$

Diganti rata-rata nyata per stasiun.

**Kalibrasi per edge (EWMA)**

$$
\bar{t}_e \leftarrow (1-\alpha)\,\bar{t}_e + \alpha\,t_e,\qquad \alpha = 0{,}2
$$

Nilai teori dipakai sampai edge punya minimal 3 sampel; waktu putar dan loading dikalibrasi dengan cara yang sama.

**Contoh A → C (rute A-B-C, tanpa belok)**

$$
\hat{t} = \frac{200}{12} + 2(1{,}25) + 20 + 20 \approx 59{,}2\ \text{s}
$$

## 12 · Frame serial (HP ↔ ESP32 ↔ STM32)

Biner, little-endian, sama di semua hop. ESP32 adalah hub: meneruskan frame antara HP dan F401 apa adanya, menerima frame housekeeping dari F103, dan menambah frame supervisi sendiri. Detail field adalah keputusan lead; struktur berikut adalah titik awal.

``` code
| 0xAA 0x55 | len (u8) | type (u8) | seq (u8) | payload (len byte) | CRC16-CCITT (u16) |
```

| Type | Nama       | Arah                | Payload                                                                                      | Frekuensi    |
|------|------------|---------------------|----------------------------------------------------------------------------------------------|--------------|
| 0x01 | CMD_VEL    | HP → STM            | v (i16, mm/s), ω (i16, mrad/s)                                                               | 20 Hz        |
| 0x02 | HEARTBEAT  | HP → ESP, ESP → STM | counter (u16)                                                                                | 10 Hz        |
| 0x03 | SET_PARAM  | HP → STM            | id (u8), nilai (f32)                                                                         | saat perlu   |
| 0x04 | CMD_STATE  | HP → STM            | stop, enable, reset_fault, lock (u8)                                                         | saat perlu   |
| 0x81 | TELEM      | STM → HP            | enc L/R (i32), x, y, θ (f32), v, ω (i16), sensor jarak ToF (u16 ×3), IR posisi (i16), flag (u32) | 50 Hz        |
| 0x82 | FAULT      | STM → HP            | kode (u8), data (u16)                                                                        | saat terjadi |
| 0x83 | NODE       | STM → HP            | UID RFID (4–7 byte), tipe persimpangan (u8)                                                  | saat terbaca |
| 0x84 | PAYLOAD    | F103 → HP           | berat (i32, g), stabil (u8)                                                                  | 10 Hz        |
| 0x85 | HOUSEKEEP  | F103 → HP           | V_BAT, V_MOT (u16, mV), T_driver, T_baterai (i16, 0,1 °C), tegangan sel ×4 dan rail tersaklar (u16, mV) | 1 Hz |
| 0x86 | POWER      | STM → HP            | arus INA226 + 6 kanal INA3221 (i16, mA), flag alert (u8)                                     | 5 Hz         |
| 0x90 | SUPERVISOR | ESP → HP            | hp_alive, stm_alive, f103_alive, safe_ok (u8), v_baterai (u16)                               | 1 Hz         |
| 0x7F | ACK        | dua arah            | seq yang dibalas, hasil (u8)                                                                 | per perintah |

STM32 berhenti sendiri bila tidak menerima `CMD_VEL` atau `HEARTBEAT` valid selama 200 ms (SR-11).

## 13 · Siapa bisa mulai apa, sekarang

**Simulator AGV (dikerjakan pertama)**

Simulator Unity (`unity-sim/`) berperan sebagai AGV: menerima mission dan perintah, berjalan di peta 9 node dengan kecepatan dari `default_params.json`, mengirim telemetry, status, event, dan alarm sesuai kontrak. Simulator adalah **acuan teoretis tanpa noise**: diameter roda 0,060 m, lebar sumbu roda diukur dari sasis jadi, tiga ToF depan, bumper depan/kiri/kanan, tanpa radar putar. Jangan menambahkan noise buatan. Bila AGV fisik sudah ada, simulator pindah ke prefix `sim/1` (bagian 7). Opsional: mode bayangan (digital twin), yaitu simulator berlangganan `agv/1/telemetry` dan hanya memperagakan pose AGV nyata.

**Backend**

Bridge MQTT, koleksi MongoDB, REST, WebSocket hub, dispatcher FIFO, perhitungan KPI.

**Frontend SCADA**

Peta live dan panel kontrol, terhadap WebSocket dan REST; awalnya dengan data dari simulator.

**Frontend MES**

Work order, antrean, stasiun, KPI, riwayat.

**HP agent**

State machine, routing Dijkstra dengan tie-break, eksekusi mission, klien MQTT; frame serial ke ESP32 bisa diuji dengan loopback.

**Firmware**

Frame serial, timeout, kontrol motor; diuji dari laptop lewat USB-serial sebelum HP terhubung.

Kontrak ini disimpan di repository bersama (`contracts/`: `enums.json`, `map.json`, contoh payload). Perubahan apa pun lewat pull request yang disetujui lead, dengan menaikkan `v`.


## Ekstensi v1.3 — eksplorasi dan prediksi operasional

- `explore_start`: engineer, simulator, Semi-Otomatis, IDLE, pose awal sah dan RFID terbaca, tanpa misi/antrean/muatan. Peta pengetahuan dimulai dari satu pengamatan RFID awal, tanpa adjacency arena. Sensor membaca geometri `PhysicalArenaMap` yang tetap.
- `explore_stop`: akhiri pada node berikutnya. Pause/stop/interlock lama tetap berlaku.
- Event `exploration_progress`: `mode=DISCOVER_EMPTY_MAP`, `status`, `phase`, `verified_nodes`, `verified_edges`, `frontier_count`, `graph_json`. Grafik memuat UID, koordinat odometri, panjang edge dan arah hasil pengamatan. Tidak mengandung penetapan peran stasiun otomatis.
- Mission boleh membawa `route` opsional dari MES. Unity memvalidasi endpoint, edge, siklus dan blokir saat akan memulai perjalanan pengantaran; jika rekomendasi tidak sah, kembali ke router lokal.
- API `/api/intelligence`: prediksi, hasil eksplorasi, dan model kondisi. `/train` dan `/dataset` memerlukan engineer. Pelatihan per sumber; fitur ETA dibekukan saat dispatch, evaluasi berdasarkan urutan waktu. Model regresi hanya aktif bila galat uji lebih kecil dari baseline.
- `/label-normal` memberi label eksplisit pada rentang telemetri yang sudah ditinjau engineer. Model kondisi tidak mengambil alih interlock atau mengubah state AGV.
- Semua prediksi terpisah dari acuan Performance tetap. Model simulator tidak digunakan untuk sumber real. Firmware lama tetap dapat mengabaikan ekstensi; perintah eksplorasi saat ini ditolak untuk sumber real.
- `POST /api/intelligence/exploration/draft?source=sim`: engineer mengirim `graph_sha256`, `base_map_version` dan `assignments` (`ID hasil penemuan → ID peta aktif`). Server menolak hasil belum lengkap, hash/versi kedaluwarsa, UID ganda, angka tidak hingga, graf terputus atau penetapan identitas yang tidak lengkap. Peran MES diwarisi dari identitas yang dipilih. Tidak mengubah peta aktif saat draf disimpan.
- Penerbitan draf hasil simulator memakai alur `/api/map/drafts/{draft_id}/publish` dan ack peta yang sudah ada. Mode pengganti `agv/1`, robot diam, tanpa misi dan AGV fisik offline diperlukan. Versi baru berstatus PENDING sampai ack LOADED dengan hash cocok; simulator pembanding `sim/1` tidak mengaktifkan peta bersama. Pembaca topologi dan siaran edge hanya memuat edge peta aktif, sementara dokumen edge lama tetap menjadi riwayat.
