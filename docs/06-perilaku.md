*Kelompok 1 · Dokumentasi pembuatan · Perilaku v0.2*

# Perilaku AGV Kelompok 1

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/1orJt1Gm15WhpxyUWvcBpF> (belum diperbarui). Perubahan: kecepatan baru (usulan OPEN-19), state `CHARGING`, putar di tempat hanya di node dengan bumper samping (tanpa pemindaian area sapuan), tanpa sensor batas tray, ESP32 juga mengawasi F103.

State machine dan alur perilaku AGV di tiga lapisan: HP agent (mission dan navigasi), STM32 (gerak dan safety), dan ESP32 (supervisi). Setiap transisi merujuk ke ID requirement. Nama state di halaman ini adalah enum resmi yang dipakai di kontrak protokol.

## 1 · Tiga lapisan, tiga state machine

**HP agent**

Memutuskan ke mana AGV pergi: mission, rute, node, halangan, antrean. Tidak pernah dipercaya untuk menghentikan AGV dalam keadaan darurat.

**STM32**

Menjalankan gerak dan menjaga safety lokal: timeout perintah, arus, encoder, garis hilang, halangan. Fault di sini dikunci sampai direset operator.

**ESP32**

Mengawasi kedua controller lain, memegang SAFE_OK, melapor ke SCADA lewat jalurnya sendiri, dan bisa menyalakan ulang HP.

Ketiganya saling melengkapi: bila HP salah keputusan, STM32 dan rantai hardware tetap menghentikan AGV; bila STM32 hang, ESP32 menurunkan SAFE_OK; bila keduanya gagal, E-stop memutus daya motor.

## 2 · Mode operasi

Mode dan state adalah dua hal terpisah: mode menyatakan siapa yang memberi perintah, state menyatakan apa yang sedang dikerjakan. Perpindahan mode hanya saat AGV diam (FR-40).

```mermaid
stateDiagram-v2
  [*] --> MANUAL: setelah boot
  MANUAL --> AUTO: diam + pose valid
  MANUAL --> SEMI_AUTO: diam + pose valid
  MANUAL --> MAINTENANCE: diam + peran engineer
  AUTO --> MANUAL: diam
  AUTO --> SEMI_AUTO: diam + tanpa mission aktif
  SEMI_AUTO --> AUTO: diam + antrean kosong
  SEMI_AUTO --> MANUAL: diam
  MAINTENANCE --> MANUAL: diam
  
```

| Mode        | Sumber gerak                 | Mission MES | Reroute otomatis | Batas kecepatan                                 |
|-------------|------------------------------|-------------|------------------|-------------------------------------------------|
| AUTO        | Rute dari HP                 | Ya (FR-58)  | Ya               | 0,15 m/s                                        |
| SEMI_AUTO   | Antrean node dari operator   | Tidak       | Tidak (FR-53)    | 0,15 m/s                                        |
| MANUAL      | v, ω dari operator (deadman) | Tidak       | —                | 0,10 m/s (SR-35)                                |
| MAINTENANCE | Manual + perintah kalibrasi  | Tidak       | —                | 0,10 m/s, parameter safety boleh diubah (SR-36) |

AGV menyala di MANUAL sehingga tidak pernah bergerak sendiri setelah boot. Masuk ke AUTO atau SEMI_AUTO mensyaratkan pose valid.

## 3 · State HP agent

### Operasional

```mermaid
stateDiagram-v2
  [*] --> BOOT
  BOOT --> POSE_UNKNOWN: peta dimuat
  POSE_UNKNOWN --> IDLE: set_pose operator
  POSE_UNKNOWN --> VERIFY_POSE: pose terakhir tersimpan
  VERIFY_POSE --> IDLE: node berikut cocok
  VERIFY_POSE --> POSE_UNKNOWN: tidak cocok
  IDLE --> MOVING: mission, antrean, atau manual_vel
  MOVING --> AT_STATION: tiba di stasiun tahap
  AT_STATION --> MOVING: confirm_loaded
  AT_STATION --> IDLE: confirm_unloaded
  MOVING --> IDLE: tujuan tercapai atau stop
  MOVING --> WAIT_OBSTACLE: halangan di edge
  WAIT_OBSTACLE --> MOVING: hilang atau reroute
  WAIT_OBSTACLE --> WAIT_DECISION: tidak ada rute atau SEMI_AUTO
  WAIT_DECISION --> MOVING: keputusan operator
  WAIT_DECISION --> IDLE: batal di tempat
  MOVING --> PAUSED: pause
  PAUSED --> MOVING: resume
  PAUSED --> IDLE: stop
  
```

### Lapisan safety (berlaku dari state mana pun)

```mermaid
stateDiagram-v2
  OPERASIONAL --> SAFE_STOP: fault STM32, SAFE_OK turun, link SCADA putus, sensor gagal
  OPERASIONAL --> E_STOP: kontak E-stop terbuka
  OPERASIONAL --> LOW_BATTERY: baterai kritis
  OPERASIONAL --> CHARGING: charger tercolok (CHG_DET), AGV diam
  CHARGING --> IDLE: charger dicabut
  SAFE_STOP --> FAULT: AGV diam
  E_STOP --> FAULT: tombol dilepas
  FAULT --> POSE_UNKNOWN: reset_fault dan AGV sempat dipindah
  FAULT --> IDLE: reset_fault dan pose masih valid
  LOW_BATTERY --> [*]: HP shutdown terkontrol (FR-43)
  
```

### Enum resmi

`BOOT` · `POSE_UNKNOWN` · `VERIFY_POSE` · `IDLE` · `MOVING` · `AT_STATION` · `WAIT_OBSTACLE` · `WAIT_DECISION` · `PAUSED`

`SAFE_STOP` · `E_STOP` · `FAULT` · `LOW_BATTERY` · `CHARGING`

`CHARGING`: motor dikunci firmware selama charger tercolok (keputusan 28 Okt). Perintah gerak ditolak dengan alarm `CHARGER_CONNECTED` (INFO). Bila charger tercolok saat AGV bergerak, AGV melakukan RAMP_STOP dulu.

Detail dikirim di field `substate`: `EDGE_CHECK`, `FOLLOW_LINE`, `APPROACH_NODE`, `AT_NODE`, `TURNING`, `RETURNING`, `MANUAL_DRIVE`, `LOADING`, `UNLOADING`.

### Aturan state

- Setelah `FAULT`, AGV tidak melanjutkan mission sendiri. Operator memilih lanjutkan, kembali ke node terdekat, atau batalkan (FR-36, SR-03).
- Bila selama `FAULT` terdeteksi AGV diangkat atau bergerak tanpa perintah, pose dinyatakan tidak valid (FR-34).
- `PAUSED` menghentikan AGV dengan deselerasi normal di tempat, termasuk di tengah edge; `stop` menghentikan lalu membatalkan tugas gerak saat ini.

## 4 · Perilaku di dalam MOVING

```mermaid
stateDiagram-v2
  [*] --> EDGE_CHECK
  EDGE_CHECK --> FOLLOW_LINE: edge berikut bebas (FR-46)
  EDGE_CHECK --> HALANGAN: ada benda di awal edge
  FOLLOW_LINE --> APPROACH_NODE: sisa jarak edge kurang dari 15 cm
  FOLLOW_LINE --> HALANGAN: benda di zona deteksi
  FOLLOW_LINE --> RETURNING: blokir mendesak atau reroute
  APPROACH_NODE --> AT_NODE: penanda garis dan RFID terbaca
  AT_NODE --> SELESAI: node tujuan
  AT_NODE --> EDGE_CHECK: edge berikut lurus
  AT_NODE --> TURNING: edge berikut beda arah
  TURNING --> EDGE_CHECK: heading dalam toleransi dan garis diterima (FR-60)
  RETURNING --> APPROACH_NODE: kembali ke node sebelumnya
  
```

| Substate      | Yang dilakukan                                                                                                                         | Kecepatan                            | Requirement         |
|---------------|----------------------------------------------------------------------------------------------------------------------------------------|--------------------------------------|---------------------|
| EDGE_CHECK    | AGV diam menghadap edge berikut; sensor halangan memeriksa awal edge; status blokir edge dicek ulang                                   | 0                                    | FR-46, FR-54        |
| FOLLOW_LINE   | PID line following, odometri jarak, koreksi heading terhadap arah edge                                                                 | 0,12 m/s                             | PR-02, PR-10, FR-35 |
| APPROACH_NODE | Melambat, mencari penanda garis node, membaca RFID; zona halangan boleh dipersingkat ke 20 cm bila node tujuan                         | 0,06 m/s                             | PR-02, FR-44, FR-47 |
| AT_NODE       | Berhenti tepat di node (poros di atas node), konfirmasi UID, reset odometri ke koordinat node, simpan pose (FR-31), ambil node berikut | 0                                    | PR-11, FR-31, FR-33 |
| TURNING       | Hanya di node. Zero-radius turn dengan gyro; bumper samping tertekan → berhenti (SR-27); berhenti saat heading dalam toleransi dan garis baru terdeteksi | ≤ 0,5 rad/s | FR-23, FR-50, FR-60 |
| RETURNING     | Putar balik 180° di tengah edge (bumper samping aktif; perlu disetujui ulang bersama FR-50), lalu line following ke node sebelumnya       | 0,12 m/s                             | FR-19, FR-26        |

Garis hilang lebih dari 5 cm di substate mana pun memicu `SAFE_STOP` (SR-24). Mundur lebih dari 5 cm tidak pernah dilakukan; koreksi posisi di node maksimal 5 cm (FR-51).

## 5 · Eksekusi mission (mode AUTO)

```mermaid
flowchart TD
  A["Terima mission"] --> B{"map_version sama,<br>IDLE, mode AUTO,<br>baterai di atas peringatan?"}
  B -->|"tidak"| R["REJECTED + alasan"]
  B -->|"ya"| C["Hitung rute ke node asal<br>Dijkstra + biaya edge + tie-break"]
  C --> D["ACCEPTED (kirim rute)"]
  D --> E["TO_PICKUP: jalankan rute"]
  E --> F["Tiba di node asal:<br>AT_STATION / LOADING, driver dikunci"]
  F --> G{"Berat stabil dan ≤ batas PR-12?"}
  G -->|"tidak ada barang"| G1["Tunggu"] --> G
  G -->|"melebihi batas"| G2["Alarm OVERWEIGHT, tunggu"] --> G
  G -->|"ya"| H{"confirm_loaded?"}
  H -->|"ya"| I["Hitung rute ke tujuan"]
  I --> J["TO_DROPOFF: jalankan rute,<br>pantau payload (FR-04a)"]
  J --> K["Tiba di tujuan:<br>AT_STATION / UNLOADING, driver dikunci"]
  K --> L{"Berat turun dan<br>confirm_unloaded?"}
  L -->|"ya"| M["COMPLETED, tare ulang"]
  M --> N["IDLE"]
  
```

### Di setiap node yang dilewati

1.  Cocokkan UID RFID dengan node yang diharapkan; tidak cocok → berhenti, `RFID_MISMATCH`, minta pose (SR-25).
2.  Periksa tingkat baterai. Bila *rendah*: bandingkan energi untuk menyelesaikan mission dengan energi kembali ke node asal, pilih yang cukup (FR-37).
3.  Ambil status edge terbaru; bila edge berikut kini terblokir, hitung ulang rute dari node ini.
4.  Kirim event `node_reached`; MES memperbarui ETA.

## 6 · Halangan, blokir, dan reroute

```mermaid
flowchart TD
  O0["Benda di zona deteksi<br>dan heading searah edge (FR-45)"] --> O1["Deselerasi darurat, berhenti,<br>WAIT_OBSTACLE"]
  O1 --> O2{"Mode"}
  O2 -->|"SEMI_AUTO"| D1["WAIT_DECISION"]
  O2 -->|"AUTO"| O3["Tunggu T_wait (default 12 s)"]
  O3 --> O4{"Masih ada?"}
  O4 -->|"tidak"| OK["Lanjut rute semula (FR-18)"]
  O4 -->|"ya"| O5["event edge_blocked_detected<br>backend menandai edge"]
  O5 --> O6["Putar balik 180°<br>(bumper samping aktif)"]
  O6 --> O7["Kembali ke node sebelumnya"]
  O7 --> O8["Hitung rute baru tanpa edge itu"]
  O8 --> O9{"Ada rute?"}
  O9 -->|"ya"| RR["Lanjut, event reroute"]
  O9 -->|"tidak"| D2["WAIT_DECISION,<br>alarm NO_ROUTE (FR-21)"]
  D2 --> D3{"Keputusan operator (FR-27)"}
  D3 -->|"WAIT"| O8
  D3 -->|"RETURN_ORIGIN"| RO["Rute ke node asal"]
  D3 -->|"CANCEL_STAY"| CS["Batalkan mission, diam"]
  D3 -->|"MANUAL"| MN["Mode MANUAL"]
  
```

**Blokir oleh operator**

Biasa: berlaku saat AGV menetapkan node sub-tujuan berikutnya. Mendesak: AGV berhenti, putar balik, kembali ke node sebelumnya, lalu hitung ulang (FR-26). Hanya operator yang bisa membukanya (FR-24).

**Blokir dari deteksi**

Dibuka otomatis setelah waktu backoff: T_(n) = T₀·2^(n−1), maksimum T_(max). Setelah 3 kali terblokir berturut-turut, edge tetap terblokir sampai operator membukanya (FR-25, FR-25a).

## 7 · Startup dan pemulihan pose

```mermaid
flowchart TD
  S0["Daya logika menyala"] --> S1["HP boot, service agent start otomatis"]
  S1 --> S2["Muat peta lokal,<br>bandingkan dengan arena/map"]
  S2 --> S3["State POSE_UNKNOWN, mode MANUAL"]
  S3 --> S4{"Ada set_pose dari operator?"}
  S4 -->|"ya"| ID["IDLE, pose valid"]
  S4 -->|"tidak"| S5{"Pose terakhir tersimpan?"}
  S5 -->|"tidak"| W["Tunggu operator,<br>alarm POSE_UNKNOWN"]
  S5 -->|"ya"| S6{"Magnetometer cocok<br>dengan arah edge?"}
  S6 -->|"tidak / tidak yakin"| W
  S6 -->|"ya"| S7["VERIFY_POSE:<br>gerakan pertama dengan kecepatan dikurangi"]
  S7 --> S8{"Node berikut: UID dan<br>panjang edge cocok?"}
  S8 -->|"ya"| ID
  S8 -->|"tidak"| W
  
```

AGV tidak pernah bergerak sendiri saat boot. Verifikasi pose terjadi pada gerakan pertama yang diperintahkan operator atau mission, dengan kecepatan dikurangi (FR-32). Kapan pun IMU mendeteksi AGV diangkat, pose langsung tidak valid (FR-34).

## 8 · Baterai

```mermaid
flowchart LR
  OK["OK"] -->|"sisa ≤ 30%"| WR["PERINGATAN<br>mission berjalan diteruskan,<br>mission baru ditolak"]
  WR -->|"sisa ≤ 20%"| LO["RENDAH<br>bandingkan energi:<br>selesaikan atau kembali ke asal"]
  LO -->|"sisa ≤ 10% atau<br>V di bawah 12,0 V"| CR["KRITIS<br>berhenti terkontrol,<br>LOW_BATTERY"]
  CR --> SD["HP shutdown terkontrol,<br>ESP32 tetap melapor"]
  
```

Threshold mengikuti usulan OPEN-02 dan dikalibrasi setelah T7. Energi per meter untuk perbandingan diambil dari pengukuran INA226.

## 9 · State machine STM32

```mermaid
stateDiagram-v2
  [*] --> INIT
  INIT --> DISABLED: self-test sensor lolos
  INIT --> FAULT: self-test gagal
  DISABLED --> RUN: CMD_STATE enable, SAFE_OK tinggi, bumper OK
  RUN --> RAMP_STOP: v = 0, halangan, charger tercolok
  RAMP_STOP --> RUN: perintah gerak valid baru
  RAMP_STOP --> DISABLED: diam lebih dari 1 s
  RUN --> LOCKED: CMD_STATE lock
  LOCKED --> DISABLED: unlock
  RUN --> FAULT: timeout, arus lebih, encoder tidak cocok, sensor gagal, garis hilang, diangkat, bumper
  FAULT --> DISABLED: reset_fault dan penyebab sudah hilang
  RUN --> ESTOP: daya motor hilang
  ESTOP --> FAULT: daya motor kembali
  
```

| State     | EN_STM | Keterangan                                                                             |
|-----------|--------|----------------------------------------------------------------------------------------|
| INIT      | LOW    | Cek sensor I²C, encoder, ADC; kirim versi firmware                                     |
| DISABLED  | LOW    | Default setelah boot dan setelah reset fault                                           |
| RUN       | HIGH   | Mengikuti CMD_VEL dengan ramp; menghentikan diri bila tidak ada CMD_VEL 200 ms (SR-11) |
| RAMP_STOP | HIGH   | Deselerasi 0,5 m/s² (normal) atau 1,0 m/s² (halangan); tidak latch                     |
| LOCKED    | LOW    | Loading dan unloading (FR-03)                                                          |
| FAULT     | LOW    | Latch; hanya keluar dengan reset_fault                                                 |
| ESTOP     | LOW    | Terdeteksi dari kutub 2 saklar E-stop (`E_STOP_IN`, PC10)                              |

## 10 · State machine ESP32 (supervisor)

```mermaid
stateDiagram-v2
  [*] --> STARTUP
  STARTUP --> NORMAL: heartbeat HP dan STM32 diterima
  NORMAL --> HP_LOST: heartbeat HP hilang 500 ms
  NORMAL --> STM_LOST: heartbeat STM32 hilang 200 ms
  HP_LOST --> NORMAL: heartbeat HP kembali
  HP_LOST --> HP_RESTART: hilang lebih dari 60 s
  HP_RESTART --> HP_LOST: tekan tombol power, tunggu 90 s
  STM_LOST --> NORMAL: heartbeat STM32 kembali
  
```

- `SAFE_OK` HIGH hanya di `NORMAL`. Saat kembali ke NORMAL, AGV tetap diam karena STM32 masih di FAULT sampai operator me-reset.
- Di setiap transisi, ESP32 mengirim alarm lewat MQTT miliknya sendiri (`HP_HEARTBEAT_LOST`, `STM_HANG`), sehingga SCADA tahu penyebabnya walau HP mati.
- `HP_RESTART` hanya dicoba satu kali per kejadian; bila HP tetap hilang, ESP32 berhenti mencoba dan alarm tetap aktif.
- **F103 (v0.2, usulan):** ESP32 juga menerima heartbeat F103. F103 hilang lebih dari 1 s → ESP32 mereset F103 lewat NRST sekali dan mengirim `SENSOR_FAULT` (WARNING); mission baru ditolak selama suhu dan tegangan tidak terbaca. SAFE_OK tidak diturunkan, karena F103 tidak memegang fungsi gerak. Bila suhu kritis tidak bisa dipastikan lebih dari 10 s, AGV masuk `SAFE_STOP`.
- ESP32 bisa mereset F401 dan F103 (NRST) dan memaksa bootloader (BOOT0), jadi kedua STM32 bisa di-flash lewat ESP32.

## 11 · Parameter perilaku

Nilai awal; kelas mengikuti FR-28 (O = operasional, S = safety, A = batas absolut firmware).

| Parameter                   | Default     | Kelas | Requirement  |
|-----------------------------|-------------|-------|--------------|
| obstacle_wait_s             | 12          | O     | FR-17, PR-19 |
| edge_reopen_base_s (T₀)     | 30          | O     | FR-25a       |
| edge_reopen_max_s (T_(max)) | 240         | O     | FR-25a       |
| edge_block_repeat_limit     | 3           | O     | FR-25a       |
| heading_tolerance_deg       | 12          | O     | FR-45, FR-60 |
| approach_distance_cm        | 15          | O     | PR-02        |
| v_edge / v_approach (m/s)   | 0,12 / 0,06 | O     | PR-02        |
| v_max (m/s)                 | 0,15        | S     | PR-01        |
| v_manual_max (m/s)          | 0,10        | S     | SR-35        |
| obstacle_zone_cm            | 35 (min 20) | S     | PR-16        |
| line_lost_cm                | 5           | S     | SR-24        |
| scada_link_timeout_s        | 3           | S     | SR-29        |
| cmd_timeout_ms              | 200         | A     | SR-11        |
| hp_heartbeat_timeout_ms     | 500         | A     | SR-12        |
| decel_emergency (m/s²)      | 1,0         | A     | PR-05        |
| reverse_max_cm              | 5           | A     | FR-51        |
