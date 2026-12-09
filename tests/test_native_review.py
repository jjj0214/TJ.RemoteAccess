"""Regression tests for candidate and trusted metadata checks, in disposable Git repos."""
import json
import os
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
        (self.repo / gate.RECORD).write_text(json.dumps({
            "schema": 1, "kind": "bootstrap", "session_id": "13b287ae-a2ba-4e23-af3f-c4ca607b30ce"
        }), encoding="utf-8")
        self.git("init", "-b", "development/native")
        self.git("config", "user.name", "Gate test")
        self.git("config", "user.email", "gate-test@example.invalid")
        self.git("config", "core.autocrlf", "false")
        self.git("add", ".")
        self.git("commit", "-m", "bootstrap")
        self.root = self.head()
        state = json.loads((SOURCE / gate.STATE).read_text(encoding="utf-8"))
        self.ids = sorted(state["items"])
        self.write(gate.STATE, json.dumps(state))
        self.write("docs/ADR-fixture.md", "Initial policy proposal\n")
        self.status()
        self.review([gate.STATE, gate.STATUS, "docs/ADR-fixture.md"], self.ids, "policy")
        self.git("add", ".")
        self.command("check", "--staged", "--proposal")
        self.git("commit", "-m", "policy candidate")
        self.base = self.head()

    def git(self, *args):
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        return subprocess.run(["git", *args], cwd=self.repo, text=True,
                              capture_output=True, check=True, env=env)

    def head(self):
        return self.git("rev-parse", "HEAD").stdout.strip()

    def command(self, *args, ok=True):
        # Override only the pinned production root for this disposable fixture.
        # The production CLI has no such override.
        runner = ("import importlib.util,sys; "
                  "spec=importlib.util.spec_from_file_location('gate_fixture',sys.argv[1]); "
                  "gate=importlib.util.module_from_spec(spec); spec.loader.exec_module(gate); "
                  "gate.BOOTSTRAP_ROOT=sys.argv[2]; sys.argv=[sys.argv[1],*sys.argv[3:]]; "
                  "raise SystemExit(gate.main())")
        p = subprocess.run([sys.executable, "-I", "-c", runner,
                            str(SOURCE / "tools/native_review.py"), self.root,
                            "--repo", str(self.repo), *args],
                           cwd=self.repo, text=True, capture_output=True)
        self.assertEqual(p.returncode == 0, ok, p.stdout + p.stderr)
        return p

    def write(self, path, value):
        f = self.repo / path
        f.parent.mkdir(parents=True, exist_ok=True)
        with f.open("w", encoding="utf-8", newline="\n") as stream:
            stream.write(value)

    def status(self):
        with (self.repo / gate.STATUS).open("a", encoding="utf-8") as f:
            f.write("\nFixture task status.\n")

    def review(self, paths, ids=("REQ-005",), kind="development"):
        args = ["record", "--reviewed-by", "test", "--task", "fixture",
                "--review-note", "review constraints", "--constraints", "no product changes",
                "--uncertainties", "fixture only", "--test", "negative regression",
                "--ack", gate.ACK, "--kind", kind]
        for path in paths:
            args += ["--path", path]
        for req in ids:
            args += ["--scope", req]
        self.command(*args)

    def commit(self, message):
        self.git("add", ".")
        self.git("commit", "-m", message)
        return self.head()

    def ordinary(self):
        self.status()
        self.review([gate.STATUS])
        return self.commit("ordinary status")

    def edit_record(self, fn):
        path = self.repo / gate.RECORD
        data = json.loads(path.read_text(encoding="utf-8"))
        fn(data)
        self.write(gate.RECORD, json.dumps(data))

    def state_update(self, fn):
        data = json.loads((self.repo / gate.STATE).read_text(encoding="utf-8"))
        fn(data)
        self.write(gate.STATE, json.dumps(data))

    def evidence(self, kind, result="PASS"):
        return {"type": kind, "commit": self.head(), "sha256": "a" * 64,
                "result": result, "run_id": "fixture", "source": "fixture-only",
                "test_id": "fixture", "environment": "disposable"}

    def accept_requirements(self, *reqs):
        before = self.head()
        def accept(data):
            for req in reqs:
                data["items"][req] = {
                    "state": "ACCEPTED",
                    "evidence": [self.evidence(kind) for kind in ("test", "review", "acceptance")]}
        self.state_update(accept)
        adr = "docs/ADR-accept-" + "-".join(reqs) + ".md"
        self.write(adr, "fixture approval only\n")
        self.status()
        self.review([gate.STATE, gate.STATUS, adr], reqs, kind="policy")
        accepted = self.commit("fixture acceptance")
        self.command("check", "--base", before, "--approved-head", accepted)
        return accepted

    def activate_phase0(self):
        accepted = self.accept_requirements("REQ-005")
        self.state_update(lambda d: d.update(phase="PHASE_0"))
        self.write("docs/ADR-phase.md", "fixture phase transition\n")
        self.status()
        self.review([gate.STATE, gate.STATUS, "docs/ADR-phase.md"], kind="policy")
        phase = self.commit("fixture phase")
        self.command("check", "--base", accepted, "--approved-head", phase)
        return phase

    def test_policy_candidate_not_approval(self):
        p = self.command("check", "--base", self.root, "--proposal")
        self.assertIn("NATIVE_POLICY_PROPOSAL_PASS", p.stdout)
        self.command("check", "--base", self.root, ok=False)
        self.command("check", "--base", self.root, "--approved-head", self.base)
        self.command("check", "--base", self.root, "--approved-head", self.root, ok=False)

    def test_normal_fresh_worktree_staged_range(self):
        self.status()
        self.review([gate.STATUS])
        self.command("check")
        self.git("add", ".")
        self.command("check", "--staged")
        self.git("commit", "-m", "normal")
        self.command("check", "--base", self.base)

    def test_missing_review_worktree_and_stage(self):
        self.status()
        self.command("check", ok=False)
        self.git("add", ".")
        self.command("check", "--staged", ok=False)

    def test_reused_session(self):
        previous = json.loads((self.repo / gate.RECORD).read_text(encoding="utf-8"))["session_id"]
        self.status()
        self.review([gate.STATUS])
        self.edit_record(lambda r: r.update(session_id=previous))
        self.command("check", ok=False)

    def test_wrong_req_and_scope(self):
        self.status()
        self.review([gate.STATUS])
        self.edit_record(lambda r: r.update(scope=["REQ-999"]))
        self.command("check", ok=False)
        self.review([gate.STATUS])
        self.edit_record(lambda r: r.update(allowed_paths=[gate.STATUS, "extra.cpp"]))
        self.command("check", ok=False)

    def test_stale_status_hash(self):
        self.status()
        self.review([gate.STATUS])
        self.edit_record(lambda r: r.update(status_before_sha256="0" * 64))
        self.command("check", ok=False)

    def test_document_changed_after_review(self):
        self.status()
        self.review([gate.STATUS])
        self.write("AGENTS.md", "unreviewed change\n")
        self.command("check", "--proposal", ok=False)

    def test_refreshed_hash_cannot_authorize_policy(self):
        self.status()
        self.write("AGENTS.md", "modified policy\n")
        self.write("docs/ADR-change.md", "policy change\n")
        self.review([gate.STATUS, "AGENTS.md", "docs/ADR-change.md"], kind="policy")
        self.command("check", ok=False)
        candidate = self.commit("policy change")
        self.command("check", "--base", self.base, ok=False)
        self.command("check", "--base", self.base, "--approved-head", candidate)

    def test_policy_cannot_mix_product(self):
        self.status()
        self.write("docs/ADR-change.md", "policy change\n")
        self.write("src/demo.cpp", "int main() { return 0; }\n")
        self.review([gate.STATUS, "docs/ADR-change.md", "src/demo.cpp"], kind="policy")
        self.command("check", "--proposal", ok=False)

    def test_intermediate_commit_without_review(self):
        self.status()
        self.commit("missing review")
        self.ordinary()
        self.command("check", "--base", self.base, ok=False)

    def test_nonconsecutive_session_reuse(self):
        first = self.ordinary()
        sid = json.loads((self.repo / gate.RECORD).read_text(encoding="utf-8"))["session_id"]
        self.ordinary()
        self.status()
        self.review([gate.STATUS])
        self.edit_record(lambda r: r.update(session_id=sid))
        self.commit("reused session")
        self.command("check", "--base", first, ok=False)

    def test_multiple_valid_commits(self):
        self.ordinary()
        self.ordinary()
        self.command("check", "--base", self.base)

    def test_wrong_scope_on_state_change(self):
        self.status()
        self.state_update(lambda d: d["items"]["REQ-060"].update(state="BLOCKED", blocker="fixture"))
        self.review([gate.STATUS, gate.STATE])
        self.command("check", ok=False)

    def test_pass_without_evidence(self):
        self.status()
        self.state_update(lambda d: d["items"]["REQ-005"].update(state="TEST_PASS"))
        self.review([gate.STATUS, gate.STATE])
        self.command("check", ok=False)

    def test_phase_requires_preceding_acceptance(self):
        self.status()
        self.state_update(lambda d: d.update(phase="PHASE_0"))
        self.write("docs/ADR-phase.md", "phase change\n")
        self.review([gate.STATUS, gate.STATE, "docs/ADR-phase.md"], kind="policy")
        self.command("check", "--proposal", ok=False)

    def test_bootstrap_blocks_product(self):
        self.status()
        self.write("src/demo.cpp", "int main() { return 0; }\n")
        self.review([gate.STATUS, "src/demo.cpp"])
        self.command("check", ok=False)

    def test_phase0_experiments_allowed_product_blocked(self):
        phase = self.activate_phase0()
        self.status()
        self.write("experiments/demo.cpp", "int main() { return 0; }\n")
        self.review([gate.STATUS, "experiments/demo.cpp"], ("REQ-002",))
        self.commit("isolated experiment")
        self.command("check", "--base", phase)
        self.status()
        self.write("src/demo.cpp", "int main() { return 0; }\n")
        self.review([gate.STATUS, "src/demo.cpp"], ("REQ-003",))
        self.command("check", ok=False)

    def test_merge_tree_and_parent_binding(self):
        self.git("switch", "-c", "feature")
        feature = self.ordinary()
        self.git("switch", "development/native")
        self.git("merge", "--no-ff", "feature", "-m", "merge feature")
        merge = self.head()
        self.command("check", "--base", self.base, "--head", feature, "--merge", merge)
        self.command("check", "--integration", self.base)
        self.command("check", "--base", self.base, "--head", feature, "--merge", feature, ok=False)
        self.status()
        self.commit("unreviewed direct change")
        self.command("check", "--integration", merge, ok=False)

    def test_changed_merge_tree_rejected(self):
        self.git("switch", "-c", "feature")
        feature = self.ordinary()
        self.git("switch", "development/native")
        self.git("merge", "--no-ff", "--no-commit", "feature")
        self.write("unreviewed.txt", "different tree\n")
        merge = self.commit("altered merge")
        self.command("check", "--base", self.base, "--head", feature, "--merge", merge, ok=False)

    def test_guard_and_test_changes_require_approval(self):
        for path in ("tools/native_review.py", "tests/test_native_review.py",
                     ".github/workflows/native-design-gate.yml"):
            self.status()
            self.write(path, "# changed candidate content\n")
            self.review([gate.STATUS, path])
            self.command("check", "--proposal", ok=False)
            self.git("reset", "--hard", self.base)

    def test_production_root_pin_rejects_fixture_without_override(self):
        p = subprocess.run([sys.executable, "-I", str(SOURCE / "tools/native_review.py"),
                            "--repo", str(self.repo), "check", "--base", self.root, "--proposal"],
                           cwd=self.repo, text=True, capture_output=True)
        self.assertNotEqual(p.returncode, 0)
        self.assertIn("missing parent requirements state", p.stderr)

    def test_same_transition_cannot_invalidate_prerequisite(self):
        self.activate_phase0()
        self.accept_requirements("REQ-001", "REQ-002")
        def invalidate(data):
            data["phase"] = "FOUNDATION"
            data["items"]["REQ-001"] = {"state": "BLOCKED", "blocker": "fixture failure", "evidence": []}
        self.state_update(invalidate)
        self.write("docs/ADR-foundation.md", "fixture\n")
        self.status()
        self.review([gate.STATUS, gate.STATE, "docs/ADR-foundation.md"], ("REQ-001",), "policy")
        result = self.command("check", "--proposal", ok=False)
        self.assertIn("cumulative phase prerequisite", result.stderr)

    def test_earlier_invalidated_prerequisite_blocks_transition(self):
        self.activate_phase0()
        self.accept_requirements("REQ-001", "REQ-002")
        self.state_update(lambda d: d["items"].update(
            {"REQ-005": {"state": "BLOCKED", "blocker": "fixture failure", "evidence": []}}))
        self.status()
        self.review([gate.STATUS, gate.STATE], ("REQ-005",))
        self.command("check")
        self.commit("invalidate previous acceptance")
        self.state_update(lambda d: d.update(phase="FOUNDATION"))
        self.status()
        self.write("docs/ADR-foundation.md", "fixture\n")
        self.review([gate.STATUS, gate.STATE, "docs/ADR-foundation.md"], ("REQ-001",), "policy")
        result = self.command("check", "--proposal", ok=False)
        self.assertIn("REQ-005", result.stderr)

    def test_valid_cumulative_transition(self):
        self.activate_phase0()
        accepted = self.accept_requirements("REQ-001", "REQ-002")
        self.state_update(lambda d: d.update(phase="FOUNDATION"))
        self.status()
        self.write("docs/ADR-foundation.md", "fixture\n")
        self.review([gate.STATUS, gate.STATE, "docs/ADR-foundation.md"], ("REQ-001", "REQ-002"), "policy")
        candidate = self.commit("foundation")
        self.command("check", "--base", accepted, "--approved-head", candidate)

    def test_acceptance_requires_review_and_no_unresolved_failure(self):
        for evidence in ([self.evidence("acceptance")],
                         [self.evidence("acceptance"), self.evidence("review"), self.evidence("test", "FAIL")],
                         [self.evidence("acceptance"), self.evidence("review"), self.evidence("test"),
                          self.evidence("build", "NOT_RUN")],
                         [self.evidence("acceptance"), self.evidence("review"), self.evidence("test"),
                          self.evidence("test")]):
            self.state_update(lambda d: d["items"].update(
                {"REQ-005": {"state": "ACCEPTED", "evidence": evidence}}))
            self.status()
            self.write("docs/ADR-invalid.md", "fixture\n")
            self.review([gate.STATUS, gate.STATE, "docs/ADR-invalid.md"], ("REQ-005",), "policy")
            self.command("check", "--proposal", ok=False)
            self.git("reset", "--hard", self.base)

    def test_affected_acceptance_must_be_invalidated_and_repair_allowed(self):
        self.activate_phase0()
        self.accept_requirements("REQ-002")
        self.status()
        self.write("experiments/demo.cpp", "int main() { return 0; }\n")
        self.review([gate.STATUS, "experiments/demo.cpp"], ("REQ-002",))
        self.assertIn("affected ACCEPTED", self.command("check", ok=False).stderr)
        self.state_update(lambda d: d["items"].update(
            {"REQ-002": {"state": "BLOCKED", "blocker": "revalidation required", "evidence": []}}))
        self.review([gate.STATUS, gate.STATE, "experiments/demo.cpp"], ("REQ-002",))
        self.command("check")

    def test_claude_nested_rules_require_policy(self):
        self.status()
        path = "experiments/.claude/rules/native.md"
        self.write(path, "fixture\n")
        self.review([gate.STATUS, path])
        self.assertIn("incorrect review classification", self.command("check", "--proposal", ok=False).stderr)

    def test_uuid_alias_reuse_rejected(self):
        previous = json.loads((self.repo / gate.RECORD).read_text(encoding="utf-8"))["session_id"]
        self.status()
        self.review([gate.STATUS])
        self.edit_record(lambda r: r.update(session_id=previous.upper()))
        self.assertIn("canonical", self.command("check", ok=False).stderr)

    def test_record_only_commit_rejected(self):
        self.review([gate.STATUS])
        self.command("check", ok=False)


    def test_standalone_rejects_deferred_implementation_scope(self):
        self.activate_phase0()
        self.status()
        path = "experiments/common.cpp"
        self.write(path, "int main() { return 0; }\n")
        self.review([gate.STATUS, path], ("REQ-062",))
        result = self.command("check", ok=False)
        self.assertIn("Industrial implementation scope deferred", result.stderr)
        self.review([gate.STATUS, path], ("REQ-002",))
        self.command("check")


class StandaloneFirstTests(unittest.TestCase):
    """Pure phase-policy fixtures, not evidence of actual product acceptance."""

    def setUp(self):
        self.all_ids = set(json.loads((SOURCE / gate.STATE).read_text(
            encoding="utf-8"))["items"])
        self.standalone = set().union(*(gate.EXIT_REQUIREMENTS.get(p, set())
                                       for p in gate.PHASES[:gate.PHASES.index("STABLE")]))

    def phase_state(self, phase, accepted=()):
        return {"phase": phase, "items": {
            key: {"state": "ACCEPTED" if key in accepted else "PLANNED",
                  "evidence": []} for key in self.all_ids}}

    def assert_transition(self, before, after, accepted, *, new_accepted=None, policy=True):
        old = self.phase_state(before, accepted)
        new = self.phase_state(after, accepted if new_accepted is None else new_accepted)
        gate.check_phase(old, new, {gate.STATE, gate.STATUS}, policy)

    def test_catalog_partition_and_order(self):
        self.assertEqual(gate.INDUSTRIAL_REQUIREMENTS, {"REQ-060", "REQ-061", "REQ-062", "REQ-063"})
        self.assertEqual(len(self.standalone), 35)
        self.assertEqual(len(self.all_ids), 39)
        self.assertFalse(self.standalone & gate.INDUSTRIAL_REQUIREMENTS)
        self.assertEqual(self.standalone | gate.INDUSTRIAL_REQUIREMENTS, self.all_ids)
        assigned = [key for reqs in gate.EXIT_REQUIREMENTS.values() for key in reqs]
        self.assertEqual(len(assigned), len(set(assigned)))
        self.assertEqual(gate.PHASES[-4:], ("RC", "STABLE", "INDUSTRIAL", "INTEGRATED"))

    def test_standalone_acceptance_does_not_require_industrial(self):
        self.assert_transition("RC", "STABLE", self.standalone)

    def test_standalone_missing_or_invalidated_user_acceptance(self):
        with self.assertRaisesRegex(gate.GateError, "REQ-073"):
            self.assert_transition("RC", "STABLE", self.standalone - {"REQ-073"})
        with self.assertRaisesRegex(gate.GateError, "REQ-073"):
            self.assert_transition("RC", "STABLE", self.standalone,
                                   new_accepted=self.standalone - {"REQ-073"})

    def test_industrial_entry_requires_separate_transition_and_standalone_acceptance(self):
        with self.assertRaisesRegex(gate.GateError, "consecutive"):
            self.assert_transition("RC", "INDUSTRIAL", self.standalone)
        with self.assertRaisesRegex(gate.GateError, "REQ-073"):
            self.assert_transition("STABLE", "INDUSTRIAL", self.standalone - {"REQ-073"})
        with self.assertRaisesRegex(gate.GateError, "REQ-071"):
            self.assert_transition("STABLE", "INDUSTRIAL", self.standalone,
                                   new_accepted=self.standalone - {"REQ-071"})
        with self.assertRaisesRegex(gate.GateError, "separately approved"):
            self.assert_transition("STABLE", "INDUSTRIAL", self.standalone, policy=False)
        self.assert_transition("STABLE", "INDUSTRIAL", self.standalone)

    def test_deferred_state_and_evidence_cannot_advance_before_entry(self):
        for phase in ("FOUNDATION", "RC", "STABLE"):
            for key in gate.INDUSTRIAL_REQUIREMENTS:
                old = self.phase_state(phase)
                new = self.phase_state(phase)
                for state, ev in (("IMPLEMENTED", [{}]), ("ACCEPTED", [{}]),
                                  ("PLANNED", [{}]), ("BLOCKED", [{}])):
                    with self.subTest(phase=phase, req=key, state=state):
                        new["items"][key] = {"state": state, "evidence": ev}
                        with self.assertRaisesRegex(gate.GateError, "Industrial requirement deferred"):
                            gate.check_phase(old, new, {gate.STATE, gate.STATUS}, False)
                new["items"][key] = {"state": "BLOCKED", "blocker": "fixture", "evidence": []}
                gate.check_phase(old, new, {gate.STATE, gate.STATUS}, False)

    def test_deferred_paths_are_blocked_but_standalone_files_allowed(self):
        for phase in ("FOUNDATION", "RC", "STABLE"):
            old = self.phase_state(phase)
            for path in gate.INDUSTRIAL_PATHS:
                for candidate in (path, path.upper() + "/demo.cpp"):
                    with self.subTest(phase=phase, path=candidate):
                        with self.assertRaisesRegex(gate.GateError, "Industrial implementation path deferred"):
                            gate.check_phase(old, old, {candidate, gate.STATUS}, False)
            gate.check_phase(old, old, {"src/TJRA.Viewer/TransferFiles.cpp", gate.STATUS}, False)
            gate.check_phase(old, old, {"src/TJRA.Adaptive/Performance.cpp", gate.STATUS}, False)

    def test_industrial_entry_cannot_include_deferred_progress_or_product(self):
        old = self.phase_state("STABLE", self.standalone)
        new = self.phase_state("INDUSTRIAL", self.standalone)
        new["items"]["REQ-062"] = {"state": "IMPLEMENTED", "evidence": [{}]}
        with self.assertRaisesRegex(gate.GateError, "Industrial requirement deferred"):
            gate.check_phase(old, new, {gate.STATE, gate.STATUS}, True)
        new = self.phase_state("INDUSTRIAL", self.standalone)
        with self.assertRaisesRegex(gate.GateError, "Industrial implementation path deferred"):
            gate.check_phase(old, new, {gate.STATE, gate.STATUS, "src/TJRA.Integration/provider.cpp"}, True)

    def test_industrial_work_allowed_after_entry(self):
        old = self.phase_state("INDUSTRIAL", self.standalone)
        new = self.phase_state("INDUSTRIAL", self.standalone)
        new["items"]["REQ-062"] = {"state": "IMPLEMENTED", "evidence": [{}]}
        gate.check_phase(old, new, {gate.STATE, gate.STATUS, "src/TJRA.Integration/provider.cpp"}, False)

    def test_integrated_completion_requires_all_requirements(self):
        with self.assertRaisesRegex(gate.GateError, "REQ-062"):
            self.assert_transition("INDUSTRIAL", "INTEGRATED", self.all_ids - {"REQ-062"})
        with self.assertRaisesRegex(gate.GateError, "REQ-071"):
            self.assert_transition("INDUSTRIAL", "INTEGRATED", self.all_ids,
                                   new_accepted=self.all_ids - {"REQ-071"})
        self.assert_transition("INDUSTRIAL", "INTEGRATED", self.all_ids)


if __name__ == "__main__":
    unittest.main()
