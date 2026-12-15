# Skematik AGV Kelompok 1 — catatan 28 Oktober 2026

Proyek KiCad ini dibuat oleh `gen_skematik.py` dari keputusan di chat 23–28 Oktober. Formatnya KiCad 7. KiCad 9 akan membukanya dan menawarkan untuk mengonversi saat disimpan; terima saja. Netlist sudah diekspor dengan `kicad-cli` dan dibandingkan net demi net dengan maksud generator (`verify.py`). Hasilnya 216 komponen, 181 net bernama, dan tidak ada net yang hanya punya satu ujung.

## Cara membaca

Semua sambungan memakai **global label** di ujung setiap pin. Dua pin dengan label yang sama berarti tersambung, termasuk kalau letaknya di sheet berbeda. Tidak ada kabel panjang di gambar. Setiap komponen punya field `Versi` berisi `MVP`, `Budget`, atau `Full`. Di Symbol Fields Table, filter berdasarkan field ini untuk melihat isi setiap versi.

| Sheet | Isi |
|---|---|
| 1 Daya | Pack + BMS, titik bintang, fuse, shunt VBAT/VMOT/VHP/+5V_AKT, port charge, relay + E-stop, 5 regulator, 2× INA3221, saklar rail SR-37 |
| 2 MCU & safety | F401, ESP32-S3, UART bintang, reset open-drain, pompa muatan SAFE_OK, 74HCT08, 74HCT245, bumper, PC817 tombol HP |
| 3 Motor | 2× BTS7960, kondisi sinyal IS, TVS VMOT, konektor motor + encoder |
| 4 Sensor | Array IR 8× TCRT5000 (board kontrol + board array), pull-up I²C, TCA9548A + 5 VL53L0X + 2 VL6180X, MPU6050, QMC5883L, PCA9685 + servo, RC522 |
| 5 Housekeeping | Blue Pill, pembagi VBAT/VMOT, NTC, kipas, buzzer, ULN2803 + LED, HX711, HC-SR04P |

## Keputusan yang diterapkan

- **Port charge** masuk di sisi beban shunt VBAT, antara shunt dan saklar utama, sesuai keputusan 23 Oktober. Arus pengisian terbaca negatif di INA#1 CH1. Urutannya XT30 → MBR1045 → fuse 3 A → `VBAT_S`. Ini berbeda dari skematikmu sebelumnya, yang menempelkan port langsung ke B+.
- **CHG_DET** (pembagi 100k/22k + 100 nF + zener 3,3 V) diambil sebelum dioda dan masuk ke F401 **PC9**, yang sebelumnya cadangan. Firmware mengunci motor saat charger tercolok.
- **Dioda charge MBR1045 (TO-220)**, bukan SB560, karena kaki DO-201 tidak muat di lubang dot matrix (keputusan 24 Oktober).
- **TVS SMBJ15A unidirectional**, katoda ke VMOT, dekat BTS7960.
- **SAFE_OK** memakai pompa muatan 100R → 1 µF → 2× **1N5819** → 100 nF ∥ 100k. Diodanya Schottky, bukan 1N4148: VIH 74HCT08 adalah 2,0 V, dan dengan 1N4148 keluarannya hanya sekitar 2,2–2,4 V. Dengan Schottky sekitar 2,6–2,8 V. Waktu turunnya sekitar 10 ms.
- **Rantai enable:** `MOTOR_EN = EN_STM ∧ SAFE_OK_DC ∧ BUMPER_OK`. Bumper berupa dua kontak NC seri dari +3V3 dengan pull-down, jadi kabel putus terbaca sebagai bumper tertekan. Status E-stop memakai kontak NC kedua ke GND dengan pull-up, jadi kabel putus terbaca sebagai E-stop ditekan.
- **Rail +5V_ESP** (MP1584 kedua) khusus untuk ESP32, mengikuti skematikmu.
- **Saklar rail SR-37:** AO3401 + BS170 + DIP. Posisi DIP 1 = +5V_AKT, 2 = +3V3_SNS (RC522, HX711, HC-SR04P), 3 = +3V3_TOF (TCA + semua ToF), 4 = VHP. MCU, INA3221, dan perangkat I²C1 tidak pernah berada di rail tersaklar. Pull-up I²C2 ditarik ke +3V3_TOF supaya tidak memberi daya balik saat rail itu mati.
- **Encoder** disuplai +3V3 supaya keluarannya aman untuk F401.

## Wajib dicek sebelum menyolder

1. **Simbol modul belum terhubung ke footprint.** Simbol F401, ESP32, Blue Pill, INA3221, BTS7960, dan modul sensor ada di library `AGV_Sch`, dengan pin dinamai menurut port (PA0, IO17, dan seterusnya). Footprint-nya sengaja dikosongkan, karena urutan pin di `Modul_Custom` milikmu tidak bisa kulihat. Pakai *Change Symbol* ke simbol `Modul_Custom` yang setara, atau isi footprint lalu cocokkan nomor pinnya. Simbol BMS, MP1584, Mini560, XL4005, XL4015, dan relay adalah salinan persis simbolmu, jadi footprint-nya sudah terhubung.
2. **GND modul BTS7960.** Pada IBT-2, pin GND di header logika biasanya tersambung ke B− di board. Kalau benar begitu, GND dan GNDPWR bertemu juga di modul, bukan hanya di NetTie. Ukur dengan multimeter. Kalau tersambung, tarik kabel GND sinyal dari board kontrol ke modul sependek mungkin, dan jangan buat jalur GND kedua yang paralel.
3. **Kaki MBR1045, BC547, dan encoder 25GA370.** Urutan kaki di simbol mengikuti asumsi umum (TO-220AC pin 1 = K, BC547 C-B-E). Urutan warna kabel encoder berbeda antar penjual.
4. **TCRT5000** belum diberi footprint. Pastikan urutan A/K/C/E dengan multimeter.
5. **Peta pin F401** belum divalidasi di CubeMX.

## Selisih dengan BOM 26 Oktober

| Komponen | Skematik | BOM | Keterangan |
|---|---|---|---|
| MBR1045 TO-220 + heatsink | 1 | 0 | Baru (menggantikan SB560) |
| Fuse 3 A + holder sisi AGV | 1 | (dihitung di B-04) | Pastikan set ketiga ada |
| Elco 220 µF 25 V | 1 | 0 | Input bersama buck |
| Elco 1000 µF 10 V low-ESR | 4 | 3 | +1 untuk +5V_ESP |
| Elco 100 µF 10 V | 1 | 0 | Dekat pin 5V ESP32 |
| MP1584 | 2 terpakai | MVP 1 | MVP butuh 2; cadangan habis |
| 1N5819 | 3 + 1 (VBUS OTG) | 4 | Cadangan habis, beli +2 |
| Zener 3,3 V | 3 | 2 | +1 untuk CHG_DET |
| 1N4148 | 1 | 6 | Pompa muatan pindah ke Schottky |

Yang lain masih tercakup jumlah BOM: resistor 1k (10/20), 10k (17/30), 100k (7/10), 100k 1 % (3/4), 22k (9/10), 4,7k (6/10), dan 100 nF (13/40).

**Ketidakcocokan di BOM MVP:** buzzer tercantum di MVP, padahal rail +5V_AKT (XL4015) dan F103 yang menggerakkannya baru ada di Budget. Pilih salah satu: buzzer dipindah ke Budget, atau di MVP buzzer digerakkan F401 dari +5V.

## Membuat ulang

```
python3 gen_skematik.py out   # tulis ulang semua .kicad_sch
python3 verify.py             # butuh out/check.xml dari kicad-cli sch export netlist
```

Ubah generatornya, bukan file `.kicad_sch`, selama skematik masih berubah besar. Setelah tata letak mulai dirapikan manual di KiCad, berhenti memakai generator. Perubahan manual akan tertimpa kalau generator dijalankan lagi.
