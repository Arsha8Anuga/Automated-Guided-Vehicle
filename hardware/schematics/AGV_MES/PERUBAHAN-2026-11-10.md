# Perubahan skematik AGV_MES — 10 Nov 2026 (revisi 2, setelah ERC)

## Aturan gambar yang dipakai
- Simbol GND selalu menghadap ke bawah, simbol rail (+3V3, +5V, VMOT, ...) selalu menghadap ke atas.
- Label sinyal menempel di pin dengan kabel 5,08 mm; jalur daya dibawa ke kolom di luar label, lalu naik (rail) atau turun (GND).
- Sheet motor, actuator, sensor, housekeeping digambar ulang dengan aturan ini. Perubahan tangan di sheet sensor versi sebelumnya ikut tergantikan.
- Diperiksa dengan pemeriksa internal: tidak ada teks yang saling menimpa, tidak ada kabel < 2,54 mm, tidak ada hubung singkat antar-net (di sheet baru). Posisi teks dihitung perkiraan, jadi tetap lihat sekilas di KiCad.

## Perbaikan ERC
| ERC | Perbaikan |
|---|---|
| undefined_netclass (18) | Properti `Netclass` kosong di global label dihapus |
| pin_to_pin Power output (P-, OUT-) | Cache simbol disegarkan dari library; P- dan B- BMS jadi passive |
| power_pin_not_driven | PWR_FLAG untuk +3V3, +3V3_SNS, +3V3_TOF, +5V, +5V_ACT, +5V_ACT_RAW, +5V_SERVO, VBAT, VHP, V_CHG (sheet HOUSEKEEPING); IN+ modul regulator jadi passive |
| U11 D2 power input | Pin PD2 di simbol STM32 diubah jadi bidirectional (Microcontroller_AGV) |
| U11 pin 59/60 (GND/3V3 SWD) | J3 dipindah ke area kosong di MCU SAFETY, disambung lewat label SWCLK/SWDIO, GND dan +3V3 dari rail; pin 60 no-connect (sama dengan pin 31 di board), pin 59 ke GND |
| R_IS + L_IS output-output | Pin IS BTS7960 jadi passive |
| SMBJ15A unspecified | Pin jadi passive (library dan cache) |
| multiple_net_names | DIP_6→MOTOR_EN, INA_ALERT_RAW→INA_ALERT, PWM_xx_Ax→PWM_xx, INA226/INA3221 SCL/SDA→I2C1_SCL/SDA; MUX_C12–C14 langsung ke GND di U18 |
| footprint_link_issues (38) | `fp-lib-table` proyek ditambahkan, menunjuk ke `Modul_Custom_AGV_json/Modul_Custom.pretty` |
| lib_symbol_mismatch | Disegarkan, kecuali BluePill (lihat di bawah) |

## Yang belum bisa kuperbaiki
- **BluePill_STM32F103C6T6**: posisi pin di library berbeda dengan salinan di skematik. Jangan klik "Update from library" sebelum mengecek, karena kabel bisa lepas dari pin. Peringatan ini akan tetap muncul.
- **U17 A4–A7 (tri-state) ke GND**: peringatan bawaan simbol 74HC245, aman diabaikan.
- Teks di sheet lama (power_line_2, aux) yang nilainya kuisi bisa sedikit lebih panjang dari sebelumnya ("R" → "100k"). Geser seperlunya.

## Pasang
Ekstrak di atas folder induk dan timpa. File library yang ikut berubah:
- `Modul_Custom_AGV_json/Modul_Custom.kicad_sym` (tipe pin, pin 4 IR = LED_K)
- `docs-agv-kelompok1/electrical docs/design/Custom Symbols/Microcontroller_AGV.kicad_sym` (PD2)
- `docs-agv-kelompok1/electrical docs/design/SMBJ15A/SMBJ15A.kicad_sym` (tipe pin)
Hapus `_autosave-*` dan `~AGV_MES.kicad_sch.lck` sebelum membuka.

## Perubahan BOM Full (dokumen belum diubah)
- LED 5 mm 12 → 8; resistor 330 Ω 12 → 8; CD74HC4067 0 → 1.
- Baru: 1M 1 % ×5, 470k 1 % ×1, 330k 1 % ×1, 220k 1 % ×1.
- 100k ¼ W 20 → 30; 100 nF 40 → 50; 1N4148 6 → 8; konektor 1×4 untuk SWD tetap.
