"""Simbol untuk skematik AGV. AGV_Sch:* = buatan generator; Modul_Custom:* = salinan persis simbol Zena."""
from kisch import Sym, P, box, two_pin, poly, rectg, G

L = "AGV_Sch:"
FP_R = "Resistor_THT:R_Axial_DIN0207_L6.3mm_D2.5mm_P7.62mm_Horizontal"
FP_C = "Capacitor_THT:C_Disc_D5.0mm_W2.5mm_P5.00mm"
FP_DO41 = "Diode_THT:D_DO-41_SOD81_P10.16mm_Horizontal"
FP_DO35 = "Diode_THT:D_DO-35_SOD27_P7.62mm_Horizontal"
FP_TO92 = "Package_TO_SOT_THT:TO-92_Inline"
FP_SOT_ADP = "Connector_PinHeader_2.54mm:PinHeader_1x03_P2.54mm_Vertical"  # SOT-23 di adaptor DIP

# ---------------------------------------------------------------- 2 pin
R = two_pin(L + "R", "R", "R", rectg(-2.54, 1.016, 2.54, -1.016), footprint=FP_R)
C = two_pin(L + "C", "C", "C",
            poly((-0.762, 1.524), (-0.762, -1.524), w=0.3) + poly((0.762, 1.524), (0.762, -1.524), w=0.3)
            + poly((-2.54, 0), (-0.762, 0)) + poly((0.762, 0), (2.54, 0)), footprint=FP_C)
CP = two_pin(L + "CP", "C", "CP",
             rectg(-1.016, 1.524, -0.508, -1.524) + poly((0.762, 1.524), (0.762, -1.524), w=0.3)
             + poly((-2.54, 0), (-1.016, 0)) + poly((0.762, 0), (2.54, 0)) + poly((-2.286, 1.524), (-1.524, 1.524))
             + poly((-1.905, 1.905), (-1.905, 1.143)), n1=("1", "+"), n2=("2", "-"), desc="Elco, pin 1 = +")
_dio = poly((-1.27, 1.27), (-1.27, -1.27), (1.27, 0), (-1.27, 1.27)) + poly((-2.54, 0), (2.54, 0), w=0)
D = two_pin(L + "D", "D", "D", _dio + poly((1.27, 1.27), (1.27, -1.27)), n1=("2", "A"), n2=("1", "K"),
            footprint=FP_DO41, desc="Dioda, kiri anoda / kanan katoda")
DS = two_pin(L + "D_Schottky", "D", "D_Schottky",
             _dio + poly((1.778, 0.762), (1.778, 1.27), (1.27, 1.27), (1.27, -1.27), (0.762, -1.27), (0.762, -0.762)),
             n1=("2", "A"), n2=("1", "K"), footprint=FP_DO41)
DZ = two_pin(L + "D_Zener", "D", "D_Zener", _dio + poly((0.762, 1.27), (1.27, 1.27), (1.27, -1.27), (1.778, -1.27)),
             n1=("2", "A"), n2=("1", "K"), footprint=FP_DO35)
LED = two_pin(L + "LED", "D", "LED", _dio + poly((1.27, 1.27), (1.27, -1.27)) + poly((0, 1.778), (1.016, 2.794))
              + poly((0.762, 1.778), (1.778, 2.794)), n1=("2", "A"), n2=("1", "K"),
              footprint="LED_THT:LED_D5.0mm")
FUSE = two_pin(L + "Fuse", "F", "Fuse", rectg(-2.54, 0.762, 2.54, -0.762) + poly((-2.54, 0), (2.54, 0), w=0))
NETTIE = two_pin(L + "NetTie", "NT", "NetTie", poly((-2.54, 0), (2.54, 0), w=0.5),
                 footprint="NetTie:NetTie-2_THT_Pad1.0mm", desc="Satu-satunya titik temu GND dan GNDPWR")
NETTIE.in_bom = False
SW = two_pin(L + "SW", "SW", "SW",
             '(circle (center -2.032 0) (radius 0.508) (stroke (width 0) (type default)) (fill (type none)))'
             '(circle (center 2.032 0) (radius 0.508) (stroke (width 0) (type default)) (fill (type none)))'
             + poly((-1.524, 0.254), (1.778, 1.524)))
CELL = two_pin(L + "Cell", "BT", "LiFePO4 3,2 V",
               poly((-0.508, 2.032), (-0.508, -2.032), w=0.4) + poly((0.508, 1.016), (0.508, -1.016), w=0.6)
               + poly((-2.54, 0), (-0.508, 0)) + poly((0.508, 0), (2.54, 0)), n1=("1", "+"), n2=("2", "-"))
BUZ = two_pin(L + "Buzzer", "BZ", "Buzzer aktif 5 V", '(circle (center 0 0) (radius 1.778) (stroke (width 0.254) (type default)) (fill (type none)))',
              n1=("1", "+"), n2=("2", "-"), footprint="Buzzer_Beeper:Buzzer_12x9.5RM7.6")

# ---------------------------------------------------------------- 3-4 pin
RSH = box(L + "R_Shunt", "R", "R_Shunt", [("1", "I+")], [("4", "I-")], top=[("2", "S+"), ("3", "S-")],
          desc="Shunt 4 terminal: 1/4 arus, 2/3 sense Kelvin", width=10.16)
NMOS = box(L + "NMOS", "Q", "NMOS", [("1", "G")], [("3", "D"), None, ("2", "S")], footprint=FP_SOT_ADP,
           desc="AO3400 SOT-23 di adaptor (1=G 2=S 3=D)", width=7.62)
PMOS = box(L + "PMOS", "Q", "PMOS", [("1", "G")], [("2", "S"), None, ("3", "D")], footprint=FP_SOT_ADP,
           desc="AO3401 SOT-23 di adaptor (1=G 2=S 3=D)", width=7.62)
BS170 = box(L + "BS170", "Q", "BS170", [("2", "G")], [("1", "D"), None, ("3", "S")], footprint=FP_TO92,
            desc="BS170 TO-92 (1=D 2=G 3=S)", width=7.62)
NPN = box(L + "NPN", "Q", "BC547", [("2", "B")], [("1", "C"), None, ("3", "E")], footprint=FP_TO92,
          desc="BC547 TO-92 (1=C 2=B 3=E), cek kaki sebelum solder", width=7.62)
PC817 = box(L + "PC817", "U", "PC817", [("1", "A"), ("2", "K")], [("4", "C"), ("3", "E")],
            footprint="Package_DIP:DIP-4_W7.62mm", width=10.16)
TCRT = box(L + "TCRT5000", "U", "TCRT5000", [("A", "A"), ("K", "K")], [("C", "C"), ("E", "E")],
           desc="Pin LED A/K dan fototransistor C/E; footprint dipasang setelah dicek dengan multimeter", width=10.16)
ESTOP = box(L + "EStop_2NC", "SW", "E-stop 22 mm latching", [("1", "A1"), ("2", "A2")], [("3", "B1"), ("4", "B2")],
            desc="Dua blok kontak NC: A1-A2 koil relay, B1-B2 status", width=12.7)

# ---------------------------------------------------------------- IC DIP
HCT08 = box(L + "74HCT08", "U", "74HCT08",
            [("1", "1A"), ("2", "1B"), ("4", "2A"), ("5", "2B"), ("9", "3A"), ("10", "3B"), ("12", "4A"), ("13", "4B"), ("14", "VCC"), ("7", "GND")],
            [("3", "1Y"), None, ("6", "2Y"), None, ("8", "3Y"), None, ("11", "4Y")],
            footprint="Package_DIP:DIP-14_W7.62mm", width=12.7)
HCT245 = box(L + "74HCT245", "U", "74HCT245",
             [("1", "DIR"), ("19", "~OE")] + [(str(i + 2), "A%d" % (i + 1)) for i in range(8)] + [("20", "VCC"), ("10", "GND")],
             [None, None] + [(str(18 - i), "B%d" % (i + 1)) for i in range(8)],
             footprint="Package_DIP:DIP-20_W7.62mm", width=12.7)
ULN = box(L + "ULN2803", "U", "ULN2803",
          [(str(i + 1), "IN%d" % (i + 1)) for i in range(8)] + [("9", "GND")],
          [(str(18 - i), "OUT%d" % (i + 1)) for i in range(8)] + [("10", "COM")],
          footprint="Package_DIP:DIP-18_W7.62mm", width=12.7)
DIP8 = box(L + "SW_DIP_x08", "SW", "DIP switch 8",
           [(str(i + 1), "%d" % (i + 1)) for i in range(8)], [(str(16 - i), "%d'" % (i + 1)) for i in range(8)],
           footprint="Button_Switch_THT:SW_DIP_SPSTx08_Slide_9.78x22.5mm_W7.62mm_P2.54mm", width=10.16)


def conn(lib, n, names, fp="", desc=""):
    return box(L + lib, "J", lib, [(str(i + 1), names[i]) for i in range(n)], [], footprint=fp, desc=desc, width=7.62)


def jst(n):
    return "Connector_JST:JST_XH_B%dB-XH-A_1x%02d_P2.50mm_Vertical" % (n, n)


J_XT30 = conn("Conn_XT30", 2, ["+", "-"], "Connector_AMASS:AMASS_XT30U-M_1x02_P5.0mm_Vertical", "Port charge di casing")
J2 = conn("Conn_2", 2, ["1", "2"], jst(2))
J3 = conn("Conn_3", 3, ["1", "2", "3"], jst(3))
J4 = conn("Conn_4", 4, ["E+", "E-", "A-", "A+"], jst(4))
J6M = conn("Conn_Motor", 6, ["M+", "M-", "VCC", "GND", "A", "B"], jst(6),
           "Motor 25GA370 + encoder; urutan warna kabel WAJIB dicek dengan datasheet penjual")
J12 = conn("Conn_IR12", 12, ["IR1", "IR2", "IR3", "IR4", "IR5", "IR6", "IR7", "IR8", "3V3", "5V", "LED_K", "GND"],
           "Connector_PinHeader_2.54mm:PinHeader_1x12_P2.54mm_Vertical", "Kabel antar board kontrol <-> board array IR")

# ---------------------------------------------------------------- modul (footprint dikosongkan: pakai library Zena)
INA = box(L + "INA3221_Module", "U", "INA3221",
          [("VS", "VS"), ("GND", "GND"), ("SCL", "SCL"), ("SDA", "SDA"), ("A0", "A0"), ("PV", "PV"), ("CRI", "CRI"), ("WAR", "WAR"), ("TC", "TC")],
          [("CH1+", "CH1+"), ("CH1-", "CH1-"), ("CH2+", "CH2+"), ("CH2-", "CH2-"), ("CH3+", "CH3+"), ("CH3-", "CH3-")],
          desc="Modul INA3221. Kanal pakai shunt luar: R100 bawaan dilepas, CHx+/- jadi jalur sense Kelvin")
BTS = box(L + "BTS7960_Module", "U", "BTS7960 (IBT-2)",
          [("RPWM", "RPWM"), ("LPWM", "LPWM"), ("R_EN", "R_EN"), ("L_EN", "L_EN"), ("R_IS", "R_IS"), ("L_IS", "L_IS"), ("VCC", "VCC"), ("GND", "GND")],
          [("B+", "B+"), ("B-", "B-"), None, ("M+", "M+"), ("M-", "M-")])
F401 = box(L + "STM32F401RET6_Board", "U", "STM32F401RET6 mini",
           [("PA%d" % i, "PA%d" % i) for i in range(16)] + [("PD2", "PD2"), ("NRST", "RST"), ("VBAT", "VBAT")],
           [("PB%d" % i, "PB%d" % i) for i in range(16) if i != 11] + [("B11", "B11 (NC)", "no_connect")]
           + [("PC%d" % i, "PC%d" % i) for i in range(16)] + [("5V", "5V"), ("3V3", "3V3"), ("GND", "GND")],
           desc="Board mini F401RET6. Pin dinamai port; petakan ke footprint board saat Change Symbol")
ESP = box(L + "ESP32-S3-DevKitC-1", "U", "ESP32-S3-DevKitC-1",
          [("IO%d" % i, "IO%d" % i) for i in range(22)] + [("EN", "EN")],
          [("IO%d" % i, "IO%d" % i) for i in range(35, 49)] + [("5V", "5V"), ("3V3", "3V3"), ("GND", "GND")],
          desc="DevKitC-1. IO35-37 dipakai PSRAM pada N8R8/N16R8")
BLUEPILL = box(L + "BluePill_F103C6", "U", "Blue Pill STM32F103C6T6",
               [("PA%d" % i, "PA%d" % i) for i in range(16)] + [("NRST", "R"), ("BOOT0", "BOOT0")],
               [("PB%d" % i, "PB%d" % i) for i in range(16)] + [("PC13", "PC13"), ("PC14", "PC14"), ("PC15", "PC15"), ("5V", "5V"), ("3V3", "3V3"), ("GND", "GND")],
               desc="BOOT0 = pin tengah header jumper (jumper dilepas)")
TCA = box(L + "TCA9548A_Module", "U", "TCA9548A",
          [("VIN", "VIN"), ("GND", "GND"), ("SDA", "SDA"), ("SCL", "SCL"), ("RST", "RST"), ("A0", "A0"), ("A1", "A1"), ("A2", "A2")],
          sum([[("SD%d" % i, "SD%d" % i), ("SC%d" % i, "SC%d" % i)] for i in range(8)], []))
VL53 = box(L + "VL53L0X_Module", "U", "VL53L0X GY-530",
           [("VIN", "VIN"), ("GND", "GND"), ("SCL", "SCL")], [("SDA", "SDA"), ("GPIO1", "GPIO1"), ("XSHUT", "XSHUT")])
VL61 = box(L + "VL6180X_Module", "U", "VL6180X",
           [("VIN", "VIN"), ("GND", "GND"), ("SCL", "SCL")], [("SDA", "SDA"), ("GPIO0", "GPIO0"), ("GPIO1", "GPIO1")])
RC522 = box(L + "RC522_Module", "U", "RC522",
            [("SDA", "SDA(SS)"), ("SCK", "SCK"), ("MOSI", "MOSI"), ("MISO", "MISO")],
            [("IRQ", "IRQ"), ("GND", "GND"), ("RST", "RST"), ("3V3", "3.3V")], desc="Hanya 3,3 V")
MPU = box(L + "GY-521_MPU6050", "U", "GY-521 MPU6050",
          [("VCC", "VCC"), ("GND", "GND"), ("SCL", "SCL"), ("SDA", "SDA")], [("XDA", "XDA"), ("XCL", "XCL"), ("AD0", "AD0"), ("INT", "INT")])
QMC = box(L + "GY-271_QMC5883L", "U", "QMC5883L",
          [("VCC", "VCC"), ("GND", "GND"), ("SCL", "SCL")], [("SDA", "SDA"), ("DRDY", "DRDY")])
PCA = box(L + "PCA9685_Module", "U", "PCA9685",
          [("VCC", "VCC"), ("GND", "GND"), ("SDA", "SDA"), ("SCL", "SCL"), ("OE", "OE"), ("V+", "V+")],
          [("PWM0", "PWM0"), ("PWM1", "PWM1")], desc="Hanya kanal 0-1 digambar. Matikan ALLCALL (0x70)")
HX = box(L + "HX711_Module", "U", "HX711",
         [("VCC", "VCC"), ("GND", "GND"), ("DT", "DT"), ("SCK", "SCK")],
         [("E+", "E+"), ("E-", "E-"), ("A-", "A-"), ("A+", "A+"), ("B-", "B-"), ("B+", "B+")])
HCSR = box(L + "HC-SR04P", "U", "HC-SR04P", [("VCC", "VCC"), ("TRIG", "TRIG")], [("ECHO", "ECHO"), ("GND", "GND")])

# ---------------------------------------------------------------- salinan simbol Modul_Custom (geometri & nomor pin identik)
def _mod(name, desc, left, right, rect):
    pins = [P(n, nm, t, -10.16, y, 0) for n, nm, t, y in left] + [P(n, nm, t, 10.16, y, 180) for n, nm, t, y in right]
    return Sym("Modul_Custom:" + name, "U" if "Relay" not in name else "K", name, pins, rect, desc=desc,
               footprint="Modul_Custom:" + name)


BMS = _mod("BMS_4S_LiFePO4_BM3451", "BMS 4S LiFePO4 BM3451 common port (EasyWare EP003956)",
           [("1", "B-", "power_in", 7.62), ("3", "B0", "passive", 5.08), ("4", "B1", "passive", 2.54),
            ("5", "B2", "passive", 0), ("6", "B3", "passive", -2.54), ("7", "B4(B+)", "passive", -5.08)],
           [("2", "P-", "power_out", 7.62)], (-7.62, 10.16, 7.62, -7.62))
_buck = lambda n, d: _mod(n, d, [("1", "IN+", "power_in", 2.54), ("2", "IN-", "power_in", 0)],
                          [("3", "OUT+", "power_out", 2.54), ("4", "OUT-", "power_out", 0)], (-7.62, 5.08, 7.62, -2.54))
MP1584 = _buck("MP1584_Module", "Modul buck MP1584 (praktis 1,5-2 A kontinu)")
XL4005 = _buck("XL4005_Module", "Modul buck XL4005 5 A CC/CV")
XL4015 = _buck("XL4015_Module", "Modul buck XL4015 5 A CC/CV")
MINI560 = _mod("Mini560_Pro_Module", "Modul buck Mini560 Pro 3,3 V. EN tanpa pull-up: jangan mengambang",
               [("1", "VIN", "power_in", 2.54), ("2", "GND", "power_in", 0), ("3", "EN", "input", -2.54)],
               [("4", "VOUT", "power_out", 2.54), ("5", "GND", "power_in", 0)], (-7.62, 5.08, 7.62, -5.08))
RELAY = _mod("Relay_Auto_12V_30A", "Relay otomotif 12 V 30 A (85/86 koil, 30 common, 87 NO)",
             [("85", "85", "passive", 2.54), ("86", "86", "passive", 0)],
             [("30", "30", "passive", 2.54), ("87", "87", "passive", 0)], (-7.62, 5.08, 7.62, -2.54))
