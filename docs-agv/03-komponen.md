*Kelompok 1 · Referensi pembelian · Versi 0.1*

# Daftar Komponen AGV Kelompok 1

> Snapshot 7 Oktober 2026. Versi interaktif: <https://claude.ai/artifact/XRVQuvZpkpswN8p6RNaqsr>.

Material yang dibutuhkan untuk AGV, fungsinya, alternatif yang bisa dipakai, dan kekurangan alternatif tersebut. Semua elektronik dirakit di PCB dot matrix. Kolom kata kunci dipakai untuk mencari di Shopee atau Tokopedia; cek spesifikasi di listing sebelum membeli, karena judul listing sering tidak akurat.

## A · Penggerak

| No   | Komponen                                                                       | Jumlah | Fungsi                                                                     | Alternatif                                 | Kekurangan alternatif                                                                     | Kata kunci pencarian         |
|------|--------------------------------------------------------------------------------|--------|----------------------------------------------------------------------------|--------------------------------------------|-------------------------------------------------------------------------------------------|------------------------------|
| A-01 | Motor DC gearbox JGB37-520 12 V, rasio 1:60 (±170 rpm), encoder Hall \[Wajib\] | 2      | Penggerak differential drive; encoder untuk kontrol kecepatan dan odometri | 25GA370 12 V dengan encoder                | Torque lebih kecil, margin tipis untuk massa 7 kg                                         | JGB37-520 encoder 12V 170rpm |
| A-02 | Roda karet Ø65 mm dengan hub poros D 6 mm \[Wajib\]                            | 2      | Traksi ke lantai                                                           | Roda Ø85 mm                                | Butuh torque ±30% lebih besar; menaikkan badan sehingga ruang dalam batas 20 cm berkurang | roda 65mm hub 6mm JGB37      |
| A-03 | Bracket motor JGB37 (L-bracket logam) \[Wajib\]                                | 2      | Mengikat motor ke base plate dengan kelurusan terjaga                      | Bracket 3D print                           | Bisa melentur atau kendur, roda tidak lagi sejajar                                        | bracket JGB37 37mm           |
| A-04 | Ball caster (bola logam Ø15–25 mm) \[Wajib\]                                   | 4      | Titik tumpu di keempat sudut, bebas arah untuk zero-radius turn            | Swivel caster (roda putar)                 | Harus memutar arah dulu saat AGV berganti arah, mengganggu putar di tempat dan odometri   | ball caster bola besi        |
| A-05 | Pegas tekan kecil + baut panjang M3/M4 \[Wajib\]                               | 4 set  | Suspensi caster supaya roda penggerak selalu menanggung beban (PR-28)      | Caster dipasang 1–2 mm lebih tinggi (shim) | AGV sedikit goyang saat akselerasi                                                        | pegas tekan per kecil        |
| A-06 | Driver motor BTS7960 (IBT-2) \[Wajib\]                                         | 2      | Mengendalikan arah dan PWM motor; output IS untuk current sense (SR-20)    | DRV8871 + INA226 per motor                 | Lebih mahal dan sulit dicari; current sense harus dari modul terpisah                     | BTS7960 IBT-2 43A            |
|      |                                                                                |        |                                                                            | TB6612FNG                                  | Arus kontinu 1,2 A di bawah arus stall 3,2 A; tanpa current sense                         |                              |
|      |                                                                                |        |                                                                            | L298N                                      | Drop tegangan ±2 V, panas, tanpa current sense                                            |                              |
| A-07 | Level shifter 74HCT245 (atau 74HCT125) \[Wajib\]                               | 1      | Menaikkan sinyal PWM 3,3 V STM32 dan data WS2812 ke logika 5 V             | Modul level converter MOSFET dua arah      | Tepi sinyal lambat, kurang cocok untuk PWM kHz                                            | 74HCT245                     |
| A-08 | Gerbang AND 74HCT08 \[Wajib\]                                                  | 1      | Enable motor = EN STM32 ∧ SAFE_OK ESP32 ∧ bumper (rantai safety hardware)  | Wired-AND dengan transistor                | Lebih banyak komponen diskrit, mudah salah default                                        | 74HCT08                      |

## B · Daya

| No   | Komponen                                                                     | Jumlah       | Fungsi                                                            | Alternatif                            | Kekurangan alternatif                                                                    | Kata kunci pencarian         |
|------|------------------------------------------------------------------------------|--------------|-------------------------------------------------------------------|---------------------------------------|------------------------------------------------------------------------------------------|------------------------------|
| B-01 | Sel LiFePO4 32700 3,2 V 6 Ah (flat top) \[Wajib\]                            | 4            | Pack 4S 12,8 V ±77 Wh                                             | Li-ion 18650 3S2P                     | Lebih ringan, tetapi risiko thermal lebih tinggi dan rentang tegangan berbeda (9–12,6 V) | LiFePO4 32700 6000mAh        |
|      |                                                                              |              |                                                                   | Aki VRLA 12 V                         | Berat ±2 kg, menghabiskan anggaran massa                                                 |                              |
| B-02 | BMS 4S LiFePO4 20 A dengan balancing \[Wajib\]                               | 1            | Proteksi overcharge, overdischarge, short; menyeimbangkan sel     | BMS tanpa balancing                   | Tegangan sel melenceng dari waktu ke waktu, kapasitas efektif turun                      | BMS 4S LiFePO4 20A balance   |
| B-03 | Nickel strip nikel murni (atau jasa spot weld) \[Wajib\]                     | ±0,5 m       | Menyambung sel menjadi pack                                       | Holder 32700 dengan terminal baut     | Lebih besar, resistansi kontak lebih tinggi                                              | nickel strip pure nickel     |
| B-04 | Charger LiFePO4 14,6 V 2–3 A \[Wajib\]                                       | 1            | Mengisi pack 4S                                                   | PSU lab mode CC/CV                    | Harus diset benar setiap kali; salah set bisa merusak sel                                | charger lifepo4 14.6V 2A     |
| B-05 | Fuse holder blade + fuse 10 A \[Wajib\]                                      | 1 + cadangan | Proteksi arus berlebih di dekat terminal baterai                  | PTC resettable                        | Lambat bereaksi, resistansi seri menurunkan tegangan                                     | fuse holder blade 10A        |
| B-06 | Saklar utama rocker/toggle ≥ 15 A DC \[Wajib\]                               | 1            | Memutus seluruh sistem                                            | Saklar kecil biasa                    | Rating DC kurang, kontak panas atau lengket                                              | saklar rocker 15A            |
| B-07 | Tombol E-stop jamur 22 mm latching, kontak NC \[Wajib\]                      | 1            | Henti darurat (SR-30)                                             | Push button biasa                     | Tidak terkunci, tidak berkontak NC, tidak memenuhi SR-30                                 | emergency stop 22mm NC       |
| B-08 | Relay otomotif 12 V 30 A + soket \[Wajib\]                                   | 1            | Memutus daya motor saat E-stop ditekan (koil diputus oleh E-stop) | Kontak E-stop langsung di jalur motor | Rating DC kontak E-stop biasanya kecil; bisa melebur saat arus stall                     | relay mobil 12V 30A 4 pin    |
| B-09 | Buck XL4016 (rail HP ±4,0 V) \[Wajib\]                                       | 1            | Suplai HP dari baterai                                            | LM2596                                | Maksimal 3 A, margin kecil untuk lonjakan HP                                             | XL4016 step down             |
| B-10 | Buck 5 V 3 A (XL4015/MP1584) \[Wajib\]                                       | 1            | Rail logika 5 V (MCU, sensor, servo)                              | LM2596                                | Ripple dan panas lebih tinggi pada beban servo                                           | step down 5V 3A              |
| B-11 | Regulator 3,3 V terpisah untuk sensor (buck mini atau LDO ≥500 mA) \[Wajib\] | 1            | Rail 3,3 V sensor, tidak membebani LDO board Black Pill           | LDO bawaan board                      | Arus terbatas; ToF, RFID, dan IMU bersama bisa membuatnya panas atau drop                | AMS1117 3.3V, mini buck 3.3V |
| B-12 | Kapasitor low-ESR 1000 µF 10 V + keramik 10 µF \[Wajib\]                     | 2 set        | Menahan lonjakan arus di dekat HP dan rail logika                 | Tanpa kapasitor tambahan              | HP bisa reboot saat motor start (C3 gagal)                                               | kapasitor low esr 1000uF     |
| B-13 | Kapasitor 470 µF 25 V \[Wajib\]                                              | 2            | Bulk di input driver motor                                        | Tanpa kapasitor                       | Noise motor masuk rail baterai                                                           | elco 470uF 25V               |
| B-14 | Modul INA226 + shunt 10 mΩ (R010) \[Wajib\]                                  | 1            | Arus dan energi baterai (FR-37, T7)                               | INA219                                | ADC 12-bit, kurang akurat untuk coulomb counting                                         | INA226 module                |
|      |                                                                              |              |                                                                   | ACS712                                | Noise tinggi, keluaran analog 5 V                                                        |                              |
| B-15 | P-MOSFET + driver (mis. AO3401/IRF9540 + 2N7002), resistor gate \[Wajib\]    | 4 set        | Isolasi daya per subsistem (SR-37)                                | Modul load switch jadi                | Lebih mahal, ukuran bervariasi                                                           | AO3401, 2N7002               |
| B-16 | DIP switch 4–8 posisi \[Wajib\]                                              | 1            | Sinyal logika untuk menyalakan/mematikan rail lewat MOSFET        | Toggle per rail                       | Besar dan harus membawa arus beban                                                       | DIP switch 8 pin             |

## C · Kontrol dan komunikasi

| No   | Komponen                                                         | Jumlah | Fungsi                                                        | Alternatif                 | Kekurangan alternatif                               | Kata kunci pencarian |
|------|------------------------------------------------------------------|--------|---------------------------------------------------------------|----------------------------|-----------------------------------------------------|----------------------|
| C-01 | STM32F411 Black Pill \[Wajib\]                                   | 1      | Real-time controller: motor, encoder, sensor, safety          | STM32F103 Blue Pill        | Sering chip klon, RAM dan kecepatan lebih rendah    | STM32F411 black pill |
|      |                                                                  |        |                                                               | Nucleo F4                  | Mahal dan besar                                     |                      |
| C-02 | ESP32-S3 DevKit (WROOM-1U + antena 2,4 GHz) \[Wajib\]            | 1      | Communication controller dan supervisor, jalur alarm ke SCADA | ESP32-S3 dengan antena PCB | Sinyal lebih lemah di dalam casing                  | ESP32-S3 WROOM-1U    |
|      |                                                                  |        |                                                               | ESP32 klasik (WROOM-32)    | Tidak punya USB native, CDC ke HP butuh bridge      |                      |
| C-03 | ST-Link V2 \[Wajib\]                                             | 1      | Flash dan debug STM32 lewat SWD                               | Bootloader USB DFU         | Tidak bisa debug langkah demi langkah               | ST-Link V2           |
| C-04 | Kabel USB-C OTG (jalur VBUS diputus atau diberi dioda) \[Wajib\] | 1      | Link HP ↔ ESP32 (CDC)                                         | Wi-Fi UDP                  | Bergantung pada sinyal Wi-Fi HP yang lemah          | kabel OTG type C     |
| C-05 | Optocoupler PC817 + resistor \[Wajib\]                           | 1      | Menekan tombol power HP dari ESP32 (C5)                       | MOSFET sinyal kecil        | Pad dan ground harus diverifikasi; tidak terisolasi | PC817                |
| C-06 | Router Wi-Fi bekas \[Wajib\]                                     | 1      | Access point khusus arena (ENV-11)                            | Hotspot laptop atau HP     | Kurang stabil, jangkauan terbatas                   |                      |

## D · Sensor navigasi

| No   | Komponen                                             | Jumlah     | Fungsi                                              | Alternatif         | Kekurangan alternatif                              | Kata kunci pencarian            |
|------|------------------------------------------------------|------------|-----------------------------------------------------|--------------------|----------------------------------------------------|---------------------------------|
| D-01 | Array IR analog 8 kanal (pin AO per kanal) \[Wajib\] | 1          | Posisi garis dan deteksi persimpangan (PR-26)       | Modul IR digital   | Resolusi sebesar pitch, line following patah-patah | sensor garis 8 channel analog   |
|      |                                                      |            |                                                     | Array 5 kanal      | Rentang sempit, deteksi cabang lebih sulit         |                                 |
| D-02 | Mux analog CD74HC4067 \[Wajib\]                      | 1          | 8 sinyal IR + NTC ke satu pin ADC                   | ADS1115            | Lambat (±100 sampel/kanal/s)                       | CD74HC4067                      |
| D-03 | RC522 + tag stiker 13,56 MHz \[Wajib\]               | 1 + 12 tag | Identitas node (FR-47)                              | PN532              | Lebih mahal, jangkauan sedikit lebih baik          | RC522 RFID, tag NFC stiker NTAG |
| D-04 | MPU6050 (GY-521) \[Wajib\]                           | 1          | Heading dari gyro, deteksi slip, benturan, diangkat | BNO055             | Mahal untuk fitur fusion yang tidak dibutuhkan     | GY-521 MPU6050                  |
| D-05 | QMC5883L \[Opsional\]                                | 1          | Perkiraan orientasi saat startup (FR-49)            | Tanpa magnetometer | Orientasi awal selalu dikonfirmasi operator        | QMC5883L                        |

## E · Sensor keselamatan

| No   | Komponen                                           | Jumlah | Fungsi                                            | Alternatif                                   | Kekurangan alternatif                                       | Kata kunci pencarian |
|------|----------------------------------------------------|--------|---------------------------------------------------|----------------------------------------------|-------------------------------------------------------------|----------------------|
| E-01 | VL53L0X (sensor depan) \[Wajib\]                   | 3      | Zona deteksi halangan depan (PR-16, PR-17)        | VL53L1X                                      | Lebih mahal; jangkauan lebih jauh tidak dibutuhkan          | VL53L0X              |
|      |                                                    |        |                                                   | Sharp GP2Y0A21                               | Output tidak linear, buta di bawah ±10 cm                   |                      |
| E-02 | HC-SR04P (versi 3,3 V) \[Wajib\]                   | 1      | Sensor pelengkap untuk benda bening dan mengkilap | HC-SR04 5 V                                  | Butuh pembagi tegangan di pin Echo                          | HC-SR04P 3.3V        |
| E-03 | Mux I²C TCA9548A \[Wajib\]                         | 1      | Memisahkan sensor ToF yang beralamat sama         | Pin XSHUT per sensor                         | Butuh lebih banyak GPIO                                     | TCA9548A             |
| E-04 | Micro switch lever roller \[Wajib\]                | 2      | Bumper depan (SR-16)                              | Sensor jarak saja                            | Tidak ada lapisan terakhir bila sensor gagal                | micro switch roller  |
| E-05 | Servo MG90S + VL53L0X (radar samping) \[Opsional\] | 2 + 2  | Memantau area sapuan putar (FR-50)                | Bumper samping dan belakang + 4 micro switch | Baru bereaksi setelah kontak                                | MG90S                |
| E-06 | Driver servo PCA9685 (I²C) \[Opsional\]            | 1      | PWM servo radar tanpa memakai pin timer STM32     | PWM dari ESP32                               | Data radar dan gerak servo berada di dua controller berbeda | PCA9685 16 channel   |
| E-07 | NTC 10 kΩ \[Wajib\]                                | 2      | Suhu driver dan baterai (FR-48)                   | DS18B20                                      | Lebih lambat dan lebih mahal                                | NTC 10K              |
| E-08 | Kipas 40 mm 5 V + MOSFET \[Wajib\]                 | 1      | Pendinginan aktif (FR-61)                         | Kipas 30 mm                                  | Aliran udara kecil                                          | fan 40mm 5V          |

## F · Payload

| No   | Komponen                                | Jumlah   | Fungsi                                       | Alternatif                          | Kekurangan alternatif                          | Kata kunci pencarian     |
|------|-----------------------------------------|----------|----------------------------------------------|-------------------------------------|------------------------------------------------|--------------------------|
| F-01 | Load cell batang 5 kg + HX711 \[Wajib\] | 1        | Berat dan keberadaan payload (FR-04, FR-04a) | 4 load cell setengah jembatan 50 kg | Kurang presisi untuk beban 2 kg                | load cell 5kg HX711      |
| F-02 | VL6180X \[Opsional\]                    | 2        | Batas tray depan dan belakang (FR-16)        | IR break-beam atau limit switch     | Hanya on/off, tidak tahu barang mulai bergeser | VL6180X                  |
| F-03 | Karet lembaran anti-slip \[Wajib\]      | 1 lembar | Alas tray                                    | Tanpa alas                          | Barang bergeser pada perlambatan rendah        | karet anti slip lembaran |

## G · Indikator dan antarmuka

| No   | Komponen                                      | Jumlah | Fungsi                                                | Alternatif             | Kekurangan alternatif                             | Kata kunci pencarian |
|------|-----------------------------------------------|--------|-------------------------------------------------------|------------------------|---------------------------------------------------|----------------------|
| G-01 | LED strip WS2812B (±30 LED) \[Wajib\]         | 1      | Lampu status keliling (IF-32)                         | LED 3 warna biasa      | Tidak terlihat dari semua sisi                    | WS2812B strip        |
| G-02 | Buzzer aktif 5 V \[Wajib\]                    | 1      | Peringatan sebelum AGV bergerak (IF-32)               | Tanpa buzzer           | Mahasiswa di stasiun tidak tahu AGV akan bergerak | buzzer aktif 5V      |
| G-03 | GPIO expander PCF8574 atau MCP23017 \[Wajib\] | 1      | Output lambat non-safety: buzzer, kipas, enable lampu | Shift register 74HC595 | Hanya output                                      | MCP23017             |

## H · Perakitan elektronik (PCB dot matrix)

| No   | Komponen                                             | Jumlah   | Fungsi                                       | Alternatif             | Kekurangan alternatif                                | Kata kunci pencarian |
|------|------------------------------------------------------|----------|----------------------------------------------|------------------------|------------------------------------------------------|----------------------|
| H-01 | PCB dot matrix 7×9 cm dan 9×15 cm \[Wajib\]          | 4        | Papan rakit kontrol, sensor, dan daya        | PCB custom             | Waktu pemesanan lama, desain harus final             | PCB lubang 9x15      |
|      |                                                      |          |                                              | Breadboard             | Kontak longgar karena getaran, jangan dipakai di AGV |                      |
| H-02 | Header male/female, socket IC \[Wajib\]              | 1 set    | Modul bisa dicabut dan diganti               | Solder langsung        | Modul rusak sulit diganti                            | pin header female    |
| H-03 | Terminal block sekrup 5,08 mm \[Wajib\]              | ±10      | Sambungan kabel daya ke PCB                  | Solder langsung        | Sulit dibongkar saat debugging                       | terminal block 5.08  |
| H-04 | Konektor JST-XH 2–6 pin + crimper \[Wajib\]          | 1 set    | Kabel sensor yang tidak lepas karena getaran | Kabel dupont           | Mudah lepas saat AGV bergetar                        | JST XH 2.54 kit      |
| H-05 | Konektor XT30/XT60 \[Wajib\]                         | 2 pasang | Konektor baterai                             | Terminal block         | Rawan terbalik polaritas                             | XT60                 |
| H-06 | Kabel silikon 18 AWG + kabel 22–26 AWG \[Wajib\]     | 1 set    | Jalur daya dan sinyal                        | Kabel tipis untuk daya | Drop tegangan dan panas                              | kabel silikon 18AWG  |
| H-07 | Resistor, kapasitor, dioda Schottky 1N5819 \[Wajib\] | 1 kit    | Pull-up, resistor seri sinyal, proteksi VBUS | –                      | –                                                    | resistor kit         |
| H-08 | Heat shrink, timah, flux, cable tie \[Wajib\]        | 1 set    | Isolasi dan kerapian                         | –                      | –                                                    | heat shrink set      |

## I · Mekanik

| No   | Komponen                                                                        | Jumlah     | Fungsi                          | Alternatif          | Kekurangan alternatif            | Kata kunci pencarian |
|------|---------------------------------------------------------------------------------|------------|---------------------------------|---------------------|----------------------------------|----------------------|
| I-01 | Triplek 9 mm (base) dan 4–6 mm atau akrilik 3 mm (lantai tengah, dek) \[Wajib\] | 1 set      | Struktur penahan beban          | Kardus              | Melentur, merusak kelurusan roda | triplek 9mm          |
| I-02 | Spacer/standoff M3 + baut mur M3, M4 \[Wajib\]                                  | 1 set      | Menyusun lantai bertingkat      | Lem atau dobel tape | Tidak bisa dibongkar             | spacer kuningan M3   |
| I-03 | Kardus \[Wajib\]                                                                | secukupnya | Casing pelindung                | Akrilik             | Mahal                            |                      |
| I-04 | Filament PLA/PETG \[Wajib\]                                                     | ±250 g     | Bracket kritis (caster, sensor) | Bracket logam       | Sulit mendapat bentuk khusus     | filament PLA         |
| I-05 | Velcro strap dan dobel tape busa \[Wajib\]                                      | 1 set      | Pengikat baterai dan modul      | Cable tie           | Sulit dibongkar                  | velcro strap         |

## J · Arena

| No   | Komponen                                                                      | Jumlah   | Fungsi                   | Alternatif           | Kekurangan alternatif          | Kata kunci pencarian              |
|------|-------------------------------------------------------------------------------|----------|--------------------------|----------------------|--------------------------------|-----------------------------------|
| J-01 | Lakban listrik hitam 19 mm \[Wajib\]                                          | 3–4 roll | Garis jalur (ENV-06)     | Lakban kain hitam    | Lebar ±48 mm harus dipotong    | isolasi listrik hitam             |
| J-02 | Karton duplex (pengembangan) atau spanduk doff 280 × 280 cm (final) \[Wajib\] | 1        | Permukaan arena (ENV-05) | Lantai ubin langsung | Nat ubin terbaca sebagai garis | karton duplex, cetak spanduk doff |

### Yang perlu dicek saat membeli

**Motor:** minta rasio gear 1:60 (sekitar 170 rpm tanpa beban di 12 V) dan versi dengan encoder Hall. Banyak listing hanya menulis rpm; tanyakan rasio ke penjual.

**Array IR:** pastikan setiap kanal punya pin output analog (AO). Modul yang hanya punya output digital (DO) tidak memenuhi PR-26.

**INA226:** modul biasanya memakai shunt 0,1 Ω (R100) yang jenuh di sekitar 0,8 A. Ganti dengan 10 mΩ (R010).

**ESP32-S3:** pilih varian WROOM-1U (konektor antena eksternal) bila tersedia, supaya jalur alarm cadangan ke SCADA kuat.

**Sel LiFePO4:** uji kapasitas dan resistansi dalam setiap sel sebelum dirakit; pilih empat yang paling mirip.
