# Validasi S6c — konvensi telemetri IMU

14 November 2026 (Asia/Jakarta). Unity 6000.0.71f1.

## Perubahan yang diverifikasi

Source yang dibaca pada awal pemeriksaan ini sudah memuat konversi S6c. Tidak ada edit source tambahan dalam pemeriksaan ulang ini. Dibandingkan snapshot S6b, hanya **AGVMqttBridge.cs baris 315** berbeda: satu baris diganti, jumlah baris tetap **827**, di dalam blok telemetri S6b 305–317.

```csharp
yaw_deg = Mathf.DeltaAngle(0f, (float)(90 - kinematics.Imu.Yaw * 180 / Math.PI));
bias_est_dps = -kinematics.Imu.BiasEstimateDps;
```

Konversi yaw sama dengan pose.theta_deg di AGVKinematics.cs:1004. Transformasi heading arena adalah 90° − yaw internal sehingga tanda bias juga terbalik. Konvensi dan source **ImuModel tidak diubah**. Kontrak topics.json yang diperbarui pengguna sudah memuat konvensi arena, dan tidak diedit.

## Satu A→E pada pemeriksaan ulang ini

Rute **A–B–E**, nonlegacy, headingFromLine=true, bias/noise=0 dan CPR true/assumed=5880. Kendali 200 Hz (fixedDeltaTime=0,005 s); konfigurasi telemetri tetap 8 Hz. Pembaca MQTT terpisah dipastikan menerima pesan dari broker sebelum misi dikirim.

Misi **COMPLETED**, akhir **IDLE**, pose valid, tanpa alarm, MQTT online sepanjang misi.

**4794 tick × 0,005 s = 23,970 s**. Nilai float mentah 23.96999946422875 s. Pengukuran dari ConfirmLoaded sampai COMPLETED memakai probe S6b yang sama.

Digest pose: `8768C93E62088BDBE41C093C91EA9EF81D813C4F732E247BE5070B872D4A52CC` — identik dengan S6b.

## Payload broker pada tiga titik

Ketiganya berasal dari satu misi yang sama: `M-S6b-639302187847117087`. Awalan M-S6b berasal dari probe yang digunakan ulang.

| Titik | seq | pose.theta_deg | imu.yaw_deg | Selisih absolut |
|---|---:|---:|---:|---:|
| A-B | 426 | 0° | 0° | 0.00000000° |
| TURN-B | 485 | 42.5° | 42.5439453° | 0.04394530° |
| B-E | 534 | 90.2° | 90.23157° | 0.03157000° |

Ketiga selisih di bawah 0,05°, sesuai pembulatan pose.theta_deg ke satu desimal. bias_est_dps=0 pada ketiganya karena misi ini tanpa injeksi bias. Pembalikan tanda nonzero diverifikasi pada ekspresi serialisasi; tidak dilakukan misi atau injeksi bias tambahan.

Berikut JSON utuh yang diterima dari broker; timestamp, seq dan mission_id dipertahankan.

### A-B

```json
{"source":"sim","v":1,"ts":1794621988574,"seq":426,"src":"hp","state":"MOVING","substate":"FOLLOW_LINE","stm_state":"RUN","mode":"AUTO","mission_id":"M-S6b-639302187847117087","step":"TO_DROPOFF","pose":{"node":null,"edge":["A","B"],"s_cm":46.0,"x_cm":86.0,"y_cm":40.0,"theta_deg":0.0},"vel":{"v_mms":120,"w_mrads":0},"battery":{"soc":0.95,"v":13.34,"i_a":2.44,"level":"OK"},"payload":{"present":true,"weight_g":800},"temp_c":{"driver":39.2,"battery":33.4},"line":{"status":"LINE","pos_mm":0},"enc":{"ticks_l":14355,"ticks_r":14355,"cpr":5880},"imu":{"yaw_deg":0,"bias_est_dps":0},"ml":{"anomaly_score":null},"route":["A","B","E"],"rssi_dbm":-56}
```

### TURN-B

```json
{"source":"sim","v":1,"ts":1794621996211,"seq":485,"src":"hp","state":"MOVING","substate":"TURNING","stm_state":"RUN","mode":"AUTO","mission_id":"M-S6b-639302187847117087","step":"TO_DROPOFF","pose":{"node":"B","edge":null,"s_cm":100.0,"x_cm":140.0,"y_cm":40.0,"theta_deg":42.5},"vel":{"v_mms":0,"w_mrads":500},"battery":{"soc":0.95,"v":13.34,"i_a":2.44,"level":"OK"},"payload":{"present":true,"weight_g":800},"temp_c":{"driver":39.2,"battery":33.4},"line":{"status":"LOST","pos_mm":null},"enc":{"ticks_l":29463,"ticks_r":32937,"cpr":5880},"imu":{"yaw_deg":42.5439453,"bias_est_dps":0},"ml":{"anomaly_score":null},"route":["A","B","E"],"rssi_dbm":-56}
```

### B-E

```json
{"source":"sim","v":1,"ts":1794622002541,"seq":534,"src":"hp","state":"MOVING","substate":"FOLLOW_LINE","stm_state":"RUN","mode":"AUTO","mission_id":"M-S6b-639302187847117087","step":"TO_DROPOFF","pose":{"node":null,"edge":["B","E"],"s_cm":45.9,"x_cm":140.0,"y_cm":85.9,"theta_deg":90.2},"vel":{"v_mms":120,"w_mrads":-2},"battery":{"soc":0.95,"v":13.34,"i_a":2.44,"level":"OK"},"payload":{"present":true,"weight_g":800},"temp_c":{"driver":39.2,"battery":33.4},"line":{"status":"LINE","pos_mm":0.099506674405107159},"enc":{"ticks_l":41834,"ticks_r":49203,"cpr":5880},"imu":{"yaw_deg":90.23157,"bias_est_dps":0},"ml":{"anomaly_score":null},"route":["A","B","E"],"rssi_dbm":-56}
```

## Console dan integritas

Clear Console → Play Mode baru → satu A→E: **0 error, 0 warning runtime**. Tidak ada teks error/warning untuk dilaporkan. Rekaman console-runtime.json berisi data kosong, dan runtime-console.ndjson kosong.

Seluruh **44 berkas** sumber C# dan kedua pohon kontrak yang direkam sebelum pemeriksaan ulang memiliki hash yang sama setelahnya. Ini memastikan tidak ada perubahan tambahan di ImuModel, kendali, kontrak maupun source bridge selama pengujian ulang. Perbandingan bridge terhadap snapshot S6b tetap hanya menunjukkan baris 315.

Play Mode sudah dihentikan, compiling=false, runInBackground dikembalikan false. Scene tidak disimpan; pembaca dan probe ditambahkan hanya saat runtime. Backend/frontend tidak diedit dan tesnya tidak dijalankan dalam sesi connector Unity ini.

## Bukti

Bukti pemeriksaan ulang ada di **unity-sim/S6cValidation/recheck/**:

- motion-trace.json dan summary.json;
- A-B.json, TURN-B.json, B-E.json dan telemetry-broker.ndjson;
- console-runtime.json serta runtime-console.ndjson;
- before.sha256 dan after.sha256.

Bukti S6c sebelumnya tetap tersedia di folder induk; nilai tabel di laporan versi ini merujuk pada pemeriksaan ulang terbaru.
