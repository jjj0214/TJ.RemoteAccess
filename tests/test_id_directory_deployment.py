# SPDX-License-Identifier: GPL-2.0-or-later
"""Static deployment contracts and synthetic STUN response parser tests."""
import importlib.util
from pathlib import Path
import struct
import unittest

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / "tools"
spec = importlib.util.spec_from_file_location("check_tjra_directory", TOOLS / "check_tjra_directory.py")
probe = importlib.util.module_from_spec(spec)
spec.loader.exec_module(probe)


class DirectoryDeploymentTests(unittest.TestCase):
    def test_nonprivileged_service_and_no_open_registration(self):
        service = (TOOLS / "tjra-directory.service").read_text(encoding="utf-8")
        env = (TOOLS / "tjra-directory.env.example").read_text(encoding="utf-8")
        for token in ("User=tjra-directory", "NoNewPrivileges=true", "ProtectSystem=strict",
                      "ProtectHome=true", "CapabilityBoundingSet=\n", "EnvironmentFile=/etc/tjra-directory/directory.env"):
            self.assertIn(token, service)
        self.assertIn("Directory__AllowedServerPins=\n", env)
        self.assertIn("Directory__AllowOpenRegistration=false", env)
        self.assertIn("ASPNETCORE_URLS=https://0.0.0.0:8443", env)
        self.assertIn("ASPNETCORE_Kestrel__Certificates__Default__Password=\n", env)

    def test_stun_only_template(self):
        text = (TOOLS / "tjra-stun.conf.example").read_text(encoding="utf-8")
        active = {line.strip() for line in text.splitlines() if line.strip() and not line.lstrip().startswith("#")}
        self.assertEqual(active, {"listening-port=3478", "stun-only", "no-tcp", "no-tls",
                                  "no-dtls", "no-cli"})

    def test_origin_restrictions(self):
        self.assertEqual(probe.parse_directory("https://example.org:8443"), ("example.org", 8443))
        self.assertEqual(probe.parse_stun("stun:example.org:3478"), ("example.org", 3478))
        for url in ("http://example.org", "https://user@example.org", "https://example.org/path",
                    "https://example.org?x=1", "https://example.org:0"):
            with self.assertRaises(ValueError):
                probe.parse_directory(url)
        for url in ("turn:example.org:3478", "stun:example.org", "stun:example.org:0",
                    "stun:example.org:3478/path", "stun:user@example.org:3478"):
            with self.assertRaises(ValueError):
                probe.parse_stun(url)

    def test_stun_binding_response_matches_transaction(self):
        tx = bytes(range(12))
        self.assertEqual(len(probe.binding_request(tx)), 20)
        attr = struct.pack("!HHBBHI", 0x0020, 8, 0, 1,
                           54321 ^ (probe.COOKIE >> 16), 0xC0000201 ^ probe.COOKIE)
        reply = struct.pack("!HHI12s", 0x0101, len(attr), probe.COOKIE, tx) + attr
        probe.validate_binding(reply, tx)
        for invalid in (reply[:-1], reply + b"\x00", reply[:8] + b"\x00" * 12 + reply[20:],
                        struct.pack("!HHI12s", 0x0111, len(attr), probe.COOKIE, tx) + attr,
                        struct.pack("!HHI12s", 0x0101, 0, probe.COOKIE, tx)):
            with self.assertRaises(ValueError):
                probe.validate_binding(invalid, tx)


if __name__ == "__main__":
    unittest.main()
