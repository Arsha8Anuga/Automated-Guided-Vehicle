*Kelompok 1 · Referensi pembelian · Versi 0.2*

# Daftar Komponen AGV Kelompok 1

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/XRVQuvZpkpswN8p6RNaqsr> (belum diperbarui). Status beli/ada/cek per barang dan harga ada di halaman daftar belanja: <https://claude.ai/artifact/9GUQcVfuaaVt7dr8ivG4N4>.

Material yang dibutuhkan untuk AGV, fungsinya, alternatif yang bisa dipakai, dan kekurangan alternatif tersebut. Semua elektronik dirakit di PCB dot matrix, dengan komponen through-hole bila tersedia. Kolom kata kunci dipakai untuk mencari di Shopee atau Tokopedia; cek spesifikasi di listing sebelum membeli, karena judul listing sering tidak akurat.

Barang yang bergantung pada keputusan terbuka diberi tanda OPEN-xx (lihat Requirement, Bagian 0).

## Perubahan dari snapshot 7 Oktober

| Snapshot 7 Okt | Sekarang | Alasan |
|---|---|---|
| Motor JGB37-520 12 V 1:60 | N20 (JGA12-N20) 6 V 71 rpm + encoder | 13 Nov; ukuran dan anggaran (lewat 25GA370 lebih dulu) |
| Roda Ø65 mm hub 6 mm | Roda Ø60 mm hub D 3 mm | Poros N20 |
| STM32F411 Black Pill | STM32F401RET6 mini (sudah ada) + Blue Pill F103 co-processor | Barang yang dimiliki; 16 kanal ADC |
| Mux analog untuk IR | IR langsung ke ADC F401; CD74HC4067 di F103 sebagai pemeriksa tegangan | F401 punya ADC cukup |
| MCP23017 / PCF8574 | Tidak dipakai | Pin cukup setelah ada F103 |
| WS2812B dari ESP32 | 8 LED 5 mm lewat ULN2803 dari F103 | Lebih sederhana, through-hole |
| INA226 + R010 | INA226 (VBAT) + 2× INA3221, semua shunt R005 | Pengukuran per rail; satu nilai shunt |
| Charger LiFePO4 14,6 V | PSU 24 V 30 A + modul step-down CC/CV 300 W | Barang yang dimiliki |
| VMOT = VBAT setelah relay | VMOT_6V dari XL4015 #1 | N20 6 V (OPEN-17) |
| Servo radar + PCA9685 + VL53L0X samping | Bumper micro switch kiri dan kanan | 13 Nov (OPEN-07) |
| VL6180X batas tray | Tidak dipakai; FR-16 ditunda | 13 Nov |
| E-stop tombol jamur | Saklar rocker DPDT merah (sudah ada) | SR-30 direvisi |

## A · Penggerak

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| A-01 | Motor N20 (JGA12-N20) 6 V, 71 rpm, encoder Hall \[Wajib\] | 2 | Differential drive; encoder untuk kontrol kecepatan dan odometri (TIM5, TIM3 F401) | 25GA370 12 V 60 rpm + encoder | Lebih kuat, tetapi lebih besar dan lebih mahal | N20 encoder 6V 71rpm |
| A-02 | Roda Ø60 mm untuk poros D 3 mm \[Wajib\] | 2 | Traksi ke lantai | Roda karet N20 bawaan Ø34–43 mm | Kecepatan maksimum turun ke ±0,13–0,16 m/s | roda N20 60mm |
| A-03 | Bracket N20 \[Wajib\] | 2 | Mengikat motor ke base plate dengan kelurusan terjaga | Klem cetak PETG | Bisa melentur bila dinding tipis | bracket N20 |
| A-04 | Kabel/konektor encoder N20 6 pin \[Wajib\] | 2 | M1, M2, VCC, GND, A, B. Encoder disuplai +3V3 | Solder kabel langsung | Mudah putus karena getaran | kabel encoder N20 |
| A-05 | Ball caster (bola besi Ø15–25 mm) \[Wajib\] | 4 | Titik tumpu di keempat sudut, bebas arah untuk zero-radius turn | Ball caster plastik CY-15A | Lebih cepat aus | ball caster bola besi |
| A-06 | Pegas tekan Ø6–8 × 15–20 mm + baut M3/M4 + mur \[Wajib\] | 4 set | Suspensi caster supaya roda penggerak selalu menanggung beban (PR-28) | O-ring karet sebagai peredam | Langkah suspensi kecil | pegas tekan per kecil |
| A-07 | Driver motor BTS7960 (IBT-2) \[Wajib\] | 2 | Arah dan PWM motor; output IS untuk current sense (SR-20) | TB6612FNG | Tanpa current sense; arus kontinu 1,2 A sebenarnya cukup untuk N20 | BTS7960 IBT-2 43A |
| A-08 | Level shifter 74HCT245 \[Wajib\] | 1 | Menaikkan PWM 3,3 V F401 ke logika 5 V BTS7960; pull-down 10 kΩ di keempat masukan | 74AHCT245 · 74HCT541 | 74HCT541 pinout berbeda | 74HCT245 |
| A-09 | Gerbang AND 74HCT08 \[Wajib\] | 2 | `MOTOR_EN = EN_STM ∧ SAFE_OK_DC ∧ BUMPER_OK` (rantai safety hardware) + cadangan | 74AHCT08 | — (jangan 74HC08: VIH tidak cocok dengan 3,3 V) | 74HCT08 |

**Catatan A-07:** BTS7960 jauh berlebih untuk N20, tetapi tetap dipakai karena sudah dimiliki. Pin IS tidak akurat di bawah ±1 A; arus motor dibaca INA3221 (OPEN-21).

## B · Daya

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| B-01 | Pack LiFePO4 4S 12,8 V (sel 32700, sudah dilas) \[Wajib\] | 1 | Sumber utama | Li-ion 18650 3S2P | Risiko thermal lebih tinggi, rentang tegangan berbeda | — (sudah ada) |
| B-02 | BMS 4S LiFePO4 BM3451 common port (EasyWare EP003956) \[Wajib\] | 1 | Proteksi pack (OVP 3,65 V/sel, ODP 2,35 V/sel), balancing pasif | BMS BM3451 lain, common port | Harus common port; port terpisah tidak cocok dengan jalur charge | BMS 4S LiFePO4 EP003956 |
| B-03 | PSU 24 V 30 A \[Wajib\] | 1 | Sumber charger. Label: HANYA CHARGER. Tutup terminal 220 V, sambung arde | — | — | — (sudah ada) |
| B-04 | Modul step-down CC/CV 300 W (in 7–32 V, out 0,8–28 V) \[Wajib\] | 1 | Charger: CV 14,4 V (13,8 V untuk sesi bench panjang), CC ±2,2 A (1,5–3 A) | Modul CC/CV XL4016 8 A | Pendinginan lebih lemah | stepdown 300W CC CV |
| B-05 | PSU 12 V 3,3 A \[Wajib\] | 1 | Catu bench (logika, HP, roda diangkat). Bukan untuk uji lantai atau stall. Jangan pernah diparalel ke pack. Label: BENCH | — | — | — (sudah ada) |
| B-06 | Fuse 3 A + holder \[Wajib\] | 3 set + 2 cadangan | PSU → modul (slow), modul → port charge dan F1 di AGV (fast) | Tabung 5×20: T3A sisi PSU, F3A jalur charge | — | fuse holder blade 3A |
| B-07 | Fuse 10 A + holder (F2, dekat terminal baterai) \[Wajib\] | 1 set + 3 cadangan | Proteksi arus berlebih utama | Tabung 5×20 keramik T10A + holder ≥ 15 A | Jangan tabung kaca bening | fuse holder blade 10A |
| B-08 | Saklar utama ≥ 15 A DC \[Wajib\] | 1 | SW1 memutus seluruh sistem | Toggle 20 A | — | saklar rocker 15A |
| B-09 | Saklar rocker DPDT 6 pin (ON-OFF) merah sebagai E-stop \[Wajib\] | 1 | Kutub 1 seri koil relay; kutub 2 → `E_STOP_IN` F401 (PC10). Terbuka = berhenti (SR-30) | Tombol jamur 22 mm latching, 2 blok kontak NC | Lebih mahal; wajib 2 kontak NC, bukan 1NO1NC | — (sudah ada) |
| B-10 | Relay otomotif 12 V 30 A + soket \[Wajib\] | 1 | VBAT → VMOT, diputus E-stop. Flyback 1N4007 di koil | Relay 12 V 40 A 4 pin | — | relay mobil 12V 30A 4 pin |
| B-11 | Dioda Schottky SB560 \[Wajib\] | 1 | D1 anti-balik jalur charge. Kaki DO-201: bor 1,5 mm atau jepit di terminal block | MBR1045 (TO-220) | Butuh heatsink kecil | SB560 |
| B-12 | Buck Mini560 Pro 3,3 V \[Wajib\] | 1 | Rail +3V3 | MP1584 disetel 3,3 V + kunci trimpot | Trimpot bisa bergeser | Mini560 Pro 3.3V |
| B-13 | Buck MP1584 \[Wajib\] | 3 | +5V logika, +5V_ESP (khusus ESP32), + 1 cadangan | Mini560 Pro 5 V | Lebih mahal | MP1584 step down |
| B-14 | Buck XL4005 5 A \[Wajib\] | 1 | Rail VHP ±4,0 V ke HP (pad baterai) | XL4015 | — | XL4005 step down |
| B-15 | Buck XL4015 5 A CC/CV \[Wajib\] | 2 | #1: rail motor `VMOT_6V` 6,0–6,5 V setelah relay, CC ±2,5–3 A (OPEN-17). #2: `+5V_AKT` (kipas, buzzer, LED) | XL4005 | Pendinginan lebih lemah | XL4015 step down 5A |
| B-16 | Modul INA3221 \[Wajib\] | 2 | Arus 6 rail (lihat Elektronik). Lepas shunt bawaan | 3× INA219 per INA3221 | Lebih banyak alamat I²C | INA3221 module |
| B-17 | Modul INA226 \[Wajib\] | 1 | Arus dan energi VBAT, alamat 0x40 | INA219 | Rentang lebih kecil, ADC 12-bit | INA226 module |
| B-18 | Shunt R005 SMD 2512 ≥ 1 W \[Wajib\] | 9 | Semua shunt satu nilai (8 terpasang + 1 cadangan). Sense diambil tepat di pad (Kelvin); kalibrasi nol saat boot | — | Jangan campur nilai | R005 2512 |
| B-19 | P-MOSFET AO3401 + adaptor SOT-23→DIP \[Wajib\] | 4 set | Saklar rail DIP 1, 2, 3 + cadangan | AO3407 · SI2301 · SI2305 | — | AO3401, SOT23 adapter |
| B-20 | P-MOSFET IRF4905 (TO-220) \[Wajib\] | 3 | Saklar VHP (DIP 4), izin charge (DIP 5), cadangan | IRF5305 · IRF9540N | — | IRF4905 |
| B-21 | N-MOSFET BS170 (TO-92) \[Wajib\] | 5 + cadangan | Driver gate DIP 1–5. Jangan untuk beban | 2N7000 | Urutan kaki terbalik | BS170 |
| B-22 | N-MOSFET AO3400 + adaptor \[Wajib\] | 4 set | LED IR (DIP 10), Q15 izin charge, kipas, cadangan | IRLZ44N · SI2302 | IRLZ44N besar | AO3400 |
| B-23 | Zener 12 V 0,5 W \[Wajib\] | 3 | Penjepit Vgs IRF4905 | BZX55C12 · 1N5242B · 1N4742A | — | zener 12V |
| B-24 | DIP switch 12 posisi \[Wajib\] | 1 | Saklar rail, izin charge dan motor, bit mode, LED IR (lihat Elektronik) | 2× DIP 6 posisi | — | DIP switch 12 pin |
| B-25 | TVS SMBJ15A \[Wajib\] | 1 + 1 cadangan | Penjepit lonjakan di sisi 12,8 V (VMOT_RAW) | P6KE18A · 1.5KE18A | Jangan P6KE15A | SMBJ15A |
| B-26 | TVS SMBJ7.0A \[Wajib\] | 1 + 1 cadangan | Penjepit rail VMOT_6V dekat BTS7960 | P6KE7.5A | — | SMBJ7.0A |

## C · Kontrol dan komunikasi

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| C-01 | Board STM32F401RET6 mini (LQFP64, USB-C, SWD) \[Wajib\] | 1 | Kontrol real-time: motor, encoder, 8 IR, ToF, RFID, IMU, INA, safety | Nucleo-F401RE | Lebih besar; ST-Link onboard | — (sudah ada) |
| C-02 | ESP32-S3-DevKitC-1 \[Wajib\] | 1 | Hub UART bintang, watchdog F401/F103 (SAFE_OK dinamis, NRST, BOOT0), jembatan HP (USB CDC), MQTT | ESP32 klasik | Tanpa USB native | — (sudah ada) |
| C-03 | Blue Pill STM32F103C6T6 \[Wajib\] | 1 | Housekeeping: sense VBAT/VMOT, NTC, kipas, LED status, HX711, HC-SR04P, pemeriksa tegangan | F103C8T6 | — (flash lebih lega) | blue pill stm32f103 |
| C-04 | ST-Link V2 \[Wajib\] | 1 | Flash/debug F401 dan F103 lewat SWD | J-Link EDU Mini · Nucleo bekas | Lebih mahal | ST-Link V2 |
| C-05 | Adaptor USB-TTL 3,3 V (CP2102/CH340) \[Wajib\] | 1 | Sadap log UART (RX saja) | FT232RL | Pastikan jumper 3,3 V | CP2102 USB TTL |
| C-06 | Kabel OTG USB-C ±20 cm, VBUS diputus \[Wajib\] | 1 | HP ↔ ESP32 (CDC) | Kabel OTG biasa, jalur merah dipotong | — | kabel OTG type C |
| C-07 | Optocoupler PC817 \[Wajib\] | 4 | Tombol power HP, volume-down HP, `CHG_DET_N`, cadangan | LTV-817 · EL817 · TLP521-1 | — | PC817 DIP4 |
| C-08 | Router Wi-Fi bekas 2,4 GHz \[Wajib\] | 1 | Access point khusus arena (ENV-11) | Hotspot HP | Kurang stabil | — |
| C-09 | HP Samsung Galaxy A33 (root, LineageOS) \[Wajib\] | 1 | High-level controller (CON-04), daya dari XL4005, tombol power lewat PC817 | — | — | — (sudah ada) |

## D · Sensor navigasi

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| D-01 | TCRT5000 (sensor saja, tanpa modul) \[Wajib\] | 10 | Array IR analog buatan sendiri 8 kanal + 2 cadangan, pitch 12,7 mm, langsung ke ADC1 F401 | ITR20001 · lepas dari modul TCRT5000 | — | TCRT5000 |
| D-02 | RC522 + tag stiker NTAG213 \[Wajib\] | 1 set + 12 tag | Identitas node (FR-47), SPI2 F401, hanya 3,3 V | PN532 | Library berbeda | RC522 RFID, tag NFC NTAG213 |
| D-03 | IMU (modul berlabel MPU9250, terbaca MPU6500) \[Wajib\] | 1 | Heading gyro, deteksi diangkat, getaran untuk ML | MPU6050 (GY-521) | — | — (sudah ada) |
| D-04 | Magnetometer QMC5883L \[Opsional\] | 1 | Orientasi saat startup (FR-49). Alternatif: magnetometer HP | Magnetometer HP | Bergantung pada HP | QMC5883L |

**Catatan D-03:** Modul MPU9250-mu terbaca WHO_AM_I 0x70 (MPU6500) tanpa magnetometer di 0x0C, dan self-test 6 sumbu lolos. Fungsinya setara MPU6050, jadi MPU6050 tidak perlu dibeli.

## E · Sensor keselamatan

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| E-01 | VL53L0X (GY-530) \[Wajib\] | 3 | Zona halangan depan kiri, tengah, kanan (PR-16, PR-17) | VL53L1X | Library berbeda, lebih mahal | VL53L0X GY-530 |
| E-02 | Mux I²C TCA9548A \[Wajib\] | 1 | Memisahkan VL53L0X beralamat sama 0x29 (I2C2 F401) | Pin XSHUT per sensor (3 GPIO) | Butuh 3 pin dan urutan inisialisasi | TCA9548A |
| E-03 | Micro switch lever roller (kontak NC) \[Wajib\] | 5 | Bumper: 2 depan, 1 kiri, 1 kanan + 1 cadangan (SR-16, OPEN-07, OPEN-20) | Micro switch lever biasa | Asal ada kontak NC | micro switch roller KW12 |
| E-04 | Ultrasonik HC-SR04P (3,3 V) \[Opsional\] | 1 | Benda bening dan mengkilap, dibaca F103 | HC-SR04 5 V | Butuh pembagi di pin ECHO | HC-SR04P 3.3V |
| E-05 | NTC 10 kΩ B3950 probe/lug \[Opsional\] | 2 | Suhu driver dan baterai (FR-48), dibaca F103 | NTC manik + lem termal | Pemasangan kurang rapi | NTC 10K probe |
| E-06 | Kipas 40 mm 5 V \[Opsional\] | 1 | Pendinginan aktif (FR-61), PWM lewat AO3400 | Kipas 30 mm | Aliran udara kecil | fan 40mm 5V |

**Bumper belakang:** belum diputuskan (OPEN-20). Bila disetujui, tambah 1–2 micro switch.

## F · Payload

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| F-01 | Load cell batang + HX711 \[Opsional\] | 1 set | Berat dan keberadaan payload (FR-04, FR-04a). HX711 disuplai +3V3_SNS, dibaca F103 | Load cell 1 kg | Lebih presisi untuk payload ≤ 1 kg (OPEN-18) | load cell HX711 |
| F-02 | Karet lembaran anti-slip \[Wajib\] | 1 lembar | Alas tray | Alas laci anti-slip | — | karet anti slip lembaran |

**Catatan F-01:** bila payload maksimum menjadi 1 kg (OPEN-18), load cell 1 kg memberi resolusi lebih baik daripada 5 kg.

## G · Indikator dan antarmuka

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| G-01 | LED 5 mm (merah, kuning, hijau, biru) \[Opsional\] | 8 | Lampu status (IF-32), satu per kanal ULN2803, resistor 330 Ω | LED 3 mm | Kurang terlihat | LED 5mm |
| G-02 | IC ULN2803 \[Opsional\] | 1 | Driver LED status dari F103 | ULN2003 | 7 kanal | ULN2803 DIP18 |
| G-03 | Buzzer aktif 5 V + BC547 \[Opsional\] | 1 + 2 | Peringatan sebelum bergerak (IF-32), bisu lewat DIP 7 | Buzzer aktif 3–5 V | — | buzzer aktif 5V |

## H · Perakitan elektronik

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| H-01 | PCB dot matrix 9 × 15 cm \[Wajib\] | 3 | Board kontrol, board daya, array IR (strip ≥ 11 cm) | Stripboard | — | PCB lubang 9x15 |
| H-02 | PCB dot matrix 7 × 9 cm \[Wajib\] | 2 | Board kecil, housekeeping Blue Pill | Sisa potongan 9 × 15 | — | PCB lubang 7x9 |
| H-03 | Header male/female, socket IC (DIP4 ×4, DIP14 ×2, DIP18, DIP20) \[Wajib\] | 1 set | Modul dan IC bisa dicabut | Solder langsung | Sulit diganti | pin header female, socket IC |
| H-04 | Terminal block sekrup 5,08 mm \[Wajib\] | 12 | Kabel daya ke PCB (+ dudukan SB560) | KF301 | — | terminal block 5.08 |
| H-05 | Konektor JST-XH 2–6 pin + crimper \[Wajib\] | 1 set | Kabel sensor tahan getar | Kit Dupont | Mudah lepas | JST XH 2.54 kit |
| H-06 | Konektor XT60 (baterai) dan XT30 (port charge) \[Wajib\] | 2 + 1 pasang | Konektor baterai; port charge berbeda jenis supaya tidak tertukar (IF-31) | T-plug · DC barrel 5,5 mm | — | XT60, XT30 |
| H-07 | Kabel silikon 18 AWG + kabel sinyal 22–26 AWG \[Wajib\] | 4 m + 1 set | Daya dan sinyal; I²C dipilin dengan GND | NYAF 1 mm² · urai kabel UTP | — | kabel silikon 18AWG |
| H-08 | Komponen pasif dan semikonduktor kecil \[Wajib\] | lihat daftar belanja | Resistor, kapasitor, dioda 1N5819/1N4007/1N4148, zener 3,3 V, pembagi 1 % | — | — | — |
| H-09 | Heat shrink, timah, flux, cable tie \[Wajib\] | 1 set | Isolasi dan kerapian | — | — | heat shrink set |

## I · Mekanik

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| I-01 | Base plate 300 × 300 mm \[Wajib\] | 1 | Struktur utama. Jati belanda/pinus laminasi 15–18 mm (serat sejajar poros), triplek albasia/MDF 12 mm, atau triplek meranti 9 mm | Kardus + stik (prototipe tenggat) | Melentur; kelurusan roda dan odometri terganggu | papan jati belanda 18mm / triplek 9mm |
| I-02 | Lembar dek (PVC foam 5 mm, akrilik 3 mm, MDF 3–6 mm, teakwood 3–4 mm) \[Wajib\] | 2 | Lantai tengah + dek atas | — | — | PVC foam 5mm |
| I-03 | Spacer/standoff M3 20–40 mm, baut/mur/ring M3 dan M4 + nyloc \[Wajib\] | 24 + 1 set | Lantai bertingkat, bracket, caster | Baut panjang M3 + mur pengunci | — | spacer kuningan M3 |
| I-04 | Baut M4/M5 + plat dudukan load cell \[Opsional\] | 1 set | Load cell di antara dek dan tray | — | — | baut M5 |
| I-05 | Filament PETG ±250 g + TPU ±50 g \[Wajib\] | 1 set | Bracket sensor, array IR, velg, bumper (muka TPU). PLA hanya untuk bagian dingin | — | — | filament PETG |
| I-06 | Velcro strap + dobel tape busa \[Wajib\] | 1 set | Pengikat baterai dan modul | Cable tie besar | Sulit dibongkar | velcro strap |
| I-07 | Kardus / kartonplas \[Wajib\] | secukupnya | Casing pelindung, jauh dari pack baterai | ABS 2 mm · teakwood 3 mm | Lebih mahal | — (sudah ada) |

Hindari plat besi untuk base (mengganggu magnetometer). Aluminium/ACP boleh, tetapi butuh jendela RFID.

## J · Arena

| No | Komponen | Jumlah | Fungsi | Alternatif | Kekurangan alternatif | Kata kunci pencarian |
|---|---|---|---|---|---|---|
| J-01 | Lakban listrik hitam 19 mm \[Wajib\] | 4 roll | Garis jalur 12 m + node (ENV-06) | Isolasi Nitto hitam 19 mm | — | isolasi listrik hitam |
| J-02 | Karton duplex (sementara) atau spanduk doff 280 × 280 cm (final) \[Wajib\] | 1 | Permukaan arena (ENV-05) | Lantai keramik putih | Nat ubin terbaca sebagai garis | karton duplex, cetak spanduk doff |

### Yang perlu dicek saat membeli

**Motor N20:** pastikan versi 6 V dengan encoder dan rasio yang memberi ±71 rpm. Minta torsi rated (bukan stall) dari penjual dan bandingkan dengan ±0,74 kgf·cm per motor (PR-13). Konektor encoder biasanya 6 pin; cek pitch-nya.

**Tegangan motor:** N20 6 V tidak boleh disambung langsung ke VBAT 12,8–14,4 V. Setel XL4015 #1 ke 6,0–6,5 V dan ukur keluarannya **sebelum** BTS7960 dan motor disambung.

**INA3221/INA226:** modul memakai shunt bawaan R100. Lepas dan ganti dengan R005 di board daya; ambil sense tepat di pad shunt.

**TCRT5000:** cek urutan kaki A/K/C/E dengan multimeter sebelum disolder.

**Board F401:** pad berlabel "B11" tidak tersambung ke chip (LQFP64 tidak punya PB11); jangan dipakai. Cek apakah PC6/PC7 tersambung ke tombol/LED onboard (lihat Elektronik).

**BMS:** saat datang, cek IC BM3451, label 4S LiFePO4, common port, dan ukuran. Balancing pasif hanya bekerja di ujung pengisian.
