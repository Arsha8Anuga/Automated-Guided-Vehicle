"""Penulis skematik KiCad minimal (format 20230121 = KiCad 7, dibuka KiCad 8/9 tanpa masalah).

Konektivitas lewat global label di ujung setiap pin, jadi tidak ada routing kabel.
Semua simbol tanpa rotasi/mirror supaya posisi pin = (X + px, Y - py).
"""
import uuid as _uuid

PROJECT = "AGV_MES"
G = 2.54


def U():
    return str(_uuid.uuid4())


def q(s):
    return '"' + str(s).replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n") + '"'


def fnum(v):
    v = round(v, 4)
    return ("%d" % v) if v == int(v) else ("%g" % v)


FONT = "(effects (font (size 1.27 1.27)))"
FONT_H = "(effects (font (size 1.27 1.27)) hide)"


# ------------------------------------------------------------------ simbol library
class Sym:
    """Simbol library. pins: list of dict(num, name, type, x, y, ang, len)."""

    def __init__(self, lib_id, ref, value, pins, rect=None, graphics="", desc="",
                 footprint="", hide_pin_names=False, hide_pin_numbers=False, in_bom=True):
        self.lib_id, self.ref, self.value = lib_id, ref, value
        self.pins, self.rect, self.graphics = pins, rect, graphics
        self.desc, self.footprint = desc, footprint
        self.hide_pin_names, self.hide_pin_numbers, self.in_bom = hide_pin_names, hide_pin_numbers, in_bom
        nums = [p["num"] for p in pins]
        assert len(nums) == len(set(nums)), (lib_id, "nomor pin ganda")

    @property
    def short(self):
        return self.lib_id.split(":", 1)[1]

    def extents(self):
        xs = [p["x"] for p in self.pins] + ([self.rect[0], self.rect[2]] if self.rect else [])
        ys = [p["y"] for p in self.pins] + ([self.rect[1], self.rect[3]] if self.rect else [-2.54, 2.54])
        return min(xs), max(xs), min(ys), max(ys)

    def sexpr(self, name=None):
        name = name or self.lib_id
        out = ["(symbol %s" % q(name)]
        if self.hide_pin_numbers:
            out.append("(pin_numbers hide)")
        out.append("(pin_names (offset 1.016)%s)" % (" hide" if self.hide_pin_names else ""))
        out.append("(in_bom %s) (on_board yes)" % ("yes" if self.in_bom else "no"))
        x0, x1, y0, y1 = self.extents()
        out.append("(property \"Reference\" %s (at 0 %s 0) %s)" % (q(self.ref), fnum(y1 + 1.27), FONT))
        out.append("(property \"Value\" %s (at 0 %s 0) %s)" % (q(self.value), fnum(y0 - 1.27), FONT))
        out.append("(property \"Footprint\" %s (at 0 0 0) %s)" % (q(self.footprint), FONT_H))
        out.append("(property \"Datasheet\" \"~\" (at 0 0 0) %s)" % FONT_H)
        out.append("(property \"ki_description\" %s (at 0 0 0) %s)" % (q(self.desc), FONT_H))
        g = []
        if self.rect:
            a, b, c, d = self.rect
            g.append("(rectangle (start %s %s) (end %s %s) (stroke (width 0.254) (type default)) (fill (type background)))"
                     % (fnum(a), fnum(b), fnum(c), fnum(d)))
        g.append(self.graphics)
        out.append("(symbol %s %s)" % (q(self.short + "_0_1"), " ".join(g)))
        ps = []
        for p in self.pins:
            ps.append("(pin %s line (at %s %s %d) (length %s) (name %s %s) (number %s %s))" % (
                p["type"], fnum(p["x"]), fnum(p["y"]), p["ang"], fnum(p.get("len", G)),
                q(p["name"]), FONT, q(p["num"]), FONT))
        out.append("(symbol %s %s)" % (q(self.short + "_1_1"), " ".join(ps)))
        out.append(")")
        return "\n".join(out)


def P(num, name, typ, x, y, ang, ln=G):
    return dict(num=str(num), name=name, type=typ, x=x, y=y, ang=ang, len=ln)


def box(lib_id, ref, value, left, right, top=(), bottom=(), desc="", footprint="", width=None, typ="passive"):
    """Simbol kotak. left/right: list of (num, name) atau (num, name, type); None = baris kosong."""
    def norm(lst):
        return [None if e is None else (e if len(e) == 3 else (e[0], e[1], typ)) for e in lst]
    left, right, top, bottom = norm(left), norm(right), norm(top), norm(bottom)
    n = max(len(left), len(right), 1)
    longest = max([len(e[1]) for e in left + right if e] + [2])
    if width is None:
        width = max(10.16, round((longest * 2 * 1.0 + 4) / G) * G)
        if top or bottom:
            width = max(width, (max(len(top), len(bottom)) + 1) * G)
    half = round(width / 2 / G) * G
    ytop = ((n - 1) // 2 + 1) * G
    pins = []
    for i, e in enumerate(left):
        if e:
            pins.append(P(e[0], e[1], e[2], -half - G, ytop - i * G, 0))
    for i, e in enumerate(right):
        if e:
            pins.append(P(e[0], e[1], e[2], half + G, ytop - i * G, 180))
    ybot = ytop - (n - 1) * G
    for i, e in enumerate(top):
        if e:
            pins.append(P(e[0], e[1], e[2], -half + (i + 1) * G, ytop + 2 * G, 270))
    for i, e in enumerate(bottom):
        if e:
            pins.append(P(e[0], e[1], e[2], -half + (i + 1) * G, ybot - 2 * G, 90))
    rect = (-half, ytop + G, half, ybot - G)
    return Sym(lib_id, ref, value, pins, rect, desc=desc, footprint=footprint)


def two_pin(lib_id, ref, value, graphics, n1=("1", "~"), n2=("2", "~"), footprint="", desc=""):
    """Komponen 2 pin mendatar: pin n1 di kiri, n2 di kanan."""
    pins = [P(n1[0], n1[1], "passive", -3 * G / 2 - 1.27, 0, 0, 1.27 + 1.27),
            P(n2[0], n2[1], "passive", 3 * G / 2 + 1.27, 0, 180, 1.27 + 1.27)]
    # ujung pin di kelipatan 1.27 (±5.08)
    pins[0]["x"], pins[1]["x"] = -5.08, 5.08
    s = Sym(lib_id, ref, value, pins, None, graphics, desc, footprint, hide_pin_names=True, hide_pin_numbers=True)
    return s


def poly(*pts, w=0.254, fill="none"):
    return "(polyline (pts %s) (stroke (width %s) (type default)) (fill (type %s)))" % (
        " ".join("(xy %s %s)" % (fnum(a), fnum(b)) for a, b in pts), fnum(w), fill)


def rectg(a, b, c, d, fill="none"):
    return "(rectangle (start %s %s) (end %s %s) (stroke (width 0.254) (type default)) (fill (type %s)))" % (
        fnum(a), fnum(b), fnum(c), fnum(d), fill)


# ------------------------------------------------------------------ sheet
class Sheet:
    def __init__(self, filename, title, paper="A3", page_w=420, page_h=297):
        self.filename, self.title, self.paper = filename, title, paper
        self.W, self.H = page_w, page_h
        self.uuid = U()
        self.items = []
        self.libs = {}
        self.placed = []          # (ref, sym, X, Y)
        self.nets = {}            # net -> list of (ref, pin)
        self.nc = []              # (ref, pin)
        # flow layout
        self.cx, self.cy, self.row_h = 15.24, 25.4, 0
        self.path = None          # instance path, diisi Project

    # ---- layout
    def heading(self, text, size=2.54):
        self.newline()
        self.text(text, self.cx, self.cy, size)
        self.cy += 5.08

    def newline(self, gap=7.62):
        if self.cx > 15.24 or self.row_h:
            self.cy += self.row_h + gap
        self.cx, self.row_h = 15.24, 0

    def text(self, s, x, y, size=1.27):
        self.items.append("(text %s (at %s %s 0) (effects (font (size %s %s)) (justify left bottom)) (uuid %s))"
                          % (q(s), fnum(x), fnum(y), fnum(size), fnum(size), U()))

    def note(self, s):
        """Catatan multi-baris di posisi flow."""
        self.newline(2.54)
        lines = s.count("\n") + 1
        self.text(s, self.cx, self.cy + 1.27)
        self.cy += lines * 2.0 + 2.54

    def add(self, sym, ref, value=None, conns=None, fields=None, footprint=None, dnp=False, label_len=None):
        """Tempatkan simbol di posisi flow. conns: {pin_num_or_name: net | None(=NC)}."""
        conns = conns or {}
        x0, x1, y0, y1 = sym.extents()
        def lablen(side):
            ns = [conns.get(p["num"], conns.get(p["name"])) for p in sym.pins if p["ang"] == side]
            ns = [n for n in ns if n]
            return (max(len(n) for n in ns) * 1.05 + 6) if ns else 2.54
        wl, wr = lablen(0), lablen(180)
        w = (x1 - x0) + wl + wr
        def vlen(side):
            ns = [conns.get(p["num"], conns.get(p["name"])) for p in sym.pins if p["ang"] == side]
            ns = [n for n in ns if n]
            return (max(len(n) for n in ns) * 1.05 + 5.08) if ns else 0
        top, bot = vlen(270), vlen(90)
        h = (y1 - y0) + top + bot + 5.08
        if self.cx + w > self.W - 12.7:
            self.newline()
        X = round((self.cx + wl - x0) / G) * G
        Y = round((self.cy + y1 + 2.54 + top) / G) * G
        self.cx += w + 5.08
        self.row_h = max(self.row_h, h)
        assert Y - y0 + bot < self.H - 40, (self.filename, ref, "keluar halaman")
        self.place(sym, ref, X, Y, value, conns, fields, footprint, dnp)

    def place(self, sym, ref, X, Y, value=None, conns=None, fields=None, footprint=None, dnp=False):
        self.libs[sym.lib_id] = sym
        conns = conns or {}
        byname = {}
        for p in sym.pins:
            byname.setdefault(p["name"], []).append(p)
        used = set()
        for key, net in conns.items():
            pins = [p for p in sym.pins if p["num"] == str(key)] or byname.get(key, [])
            assert pins, (ref, sym.lib_id, "pin tidak ada", key)
            for p in pins:
                assert p["num"] not in used, (ref, "pin disambung dua kali", key)
                used.add(p["num"])
                px, py = X + p["x"], Y - p["y"]
                if net is None:
                    self.items.append("(no_connect (at %s %s) (uuid %s))" % (fnum(px), fnum(py), U()))
                    self.nc.append((ref, p["num"]))
                else:
                    self.label_at(px, py, p["ang"], net)
                    self.nets.setdefault(net, []).append((ref, p["num"]))
        missing = [p["num"] + "/" + p["name"] for p in sym.pins if p["num"] not in used]
        assert not missing, (ref, sym.lib_id, "pin belum disambung", missing)
        props = [("Reference", ref, False), ("Value", value or sym.value, False),
                 ("Footprint", sym.footprint if footprint is None else footprint, True),
                 ("Datasheet", "~", True)]
        for k, v in (fields or {}).items():
            props.append((k, v, True))
        x0, x1, y0, y1 = sym.extents()
        out = ["(symbol (lib_id %s) (at %s %s 0) (unit 1)" % (q(sym.lib_id), fnum(X), fnum(Y)),
               "(in_bom %s) (on_board yes) (dnp %s)" % ("yes" if sym.in_bom else "no", "yes" if dnp else "no"),
               "(uuid %s)" % U()]
        for i, (k, v, hid) in enumerate(props):
            if k == "Reference" and any(p["ang"] == 270 for p in sym.pins):
                at = (X + x1 + 2.54, Y - sym.rect[1] - 1.27)
            elif k == "Reference":
                at = (X, Y - y1 - 1.27)
            elif k == "Value":
                at = (X, Y - y0 + 1.27)
            else:
                at = (X, Y)
            out.append("(property %s %s (at %s %s 0) %s)" % (q(k), q(v), fnum(at[0]), fnum(at[1]), FONT_H if hid else FONT))
        for p in sym.pins:
            out.append("(pin %s (uuid %s))" % (q(p["num"]), U()))
        out.append("(instances (project %s (path %s (reference %s) (unit 1))))" % (q(PROJECT), q("@PATH@"), q(ref)))
        out.append(")")
        self.items.append("\n".join(out))
        self.placed.append((ref, sym, X, Y, value or sym.value))

    def label_at(self, px, py, ang, net):
        d = {0: (-G, 0, 180), 180: (G, 0, 0), 270: (0, -G, 90), 90: (0, G, 270)}[ang]
        lx, ly = px + d[0], py + d[1]
        self.items.append("(wire (pts (xy %s %s) (xy %s %s)) (stroke (width 0) (type default)) (uuid %s))"
                          % (fnum(px), fnum(py), fnum(lx), fnum(ly), U()))
        just = {0: "left", 180: "right", 90: "left", 270: "right"}[d[2]]
        self.items.append("(global_label %s (shape passive) (at %s %s %d) (fields_autoplaced) "
                          "(effects (font (size 1.27 1.27)) (justify %s)) (uuid %s))"
                          % (q(net), fnum(lx), fnum(ly), d[2], just, U()))

    def render(self, root_uuid=None, sheets=()):
        out = ["(kicad_sch (version 20230121) (generator eeschema)",
               "(uuid %s)" % self.uuid, "(paper %s)" % q(self.paper),
               "(title_block (title %s) (company \"AGV Kelompok 1\") (comment 1 \"Dibuat generator gen_skematik.py dari keputusan s.d. 28 Okt 2026\"))" % q(self.title),
               "(lib_symbols"]
        for s in self.libs.values():
            out.append(s.sexpr())
        out.append(")")
        body = "\n".join(self.items).replace('"@PATH@"', q(self.path))
        out.append(body)
        for s in sheets:
            out.append(s)
        if root_uuid:
            out.append("(sheet_instances (path \"/\" (page \"1\")))")
        out.append(")")
        return "\n".join(out)
