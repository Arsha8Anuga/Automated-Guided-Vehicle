"""Bandingkan netlist hasil kicad-cli dengan net yang dimaksud generator, lalu cek jalur-jalur kritis."""
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict

sys.argv = [sys.argv[0], "out"]
import gen_skematik as g

want = defaultdict(set)
for sh in g.sheets:
    for n, nodes in sh.nets.items():
        want[n] |= set(nodes)
placed = {r for sh in g.sheets for r, *_ in sh.placed}

x = ET.parse(sys.argv[1] if len(sys.argv) > 2 else "out/check.xml")
got_comps = {c.get("ref") for c in x.iter("comp")}
got = {}
for net in x.iter("net"):
    name = net.get("name").lstrip("/")
    got[name] = {(n.get("ref"), n.get("pin")) for n in net.iter("node")}

errs = []
if placed != got_comps:
    errs.append("komponen beda: hilang %s, lebih %s" % (placed - got_comps, got_comps - placed))
for n, nodes in want.items():
    if got.get(n) != nodes:
        errs.append("net %s: ingin %s dapat %s" % (n, sorted(nodes), sorted(got.get(n, []))))
extra = [n for n, v in got.items() if n not in want and not n.startswith("unconnected-")]
if extra:
    errs.append("net tak terduga: %s" % extra)


# ---- jalur kritis (berdasar nilai komponen)
val = {}
for c in x.iter("comp"):
    val[c.get("ref")] = c.findtext("value")
def on(net, value):
    return any(val[r].startswith(value) for r, _ in got[net])
checks = [
    ("VBAT_S", "3A blade"),  # port charge masuk di sisi beban shunt VBAT
    ("VBAT_S", "R010"), ("VBAT_F", "10A"), ("VMOT", "SMBJ15A"), ("VMOT", "BTS7960"),
    ("MOTOR_EN", "74HCT08"), ("SAFE_OK_DC", "STM32F401"), ("CHG_DET", "STM32F401"),
    ("ESTOP_COIL", "1N4007"), ("NRST_F103", "Blue Pill"), ("BOOT0_F103", "ESP32"),
]
for net, v in checks:
    if not on(net, v):
        errs.append("jalur kritis: %s tidak menyentuh %s" % (net, v))
# GND dan GNDPWR hanya bertemu lewat NetTie (dua net berbeda)
if "GND" not in got or "GNDPWR" not in got:
    errs.append("GND/GNDPWR hilang")

print("komponen", len(got_comps), "net", len(got))
print("\n".join(errs) if errs else "OK: netlist KiCad identik dengan maksud generator, jalur kritis lengkap")
sys.exit(1 if errs else 0)
