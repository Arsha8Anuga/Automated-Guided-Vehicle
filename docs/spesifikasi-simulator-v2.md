*Kelompok 1 · Simulator Unity · Spesifikasi v2 (draf, 13 November 2026)*

# Spesifikasi Simulator Unity v2: Model 3D, Fungsi Inti Gerak, dan ML

Dokumen ini adalah acuan untuk mengubah `unity-sim/` (atau untuk agen AI yang mengerjakannya). Belum ada kode yang diubah. Keputusan lain tetap mengikuti `AGENTS.md`, `docs/05-kontrak-protokol.md` (kontrak v1.1), dan `docs/revisi-2026-11-13.md`.

Status butir di dokumen ini:
- **Keputusan** = sudah diputuskan Zena.
- **Usulan** = rekomendasi; nilainya boleh diubah tim.
- **Terbuka** = belum diputuskan; agen tidak boleh memutuskannya sendiri.

## 0. Prinsip

1. **Ideal, tanpa noise.** Simulator tetap acuan teoretis. Tidak ada selip, noise sensor, jitter, atau gangguan acak.
2. **Isi fungsinya mengikuti AGV asli.** Gerak tidak lagi ditempel langsung di sepanjang edge. AGV virtual membaca garis lewat array IR, dikendalikan PID, digerakkan dua roda N20, dan mengukur dirinya lewat encoder, sama seperti firmware.
3. **Logika kendali ditulis sebagai kelas C# murni** (tanpa `UnityEngine`), dengan struktur fungsi yang sama dengan firmware STM32: baca sensor → hitung posisi garis → PID → setpoint roda. Tujuannya: logika bisa diuji di Unity lalu dipindahkan ke C dengan perubahan minimal, dan perbedaan perilaku simulator lawan AGV nyata benar-benar berasal dari dunia fisik, bukan dari dua algoritme yang berbeda.
4. **Deterministik.** Kendali berjalan di `FixedUpdate` dengan langkah tetap. Dua kali menjalankan mission yang sama memberi hasil yang sama.

## 1. Model 3D

### 1.1 Keputusan

| Butir | Nilai |
|---|---|
| Base | **Panjang 300 mm (sumbu maju) × lebar 200 mm** (keputusan 13 Nov, menggantikan 300 × 300 mm) |
| Susunan | Mengikuti dokumen desain (`02-desain-arena-agv.md`): base, dek tengah, dek atas dengan tray, standoff di antaranya |
| Penggerak | Motor N20 + roda Ø60 mm, poros roda di tengah panjang badan |
| Tumpuan | 4 ball caster di sudut, bersuspensi pegas |
| Sensor | Array IR 8 kanal di depan bawah, 3 VL53L0X di depan, RFID di bawah poros |
| Pelindung | Bumper depan, kiri, kanan (tanpa belakang; OPEN-20) |
| Atas | Tray dengan bibir di atas load cell, E-stop di sudut belakang, dudukan HP, 8 LED status |

### 1.2 Usulan dimensi (boleh disesuaikan setelah sasis jadi)

Koordinat lokal AGV: +Z maju, +X kanan, +Y atas. Titik asal di tengah poros roda, di permukaan lantai.

| Bagian | Ukuran (P × L × T, mm) | Posisi pusat (X, Y, Z mm) | Catatan |
|---|---|---|---|
| Base | 300 × 200 × 12 | (0, 45, 0) | Kayu/triplek; warna kayu. Bawah base 39 mm dari lantai |
| Motor N20 ×2 | 12 × 10 × 34 (badan + gearbox) | (±70, 30, 0) | Di bawah base; sumbu sejajar X |
| Roda ×2 | Ø60, tebal 20 | (±(lebar roda), 30, 0) | **Terbuka:** di dalam atau di luar lebar base (lihat 1.3) |
| Caster ×4 | Ø20 | (±75, 10, ±125) | Bola besi; disetel supaya base rata |
| Array IR | 105 × 15 × 6 | (0, 8, 130) | 8 sensor, pitch 12,7 mm, ±8 mm dari lantai |
| VL53L0X ×3 | 25 × 11 × 4 | (−60/0/+60, 60, 150) | Menghadap +Z |
| RFID RC522 | 60 × 40 × 3 | (0, 30, 0) | Di bawah base, tepat di atas poros |
| Bumper depan | 200 × 25 × 10 (muka TPU) | (0, 40, 155) | Dua micro switch di belakangnya |
| Bumper kiri/kanan | 10 × 25 × 220 | (∓105, 40, 0) | Satu micro switch per sisi |
| Dek tengah | 280 × 190 × 5 | (0, 90, 0) | Di atas standoff 40 mm |
| Dek atas + tray | 280 × 190 × 5, bibir 10 mm | (0, 140, 0) | Load cell di antara dek atas dan tray |
| E-stop | Ø22 | (−70, 160, −120) | Sudut belakang kiri, merah |
| Dudukan HP | 80 × 10 × 165 | (0, 165, −110) | HP menghadap belakang/atas |
| LED status ×8 | Ø5 | Tepi atas, menyebar di keliling | Warna sesuai IF-32 |

Tinggi total ±170 mm, di bawah batas tinggi AGV (OPEN-01).

### 1.3 Terbuka: posisi roda

Dengan lebar base 200 mm, dua roda tebal 20 mm bisa:
- **di dalam lebar base** (lebar sumbu roda ±150 mm, badan tetap 200 mm), atau
- **di luar base** (lebar sumbu roda ±220 mm, lebar total ±240 mm; bumper samping harus lebih menonjol dari roda).

Pilihan ini menentukan `wheelTrackM`, posisi bumper samping, dan lebar zona sapuan. Tunggu keputusan tim. Setelah sasis dibuat, ukur nilai sebenarnya.

### 1.4 Dampak ke dokumen dan kode

| Yang berubah | Lama | Baru |
|---|---|---|
| Jari-jari putar R (setengah diagonal badan) | 212 mm | ±180 mm (√(150² + 100²)) |
| PR-27 r_putar = ⌈R + 5 cm⌉₁₀ | 30 cm | Tetap 30 cm |
| Contoh FR-50 (v sudut di sudut chassis, ω = 0,5 rad/s) | 0,11 m/s | 0,09 m/s |
| `AGVSensors.bumperBodyWidthM` | 0,30 | 0,20 (atau lebar total bila roda di luar) |
| `AGVSensors.tofWidthM` | 0,30 | 0,20 |
| `AGVKinematics.wheelTrackM` | 0,26 | Sesuai 1.3 |
| Collider badan | 0,30 × 0,30 | 0,30 × 0,20 |
| `03-komponen.md` I-01, `02-desain-arena-agv.md` | 300 × 300 mm | 300 × 200 mm |

### 1.5 Cara membangun

- Tetap lewat `AGVSceneBuilder` (menu **Tools > AGV > Build Arena & Robot**), dari bentuk dasar Unity. Tidak perlu FBX atau Blender untuk versi ini.
- Setiap bagian menjadi GameObject dengan nama jelas (`Base`, `Deck_Mid`, `Deck_Top`, `Tray`, `Wheel_L`, `Motor_L`, `Caster_FL`, `Bumper_Front`, `ToF_C`, `IR_Array`, `EStop`, `Phone_Mount`, `LED_1`…`LED_8`) supaya bisa dicari dan diganti nanti.
- Material sederhana: kayu (base), abu-abu (dek), hitam (roda, IR), merah (E-stop, bumper), hijau (PCB).
- Collider: satu BoxCollider badan 0,30 × tinggi × 0,20 untuk tabrakan, ditambah trigger bumper. Bagian dekoratif tanpa collider.
- Ganti hanya visual dan collider. Nama komponen skrip (`AGVKinematics`, `AGVSensors`, `AGVStateMachine`, `AGVMqttBridge`) dan referensinya tetap.

## 2. Fungsi inti gerak (keputusan: tingkat "inti gerak")

Rantai yang disimulasikan: **array IR → posisi garis → PID → setpoint roda → motor N20 (ideal) → encoder → odometri**. RFID, ToF, bumper, dan state machine tetap seperti sekarang, tapi membaca hasil rantai ini.

### 2.1 Array IR 8 kanal

| Butir | Nilai |
|---|---|
| Jumlah dan susunan | 8 sensor TCRT5000, pitch 12,7 mm, tegak lurus arah maju |
| Posisi | 130 mm di depan poros roda, 8 mm di atas lantai |
| Bidang baca tiap sensor | Lingkaran Ø6 mm di lantai (usulan) |
| Garis | Lakban hitam 19 mm di atas permukaan putih (ENV-06) |
| Keluaran | Nilai ADC 12-bit per sensor |

Model ideal: nilai sensor sebanding dengan fraksi luas bidang baca yang tertutup garis:

```
adc_i = ADC_PUTIH + (ADC_HITAM − ADC_PUTIH) × fraksi_hitam_i
```

dengan `ADC_PUTIH` dan `ADC_HITAM` sebagai parameter (usulan 300 dan 3800). Tidak ada noise. Geometri garis diambil dari peta (edge sebagai segmen lurus selebar 19 mm, node sebagai area penanda).

Posisi garis dihitung seperti di firmware, dengan centroid berbobot setelah normalisasi:

```
w_i = (adc_i − ADC_PUTIH) / (ADC_HITAM − ADC_PUTIH)
pos_mm = Σ(w_i × x_i) / Σ(w_i)      x_i = (i − 3,5) × 12,7 mm
```

Bila Σw_i hampir nol, garis hilang (alarm sesuai kontrak). Bila hampir semua sensor hitam, itu **penanda node**.

### 2.2 Pengendali PID

Kelas C# murni `LineFollowController` (tanpa `UnityEngine`):

```
masukan : pos_mm (2.1), v_target (dari state machine: v_edge / v_approach), dt
keluaran: v_L, v_R (m/s)
e      = 0 − pos_mm
ω_cmd  = Kp·e + Ki·∫e dt + Kd·de/dt          (anti-windup, batas ω)
v_L    = v_target − ω_cmd · track / 2
v_R    = v_target + ω_cmd · track / 2
```

`Kp`, `Ki`, `Kd`, dan batas ω menjadi parameter baru kelas O di kontrak (lihat 4). Nilai awal disetel di simulator, lalu disetel ulang di AGV nyata. Selisih kedua setelan itu adalah informasi yang berguna.

### 2.3 Motor N20 dan roda (ideal)

| Butir | Nilai |
|---|---|
| Kecepatan tanpa beban | 71 rpm → 0,223 m/s dengan roda Ø60 mm |
| Model | Orde satu: `v_roda += (v_set − v_roda) · dt / τ`, τ = 0,05 s (usulan) |
| Saturasi | ±0,223 m/s per roda |
| Arus motor (ideal) | `I = I_0 + k_τ · |a|` + komponen hambat gulir; parameter dari pengukuran M1. Sampai ada data: model sederhana yang dicatat sebagai TODO |

Gerak badan dihitung dari kecepatan kedua roda (kinematika differential drive), bukan dari jalur edge:

```
v = (v_L + v_R) / 2      ω = (v_R − v_L) / track
θ += ω·dt                x += v·sin θ·dt      z += v·cos θ·dt
```

### 2.4 Encoder

| Butir | Nilai |
|---|---|
| CPR di poros roda | **Terbuka:** `encoder_cpr` = PPR encoder motor × rasio gearbox × 4 (kuadratur). Isi dari datasheet penjual atau ukur dengan memutar roda satu putaran |
| Keluaran | Jumlah tick integer per roda, akumulatif, dibulatkan ke bawah seperti counter timer |
| Odometri | Dihitung dari tick, bukan dari Transform: `jarak = Δtick / CPR · π · D` |

Pose yang dikirim di telemetri berasal dari odometri encoder + koreksi RFID di node, sama dengan AGV nyata. Pose Transform Unity hanya untuk tampilan dan validasi.

### 2.5 Node dan belokan

1. Mendekati node: kecepatan turun ke `v_approach` berdasarkan jarak odometri ke node berikutnya.
2. Penanda node terdeteksi IR, lalu RFID dibaca dalam ±2 cm dari pusat node: pose dikoreksi ke koordinat node.
3. Berbelok di tempat dengan yaw IMU ideal (integrasi ω) sampai mendekati heading target, lalu putaran diteruskan pelan sampai IR kembali menemukan garis (FR-23, FR-60).
4. Lanjut ke edge berikutnya.

### 2.6 Laju dan urutan

| Loop | Laju | Tempat |
|---|---|---|
| Fisika dan kendali (IR → PID → motor → encoder) | 200 Hz (`Time.fixedDeltaTime` = 0,005) | `FixedUpdate` |
| ToF | 10 Hz | Sesuai PR-18 |
| Telemetri MQTT | 5 Hz | Seperti sekarang |
| Tampilan | Frame rate | `Update` |

### 2.7 Kriteria terima

| Uji | Syarat (kondisi ideal) |
|---|---|
| Lurus 2 m pada `v_edge` | \|pos_mm\| maksimum ≤ 2 mm setelah 0,3 m pertama |
| Waktu edge 100 cm | Selisih dengan waktu teori ≤ 5 % |
| Berhenti di node | Galat posisi ≤ 10 mm, galat heading ≤ 3° |
| Belok 90° | Garis baru ditemukan, \|pos_mm\| ≤ 5 mm dalam 0,2 m |
| Odometri | Galat jarak encoder lawan Transform ≤ 1 tick per edge |
| Determinisme | Dua kali Mission A→C memberi log pose yang identik |
| Kompatibilitas | MES, SCADA, dan 19 tes backend tetap bekerja tanpa perubahan |

## 3. ML/DL

### 3.1 Keputusan

Ada dua model:
- **Model kecil di STM32** untuk deteksi anomali di dekat motor dan sensor.
- **Model lebih besar di HP** (Galaxy A33).

### 3.2 Model kecil di STM32 (usulan)

| Butir | Usulan |
|---|---|
| Tujuan | Deteksi anomali gerak: motor macet atau tersendat, roda selip, beban tidak wajar, getaran aneh |
| Masukan (jendela 1 s) | Arus motor kiri dan kanan (INA3221), duty PWM, kecepatan encoder kiri dan kanan, RMS getaran IMU, \|pos_mm\| IR |
| Fitur | Rata-rata, simpangan, dan **residual terhadap acuan**: arus aktual lawan arus yang diharapkan untuk duty dan kecepatan itu |
| Model | Autoencoder kecil (mis. 12–8–4–8–12) atau jarak Mahalanobis. Keluaran: skor anomali |
| Target | F401 (512 KB flash, 96 KB RAM) atau Blue Pill co-processor. Kuantisasi int8 lewat TFLite Micro, CMSIS-NN, atau X-CUBE-AI |
| Anggaran | Model ≤ 20 KB, inferensi ≤ 5 ms, sekali per jendela |
| Keluaran ke HP | `anomaly_score` di frame serial, diteruskan ke telemetri |

### 3.3 Model besar di HP

**Terbuka:** tujuannya belum ditentukan. Kandidat yang cocok dengan data proyek ini:
- **Prediksi waktu tempuh per edge** dari kondisi (baterai, payload, riwayat edge), dibandingkan dengan waktu teori dari Unity.
- **Kesehatan baterai dan sistem** dari urutan telemetri panjang (model urutan, mis. TCN atau LSTM kecil).
- **Penggabungan** skor anomali STM32 dengan konteks misi sebelum alarm dikirim ke SCADA.

Runtime yang diusulkan: TFLite atau ONNX Runtime di Android. Pilih satu tujuan dulu sebelum menyiapkan data.

### 3.4 Peran simulator untuk ML

- Simulator menjalankan **model yang sama** dengan AGV, lewat paket inferensi Unity (Unity 6: *Inference Engine*, dulu Sentis; cek nama paket di Package Manager) dengan file ONNX yang sama.
- Dalam kondisi ideal, simulator menghasilkan **acuan "normal sempurna"**: arus, kecepatan, dan residual yang diharapkan untuk setiap duty, kecepatan, dan payload. Inilah nilai terbesarnya untuk ML.
- **Batas yang tidak boleh dilanggar:** data simulator yang tanpa noise **tidak boleh** menjadi satu-satunya data latih. Model yang hanya belajar dari dunia ideal akan menganggap semua kondisi nyata sebagai anomali. Data latih normal harus berasal dari AGV fisik; simulator menyediakan acuan untuk menghitung residual dan untuk menguji alur end-to-end.
- Tambahkan mode uji di HUD untuk menyuntikkan anomali sintetis yang **terkontrol dan diberi label** (mis. motor kiri macet 50 %, payload 1,5 kg), untuk memastikan alur skor → telemetri → SCADA bekerja. Mode ini mati secara default, dan pesan yang dihasilkannya diberi tanda uji.

## 4. Perubahan kontrak (draf v1.2)

| Bagian | Tambahan |
|---|---|
| Parameter (kelas O) | `pid_kp`, `pid_ki`, `pid_kd`, `pid_w_max`, `ir_adc_white`, `ir_adc_black`, `encoder_cpr` |
| Telemetri | `line.pos_mm`, `line.ir_raw` (8 nilai, opsional, laju rendah), `enc.ticks_l`, `enc.ticks_r`, `ml.anomaly_score` |
| Frame serial | `anomaly_score` di frame TELEM atau frame baru |

Kedua salinan kontrak (`contracts/` dan `unity-sim/Assets/StreamingAssets/contracts/`) diperbarui bersamaan. Backend cukup menyimpan dan meneruskan field baru; tidak ada perubahan perilaku.

## 5. Urutan kerja yang disarankan

1. **Model 3D** (bagian 1), setelah posisi roda (1.3) diputuskan. Jalankan ulang `AGVSceneBuilder`, cek visual, cek bumper samping.
2. **Array IR + posisi garis** (2.1), ditampilkan di HUD dulu tanpa mengendalikan gerak.
3. **PID + motor + encoder** (2.2–2.4), menggantikan gerak sepanjang edge; uji lurus dan waktu edge (2.7).
4. **Node dan belokan** (2.5), lalu uji Mission A→C, C→G, G→I.
5. **Kontrak v1.2** (4) dan telemetri baru.
6. **ML:** pengambilan data dari AGV fisik, model STM32, lalu model HP. Simulator ikut menjalankan model setelah file ONNX tersedia.

Langkah 1–4 cukup untuk demo. Langkah 6 bergantung pada AGV fisik dan kemungkinan melewati tenggat ±23 November; jangan menjanjikannya untuk demo kecuali data nyata sudah ada.

## 6. Yang masih terbuka

| Topik | Pertanyaan |
|---|---|
| Posisi roda | Di dalam atau di luar lebar base 200 mm (1.3) |
| `encoder_cpr` | PPR encoder N20 dan rasio gearbox (2.4) |
| Arus motor ideal | Konstanta dari pengukuran M1 (2.3) |
| Model HP | Tujuan model besar (3.3) |
| Bumper belakang | OPEN-20 |
