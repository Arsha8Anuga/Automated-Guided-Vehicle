"""Verifikasi firmware dengan stub Arduino dan server HTTP loopback."""
import json
import os
import shutil
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import unittest
from urllib.request import Request, urlopen

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from agent import sync
from server import create_server


class FirmwareTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        tmp = tempfile.TemporaryDirectory()
        cls.addClassCleanup(tmp.cleanup)
        shutil.copyfile(HERE / "AGV_ArduinoHost.h", Path(tmp.name) / "Arduino.h")
        executable = Path(tmp.name) / ("test.exe" if os.name == "nt" else "test")
        subprocess.run(
            [os.environ.get("CXX", "g++"), "-std=c++17", "-Wall", "-Wextra", "-Werror",
             "-DARDUINO_ARCH_STM32", "-I", tmp.name,
             str(HERE / "operasional_firmware_test.cpp"), "-o", str(executable)],
            check=True,
        )
        cls.lines = subprocess.check_output([str(executable)]).splitlines()
        cls.samples = [json.loads(line) for line in cls.lines]

    def test_frame_housekeeping_preserves_schema_and_rx_limit(self):
        first, second, *_ = self.samples
        self.assertTrue(all(len(line) <= 1022 for line in self.lines))
        self.assertEqual((first["board"], first["seq"], second["seq"]), ("f103", 0, 1))
        self.assertEqual(first["ntc_raw"], [16, 4079])
        self.assertEqual(first["mux_raw"], [200 * i for i in range(15)] + [4095])
        self.assertEqual(first["ultrasonic_mm"], 343)
        self.assertEqual(first["ultrasonic_status"], "ok")
        self.assertIsNone(second["ultrasonic_mm"])
        self.assertEqual(second["ultrasonic_status"], "echo_timeout")
        self.assertIsNone(second["load_raw"])
        self.assertIsNone(second["load_age_ms"])
        self.assertEqual(second["load_status"], "no_ready")
        self.assertEqual(first["sensor_diag"], {
            "vbat_adc": 1489, "vmot_input_adc": 0,
            "ntc_low": 1, "ntc_high": 2, "mux_low": 1, "mux_high": 1 << 15,
            "t_ms": 500, "dt_ms": None, "hx_health": "waiting", "hx_last_status": None,
        })
        self.assertEqual(second["sensor_diag"]["dt_ms"], 500)
        self.assertEqual(second["sensor_diag"]["hx_health"], "no_ready")

    def test_sampled_hx711_stale_and_fault(self):
        _, _, valid, stale, fault = self.samples
        self.assertEqual(valid["load_raw"], 1)
        self.assertEqual(valid["sensor_diag"]["hx_health"], "ok")
        self.assertIsNone(stale["load_raw"])
        self.assertEqual(stale["load_status"], "no_ready")  # Kompatibilitas R1.
        self.assertEqual(stale["sensor_diag"]["hx_health"], "stale")
        self.assertEqual(stale["sensor_diag"]["hx_last_status"], "ok")
        self.assertEqual(stale["sensor_diag"]["dt_ms"], 800)
        self.assertEqual(stale["ultrasonic_status"], "echo_high")
        self.assertIsNone(fault["load_raw"])
        self.assertEqual(fault["load_status"], "dout_stuck_low")
        self.assertEqual(fault["sensor_diag"]["hx_health"], "dout_stuck_low")

    def test_real_f103_sketch_output_reaches_http_state(self):
        with create_server("127.0.0.1", 0, "test-admin", "test-esp", "test-hp") as server:
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                url = f"http://127.0.0.1:{server.server_port}"
                sync(url, "test-hp", "hp", "1" * 32, {}, None)
                for frame in self.samples:
                    telemetry = {"f103": {"data": frame, "age_ms": 0}}
                    _, phone_online = sync(url, "test-esp", "esp32", "2" * 32, telemetry, None)
                    self.assertTrue(phone_online)
                    req = Request(url + "/api/state", headers={"Authorization": "Bearer test-admin"})
                    with urlopen(req, timeout=2) as response:
                        state = json.load(response)
                    self.assertEqual(state["devices"]["esp32"]["telemetry"], telemetry)
                    self.assertTrue(state["devices"]["hp"]["online"])
                    self.assertFalse(state["devices"]["sim-esp32"]["online"])
            finally:
                server.shutdown()
                worker.join()


class F401DiagnosticTests(unittest.TestCase):
    def test_real_f401_sketch_locks_motor_and_preserves_health_frame(self):
        arduino_json = os.environ.get("AGV_ARDUINOJSON_HEADER")
        if not arduino_json:
            self.skipTest("Isi AGV_ARDUINOJSON_HEADER dengan header tunggal ArduinoJson 7")
        with tempfile.TemporaryDirectory() as folder:
            target = Path(folder)
            shutil.copyfile(HERE / "AGV_F401Host.h", target / "Arduino.h")
            for name in ("Wire", "SPI", "VL53L0X", "MFRC522"):
                (target / (name + ".h")).write_text('#include "Arduino.h"\n', encoding="ascii")
            shutil.copyfile(arduino_json, target / "ArduinoJson.h")
            executable = target / ("f401.exe" if os.name == "nt" else "f401")
            subprocess.run(
                [os.environ.get("CXX", "g++"), "-std=c++17", "-Wall", "-Wextra", "-Werror",
                 "-DARDUINO_ARCH_STM32", "-I", str(target), str(HERE / "operasional_f401_test.cpp"),
                 "-o", str(executable)],
                check=True,
            )
            uart_log = subprocess.check_output([str(executable)])
            lines = uart_log.splitlines()
            esp = (HERE.parent / "firmware" / "AGV_ESP32_Watchdog" /
                   "AGV_ESP32_Watchdog.ino").read_text(encoding="utf-8")
            feed_start = esp.index("struct UartFeed {")
            feed_end = esp.index("\nUartFeed f401(", feed_start)
            (target / "ESP32_UartFeed.h").write_text(esp[feed_start:feed_end], encoding="utf-8")
            esp_host = executable.with_name("esp-uart" + executable.suffix)
            subprocess.run(
                [os.environ.get("CXX", "g++"), "-std=c++17", "-Wall", "-Wextra", "-Werror",
                 "-I", str(target), str(HERE / "operasional_esp_uart_test.cpp"), "-o", str(esp_host)],
                check=True,
            )
            uart_reports = subprocess.check_output([str(esp_host)], input=uart_log).splitlines()
        frames = [json.loads(row) for row in lines if row.startswith(b"{")]
        sensor_frames = [frame for frame in frames if "ir_raw" in frame]
        self.assertEqual(len(sensor_frames), 2)
        first, final = sensor_frames
        self.assertTrue(all(frame["diag_only"] for frame in sensor_frames))
        self.assertTrue(all(len(row) <= 1022 for row in lines if row.startswith(b"{")))
        self.assertEqual(first["sensor_diag"]["ir_cal_input"], 0)
        self.assertEqual(final["sensor_diag"]["ir_cal_input"], 3)
        self.assertEqual(final["sensor_diag"]["ir_cal_mask"], 0xF5)
        self.assertEqual(first["i2c_diag"]["ina_ch"], [5, 0])
        self.assertEqual(first["ina3221_0x41_v"], [0, None, 0])
        self.assertEqual(first["i2c_diag"]["ina42"], "channels_disabled")
        self.assertEqual(first["tof_mm"], [412, 412, 412])
        self.assertEqual([frame["permit"] for frame in frames if "permit" in frame], [False, False])
        fresh, stale = [json.loads(row) for row in uart_reports]
        self.assertEqual(fresh["data"], final)
        self.assertEqual((fresh["age_ms"], stale["age_ms"]), (200, 3000))
        self.assertIsNone(stale["data"])

        with create_server("127.0.0.1", 0, "test-admin", "test-esp", "test-hp") as server:
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            try:
                url = f"http://127.0.0.1:{server.server_port}"
                sync(url, "test-hp", "hp", "1" * 32, {}, None)
                for report in (fresh, stale):
                    telemetry = {"f401": report}
                    _, phone_online = sync(url, "test-esp", "esp32", "2" * 32, telemetry, None)
                    self.assertTrue(phone_online)
                    req = Request(url + "/api/state", headers={"Authorization": "Bearer test-admin"})
                    with urlopen(req, timeout=2) as response:
                        self.assertEqual(json.load(response)["devices"]["esp32"]["telemetry"], telemetry)
            finally:
                server.shutdown()
                worker.join()


if __name__ == "__main__":
    unittest.main(verbosity=2)
