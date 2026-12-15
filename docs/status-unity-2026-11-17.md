*Kelompok 1 · Simulator Unity · Status 17 November 2026*

# Status Simulator Unity setelah Tahap A–D (17 November 2026)

Ringkasan hasil kerja Unity hari ini dan keputusan yang menyertainya. Acuan rinci tahapnya ada di `brief-sol-unity-tahap2-2026-11-17.md`.

## Commit

| Commit | Isi |
|---|---|
| (sebelum Tahap C) | Geometri 17 Nov, URP 17.0.4, Tahap B pencahayaan, acuan waktu Unity diukur ulang |
| `f1a1f91` | Tahap C: layer `Decor` dikecualikan dari ToF/bumper; E-stop tanpa emisi |
| `54ae0f7` | Probe: tunggu persiapan berbasis tick FixedUpdate (determinisme uji) |
| `e7ebee9` | Tahap D: blockout `Env_Factory` (layer Decor, tanpa collider), rak generik digantikan; `Captures/` di `.gitignore` |

Pytest backend: 23 passed, 0 xfail. Console Unity: 0 error.

## Geometri yang berlaku

| Parameter | Nilai | Sumber | Status |
|---|---|---|---|
| `wheelTrackM` | 0,216 m | Penempatan 16 Nov (roda di luar plat, y ±108 mm) | **TODO: ganti hasil ukur sasis** |
| `ir_offset_cm` | 10 cm | Penempatan 16 Nov (baris sensor x 250, poros x 150) | Kontrak, kedua salinan |
| Lebar zona bumper | 0,252 m | Bar kiri/kanan di y ±118–126 mm | `bumperBodyWidthM`, tidak lagi dari lebar plat |
| `t_turn_90_s` / `t_turn_180_s` | 3,960 / 7,095 s | Diukur `S6bValidationSuite` | Kontrak, kedua salinan |

## Acuan waktu dan digest (identik Tahap C dan D)

| Rute | Waktu | Digest |
|---|---:|---|
| A→C | 19,480 s | `E1DEBA9A…055A1F` |
| A→E | 23,440 s | `167DB3CE…303C6D` |
| A→I | 42,920 s | `4583DFA8…E18470` |
| G→C (facing G–H) | 46,860 s | `59B20F1B…B2AF33` |
| G→H→I | 19,480 s | `5C280D98…95CA0C` |

Teori backend lawan Unity: selisih 0,003 s (A→C, A→E).

## Keputusan dan temuan

1. **Syarat determinisme uji.** Misi dimulai tepat 200 tick FixedUpdate setelah `set_pose` (jam IMU 1,000 s). Probe tidak boleh menunggu dengan waktu frame (`Time.unscaledTime`, `Update`). Sebelum perbaikan ini, digest G→C berubah antarjalan karena lamanya AGV diam sebelum misi bergantung pada frame rate.
2. **Estimator bias IMU (terbuka, untuk AGV fisik).** Bias = 0,5 × residual koreksi heading ÷ interval sejak koreksi sebelumnya, termasuk waktu diam. Di simulator, residual pertama (~0,06°) berasal dari resolusi array IR, bukan bias gyro. Gerbang koreksi perlu disetel ulang dengan data AGV fisik (spesifikasi simulator v2, S5).
3. **Kestabilan payload masih bergantung frame (terbuka, prioritas rendah).** `AGVSensors.UpdatePayloadState()` berjalan di `Update` dan memakai `Time.time`; `AGVStateMachine` (FixedUpdate) mensyaratkan `isWeightStable` untuk keluar dari LOADING. Dalam pemakaian normal, konfirmasi operator datang jauh setelah berat stabil, sehingga tidak berpengaruh. Hanya relevan untuk uji otomatis yang mengonfirmasi dalam jendela stabilisasi. Perbaikan bila perlu: pindahkan pembaruan rutin ke FixedUpdate dan pakai `Time.fixedTime`.
4. **Environment.** Semua objek dekor di bawah `Env_Factory`, layer `Decor`, tanpa collider; sensor memakai `sensorLayerMask` yang mengecualikan `Decor`. Tema mengikuti alur MES: A gudang bahan baku + home/charging, C proses 1 (konveyor), G proses 2 (mesin), I gudang barang jadi. Lampu menara hijau stabil; kuning/merah dan kedip dicadangkan untuk status MES (digital twin).

## Belum dikerjakan

- HUD (masih IMGUI/`OnGUI`), dibangun ulang setelah komposisi kamera final.
- Model Blender dan slot `visualPrefab` di `AGVSceneBuilder`.
- Ukur `wheelTrackM` dan `encoder_cpr` dari AGV fisik.
