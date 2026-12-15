#!/usr/bin/env python3
"""Baca dan jalankan perintah diagnostik probe H2-R1 lewat Tcl OpenOCD lokal."""
import argparse
import json
from pathlib import Path
import re
import socket
import time

ADDRESS = 0x20000EC8
MAGIC = 0x48325231
FIELDS = (
    "magic abi request command arg key done result clock_ok rcc_cr pllcfgr cfgr "
    "pwr_cr pwr_csr flash_acr rcc_bdcr cpu_cycles gpioa_odr gpiob_odr rx arm_cr "
    "arm_par arm_m0ar arm_ndtr stop_cr remaining flags count overcapture frame_idle "
    "decode_error decoded_crc rtc18 rtc19 flash_cr flash_sr rtc_read_ok active "
    "tx_brr decoded_session decoded_sequence decoded_type decoded_bit_q16 decoded_header_ok"
).split()
RESULTS = {
    1: "OK", 2: "REFUSED", 3: "CLOCK_ERROR", 4: "DMA_ERROR",
    5: "NO_FRAME", 6: "DECODE_ERROR", 7: "RTC_ERROR", 8: "UART_ERROR",
}
COMMANDS = {"clock": 1, "capture": 2, "tx": 3, "rtc-read": 4}


class OpenOcd:
    def __init__(self, port):
        self.socket = socket.create_connection(("127.0.0.1", port), timeout=2)
        self.buffer = b""

    def close(self):
        self.socket.close()

    def call(self, cmd):
        self.socket.sendall(cmd.encode("ascii") + b"\x1a")
        while b"\x1a" not in self.buffer:
            chunk = self.socket.recv(4096)
            if not chunk:
                raise OSError("OpenOCD menutup sambungan")
            self.buffer += chunk
            if len(self.buffer) > 65536:
                raise ValueError("Respons Tcl terlalu besar")
        result, self.buffer = self.buffer.split(b"\x1a", 1)
        return result.decode("ascii").strip()

    def read(self):
        # Bentuk Tcl baku adalah daftar nilai heksadesimal.
        line = self.call(f"read_memory 0x{ADDRESS:08x} 32 {len(FIELDS)}")
        words = line.split()
        if len(words) != len(FIELDS) or not all(re.fullmatch(r"0x[0-9a-fA-F]{1,8}", x) for x in words):
            raise ValueError(f"Respons read_memory tidak sah: {line[:160]}")
        snapshot = dict(zip(FIELDS, (int(x, 16) for x in words)))
        if snapshot["magic"] != MAGIC or snapshot["abi"] != 1:
            raise ValueError("Mailbox probe H2-R1 belum aktif atau alamat/ABI berbeda")
        return snapshot

    def write_words(self, start, *values):
        data = " ".join(f"0x{x:08x}" for x in values)
        response = self.call(f"write_memory 0x{ADDRESS+4*start:08x} 32 {{{data}}}")
        if response:
            raise ValueError(f"Respons write_memory tidak sah: {response[:160]}")


def uart(port, baud):
    try:
        import serial
    except ImportError as exc:
        raise ValueError("Untuk opsi UART, pasang pyserial di komputer operator") from exc
    device = serial.Serial(port=None, baudrate=baud, bytesize=8, parity="N", stopbits=1,
                           timeout=1, write_timeout=1, xonxoff=False, rtscts=False, dsrdtr=False)
    device.dtr = False
    device.rts = False
    device.port = port
    device.open()
    return device


def run(ocd, args):
    before = ocd.read()
    if args.action == "read":
        # Baca ulang agar result berasal dari request yang sudah stabil.
        after = ocd.read()
        if before["done"] != after["done"] or before["request"] != after["request"]:
            raise ValueError("Mailbox berubah selama snapshot")
        return {"mailbox": after, "result_name": RESULTS.get(after["result"], "NONE"),
                "in_flight": after["request"] != after["done"]}
    if not args.confirm_run:
        raise ValueError("Perintah probe memerlukan --confirm-run")
    if before["request"] != before["done"]:
        raise ValueError("Probe masih memiliki request aktif; baca status lebih dahulu")
    if args.action == "capture" and bool(args.stimulus) != bool(args.serial):
        raise ValueError("Capture otomatis membutuhkan --stimulus dan --serial bersama-sama")
    if args.action not in ("capture", "tx") and args.serial:
        raise ValueError("Port UART hanya digunakan untuk capture/tx")
    if args.action != "capture" and args.stimulus:
        raise ValueError("Stimulus hanya untuk capture")
    payload = args.stimulus.read_bytes() if args.stimulus else None
    if payload is not None and not 1 <= len(payload) <= (8 if args.baud == 2400 else 1060):
        raise ValueError("Panjang stimulus di luar batas probe")

    req = (before["done"] + 1) & 0xffffffff or 1
    phone_uart = uart(args.serial, args.baud) if args.serial else None
    got = None
    sent = False
    try:
        if phone_uart:
            phone_uart.reset_input_buffer()
        arg = args.baud if args.action in ("capture", "tx") else 0
        ocd.write_words(3, COMMANDS[args.action], arg, 0)
        ocd.write_words(2, req)
        if phone_uart and args.action == "tx":
            got = phone_uart.read(32)
        deadline = time.monotonic() + args.timeout
        while time.monotonic() < deadline:
            latest = ocd.read()
            if latest["request"] != req:
                raise ValueError("Request berubah saat probe aktif")
            if latest["done"] == req:
                result = ocd.read()
                if result["done"] != req or result["request"] != req:
                    raise ValueError("Snapshot hasil tidak stabil")
                if payload is not None and not sent:
                    raise ValueError("Capture selesai sebelum stimulus dapat dikirim")
                report = {"mailbox": result, "result_name": RESULTS.get(result["result"], "UNKNOWN")}
                if got is not None:
                    report.update(tx_bytes=len(got), tx_hex=got.hex(), tx_matches=got == b"\x55"*32)
                if payload is not None:
                    report["stimulus_bytes"] = len(payload)
                return report
            if payload is not None and latest["active"] == 1 and not sent:
                if phone_uart.write(payload) != len(payload):
                    raise OSError("Stimulus UART terkirim sebagian")
                phone_uart.flush()
                sent = True
            time.sleep(0.02)
        raise TimeoutError("Mailbox belum selesai. Baca status; request tidak diulang.")
    finally:
        if phone_uart:
            phone_uart.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("read", *COMMANDS))
    parser.add_argument("--tcl-port", type=int, default=6666)
    parser.add_argument("--timeout", type=float, default=5.0)
    parser.add_argument("--confirm-run", action="store_true")
    parser.add_argument("--baud", type=int, choices=(2400, 921600), default=921600)
    parser.add_argument("--serial", help="Adaptor 3,3 V lokal tanpa kabel DTR/RTS")
    parser.add_argument("--stimulus", type=Path)
    parser.add_argument("--expect", choices=tuple(RESULTS.values()), default="OK")
    args = parser.parse_args()
    if args.action != "read" and not args.confirm_run:
        parser.error("perintah probe memerlukan --confirm-run")
    if args.action == "read" and (args.serial or args.stimulus):
        parser.error("read hanya menggunakan sambungan OpenOCD")
    if not 0 < args.timeout <= 60 or not 0 < args.tcl_port <= 65535:
        parser.error("timeout atau port di luar batas")
    ocd = OpenOcd(args.tcl_port)
    try:
        report = run(ocd, args)
        print(json.dumps(report, indent=2))
        if args.action != "read" and (
            report["result_name"] != args.expect or report.get("tx_matches") is False
        ):
            return 2
        return 0
    finally:
        ocd.close()


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except (OSError, ValueError) as error:
        raise SystemExit(str(error))
