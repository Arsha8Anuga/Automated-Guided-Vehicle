"""Generator skematik AGV Kelompok 1 (KiCad 7 format, dibuka KiCad 9).

Jalankan: python3 gen_skematik.py <folder_output>
Setiap komponen punya field "Versi" (MVP / Budget / Full) sesuai BOM 26 Okt 2026.
"""
import os
import sys
from collections import defaultdict

import kisch
from kisch import Sheet, U, q
import symbols as S

OUT = sys.argv[1] if len(sys.argv) > 1 else "out"
_cnt = defaultdict(int)


def ref(prefix):
    _cnt[prefix] += 1
    return "%s%d" % (prefix, _cnt[prefix])


def add(sh, sym, conns, value=None, versi="MVP", fp=None, prefix=None, note=None):
    f = {"Versi": versi}
    if note:
        f["Catatan"] = note
    r = ref(prefix or sym.ref)
    sh.add(sym, r, value, conns, f, fp)
    return r


def R(sh, val, a, b, versi="MVP", note=None, fp=None):
    return add(sh, S.R, {"1": a, "2": b}, val, versi, fp, note=note)


def C(sh, val, a, b, versi="MVP", note=None):
    return add(sh, S.C, {"1": a, "2": b}, val, versi, note=note)


def CP(sh, val, plus, minus, versi="MVP", fp="Capacitor_THT:CP_Radial_D10.0mm_P5.00mm", note=None):
    return add(sh, S.CP, {"1": plus, "2": minus}, val, versi, fp, note=note)


def DIO(sh, sym, val, a, k, versi="MVP", fp=None, note=None):
    return add(sh, sym, {"A": a, "K": k}, val, versi, fp, note=note)


sheets = []

# =====================================================================================  1. DAYA
p = Sheet("1_daya.kicad_sch", "1 - Daya, pengisian, monitor arus", "A2", 594, 420)
sheets.append(p)

p.heading("PACK 4S LiFePO4 + BMS common port. P- = GNDPWR. XT60 (BOM H-05) dipasang di antara pack dan robot pada kabel PACK+/GNDPWR.")
for i, (plus, minus) in enumerate([("CELL1", "BMS_BM"), ("CELL2", "CELL1"), ("CELL3", "CELL2"), ("PACK+", "CELL3")]):
    add(p, S.CELL, {"+": plus, "-": minus}, "32700 6 Ah", note="Pack sudah dilas pabrik")
add(p, S.BMS, {"B-": "BMS_BM", "B0": "BMS_BM", "B1": "CELL1", "B2": "CELL2", "B3": "CELL3", "B4(B+)": "PACK+", "P-": "GNDPWR"},
    "EasyWare EP003956")
add(p, S.NETTIE, {"1": "GNDPWR", "2": "GND"}, "STAR", note="Titik bintang di P-. GND logika & GNDPWR bertemu HANYA di sini")

p.heading("JALUR UTAMA: PACK+ -> fuse 10 A -> shunt VBAT (INA#1 CH1) -> [port charge masuk di sini] -> saklar utama -> VBAT")
add(p, S.FUSE, {"1": "PACK+", "2": "VBAT_F"}, "10A blade", fp="", note="Dekat terminal baterai")
add(p, S.RSH, {"I+": "VBAT_F", "I-": "VBAT_S", "S+": "INA1_CH1P", "S-": "INA1_CH1N"}, "R010 2512", fp="",
    note="Sense Kelvin ke INA#1 CH1")
add(p, S.SW, {"1": "VBAT_S", "2": "VBAT"}, "Saklar utama >=15 A DC", fp="")

p.heading("PORT CHARGE (XT30): diode + fuse di AGV. Masuk di sisi beban shunt VBAT -> arus isi terbaca negatif di CH1. CV dikalibrasi di terminal pack.")
add(p, S.J_XT30, {"+": "CHG_IN", "-": "GNDPWR"}, "XT30 jantan (casing)")
DIO(p, S.DS, "MBR1045 (TO-220)", "CHG_IN", "CHG_D", fp="Package_TO_SOT_THT:TO-220-2_Vertical",
    note="Pin 1 = K pada TO-220AC; cek datasheet. Pasang heatsink jepit")
add(p, S.FUSE, {"1": "CHG_D", "2": "VBAT_S"}, "3A blade", fp="", note="Jaga kalau D gagal short")
R(p, "100k 1%", "CHG_IN", "CHG_DET")
R(p, "22k", "CHG_DET", "GND")
C(p, "100n", "CHG_DET", "GND")
DIO(p, S.DZ, "Zener 3V3", "GND", "CHG_DET")

p.heading("RELAY MOTOR & E-STOP: koil lewat kontak NC E-stop blok A. Blok B = status ke F401 PC11 (pull-up di sheet MCU).")
add(p, S.ESTOP, {"A1": "VBAT", "A2": "ESTOP_COIL", "B1": "ESTOP_ST", "B2": "GND"}, "E-stop 22 mm 2xNC", fp="")
add(p, S.RELAY, {"86": "ESTOP_COIL", "85": "GNDPWR", "30": "VBAT", "87": "VMOT_R"}, "Relay 12V 30A")
DIO(p, S.D, "1N4007", "GNDPWR", "ESTOP_COIL", note="Flyback koil")
add(p, S.RSH, {"I+": "VMOT_R", "I-": "VMOT", "S+": "INA1_CH2P", "S-": "INA1_CH2N"}, "R010 2512", fp="",
    note="Sense Kelvin ke INA#1 CH2")

p.heading("REGULATOR dari VBAT. Kapasitor input bersama di titik percabangan VBAT ke kelompok buck (tambahan 27 Okt).")
CP(p, "220u 25V", "VBAT", "GND", fp="Capacitor_THT:CP_Radial_D8.0mm_P3.50mm", note="Baru: belum di BOM")
C(p, "100n", "VBAT", "GND")
add(p, S.MP1584, {"IN+": "VBAT", "IN-": "GND", "OUT+": "+5V_REG", "OUT-": "GND"}, "MP1584 -> 5,0 V (logika)", note="Kunci trimpot")
CP(p, "1000u 10V lowESR", "+5V", "GND")
add(p, S.MP1584, {"IN+": "VBAT", "IN-": "GND", "OUT+": "+5V_ESP", "OUT-": "GND"}, "MP1584 -> 5,0 V (ESP32)",
    note="Rail khusus supervisor; MP1584 kedua (BOM: dari cadangan jadi terpakai)")
CP(p, "1000u 10V lowESR", "+5V_ESP", "GND", note="Baru: belum di BOM")
add(p, S.XL4015, {"IN+": "VBAT", "IN-": "GND", "OUT+": "+5V_AKT_REG", "OUT-": "GND"}, "XL4015 -> 5,0 V (aktuator)", versi="Budget")
add(p, S.RSH, {"I+": "+5V_AKT_REG", "I-": "+5V_AKT_M", "S+": "INA2_CH2P", "S-": "INA2_CH2N"}, "R050 2512", fp="", versi="Budget")
CP(p, "1000u 10V lowESR", "+5V_AKT_M", "GND", versi="Budget")
add(p, S.MINI560, {"VIN": "VBAT", "EN": "VBAT", "2": "GND", "VOUT": "+3V3_REG", "5": "GND"}, "Mini560 Pro 3,3 V",
    note="EN ke VIN (tanpa pull-up onboard)")
C(p, "10u", "+3V3", "GND")
add(p, S.XL4005, {"IN+": "VBAT", "IN-": "GND", "OUT+": "VHP_REG", "OUT-": "GND"}, "XL4005 -> 4,0 V (HP)")
add(p, S.RSH, {"I+": "VHP_REG", "I-": "VHP_M", "S+": "INA1_CH3P", "S-": "INA1_CH3N"}, "R050 2512", fp="")
CP(p, "1000u 10V lowESR", "VHP", "GND", note="Dekat HP")
add(p, S.J2, {"1": "VHP", "2": "GND"}, "Ke pad sel papan proteksi baterai HP")

p.heading("INA3221: #1 0x41 (A0->VS) VBAT/VMOT/VHP shunt luar. #2 0x42 (A0->SDA): CH1 +5V & CH3 +3V3 lewat R100 bawaan, CH2 +5V_AKT shunt luar")
add(p, S.INA, {"VS": "+3V3", "GND": "GND", "SCL": "I2C1_SCL", "SDA": "I2C1_SDA", "A0": "+3V3", "PV": None, "CRI": None,
               "WAR": None, "TC": None, "CH1+": "INA1_CH1P", "CH1-": "INA1_CH1N", "CH2+": "INA1_CH2P", "CH2-": "INA1_CH2N",
               "CH3+": "INA1_CH3P", "CH3-": "INA1_CH3N"}, "INA3221 #1 (0x41)", note="Lepas R100 CH1-CH3")
add(p, S.INA, {"VS": "+3V3", "GND": "GND", "SCL": "I2C1_SCL", "SDA": "I2C1_SDA", "A0": "I2C1_SDA", "PV": None, "CRI": None,
               "WAR": None, "TC": None, "CH1+": "+5V_REG", "CH1-": "+5V", "CH2+": "INA2_CH2P", "CH2-": "INA2_CH2N",
               "CH3+": "+3V3_REG", "CH3-": "+3V3"}, "INA3221 #2 (0x42)", versi="Budget",
    note="CH1 & CH3: arus lewat R100 bawaan. Lepas R100 CH2 saja. MVP: jumper +5V_REG->+5V, +3V3_REG->+3V3")

p.heading("SAKLAR RAIL SR-37 (Budget): DIP ON -> BS170 ON -> AO3401 ON. MVP: jumper source-drain. ESP32, F401, F103, INA tidak pernah di rail tersaklar.")
rails = [("+5V_AKT_M", "+5V_AKT", 1), ("+3V3", "+3V3_SNS", 2), ("+3V3", "+3V3_TOF", 3), ("VHP_M", "VHP", 4)]
for src, dst, k in rails:
    g, gd, dip = "SWG%d" % k, "SWGD%d" % k, "DIP%d" % k
    add(p, S.PMOS, {"S": src, "D": dst, "G": g}, "AO3401", versi="Budget", note="Rail %s" % dst)
    R(p, "10k", src, g, "Budget")
    add(p, S.BS170, {"D": g, "S": "GND", "G": gd}, "BS170", versi="Budget")
    R(p, "100R", dip, gd, "Budget")
    R(p, "100k", gd, "GND", "Budget")
add(p, S.DIP8, {"1": "+5V", "2": "+5V", "3": "+5V", "4": "+5V", "16": "DIP1", "15": "DIP2", "14": "DIP3", "13": "DIP4",
                "5": None, "6": None, "7": None, "8": None, "12": None, "11": None, "10": None, "9": None},
    "DIP 8: 1 AKT, 2 SNS, 3 TOF, 4 HP", versi="Budget")
C(p, "10u", "+3V3_SNS", "GND", "Budget")
C(p, "10u", "+3V3_TOF", "GND", "Budget")

# =====================================================================================  2. MCU & SAFETY
m = Sheet("2_mcu_safety.kicad_sch", "2 - MCU (F401, ESP32-S3) dan rantai keselamatan", "A2", 594, 420)
sheets.append(m)
m.heading("STM32F401RET6 (kontrol real-time). Peta pin 27 Okt; validasi di CubeMX. PA11 dipakai PWM -> flash lewat SWD, bukan USB DFU.")
f401 = {"PC0": "IR1", "PC1": "IR2", "PC2": "IR3", "PC3": "IR4", "PC4": "IR5", "PC5": "IR6", "PB0": "IR7", "PB1": "IR8",
        "PA4": "IS_L_ADC", "PA5": "IS_R_ADC", "PA8": "L_RPWM_3V", "PA9": "L_LPWM_3V", "PA10": "R_RPWM_3V", "PA11": "R_LPWM_3V",
        "PC12": "EN_STM", "PA0": "ENC_L_A", "PA1": "ENC_L_B", "PB4": "ENC_R_A", "PB5": "ENC_R_B",
        "PA2": "F401_TX", "PA3": "F401_RX", "PB6": "F401_DBG_TX", "PB7": "F401_DBG_RX",
        "PB8": "I2C1_SCL", "PB9": "I2C1_SDA", "PB10": "I2C2_SCL", "PB3": "I2C2_SDA",
        "PB13": "SPI2_SCK", "PB14": "SPI2_MISO", "PB15": "SPI2_MOSI", "PB12": "RC522_CS", "PC8": "RC522_RST",
        "PC10": "TCA_RST", "PC11": "ESTOP_ST", "PD2": "BUMPER_ST", "PC13": "SAFE_OK_DC", "PA6": "IMU_INT",
        "PA15": "IR_LED_EN", "PC9": "CHG_DET", "NRST": "NRST_F401", "5V": "+5V", "GND": "GND"}
add(m, S.F401, {pin["num"]: f401.get(pin["num"]) for pin in S.F401.pins}, "STM32F401RET6 mini",
    note="Tidak disambung: PA7 PA12 PA13/PA14 (SWD) PB2 (BOOT1) PC6 (tombol) PC7 (LED) PC14 PC15, 3V3 (keluaran LDO board), VBAT")
esp = {"IO17": "ESP_TX1", "IO18": "ESP_RX1", "IO15": "ESP_TX2", "IO16": "ESP_RX2", "IO4": "NRST_F401_OD",
       "IO5": "NRST_F103_OD", "IO6": "BOOT0_F103", "IO7": "SAFE_PULSE", "IO8": "HP_PWR", "5V": "+5V_ESP", "GND": "GND"}
add(m, S.ESP, {pin["num"]: esp.get(pin["num"]) for pin in S.ESP.pins}, "ESP32-S3-DevKitC-1",
    note="IO19/IO20 = USB OTG ke HP lewat konektor USB board. Hindari IO0/3/45/46 (strapping) dan IO35-37 (PSRAM)")
CP(m, "100u 10V", "+5V_ESP", "GND", fp="Capacitor_THT:CP_Radial_D6.3mm_P2.50mm", note="Lonjakan Wi-Fi; dekat pin 5V ESP32")
C(m, "10u", "+5V", "GND")

m.heading("UART bintang F401 <-> ESP32 <-> F103 (1k seri di tiap TX). Reset open-drain dari ESP32. Header debug F401 (USART1).")
R(m, "1k", "F401_TX", "ESP_RX1")
R(m, "1k", "ESP_TX1", "F401_RX")
R(m, "1k", "ESP_TX2", "F103_RX", "Budget")
R(m, "1k", "F103_TX", "ESP_RX2", "Budget")
R(m, "1k", "NRST_F401_OD", "NRST_F401", note="GPIO ESP32 mode open-drain")
R(m, "1k", "NRST_F103_OD", "NRST_F103", "Budget")
add(m, S.J3, {"1": "F401_DBG_TX", "2": "F401_DBG_RX", "3": "GND"}, "Debug F401 (ke USB-TTL)")

m.heading("SAFE_OK dinamis: ESP32 IO7 kirim kotak ~2 kHz -> pompa muatan -> SAFE_OK_DC (~2,6 V). Macet HIGH/LOW -> turun < 30 ms -> motor mati.")
R(m, "100R", "SAFE_PULSE", "SAFE_PULSE_R")
C(m, "1u", "SAFE_PULSE_R", "CP_A")
DIO(m, S.DS, "1N5819", "GND", "CP_A", note="Schottky: VIH 74HCT08 = 2,0 V, 1N4148 terlalu mepet")
DIO(m, S.DS, "1N5819", "CP_A", "SAFE_OK_DC")
C(m, "100n", "SAFE_OK_DC", "GND")
R(m, "100k", "SAFE_OK_DC", "GND", note="Pembuang muatan, tau = 10 ms")

m.heading("RANTAI ENABLE: MOTOR_EN = EN_STM AND SAFE_OK_DC AND BUMPER_OK (74HCT08 di +5V). Semua pull-down: mati saat MCU reset.")
add(m, S.HCT08, {"1A": "EN_STM", "1B": "SAFE_OK_DC", "1Y": "EN_A", "2A": "EN_A", "2B": "BUMPER_OK", "2Y": "MOTOR_EN",
                 "3A": "GND", "3B": "GND", "4A": "GND", "4B": "GND", "3Y": None, "4Y": None, "VCC": "+5V", "GND": "GND"},
    "74HCT08")
C(m, "100n", "+5V", "GND")
R(m, "10k", "EN_STM", "GND")
R(m, "10k", "MOTOR_EN", "GND")
add(m, S.SW, {"1": "+3V3", "2": "BMP_MID"}, "Bumper kiri (NC)", fp="", prefix="SW")
add(m, S.SW, {"1": "BMP_MID", "2": "BUMPER_OK"}, "Bumper kanan (NC)", fp="", prefix="SW")
R(m, "10k", "BUMPER_OK", "GND", note="Kabel putus / bumper tertekan = LOW = berhenti")
R(m, "1k", "BUMPER_OK", "BUMPER_ST")
R(m, "10k", "+3V3", "ESTOP_ST", note="E-stop ditekan / kabel putus = HIGH")

m.heading("LEVEL SHIFT PWM 3,3 V -> 5 V ke BTS7960 (74HCT245 A->B, selalu aktif). Pull-down di input: PWM = 0 saat F401 reset.")
add(m, S.HCT245, {"DIR": "+5V", "~OE": "GND", "A1": "L_RPWM_3V", "A2": "L_LPWM_3V", "A3": "R_RPWM_3V", "A4": "R_LPWM_3V",
                  "A5": "GND", "A6": "GND", "A7": "GND", "A8": "GND", "B1": "L_RPWM", "B2": "L_LPWM", "B3": "R_RPWM",
                  "B4": "R_LPWM", "B5": None, "B6": None, "B7": None, "B8": None, "VCC": "+5V", "GND": "GND"}, "74HCT245")
C(m, "100n", "+5V", "GND")
for n in ["L_RPWM_3V", "L_LPWM_3V", "R_RPWM_3V", "R_LPWM_3V"]:
    R(m, "10k", n, "GND")

m.heading("TOMBOL POWER HP lewat PC817 (IO8). C/E ke pad PWRKEY dan GND HP.")
R(m, "470R", "HP_PWR", "HP_PWR_R")
add(m, S.PC817, {"A": "HP_PWR_R", "K": "GND", "C": "HP_PWRKEY", "E": "HP_KEY_GND"}, "PC817")
add(m, S.J2, {"1": "HP_PWRKEY", "2": "HP_KEY_GND"}, "Ke pad PWRKEY HP (AWG32)")

# =====================================================================================  3. MOTOR
mo = Sheet("3_motor.kicad_sch", "3 - Driver motor, motor 25GA370 + encoder", "A3", 420, 297)
sheets.append(mo)
mo.heading("BTS7960: B- ke titik bintang dengan kabel tebal. CEK: apakah GND header modul tersambung ke B- di board (umumnya ya) -> lihat catatan.")
for side, s in (("L", "kiri"), ("R", "kanan")):
    add(mo, S.BTS, {"RPWM": side + "_RPWM", "LPWM": side + "_LPWM", "R_EN": "MOTOR_EN", "L_EN": "MOTOR_EN",
                    "R_IS": "IS_" + side, "L_IS": "IS_" + side, "VCC": "+5V", "GND": "GND", "B+": "VMOT", "B-": "GNDPWR",
                    "M+": "M%s+" % side, "M-": "M%s-" % side}, "BTS7960 " + s)
    CP(mo, "470u 25V", "VMOT", "GNDPWR")
    C(mo, "100n", "VMOT", "GNDPWR")
for side in ("L", "R"):
    R(mo, "4k7", "IS_" + side, "GND", note="Beban IS")
    R(mo, "1k", "IS_" + side, "IS_%s_ADC" % side)
    DIO(mo, S.DZ, "Zener 3V3", "GND", "IS_%s_ADC" % side, note="Jepit saat fault driver")
    C(mo, "100n", "IS_%s_ADC" % side, "GND")
DIO(mo, S.DZ, "SMBJ15A", "GNDPWR", "VMOT", fp="Diode_SMD:D_SMB",
    note="TVS unidirectional, katoda ke VMOT, dekat BTS7960. Jepit <= 24,4 V")
mo.heading("Motor 25GA370 12 V + encoder Hall. Encoder disuplai +3V3 supaya keluaran aman untuk F401.")
for side in ("L", "R"):
    add(mo, S.J6M, {"M+": "M%s+" % side, "M-": "M%s-" % side, "VCC": "+3V3", "GND": "GND",
                    "A": "ENC_%s_A" % side, "B": "ENC_%s_B" % side}, "Motor " + side)
    R(mo, "10k", "+3V3", "ENC_%s_A" % side)
    R(mo, "10k", "+3V3", "ENC_%s_B" % side)

# =====================================================================================  4. SENSOR
se = Sheet("4_sensor.kicad_sch", "4 - Sensor: array IR, ToF, RFID, IMU, servo radar", "A2", 594, 420)
sheets.append(se)
se.heading("BOARD KONTROL: konektor array IR, 10 nF dekat pin ADC, AO3400 LED_EN (PA15)")
add(se, S.J12, {"IR%d" % i: "IR%d" % i for i in range(1, 9)} | {"3V3": "+3V3", "5V": "+5V", "LED_K": "IR_LED_K", "GND": "GND"},
    "Ke board IR")
for i in range(1, 9):
    C(se, "10n", "IR%d" % i, "GND")
add(se, S.NMOS, {"G": "IR_LED_G", "D": "IR_LED_K", "S": "GND"}, "AO3400")
R(se, "100R", "IR_LED_EN", "IR_LED_G")
R(se, "100k", "IR_LED_G", "GND")
se.heading("BOARD ARRAY IR: 8x TCRT5000 pitch 12,7 mm. LED dari +5V (220R ~17 mA), fototransistor pull-up 22k ke +3V3 (setel 10-47k saat uji)")
add(se, S.J12, {"IR%d" % i: "IR%d" % i for i in range(1, 9)} | {"3V3": "+3V3", "5V": "+5V", "LED_K": "IR_LED_K", "GND": "GND"},
    "Ke board kontrol")
for i in range(1, 9):
    add(se, S.TCRT, {"A": "IRLA%d" % i, "K": "IR_LED_K", "C": "IR%d" % i, "E": "GND"}, "TCRT5000 #%d" % i)
    R(se, "220R", "+5V", "IRLA%d" % i)
    R(se, "22k", "+3V3", "IR%d" % i)

se.heading("I2C1 (PB8/PB9, +3V3 tetap): INA3221 x2, MPU6050, QMC5883L, PCA9685. I2C2 (PB10/PB3, +3V3_TOF): TCA9548A -> ToF. Cek pull-up bawaan modul.")
R(se, "4k7", "+3V3", "I2C1_SCL")
R(se, "4k7", "+3V3", "I2C1_SDA")
R(se, "4k7", "+3V3_TOF", "I2C2_SCL", note="Ke rail TOF supaya tidak memberi daya balik saat rail mati")
R(se, "4k7", "+3V3_TOF", "I2C2_SDA")
add(se, S.MPU, {"VCC": "+3V3", "GND": "GND", "SCL": "I2C1_SCL", "SDA": "I2C1_SDA", "XDA": None, "XCL": None, "AD0": "GND",
                "INT": "IMU_INT"}, "MPU6050 (0x68)", versi="Budget")
add(se, S.QMC, {"VCC": "+3V3", "GND": "GND", "SCL": "I2C1_SCL", "SDA": "I2C1_SDA", "DRDY": None}, "QMC5883L (0x0D)", versi="Full",
    note="Jauh dari motor & plat besi")
add(se, S.PCA, {"VCC": "+3V3", "GND": "GND", "SDA": "I2C1_SDA", "SCL": "I2C1_SCL", "OE": "GND", "V+": "+5V_AKT",
                "PWM0": "SERVO_L", "PWM1": "SERVO_R"}, "PCA9685 (0x40)", versi="Full")
add(se, S.J3, {"1": "SERVO_L", "2": "+5V_AKT", "3": "GND"}, "Servo MG90S kiri", versi="Full")
add(se, S.J3, {"1": "SERVO_R", "2": "+5V_AKT", "3": "GND"}, "Servo MG90S kanan", versi="Full")

se.heading("ToF lewat TCA9548A (0x70, reset PC10). CH0-2 ToF depan (MVP), CH3-4 radar samping, CH5-6 VL6180X tray (Full)")
tca = {"VIN": "+3V3_TOF", "GND": "GND", "SDA": "I2C2_SDA", "SCL": "I2C2_SCL", "RST": "TCA_RST", "A0": "GND", "A1": "GND", "A2": "GND",
       "SD7": None, "SC7": None}
for i in range(7):
    tca["SD%d" % i], tca["SC%d" % i] = "TOF%d_SDA" % i, "TOF%d_SCL" % i
add(se, S.TCA, tca, "TCA9548A (0x70)")
tofs = [("VL53L0X depan kiri", "MVP"), ("VL53L0X depan tengah", "MVP"), ("VL53L0X depan kanan", "MVP"),
        ("VL53L0X radar kiri", "Full"), ("VL53L0X radar kanan", "Full")]
for i, (name, v) in enumerate(tofs):
    add(se, S.VL53, {"VIN": "+3V3_TOF", "GND": "GND", "SCL": "TOF%d_SCL" % i, "SDA": "TOF%d_SDA" % i, "GPIO1": None, "XSHUT": None},
        name, versi=v)
for i, name in ((5, "VL6180X tray depan"), (6, "VL6180X tray belakang")):
    add(se, S.VL61, {"VIN": "+3V3_TOF", "GND": "GND", "SCL": "TOF%d_SCL" % i, "SDA": "TOF%d_SDA" % i, "GPIO0": None, "GPIO1": None},
        name, versi="Full")
se.heading("RFID RC522 di SPI2 (hanya 3,3 V)")
add(se, S.RC522, {"SDA": "RC522_CS", "SCK": "SPI2_SCK", "MOSI": "SPI2_MOSI", "MISO": "SPI2_MISO", "IRQ": None, "GND": "GND",
                  "RST": "RC522_RST", "3V3": "+3V3_SNS"}, "RC522")

# =====================================================================================  5. HOUSEKEEPING
h = Sheet("5_housekeeping.kicad_sch", "5 - Blue Pill F103: tegangan, suhu, kipas, buzzer, LED, HX711, ultrasonik", "A2", 594, 420)
sheets.append(h)
h.heading("BLUE PILL STM32F103C6T6 (Budget). Daya dari pin 5V (+5V). Jangan colok USB Blue Pill bersamaan dengan +5V luar.")
bp = {"PA0": "VBAT_SNS", "PA1": "VMOT_SNS", "PB0": "NTC_DRV", "PB1": "NTC_BAT", "PA8": "FAN_PWM", "PB5": "BUZ",
      "PB12": "LED_R", "PB13": "LED_Y", "PB14": "LED_G", "PB15": "LED_B", "PB10": "HX_DT", "PB11": "HX_SCK",
      "PB8": "US_TRIG", "PB6": "US_ECHO", "PA9": "F103_TX", "PA10": "F103_RX", "PA2": "F103_DBG_TX", "PA3": "F103_DBG_RX",
      "NRST": "NRST_F103", "BOOT0": "BOOT0_F103", "5V": "+5V", "GND": "GND"}
add(h, S.BLUEPILL, {pin["num"]: bp.get(pin["num"]) for pin in S.BLUEPILL.pins}, "Blue Pill F103C6T6", versi="Budget",
    note="Lepas jumper BOOT0; ESP32 IO6 yang mengendalikan")
R(h, "10k", "BOOT0_F103", "GND", "Budget")
C(h, "10u", "+5V", "GND", "Budget")
add(h, S.J3, {"1": "F103_DBG_TX", "2": "F103_DBG_RX", "3": "GND"}, "Debug F103 (USART2)", versi="Budget")
h.heading("PEMBAGI TEGANGAN 100k/10k 1% (30 V -> 2,73 V): hanya VBAT & VMOT. Rail lain dibaca INA3221. NTC 10k dengan pembagi 10k 1%.")
for src, dst in (("VBAT", "VBAT_SNS"), ("VMOT", "VMOT_SNS")):
    R(h, "100k 1%", src, dst, "Budget")
    R(h, "10k 1%", dst, "GND", "Budget")
    C(h, "100n", dst, "GND", "Budget")
for n, nm in (("NTC_DRV", "NTC driver"), ("NTC_BAT", "NTC baterai")):
    R(h, "10k 1%", "+3V3", n, "Budget")
    C(h, "100n", n, "GND", "Budget")
    add(h, S.J2, {"1": n, "2": "GND"}, nm, versi="Budget")
h.heading("KIPAS 40 mm (AO3400 low-side, PWM PA8), BUZZER aktif 5 V (BC547, PB5)")
add(h, S.J2, {"1": "+5V_AKT", "2": "FAN_K"}, "Kipas 5V", versi="Budget")
add(h, S.NMOS, {"G": "FAN_G", "D": "FAN_K", "S": "GND"}, "AO3400", versi="Budget")
R(h, "100R", "FAN_PWM", "FAN_G", "Budget")
R(h, "100k", "FAN_G", "GND", "Budget")
DIO(h, S.DS, "1N5819", "FAN_K", "+5V_AKT", "Budget", note="Flyback kipas")
add(h, S.BUZ, {"+": "+5V_AKT", "-": "BUZ_K"}, "Buzzer aktif 5V", versi="Budget",
    note="BOM menaruh buzzer di MVP, tapi rail +5V_AKT & F103 baru ada di Budget")
add(h, S.NPN, {"C": "BUZ_K", "B": "BUZ_B", "E": "GND"}, "BC547", versi="Budget")
R(h, "1k", "BUZ", "BUZ_B", "Budget")
DIO(h, S.D, "1N4148", "BUZ_K", "+5V_AKT", "Budget", fp=S.FP_DO35)

h.heading("LED STATUS: 4 kelompok (merah/kuning/hijau/biru) x 2 LED, ULN2803 dari GPIO F103. Full: tambah 1 LED per kelompok")
add(h, S.ULN, {"IN1": "LED_R", "IN2": "LED_Y", "IN3": "LED_G", "IN4": "LED_B", "IN5": "GND", "IN6": "GND", "IN7": "GND", "IN8": "GND",
               "OUT1": "LEDK_R", "OUT2": "LEDK_Y", "OUT3": "LEDK_G", "OUT4": "LEDK_B", "OUT5": None, "OUT6": None, "OUT7": None,
               "OUT8": None, "GND": "GND", "COM": "+5V_AKT"}, "ULN2803", versi="Budget")
for c, nm in (("R", "merah"), ("Y", "kuning"), ("G", "hijau"), ("B", "biru")):
    for k in (1, 2):
        R(h, "330R", "+5V_AKT", "LEDA_%s%d" % (c, k), "Budget")
        DIO(h, S.LED, "LED " + nm, "LEDA_%s%d" % (c, k), "LEDK_" + c, "Budget")

h.heading("PAYLOAD HX711 (3,3 V, rail SNS) + load cell 5 kg; ULTRASONIK HC-SR04P 3,3 V")
add(h, S.HX, {"VCC": "+3V3_SNS", "GND": "GND", "DT": "HX_DT", "SCK": "HX_SCK", "E+": "LC_E+", "E-": "LC_E-", "A-": "LC_A-",
              "A+": "LC_A+", "B-": None, "B+": None}, "HX711", versi="Budget")
add(h, S.J4, {"E+": "LC_E+", "E-": "LC_E-", "A-": "LC_A-", "A+": "LC_A+"}, "Load cell 5 kg", versi="Budget")
add(h, S.HCSR, {"VCC": "+3V3_SNS", "TRIG": "US_TRIG", "ECHO": "US_ECHO", "GND": "GND"}, "HC-SR04P", versi="Budget")


# =====================================================================================  tulis
def main():
    os.makedirs(OUT, exist_ok=True)
    root = Sheet("AGV_MES.kicad_sch", "AGV Kelompok 1 - skematik penuh", "A4", 297, 210)
    root.uuid = "af3829d6-b257-4224-97dd-38e3317fe366"  # UUID root proyek Zena, supaya .kicad_pro tetap cocok
    root_uuid = root.uuid
    blocks = []
    for i, sh in enumerate(sheets):
        sid = U()
        sh.path = "/%s/%s" % (root_uuid, sid)
        x, y = 25.4 + (i % 3) * 88.9, 38.1 + (i // 3) * 63.5
        blocks.append(
            "(sheet (at %s %s) (size 76.2 38.1) (fields_autoplaced) (stroke (width 0.1524) (type solid)) "
            "(fill (color 0 0 0 0.0000)) (uuid %s) "
            "(property \"Sheetname\" %s (at %s %s 0) (effects (font (size 1.27 1.27)) (justify left bottom))) "
            "(property \"Sheetfile\" %s (at %s %s 0) (effects (font (size 1.27 1.27)) (justify left top))) "
            "(instances (project %s (path %s (page %s)))))"
            % (x, y, sid, q(sh.title.split(" - ")[1] if " - " in sh.title else sh.title), x, y - 0.7,
               q(sh.filename), x, y + 38.8, q(kisch.PROJECT), q("/" + root_uuid), q(str(i + 2))))
        with open(os.path.join(OUT, sh.filename), "w") as f:
            f.write(sh.render())
    root.text("AGV Kelompok 1 - skematik penuh (keputusan s.d. 28 Okt 2026)\n"
              "Konektivitas antar-sheet lewat global label. Field 'Versi' tiap komponen: MVP / Budget / Full.\n"
              "Lihat CATATAN-SKEMATIK.md untuk hal yang harus dicek sebelum menyolder.", 25.4, 20.32, 1.5)
    with open(os.path.join(OUT, root.filename), "w") as f:
        f.write(root.render(root_uuid=root_uuid, sheets=blocks))
    # library simbol proyek
    libs = {}
    for sh in sheets:
        libs.update({k: v for k, v in sh.libs.items() if k.startswith("AGV_Sch:")})
    with open(os.path.join(OUT, "AGV_Sch.kicad_sym"), "w") as f:
        f.write("(kicad_symbol_lib (version 20220914) (generator gen_skematik)\n")
        for k, s in sorted(libs.items()):
            f.write(s.sexpr(name=s.short) + "\n")
        f.write(")\n")
    with open(os.path.join(OUT, "sym-lib-table"), "w") as f:
        f.write('(sym_lib_table\n  (lib (name "AGV_Sch")(type "KiCad")(uri "${KIPRJMOD}/AGV_Sch.kicad_sym")(options "")(descr "Simbol skematik AGV"))\n)\n')
    # ringkasan net untuk pemeriksaan
    nets = defaultdict(list)
    for sh in sheets:
        for n, nodes in sh.nets.items():
            nets[n] += nodes
    return nets


if __name__ == "__main__":
    nets = main()
    single = sorted(n for n, v in nets.items() if len(v) < 2)
    print("komponen:", sum(len(s.placed) for s in sheets), "net:", len(nets))
    print("net satu-ujung:", single)
