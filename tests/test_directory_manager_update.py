# SPDX-License-Identifier: GPL-2.0-or-later
"""Isolated updater integration: real Bash, ZIP, filesystem and transaction
records, mocked service/health/admin commands. Never touches live paths."""
import hashlib
import json
import os
from pathlib import Path
import secrets
import shutil
import subprocess
import tempfile
import unittest
import zipfile

SCRIPT = Path(__file__).resolve().parents[1] / "tools/tjra-directory-manager-update.sh"
OLD = "a" * 40
NEW = "b" * 40

@unittest.skipUnless(os.name == "posix" and getattr(os, "geteuid", lambda: -1)() == 0,
                     "Dedicated isolated Linux root CI only")
class DirectoryManagerSwitchTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="tjra-manager-fixture-")
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.base = self.root / "opt"
        self.releases = self.base / "releases"
        self.releases.mkdir(parents=True)
        self.base.chmod(0o755)
        self.releases.chmod(0o755)
        self.envfile = self.root / "directory.env"
        self.state_dir = self.root / "state"
        self.state_dir.mkdir(mode=0o700)
        self.state = self.state_dir / "enrollment.json"
        self.state.write_text('{"Pins":["fixture"]}\n')
        self.state.chmod(0o600)
        self.envfile.write_text("Directory__EnrollmentStatePath=" + str(self.state) +
            "\nDirectory__AllowOpenRegistration=false\nUNCHANGED=fixture\n")
        self.envfile.chmod(0o600)
        self.oldenv = self.envfile.read_bytes()
        self.oldstate = self.state.read_bytes()
        self.make_release(self.releases / OLD, "0.5.6-preview")
        self.current = self.base / "current"
        self.current.symlink_to(self.releases / OLD)
        self.bad = self.root / "bad-health"
        self.bin = self.root / "bin"
        self.bin.mkdir()
        self.mock("uname", "echo x86_64")
        self.mock("sleep", "exit 0")
        self.mock("runuser", 'test -f "' + str(self.state) + '"')
        self.mock("systemctl", '''case "$*" in
  "show -p User --value tjra-directory.service") echo tjra-directory;;
  "show -p WorkingDirectory --value tjra-directory.service") echo "''' + str(self.current) + '''";;
  "show -p ExecStart --value tjra-directory.service") echo "{ path=''' + str(self.current) + '''/TJ.RemoteAccess.Directory ; argv[]=... }";;
  "is-active --quiet tjra-directory.service") exit 0;;
  "restart tjra-directory.service") exit 0;;
  *) exit 1;;
esac''')
        self.mock("curl", 'if test -f "' + str(self.bad) + '" && test "$(basename "$(readlink -f "' +
            str(self.current) + '")")" = "' + NEW + '"; then exit 22; fi\n' +
            """printf '%s\\n' '{"status":"ready","relay":false,"enrollment":true}'""")
        body = SCRIPT.read_text()
        # The production script has no test-mode knobs. The fixture rewrites
        # exact fixed constants in a temporary copy, never invokes real services.
        for before, after in [
            ("base=/opt/tjra-directory", "base=" + str(self.base)),
            ("envfile=/etc/tjra-directory/directory.env", "envfile=" + str(self.envfile)),
            ("state_dir=/var/lib/tjra-directory", "state_dir=" + str(self.state_dir)),
            ("tjra-directory:tjra-directory:700", "root:root:700"),
            ("tjra-directory:tjra-directory:600", "root:root:600"),
            ("/run/lock/tjra-directory-upgrade.lock", str(self.root / "lock")),
            ("export PATH=/usr/sbin:/usr/bin:/sbin:/bin", "export PATH=" + str(self.bin) + ":/usr/sbin:/usr/bin:/sbin:/bin")
        ]:
            self.assertIn(before, body)
            body = body.replace(before, after)
        self.script = self.root / "update.sh"
        self.script.write_text(body)
        self.upload = Path("/tmp") / ("tjra-manager." + secrets.token_hex(4))
        self.upload.mkdir(mode=0o700)
        os.chown(self.upload, 65534, 65534)
        self.addCleanup(shutil.rmtree, self.upload)
        self.archive = self.upload / "artifact.zip"

    def mock(self, name, command):
        file = self.bin / name
        file.write_text("#!/bin/bash\nset -eu\n" + command + "\n")
        file.chmod(0o755)

    def make_release(self, directory, version, arch="linux-x64"):
        directory.mkdir(mode=0o755, exist_ok=True)
        h = bytearray(20)
        h[:6] = b"\x7fELF\x02\x01"
        h[18:20] = b"\x3e\x00" if arch == "linux-x64" else b"\xb7\x00"
        exe = directory / "TJ.RemoteAccess.Directory"
        exe.write_bytes(h)
        exe.chmod(0o755)
        (directory / "TJ.RemoteAccess.Directory.runtimeconfig.json").write_text(
            json.dumps({"runtimeOptions": {"tfm": "net10.0"}}))
        (directory / "TJ.RemoteAccess.Directory.deps.json").write_text(
            json.dumps({"libraries": {"TJ.RemoteAccess.Directory/" + version: {}}}))
        for f in directory.iterdir():
            if f != exe: f.chmod(0o644)

    def make_zip(self, extra=None, wrong_arch=False, version="0.5.7-preview"):
        with zipfile.ZipFile(self.archive, "w", compression=zipfile.ZIP_DEFLATED) as z:
            for arch in ("linux-x64", "linux-arm64"):
                d = self.root / ("input-" + arch)
                self.make_release(d, version, "linux-arm64" if wrong_arch else arch)
                for f in d.iterdir(): z.write(f, arch + "/" + f.name)
            if extra: z.writestr(extra, b"unsafe")
        os.chown(self.archive, 65534, 65534)
        return hashlib.sha256(self.archive.read_bytes()).hexdigest()

    def invoke(self, *args):
        env = {**os.environ, "SUDO_UID": "65534"}
        return subprocess.run(["bash", str(self.script), *args], capture_output=True,
            text=True, env=env, timeout=20)

    def check_unchanged(self, revision=OLD):
        self.assertEqual(self.current.resolve(), self.releases / revision)
        self.assertEqual(self.envfile.read_bytes(), self.oldenv)
        self.assertEqual(self.state.read_bytes(), self.oldstate)

    def apply(self, digest):
        return self.invoke("apply", OLD, NEW, digest, str(self.archive))

    def test_inspect_is_read_only(self):
        r = self.invoke("inspect")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("CURRENT=" + OLD, r.stdout)
        self.assertIn("HEALTH=READY", r.stdout)
        self.check_unchanged()
        self.assertFalse((self.base / ".manager-pending").exists())

    def test_status_command_argument_no_stdin_preserves_inspect_contract(self):
        # Same fixed boundary and POSIX quoting as ManagerCore.InspectCommand.
        script = self.script.read_text().split("\nmode=${1:-}", 1)[0] + "\nexit 2\n"
        self.assertNotIn("systemctl restart", script)
        quoted = "'" + script.replace("'", "'\\''") + "'"
        r = subprocess.run(["/bin/sh", "-c", "bash -c " + quoted + " tjra-inspect inspect"],
            stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=20)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("CURRENT=" + OLD, r.stdout)
        self.assertIn("VERSION=0.5.6-preview", r.stdout)
        self.assertIn("HEALTH=READY", r.stdout)
        self.check_unchanged()
        self.assertFalse((self.base / ".manager-pending").exists())

    def test_valid_update_and_reviewed_rollback(self):
        r = self.apply(self.make_zip())
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("SWITCH_PASS=" + NEW, r.stdout)
        self.check_unchanged(NEW)
        self.assertNotEqual(self.invoke("rollback", NEW, "c"*40).returncode, 0)
        self.check_unchanged(NEW)
        r = self.invoke("rollback", NEW, OLD)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.check_unchanged()

    def test_health_failure_restores_prior_release(self):
        self.bad.touch()
        r = self.apply(self.make_zip())
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("ROLLBACK_OK=" + OLD, r.stderr)
        self.check_unchanged()
        self.assertFalse((self.base / ".manager-pending").exists())

    def test_wrong_digest_never_extracts(self):
        self.make_zip()
        r = self.apply("f"*64)
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("SHA-256 mismatch", r.stderr)
        self.check_unchanged()
        self.assertFalse((self.releases / NEW).exists())

    def test_traversal_rejected_even_with_correct_digest(self):
        r = self.apply(self.make_zip(extra="linux-x64/../../outside"))
        self.assertNotEqual(r.returncode, 0)
        self.check_unchanged()
        self.assertFalse((self.releases / NEW).exists())

    def test_wrong_elf_or_unsupported_version_never_activates(self):
        r = self.apply(self.make_zip(wrong_arch=True))
        self.assertNotEqual(r.returncode, 0)
        self.check_unchanged()
        # Failed candidates are retained for manual inspection.
        self.assertTrue((self.releases / NEW).exists())
        shutil.rmtree(self.releases / NEW)
        r = self.apply(self.make_zip(version="0.5.5-preview"))
        self.assertNotEqual(r.returncode, 0)
        self.check_unchanged()

    def test_interrupted_transaction_blocks_new_update(self):
        pending = self.base / ".manager-pending"
        pending.write_text(OLD + "\n" + NEW + "\n")
        pending.chmod(0o600)
        r = self.apply(self.make_zip())
        self.assertNotEqual(r.returncode, 0)
        self.assertIn("Unresolved previous transaction", r.stderr)
        self.check_unchanged()
        self.assertEqual(pending.read_text(), OLD + "\n" + NEW + "\n")

if __name__ == "__main__":
    unittest.main()
