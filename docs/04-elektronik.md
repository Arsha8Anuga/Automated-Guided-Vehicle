*Kelompok 1 · Dokumentasi pembuatan · Elektronik v0.2*

# Arsitektur Elektronik AGV

> Revisi 13 November 2026, dari snapshot 7 Oktober. Versi interaktif lama: <https://claude.ai/artifact/NrLivCojAq6SADdH6Ru14Z> (belum diperbarui). Sumber gambar: proyek KiCad `AGV_MES` (sheet Daya, MCU & safety, Motor, Sensor, Housekeeping).

Diagram blok, alokasi pin STM32F401RET6, STM32F103C6T6 (Blue Pill), dan ESP32-S3, peta perangkat I²C, pemeriksa tegangan, DIP switch, dan panduan diagram daya. **Semua alokasi pin di sini adalah draf yang harus divalidasi di STM32CubeMX** dan dicocokkan dengan pinout board yang dibeli.

- **F401:** semua pin terpakai kecuali cadangan PA4, PA7 (diusulkan untuk tap bumper, OPEN-20), PC14, PC15
- **F103:** cadangan habis setelah pemeriksa tegangan CD74HC4067
- **ESP32-S3:** cadangan IO1, IO2, IO12, IO13, IO14, IO21, IO47, IO48, IO39–42

## Diagram blok

Gambar `assets/elektronik-diagram-blok.svg` masih versi 7 Oktober (Black Pill, MCP23017, WS2812B, servo radar) dan belum diperbarui. Susunan yang berlaku:

```mermaid
flowchart LR
  HP["HP Galaxy A33<br>high-level, MQTT"] -- "USB CDC (OTG, VBUS putus)" --> ESP
  ESP["ESP32-S3<br>hub UART, watchdog, SAFE_OK"] -- "UART1" --> F401
  ESP -- "UART2" --> F103
  ESP -- "NRST, BOOT0" --> F401
  ESP -- "NRST, BOOT0" --> F103
  ESP -- "PC817" --> HPBTN["Tombol power + vol-down HP"]
  F401["STM32F401RET6<br>motor, encoder, IR, ToF, RFID, IMU, INA"] -- "PWM via 74HCT245" --> BTS["2× BTS7960"]
  F103["Blue Pill F103<br>housekeeping"] -- "ULN2803" --> LED["8 LED status"]
  F401 -- "EN_STM" --> AND{{"74HCT08<br>MOTOR_EN"}}
  ESP -- "SAFE_OK (gelombang kotak → pompa muatan)" --> AND
  BUMP["Bumper NC seri<br>depan → kiri → kanan"] -- "BUMPER_OK" --> AND
  AND -- "DIP 6" --> BTS
  ESTOP["E-stop DPDT"] -- "kutub 1: koil relay" --> RELAY["Relay 30 A<br>VBAT → VMOT"]
  ESTOP -- "kutub 2: E_STOP_IN" --> F401
  RELAY --> XL["XL4015 #1<br>VMOT_6V 6,0–6,5 V"] --> BTS
  BTS --> MOT["2× N20 6 V"]
```

## Keputusan desain

- **Enable motor adalah AND hardware dari tiga sumber** (74HCT08): `EN_STM` dari F401, `SAFE_OK_DC` dari ESP32, dan rantai bumper NC. Kabel putus, MCU reset, atau bumper tertekan semuanya menghasilkan LOW. E-stop berada di luar rantai ini: kutub 1 memutus koil relay daya motor.
- **SAFE_OK berupa gelombang kotak 1 kHz** dari ESP32 IO8, lewat pompa muatan (100 Ω → 1 µF → 2× 1N5819 → 100 nF ∥ 100 kΩ). ESP32 yang macet HIGH atau LOW tidak menghasilkan tegangan, jadi motor berhenti. Diode Schottky dipakai karena VIH 74HCT08 2,0 V; dengan 1N4148 keluarannya terlalu dekat batas. Waktu turun ±10 ms.
- **ESP32 adalah pusat UART bintang** dan watchdog kedua STM32: bisa mereset (NRST) dan memaksa bootloader (BOOT0) F401 dan F103, sehingga keduanya bisa di-flash lewat ESP32.
- **IR langsung ke ADC F401** (8 kanal, ADC1 IN8–IN15). Tidak ada mux di jalur IR.
- **Housekeeping dipisah ke F103**: tegangan, suhu, kipas, LED status, load cell, ultrasonik. Tidak ada GPIO expander.
- **Bumper dan E-stop dibaca langsung oleh F401** (`BUMPER_IN` PC11, `E_STOP_IN` PC10).
- **Dua bus I²C di F401.** I2C1 untuk INA, IMU, dan magnetometer. I2C2 khusus TCA9548A dan ToF di rail `+3V3_TOF`, dengan pull-up ditarik ke rail itu supaya tidak memberi daya balik saat rail mati.
- **Semua shunt R005.** INA226 di VBAT, dua INA3221 untuk rail. Offset INA3221 ±16 mA, jadi firmware mengkalibrasi nol saat boot dengan `MOTOR_EN` LOW.

## Alokasi pin STM32F401RET6

| Pin | Sinyal | Fungsi | Rangkaian | Catatan |
|---|---|---|---|---|
| PA9 | `F401_TXD` | USART1 TX | 1 kΩ seri → ESP32 IO18 | Pin bootloader |
| PA10 | `F401_RXD` | USART1 RX | 1 kΩ seri ← ESP32 IO17 | Pin bootloader |
| PA13 / PA14 | SWDIO / SWCLK | Debug | Header 4 pin: SWDIO, SWCLK, GND, 3V3 | ST-Link V2 |
| NRST | `F401_NRST` | Reset | 1 kΩ ← ESP32 IO15 | Tombol reset board tetap berfungsi |
| BOOT0 | `F401_BOOT0` | Mode boot | 1 kΩ ← ESP32 IO16 | Pull-down board dipertahankan |
| PA0 / PA1 | `ENC_L_A` / `ENC_L_B` | TIM5 CH1/CH2 encoder | Encoder kiri suplai +3V3, pull-up 10 kΩ per kanal | 32 bit |
| PC6 / PC7 | `ENC_R_A` / `ENC_R_B` | TIM3 CH1/CH2 encoder | Encoder kanan suplai +3V3, pull-up 10 kΩ per kanal | **Cek board:** di foto 28 Okt, PC6 tersambung ke tombol dan PC7 ke LED onboard |
| PB8 | `PWM_RL` | TIM4 CH3 | 10 kΩ ke GND → 74HCT245 A0 → RPWM BTS kiri | |
| PB9 | `PWM_LL` | TIM4 CH4 | 10 kΩ ke GND → A1 → LPWM BTS kiri | |
| PA2 | `PWM_RR` | TIM2 CH3 | 10 kΩ ke GND → A2 → RPWM BTS kanan | |
| PA3 | `PWM_LR` | TIM2 CH4 | 10 kΩ ke GND → A3 → LPWM BTS kanan | Frekuensi TIM2 = TIM4 |
| PC0–PC5 | `IR1`–`IR6` | ADC1 IN10–IN15 | Kolektor TCRT5000, pull-up 22 kΩ ke +3V3, 10 nF ke GND dekat pin | |
| PB0 / PB1 | `IR7` / `IR8` | ADC1 IN8 / IN9 | Sama dengan IR1–IR6 | |
| PB6 / PB7 | `I2C1_SCL` / `I2C1_SDA` | I2C1 | 4,7 kΩ ke +3V3 | INA226, 2× INA3221, IMU, QMC5883L |
| PB10 / PB3 | `I2C2_SCL` / `I2C2_SDA` | I2C2 | 4,7 kΩ ke `+3V3_TOF` | TCA9548A dan 3 VL53L0X |
| PB13 / PB14 / PB15 | `RC522_SCK` / `MISO` / `MOSI` | SPI2 | Langsung | RC522 di `+3V3_SNS` |
| PB12 | `RC522_CS` | GPIO out | Langsung | |
| PD2 | `RC522_RST` | GPIO out | Langsung | |
| PC8 | `TCA_RST` | GPIO out | Ke RESET TCA9548A, 10 kΩ pull-up ke `+3V3_TOF` | Aktif LOW |
| PB5 | `EN_STM` | GPIO out | Ke 74HCT08 pin 1, 10 kΩ ke GND | HIGH = F401 izinkan motor |
| PC10 | `E_STOP_IN` | GPIO in | Kutub 2 E-stop ke GND, 10 kΩ ke +3V3, 100 nF, 1 kΩ seri ke pin | HIGH = ditekan atau kabel putus |
| PC11 | `BUMPER_IN` | GPIO in | 1 kΩ seri dari `BUMPER_OK` | LOW = tertekan atau kabel putus |
| PA4 / PA7 | `BUMP_TAP1` / `BUMP_TAP2` | GPIO in | 1 kΩ seri dari titik antar-saklar bumper | Usulan OPEN-20 |
| PC12 | `INA_ALERT` | EXTI | Keluaran alert INA wired-OR, 10 kΩ ke +3V3 | Aktif LOW |
| PC9 | `CHG_DET_N` | EXTI | Kolektor PC817, 10 kΩ ke +3V3, kapasitor ke GND | LOW = charger tercolok |
| PA8 | `CHG_EN` | GPIO out | DIP 5 → BS170 → gate IRF4905 izin charge | HIGH = izinkan charge; pull-down 100 kΩ |
| PA6 | `LED_EN` | GPIO out | DIP 10 → 100 Ω → gate AO3400 board IR, 100 kΩ ke GND | HIGH = LED IR menyala |
| PA5 | `BUZ_EN` | GPIO out | DIP 7 → 1 kΩ → basis BC547, 10 kΩ ke GND | |
| PA15 | `MODE0` | GPIO in | DIP 8 ke GND | Pull-up internal, dibaca saat boot |
| PB4 | `MODE1` | GPIO in | DIP 9 ke GND | Pull-up internal, dibaca saat boot |
| PC13 | LED onboard | Status | Bawaan board | |

Jangan dipakai: PA11/PA12 (USB board), PB2 (BOOT1), pad "B11" (LQFP64 tidak punya PB11). Cadangan: PC14, PC15 (bila tidak tersambung kristal).

## Alokasi pin STM32F103C6T6 (Blue Pill)

| Pin | Sinyal | Fungsi | Rangkaian | Catatan |
|---|---|---|---|---|
| PA9 / PA10 | `F103_TXD` / `F103_RXD` | USART1 | 1 kΩ seri ↔ ESP32 IO5 / IO4 | Satu-satunya UART bootloader |
| NRST | `F103_NRST` | Reset | 1 kΩ ← ESP32 IO6 | |
| BOOT0 | `F103_BOOT0` | Mode boot | 1 kΩ ← ESP32 IO7, pin tengah header BOOT0 | Jumper BOOT0 dilepas, BOOT1 tetap 0 |
| PA0 | `VBAT_SENSE` | ADC IN0 | 100 kΩ 1 % dari VBAT, 10 kΩ 1 % ke GND, 100 nF | 30 V → 2,73 V |
| PA1 | `VMOT_SENSE` | ADC IN1 | Sama, dari VMOT | |
| PA2 | `NTC_DRV` | ADC IN2 | NTC 10 kΩ dari +3V3, 10 kΩ 1 % ke GND, 100 nF | Suhu driver |
| PA3 | `NTC_BAT` | ADC IN3 | Sama | Suhu baterai |
| PA4 | `MUX_SIG` | ADC IN4 | Dari SIG CD74HC4067, 1 kΩ seri, 100 nF | Pemeriksa tegangan |
| PA5 / PA7 / PB1 / PB15 | `MUX_S0`–`S3` | GPIO out | Ke S0–S3 CD74HC4067 | EN mux ke GND |
| PA6 | `FAN_PWM` | TIM3 CH1 | 100 Ω → gate AO3400, 100 kΩ ke GND; flyback 1N5819 | Kipas dari `+5V_AKT` |
| PB0 | `US_TRIG` | GPIO out | Langsung | HC-SR04P di `+3V3_SNS` |
| PA8 | `US_ECHO` | TIM1 CH1 input capture | Langsung | |
| PB12 / PB13 | `HX711_SCK` / `HX711_DOUT` | GPIO | Langsung | HX711 di `+3V3_SNS` |
| PB5–PB11, PB14 | `LED1`–`LED8` | GPIO out | ULN2803 IN1–IN8; anoda LED lewat 330 Ω dari `+5V_AKT`, COM ke `+5V_AKT` | |
| PC13 | LED onboard | Status | | |

Suplai Blue Pill dari +3V3 yang sama dengan F401, supaya referensi ADC sama dengan sumber pembagi NTC.

## Alokasi pin ESP32-S3 DevKitC-1

| Pin | Sinyal | Fungsi | Rangkaian | Catatan |
|---|---|---|---|---|
| IO17 / IO18 | UART1 TX / RX | Link F401 | 1 kΩ seri | |
| IO4 / IO5 | UART2 TX / RX | Link F103 | 1 kΩ seri | |
| IO15 / IO16 | `F401_NRST` / `F401_BOOT0` | Watchdog dan flash F401 | 1 kΩ seri | NRST open-drain |
| IO6 / IO7 | `F103_NRST` / `F103_BOOT0` | Watchdog dan flash F103 | 1 kΩ seri | NRST open-drain |
| IO8 | `SAFE_OK` | LEDC 1 kHz, duty 50 % | Pompa muatan → `SAFE_OK_DC` | Macet HIGH/LOW = motor berhenti |
| IO10 | `MOTOR_EN_MON` | Baca status MOTOR_EN | 10 kΩ dari `MOTOR_EN`, 22 kΩ ke GND | Input saja |
| IO9 | `HP_PWR_BTN` | Tombol power HP | 470 Ω → LED PC817, 1N4148 antiparalel | |
| IO11 | `HP_VOLDN_BTN` | Tombol volume-down HP | 470 Ω → LED PC817, 1N4148 antiparalel | |
| IO19 / IO20 | USB D− / D+ | USB native ke HP (CDC) | Langsung | VBUS dibiarkan terbuka; jangan colok port USB devkit bersamaan |
| IO43 / IO44 | UART0 | Console dan flash ESP32 | Bridge USB-UART onboard | |
| 5V | `+5V_ESP` | Suplai | MP1584 #2, 100 µF + 100 nF | |

Jangan dipakai: IO0, IO3, IO45, IO46 (strapping), IO35–37 (PSRAM octal pada varian R8).

## Peta perangkat I²C

| Bus | Alamat | Perangkat |
|---|---|---|
| I2C1 | 0x40 | INA226 (VBAT) |
| I2C1 | 0x41 | INA3221 #1 |
| I2C1 | 0x42 | INA3221 #2 |
| I2C1 | 0x68 | IMU (MPU6500) |
| I2C1 | 0x0D | QMC5883L (opsional) |
| I2C2 | 0x70 | TCA9548A |
| I2C2 ch0–2 | 0x29 | VL53L0X depan kiri, tengah, kanan |

PCA9685 dan VL6180X tidak dipakai lagi, jadi bentrok alamat 0x40 dan 0x70 hilang.

## Kanal pengukuran arus

| Perangkat | Kanal | Rail | Catatan |
|---|---|---|---|
| INA226 | — | VBAT (arus bersih baterai) | Alamat 0x40 |
| INA3221 #1 | ch1 | Jalur charge | Arus pengisian terbaca positif |
| INA3221 #1 | ch2 | VMOT (gabungan) | **OPEN-21:** VS BTS7960 kiri |
| INA3221 #1 | ch3 | VHP | |
| INA3221 #2 | ch1 | +5V | |
| INA3221 #2 | ch2 | +5V_ACT_RAW | **OPEN-21:** VS BTS7960 kanan |
| INA3221 #2 | ch3 | +3V3 | |

Semua shunt R005. Rentang INA3221 ±32,8 A, resolusi 8 mA, offset ±16 mA; INA226 ±16,4 A. Tampilkan arus kanal kecil dengan resolusi 10 mA.

## Pemeriksa tegangan CD74HC4067 (F103)

Mux hanya alat ukur, bukan bagian dari proteksi. Setiap kanal punya pembagi sendiri (resistor 1 %) dan 100 nF ke GND di pin mux, sehingga tegangan di pin tidak pernah melebihi 3,3 V walaupun dalam keadaan rusak.

| Kelompok kanal | Yang diukur | Gunanya |
|---|---|---|
| Keluaran saklar DIP | +5V_AKT, +3V3_SNS, +3V3_TOF, VHP | Memastikan rail benar-benar mati/hidup sesuai DIP; mendeteksi MOSFET tembus dan daya balik |
| Rail lain | +5V_ESP, sisi charger | Rail yang tidak diukur INA |
| C8–C10 | Tegangan sel B1–B3 | Pemantauan kesehatan sel |

**Catatan sel:** sel paling bawah memberi arus ke semua pembagi, jadi pack perlahan tidak seimbang selama disimpan. Gunakan pembagi bernilai besar (1 MΩ kelas) dan cabut konektor balance saat AGV disimpan lama. Tegangan sel atas dihitung dari selisih dua pembacaan, jadi galat resistor ikut berlipat.

Firmware: buang pembacaan pertama setelah ganti kanal, waktu sampling ADC 239,5 siklus. Jangan sambungkan `SAFE_OK_DC`, `MOTOR_EN`, atau `E_STOP` ke mux. Ukur modul dulu: pastikan tidak ada pull-up atau LED di pin EN/SIG.

## DIP switch 12 posisi

Aturan: DIP OFF = fungsi mati. DIP hanya membawa sinyal logika, bukan arus beban.

| DIP | Fungsi | Transistor | Rail/beban |
|---|---|---|---|
| 1 | Rail aktuator | BS170 + AO3401 | `+5V_AKT` (kipas, buzzer, LED) dari XL4015 #2 |
| 2 | Rail sensor | BS170 + AO3401 | `+3V3_SNS` (RC522, HX711, HC-SR04P) |
| 3 | Rail ToF | BS170 + AO3401 | `+3V3_TOF` (TCA9548A, ToF, pull-up I2C2) |
| 4 | Rail HP | BS170 + IRF4905 | Masukan XL4005 (VHP) |
| 5 | Izin charge | BS170 + IRF4905 | Jalur charge (sinyal dari `CHG_EN` F401) |
| 6 | Izin motor | — | `MOTOR_EN_RAW` → `MOTOR_EN` ke R_EN+L_EN kedua BTS7960 |
| 7 | Bisu buzzer | BC547 | Buzzer |
| 8 | Mode bit 0 | — | F401 PA15 |
| 9 | Mode bit 1 | — | F401 PB4 |
| 10 | Izin LED IR | AO3400 (board IR) | LED IR ×8 |
| 11 | Kosong | — | Dulu rail servo; beri no-connect |
| 12 | Kosong | — | No-connect. Jangan dipakai untuk bypass E-stop, bumper, SAFE_OK, BMS, atau suplai MCU |

| DIP 8 | DIP 9 | Mode (dibaca saat boot) |
|---|---|---|
| OFF | OFF | Normal |
| ON | OFF | Bench (SCADA mati) |
| OFF | ON | Kalibrasi IR |
| ON | ON | Log verbose |

Zener 12 V wajib di gate IRF4905 (DIP 4, 5). Rail tersaklar diberi 10 µF + 100 nF di sisi drain; elco 1000 µF regulator tetap di sisi tak tersaklar.

## Rantai bumper

```
+3V3 ─ SW_depan_1 ─ SW_depan_2 ─┬─ SW_kiri ─┬─ SW_kanan ─┬─ BUMPER_OK → 74HCT08 + 10 kΩ ke GND
                                │           │            └─ 1 kΩ → F401 PC11 (BUMPER_IN)
                                │           └─ 1 kΩ → F401 PA7 (BUMP_TAP2)
                                └─ 1 kΩ → F401 PA4 (BUMP_TAP1)
```

Tap pertama yang LOW menunjukkan kelompok saklar yang terbuka: TAP1 LOW = depan, TAP1 HIGH dan TAP2 LOW = kiri, hanya BUMPER_IN LOW = kanan. Kabel putus terbaca sebagai bumper tertekan. Aktifkan pull-down internal di PA4 dan PA7, karena titik tap bisa mengambang bila dua kelompok terbuka bersamaan. Usulan OPEN-20; bumper belakang belum diputuskan.

## Panduan diagram daya dan wiring

### Jalur utama

1. Pack 4S → BMS (common port) → XT60 → **fuse F2 10 A sedekat mungkin dengan konektor** → shunt INA226 → `VBAT_S` → saklar utama SW1 → `VBAT`.
2. **Port charge:** XT30 → SB560 → IRF4905 izin charge (DIP 5, `CHG_EN`) → fuse F1 3 A → shunt INA3221 #1 ch1 → `VBAT_S`. Port charge di sisi beban shunt VBAT, antara shunt dan saklar utama. `CHG_DET` diambil sebelum dioda, lewat PC817 ke F401 PC9; firmware mengunci motor saat charger tercolok.
3. **Cabang motor:** `VBAT` → kontak relay 30 A (koil lewat kutub 1 E-stop) → `VMOT_RAW` → XL4015 #1 6,0–6,5 V (CC ±2,5–3 A) → `VMOT_6V` → kedua BTS7960 (OPEN-17). SMBJ15A di `VMOT_RAW`, SMBJ7.0A di `VMOT_6V` dekat driver, elco 470 µF di masukan setiap BTS7960.
4. **Cabang HP:** DIP 4 → XL4005 ±4,0 V → shunt → `VHP`, elco 1000 µF low-ESR + keramik tepat di pad baterai HP.
5. **Cabang logika:** MP1584 #1 → `+5V`; MP1584 #2 → `+5V_ESP`; Mini560 Pro → `+3V3`; XL4015 #2 → `+5V_AKT`; rail tersaklar lewat DIP 1–3. Elco 220 µF 25 V di masukan bersama buck.

### Aturan yang harus terlihat di diagram

- Ground bintang: ground motor (B− BTS7960) kembali ke titik ground utama lewat kabel tebal tersendiri. Pada IBT-2, GND header logika biasanya tersambung ke B− di modul; ukur dulu, dan jangan buat jalur GND kedua yang paralel.
- E-stop dan relay hanya memutus daya motor; HP, ESP32, STM32, dan sensor tetap menyala (SR-31).
- Isolasi rail di sisi positif (high-side), gate ditarik ke keadaan aman, dan resistor seri ±1 kΩ di sinyal antar-modul yang rail-nya bisa dimatikan terpisah (SR-37). Firmware menjadikan pin ke rail tersaklar input atau LOW sebelum rail dimatikan.
- Kabel 18 AWG untuk baterai → fuse → relay → driver → motor; 22–26 AWG untuk logika; I²C ke sensor depan dipilin dengan ground dan dijauhkan dari kabel motor.
- VBUS di kabel USB HP ↔ ESP32 diputus supaya dua sumber 5 V tidak saling mengisi.
- PSU 12 V bench tidak pernah diparalel ke pack.

### Power budget

| Beban | Normal | Puncak |
|---|---|---|
| Motor N20 ×2 (6 V) | ukur M1 | stall, ukur M1; dibatasi CC XL4015 #1 |
| HP lewat XL4005 | ±1–3 W | ±2–3 A di 4 V (lonjakan) |
| Logika 5 V dan 3,3 V (MCU, sensor, LED, kipas) | ±0,5 A | ±1 A |

Angka motor diisi dari hasil ukur M1 dengan N20. Spesifikasi lama (JGB37-520, stall 3,2 A) tidak berlaku lagi.
