*Kelompok 1 · Dokumentasi pembuatan · Elektronik v0.1*

# Arsitektur Elektronik AGV

> Snapshot 7 Oktober 2026. Versi interaktif: <https://claude.ai/artifact/NrLivCojAq6SADdH6Ru14Z>.

Diagram blok, alokasi pin STM32F411 Black Pill dan ESP32-S3, peta perangkat I²C, kanal mux analog, dan panduan untuk diagram daya dan wiring. Semua pin dipilih sesuai fungsi alternatif (AF) chip STM32F411CEU6; verifikasi ulang dengan skematik board yang dibeli.

- **30 / 31** pin STM32 dipakai
- **1** pin STM32 cadangan (PC13)
- **13 / 16** kanal mux analog
- **12** I/O cadangan di MCP23017

## Diagram blok

Jalur merah adalah rantai enable motor (safety). Kotak bergaris putus adalah komponen opsional.

![Diagram blok elektronik AGV](assets/elektronik-diagram-blok.svg)

Legenda: Controller · Rantai enable motor (hardware) · Jaringan · Opsional (\*)

## Keputusan desain di diagram ini

- **Enable motor adalah AND hardware dari tiga sumber** (74HCT08): EN dari STM32, SAFE_OK dari ESP32, dan rantai bumper NC. Motor hanya aktif bila ketiganya HIGH. Kabel putus, MCU reset, atau bumper tertekan semuanya menghasilkan LOW. E-stop berada di luar rantai ini: E-stop memutus koil relay daya motor.
- **Bumper dan E-stop bertindak di hardware; statusnya dibaca lewat MCP23017.** Pin STM32 tidak cukup untuk input langsung, dan karena aksi berhentinya sudah di hardware, pembacaan status cukup untuk diagnostik dan alarm (polling 20–50 Hz). Ini mengubah IF-04 dan SR-16 di dokumen requirement.
- **Arus motor (IS) dibaca lewat mux analog**, bersama IR dan NTC. Dengan ADC 12-bit memindai 16 kanal, tiap kanal tetap terbaca ratusan kali per detik, jauh lebih cepat dari batas deteksi stall 200 ms.
- **LED WS2812B dan tombol HP dikendalikan ESP32.** WS2812 butuh timing ketat yang mudah dibuat dengan periferal RMT ESP32, dan ESP32 tahu status yang tidak diketahui STM32 (misalnya HP mati). Keduanya aktuator, bukan sensor.
- **USB Black Pill tidak dipakai**; PA11 dan PA12 menjadi GPIO untuk HX711. Flash dan debug lewat ST-Link (SWD). Log debug lewat ESP32.
- **Dua bus I²C terpisah.** I2C1 khusus sensor halangan (lewat TCA9548A) supaya pembaruan zona 100 ms (PR-18) tidak terganggu perangkat lain; I2C3 untuk IMU, INA226, expander, dan opsi.

## Alokasi pin STM32F411 Black Pill

| Pin         | Fungsi                        | Periferal      | Catatan                                                                                      |
|-------------|-------------------------------|----------------|----------------------------------------------------------------------------------------------|
| PA0         | SAFE_OK masuk (dari ESP32)    | GPIO EXTI      | Tombol KEY bawaan board juga menarik pin ini ke LOW: menekan KEY = berhenti lokal            |
| PA1         | Mux S0                        | GPIO out       |                                                                                              |
| PA2         | HC-SR04P ECHO                 | TIM9_CH1 (AF3) | Input capture                                                                                |
| PA3         | HC-SR04P TRIG                 | TIM9_CH2 (AF3) | Pulsa ≥10 µs                                                                                 |
| PA4         | Mux S1                        | GPIO out       |                                                                                              |
| PA5         | Mux SIG                       | ADC1_IN5       | RC filter kecil (mis. 1 kΩ + 10 nF)                                                          |
| PA6         | PWM motor kiri maju (RPWM)    | TIM3_CH1 (AF2) | Lewat 74HCT245                                                                               |
| PA7         | PWM motor kiri mundur (LPWM)  | TIM3_CH2 (AF2) | Lewat 74HCT245                                                                               |
| PA8         | I2C3 SCL                      | I2C3 (AF4)     | Pull-up 4,7 kΩ ke 3,3 V                                                                      |
| PA9         | USART1 TX → ESP32             | USART1 (AF7)   | Resistor seri 1 kΩ                                                                           |
| PA10        | USART1 RX ← ESP32             | USART1 (AF7)   | Resistor seri 1 kΩ                                                                           |
| PA11        | HX711 DOUT                    | GPIO in        | USB board tidak dipakai                                                                      |
| PA12        | HX711 SCK                     | GPIO out       | SCK HIGH \< 60 µs                                                                            |
| PA13 / PA14 | SWDIO / SWCLK                 | SWD            | ST-Link, jangan dipakai                                                                      |
| PA15        | Encoder kiri A                | TIM2_CH1 (AF1) | Encoder diberi daya 3,3 V                                                                    |
| PB0         | PWM motor kanan maju (RPWM)   | TIM3_CH3 (AF2) | Lewat 74HCT245                                                                               |
| PB1         | PWM motor kanan mundur (LPWM) | TIM3_CH4 (AF2) | Lewat 74HCT245                                                                               |
| PB2         | EN_STM → 74HCT08              | GPIO out       | Pin BOOT1; cek pull-down board, tambah 10 kΩ ke GND bila tidak ada. Default LOW = motor mati |
| PB3         | Encoder kiri B                | TIM2_CH2 (AF1) |                                                                                              |
| PB4         | I2C3 SDA                      | I2C3 (AF9)     | Pull-up 4,7 kΩ ke 3,3 V                                                                      |
| PB5         | Mux S2                        | GPIO out       |                                                                                              |
| PB6         | Encoder kanan A               | TIM4_CH1 (AF2) |                                                                                              |
| PB7         | Encoder kanan B               | TIM4_CH2 (AF2) |                                                                                              |
| PB8         | I2C1 SCL                      | I2C1 (AF4)     | Bus sensor halangan                                                                          |
| PB9         | I2C1 SDA                      | I2C1 (AF4)     | Bus sensor halangan                                                                          |
| PB10        | Mux S3                        | GPIO out       |                                                                                              |
| PB12        | RC522 CS                      | GPIO out       |                                                                                              |
| PB13        | SPI2 SCK                      | SPI2 (AF5)     |                                                                                              |
| PB14        | SPI2 MISO                     | SPI2 (AF5)     |                                                                                              |
| PB15        | SPI2 MOSI                     | SPI2 (AF5)     |                                                                                              |
| PC13        | Cadangan                      | GPIO           | LED bawaan board, arus keluaran lemah                                                        |
| PC14 / PC15 | —                             | LSE 32 kHz     | Terpasang kristal, jangan dipakai                                                            |

## Alokasi pin ESP32-S3

| GPIO    | Fungsi                        | Catatan                             |
|---------|-------------------------------|-------------------------------------|
| 19 / 20 | USB D− / D+ → HP (CDC)        | Port USB native                     |
| 17      | UART1 TX → STM32 PA10         |                                     |
| 18      | UART1 RX ← STM32 PA9          |                                     |
| 4       | SAFE_OK → 74HCT08 + STM32 PA0 | Pull-down 10 kΩ; HIGH = boleh jalan |
| 5       | HP_PWR → PC817                | Tekan 2–3 s untuk menyalakan HP     |
| 6       | Data WS2812B                  | Lewat kanal cadangan 74HCT245       |
| 43 / 44 | UART0 log debug               |                                     |
| 7 / 15  | Servo radar (opsional)        | Hanya bila tidak memakai PCA9685    |

Hindari GPIO0, 3, 45, 46 (strapping) dan GPIO35–37 bila modul bervarian PSRAM octal (R8).

## Kanal mux CD74HC4067

| Kanal   | Sinyal             | Catatan                     |
|---------|--------------------|-----------------------------|
| C0–C7   | Array IR kanal 1–8 | Kalibrasi min/max per kanal |
| C8      | NTC driver motor   | Pembagi dengan 10 kΩ        |
| C9      | NTC baterai        | Pembagi dengan 10 kΩ        |
| C10     | IS motor kiri      | Dari pin IS BTS7960         |
| C11     | IS motor kanan     | Dari pin IS BTS7960         |
| C12     | Tegangan baterai   | Pembagi 100 kΩ / 22 kΩ      |
| C13–C15 | Cadangan           |                             |

## Peta perangkat I²C

| Bus        | Alamat | Perangkat                               |
|------------|--------|-----------------------------------------|
| I2C1       | 0x70   | TCA9548A                                |
| I2C1 ch0–2 | 0x29   | VL53L0X depan kiri, tengah, kanan       |
| I2C1 ch3–4 | 0x29   | VL6180X tray depan, belakang (opsional) |
| I2C1 ch5–6 | 0x29   | VL53L0X radar kiri, kanan (opsional)    |
| I2C3       | 0x68   | MPU6050                                 |
| I2C3       | 0x41   | INA226 (A0 ke VS)                       |
| I2C3       | 0x20   | MCP23017                                |
| I2C3       | 0x0D   | QMC5883L (opsional)                     |
| I2C3       | 0x40   | PCA9685 (opsional)                      |

INA226 dan PCA9685 sama-sama default 0x40. INA226 dipindah ke 0x41 dengan jumper A0 ke VS.

## I/O MCP23017

| Pin            | Fungsi                          | Arah |
|----------------|---------------------------------|------|
| GPA0           | Buzzer (lewat transistor)       | Out  |
| GPA1           | Kipas (lewat MOSFET)            | Out  |
| GPA2           | Reset TCA9548A                  | Out  |
| GPA3           | Reset RC522                     | Out  |
| GPB0           | Status kontak bantu E-stop      | In   |
| GPB1           | Status rantai bumper            | In   |
| GPA4–7, GPB2–7 | Cadangan (mis. status DIP/rail) | —    |

## Kalau pin ternyata kurang

Alokasi ini hanya menyisakan satu pin STM32 (PC13). Kalau nanti ada kebutuhan pin cepat yang baru, pilihannya berurutan dari yang paling murah:

1.  Pindahkan HX711 ke ESP32 (load cell tidak butuh respons milidetik); membebaskan PA11 dan PA12.
2.  Pakai PCA9685 untuk servo radar (sudah di I2C3), bukan pin timer.
3.  Ganti board ke STM32F407VET6 (100 pin). Semua alokasi di atas tetap valid sebagai subset, dengan lebih banyak timer dan ADC.

## Panduan diagram daya dan wiring

Untuk kamu buat. Diagram yang lengkap memuat semua butir berikut.

### Urutan jalur utama

1.  Pack 4S → BMS → konektor XT60 → **fuse 10 A sedekat mungkin dengan konektor baterai** → saklar utama → bus distribusi 12 V.
2.  Dari bus: cabang **motor** lewat kontak relay 30 A ke kedua BTS7960; koil relay diberi daya lewat kontak NC E-stop, sehingga menekan E-stop memutus motor tanpa software.
3.  Cabang **HP**: XL4016 diset ±4,0 V, kapasitor 1000 µF low-ESR + keramik tepat di konektor baterai HP, kabel sependek mungkin.
4.  Cabang **logika**: buck 5 V 3 A → P-MOSFET per rail (STM32, ESP32, sensor, servo) yang gatenya dari DIP. 3,3 V untuk sensor dari regulator terpisah (mis. buck kecil atau LDO 500 mA), bukan dari LDO board Black Pill.
5.  INA226 dengan shunt 10 mΩ di jalur negatif atau positif utama setelah fuse, supaya semua arus terukur.

### Aturan yang harus terlihat di diagram

- Ground bintang: ground motor kembali ke titik ground utama lewat kabel tersendiri, tidak lewat ground PCB logika.
- E-stop dan relay hanya memutus daya motor; HP, ESP32, STM32, dan sensor tetap menyala (SR-31).
- Isolasi rail di sisi positif (high-side), dengan resistor pull gate ke keadaan aman, dan resistor seri ±1 kΩ di sinyal antar-modul yang rail-nya bisa dimatikan terpisah (SR-37).
- Kabel 18 AWG untuk baterai → fuse → relay → driver → motor; 22–26 AWG untuk logika; I²C ke sensor depan dipilin dengan ground dan dijauhkan dari kabel motor.
- Kapasitor 470 µF di input setiap BTS7960.
- Jalur VBUS di kabel USB HP ↔ ESP32 diputus atau diberi dioda supaya dua sumber 5 V tidak saling mengisi.
- Pembagi tegangan baterai ke mux (mis. 100 kΩ / 22 kΩ: 14,6 V → ±2,6 V) sebagai cadangan pembacaan INA226.

### Power budget yang perlu dihitung di diagram

| Beban                                | Normal             | Puncak                                  |
|--------------------------------------|--------------------|-----------------------------------------|
| Motor ×2 (12 V)                      | 2 × 0,53 A (rated) | 2 × 3,2 A (stall)                       |
| HP lewat XL4016                      | ±1–3 W             | ±2–3 A di 4 V (lonjakan)                |
| Logika 5 V (MCU, sensor, LED, kipas) | ±0,5 A             | ±1,5 A dengan servo dan LED putih penuh |

Angka motor dari spesifikasi varian 1:60; ganti dengan hasil ukur M1 setelah fase 1.
