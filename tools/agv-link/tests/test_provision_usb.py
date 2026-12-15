import json
import os
import pty
import threading
import unittest
from concurrent.futures import Future

from provision_usb import exchange, usb_serial, validate


class UsbProvisionTests(unittest.TestCase):
    def test_wifi_frame_on_virtual_serial_port(self):
        master, slave = pty.openpty()
        self.addCleanup(os.close, master)
        self.addCleanup(os.close, slave)
        response = Future()

        def mock_esp():
            try:
                with os.fdopen(os.dup(master), "rb", buffering=0) as reader:
                    self.assertEqual(reader.readline(), b"\n")
                    request = json.loads(reader.readline())
                response.set_result(request)
                os.write(master, b"boot log\r\nAGV_WIFI deadbeefdeadbeef wifi_timeout\n")
                os.write(master, f"AGV_WIFI {request['id']}".encode())
                os.write(master, b" connected\r\n")
            except BaseException as error:
                if not response.done():
                    response.set_exception(error)

        with usb_serial(os.ttyname(slave)) as fd:
            threading.Thread(target=mock_esp, daemon=True).start()
            result = exchange(fd, "wifi", timeout=2, ssid="Lab AGV", password='äss"word')
        self.assertEqual(result, "connected")
        request = response.result(timeout=1)
        self.assertEqual(request["ssid"], "Lab AGV")
        self.assertEqual(request["password"], 'äss"word')
        self.assertEqual(request["command"], "wifi")

    def test_validates_utf8_byte_lengths_and_rejects_nul(self):
        validate("é" * 16, "12345678")
        validate("Lab", "")
        for ssid, password in [
            ("é" * 17, "12345678"), ("", "12345678"), ("Lab", "short"),
            ("Lab\0suffix", "12345678"), ("Lab", "12345678\0"),
        ]:
            with self.subTest(ssid=ssid):
                with self.assertRaises(ValueError):
                    validate(ssid, password)
