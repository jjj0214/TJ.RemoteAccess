"""Exercises the design gate with disposable Git repositories only."""
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

SOURCE = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(SOURCE / "tools"))
import native_review as gate

class DesignGateTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.repo = Path(self.temp.name)
        for rel in gate.BOOTSTRAP_FILES:
            dst = self.repo / rel
            dst.parent.mkdir(parents=True, exist_ok=True)
            if rel != gate.RECORD:
                shutil.copyfile(SOURCE / rel, dst)
        data = {
            "schema": 1, "kind": "bootstrap",
            "session_id": "13b287ae-a2ba-4e23-af3f-c4ca607b30ce",
            "recorded_at_utc": "2026-12-08T00:00:00+00:00",
            "baseline_commit": None, "reviewed_by": "test",
            "task": "design-only bootstrap", "scope": ["REQ-005"],
            "review_note": "fixture", "planned_tests": ["gate"],
            "acknowledgement": "DESIGN_BOOTSTRAP_ONLY",
            "documents_sha256": {p: hashlib.sha256((self.repo/p).read_bytes()).hexdigest()
                                for p in gate.CANONICAL}
        }
        (self.repo/gate.RECORD).write_text(json.dumps(data), encoding="utf-8")
        self.git("init", "-b", "development/native")
        self.git("config", "user.name", "Gate test")
        self.git("config", "user.email", "gate-test@example.invalid")
        self.git("config", "core.autocrlf", "false")
        self.git("add", ".")
        self.git("commit", "-m", "bootstrap")
        self.base = self.git("rev-parse", "HEAD").stdout.strip()

    def git(self, *args):
        return subprocess.run(["git", *args], cwd=self.repo, text=True, capture_output=True, check=True)
    def command(self, *args, ok=True):
        p = subprocess.run([sys.executable, str(self.repo/"tools/native_review.py"), *args],
                           cwd=self.repo, text=True, capture_output=True)
        self.assertEqual(p.returncode == 0, ok, p.stdout + p.stderr)
        return p
    def review(self):
        self.command("record", "--reviewed-by", "test", "--task", "fixture change",
                     "--scope", "REQ-005", "--review-note", "fixture reads and test constraints",
                     "--test", "negative test", "--ack", gate.ACK)
    def change(self):
        (self.repo/"sample.cpp").write_text("int main() { return 0; }\n", encoding="utf-8")
        self.git("add", "sample.cpp")

    def test_root_bootstrap(self):
        empty = subprocess.run(["git","hash-object","-t","tree","-w","--stdin"], input=b"",
                               cwd=self.repo, check=True, capture_output=True).stdout.decode().strip()
        self.command("check", "--base", empty)
        self.command("check")

    def test_bootstrap_rejects_new_source(self):
        self.change()
        self.command("check", "--staged", ok=False)
        self.command("check", ok=False)

    def test_fresh_review_passes_staged_and_range(self):
        self.review()
        self.change()
        self.git("add", gate.RECORD)
        self.command("check", "--staged")
        self.git("commit", "-m", "new task")
        self.command("check", "--base", self.base)

    def test_missing_staged_review_rejected(self):
        self.review()
        self.change()
        self.command("check", "--staged", ok=False)

    def test_stale_document_rejected(self):
        self.review()
        with (self.repo/"docs/01_PRODUCT_PLAN.md").open("a", encoding="utf-8") as f:
            f.write("\nChanged approved design\n")
        self.git("add", gate.RECORD, "docs/01_PRODUCT_PLAN.md")
        self.command("check", "--staged", ok=False)

    def test_second_commit_without_review_rejected(self):
        self.review()
        self.change()
        self.git("add", gate.RECORD)
        self.git("commit", "-m", "first")
        last = self.git("rev-parse", "HEAD").stdout.strip()
        (self.repo/"sample.cpp").write_text("int main() { return 1; }\n", encoding="utf-8")
        self.git("add", "sample.cpp")
        self.command("check", "--staged", ok=False)
        self.git("commit", "-m", "missing review")
        self.command("check", "--base", last, ok=False)

    def test_record_requires_ack(self):
        self.command("record", "--reviewed-by", "test", "--task", "task", "--scope", "REQ-005",
                     "--review-note", "test", "--test", "test", "--ack", "NO", ok=False)

if __name__ == "__main__":
    unittest.main()
