"""TJRA Native review metadata gate. Trusted execution must come from an approved revision."""
import argparse
import datetime as dt
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
RECORD = ".tjra/review.json"
STATE = ".tjra/requirements.json"
STATUS = "docs/STATUS.md"
CANONICAL = (
    "AGENTS.md", "CLAUDE.md", ".agents/rules/native-development.md",
    "docs/01_PRODUCT_PLAN.md", "docs/02_ARCHITECTURE.md",
    "docs/03_PRODUCT_INTEGRATION.md", "docs/04_VALIDATION_RELEASE.md",
    "docs/05_REQUIREMENTS_TRACEABILITY.md", "docs/DEVELOPMENT_GATE.md",
)
READ_REQUIRED = CANONICAL + (STATUS,)
ACK = "REVIEWED_ALL_REQUIRED_DOCS"
BOOTSTRAP_ROOT = "a5afda0ea66cfac1496e91a9c9db2f4d17d218da"
BOOTSTRAP_FILES = set(READ_REQUIRED) | {
    RECORD, "README.md", ".gitattributes", ".gitignore",
    "tools/native_review.py", "tests/test_native_review.py",
    ".githooks/pre-commit", ".github/workflows/native-design-gate.yml",
}
PHASES = ("BOOTSTRAP", "PHASE_0", "FOUNDATION", "SECURE_LAN",
          "WINDOWS_SESSION", "DIRECTORY_P2P", "PRODUCT_UX",
          "PACKAGE_UPDATE", "RC", "STABLE", "INDUSTRIAL", "INTEGRATED")
INDUSTRIAL_REQUIREMENTS = {"REQ-060", "REQ-061", "REQ-062", "REQ-063"}
INDUSTRIAL_PATHS = ("src/tjra.integration", "src/tjra.adaptive/inspection",
                    "tests/filetransferintegration", "tests/inspectionintegration",
                    "installer/filetransfer", "tools/filetransfer", "experiments/filetransfer")
EXIT_REQUIREMENTS = {
    "BOOTSTRAP": {"REQ-005"},
    "PHASE_0": {"REQ-001", "REQ-002"},
    "FOUNDATION": {"REQ-003", "REQ-004", "REQ-010"},
    "SECURE_LAN": {"REQ-011", "REQ-014", "REQ-023", "REQ-030",
                   "REQ-040", "REQ-041", "REQ-042", "REQ-043", "REQ-045"},
    "WINDOWS_SESSION": {"REQ-012", "REQ-013", "REQ-020", "REQ-021", "REQ-022", "REQ-044"},
    "DIRECTORY_P2P": {"REQ-031", "REQ-032", "REQ-033"},
    "PRODUCT_UX": {"REQ-034", "REQ-035", "REQ-036", "REQ-050", "REQ-051", "REQ-052"},
    "PACKAGE_UPDATE": {"REQ-064", "REQ-070"},
    "RC": {"REQ-071", "REQ-072", "REQ-073"},
    "INDUSTRIAL": INDUSTRIAL_REQUIREMENTS,
}
STATES = ("PLANNED", "IMPLEMENTED", "BUILD_PASS", "TEST_PASS",
          "REVIEW_PASS", "ACCEPTED", "BLOCKED")
EVIDENCE_TYPES = {"implementation", "build", "test", "review", "acceptance"}


class GateError(Exception):
    pass


def require(condition, message):
    if not condition:
        raise GateError(message)


def git(*args, check=True):
    # Do not interpret candidate files as scripts, external diff drivers or
    # replacement Git objects. A trusted caller supplies a clean Git environment.
    env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
    # The pre-commit hook must inspect the actual index (including an alternate index).
    if os.environ.get("GIT_INDEX_FILE"):
        env["GIT_INDEX_FILE"] = os.environ["GIT_INDEX_FILE"]
    env.update(GIT_NO_REPLACE_OBJECTS="1", GIT_NO_LAZY_FETCH="1",
               GIT_TERMINAL_PROMPT="0", GIT_CONFIG_NOSYSTEM="1",
               GIT_CONFIG_GLOBAL=os.devnull)
    p = subprocess.run(["git", "-C", str(ROOT), *args], stdout=subprocess.PIPE,
                       stderr=subprocess.PIPE, stdin=subprocess.DEVNULL, env=env)
    if check and p.returncode:
        raise GateError("git failed: " + p.stderr.decode("utf-8", "replace").strip())
    return p


def gittext(*args):
    return git(*args).stdout.decode("utf-8").strip()


def sha(data):
    return hashlib.sha256(data).hexdigest()


def oid(value, length=40):
    return isinstance(value, str) and re.fullmatch("[0-9a-f]{%d}" % length, value) is not None


def resolve(ref):
    require(isinstance(ref, str) and ref and not ref.startswith("-"), "invalid revision")
    value = gittext("rev-parse", "--verify", "--end-of-options", ref + "^{commit}")
    require(oid(value), "unsupported commit identity")
    return value


def head():
    return resolve("HEAD")


def parents(rev):
    return gittext("rev-list", "--parents", "-n", "1", rev).split()[1:]


def ancestor(old, new):
    return git("merge-base", "--is-ancestor", old, new, check=False).returncode == 0


def names(*args):
    return {s.decode("utf-8") for s in git(*args).stdout.split(b"\0") if s}


def safe_path(path):
    require(isinstance(path, str) and path and "\\" not in path and
            not any(ord(c) < 32 or c in '*?[]:' for c in path), "invalid scope path")
    p = PurePosixPath(path)
    require(not p.is_absolute() and str(p) == path and
            all(x not in (".", "..", ".git") for x in p.parts), "invalid scope path")
    return path


def content(path, view="worktree"):
    safe_path(path)
    if view == "worktree":
        p = ROOT / path
        require(p.is_file() and not p.is_symlink() and
                p.resolve().is_relative_to(ROOT.resolve()), "invalid file: " + path)
        return p.read_bytes()
    if view == "staged":
        entry = git("ls-files", "--stage", "-z", "--", path).stdout.split(b"\0")
        require(len(entry) == 2 and entry[0].startswith((b"100644 ", b"100755 ")) and
                entry[0].split(b"\t", 1)[0].endswith(b" 0"), "invalid index file: " + path)
        return git("cat-file", "blob", ":" + path).stdout
    entry = git("ls-tree", "-z", view, "--", path).stdout.split(b"\0")
    require(len(entry) == 2 and entry[0].startswith((b"100644 blob ", b"100755 blob ")),
            "missing/non-regular committed file: " + path)
    return git("cat-file", "blob", view + ":" + path).stdout


def hashes(view="worktree"):
    return {p: sha(content(p, view)) for p in CANONICAL}


def json_data(path, view):
    try:
        data = json.loads(content(path, view))
    except (ValueError, UnicodeError) as exc:
        raise GateError("invalid JSON: " + path) from exc
    require(isinstance(data, dict), "JSON object required: " + path)
    return data


def nonempty(value, label):
    require(isinstance(value, str) and bool(value.strip()), "missing " + label)


def strings(values, label):
    require(isinstance(values, list) and values, "missing " + label)
    for value in values:
        nonempty(value, label)
    require(len(set(values)) == len(values), "duplicate " + label)


def ids(view):
    found = re.findall(r"^\| (REQ-\d{3}) \|", content(CANONICAL[-2], view).decode("utf-8"), re.M)
    require(found and len(found) == len(set(found)), "invalid requirement catalog")
    return set(found)


def state(view):
    data = json_data(STATE, view)
    require(data.get("schema") == 1 and data.get("phase") in PHASES, "invalid phase/state schema")
    items = data.get("items")
    require(isinstance(items, dict) and set(items) == ids(view), "requirement state/catalog mismatch")
    for key, item in items.items():
        require(isinstance(item, dict) and item.get("state") in STATES, "invalid state: " + key)
        ev = item.get("evidence")
        require(isinstance(ev, list), "missing evidence list: " + key)
        kinds = set()
        identities = set()
        for e in ev:
            require(isinstance(e, dict) and e.get("type") in EVIDENCE_TYPES and
                    oid(e.get("commit")) and oid(e.get("sha256"), 64), "invalid evidence identity: " + key)
            require(e.get("result") in ("PASS", "FAIL", "SKIP", "NOT_RUN"), "invalid evidence result")
            for field in ("run_id", "source", "test_id", "environment"):
                nonempty(e.get(field), field)
            identity = (e["type"], e["test_id"], e["environment"])
            require(identity not in identities, "duplicate active evidence: " + key)
            identities.add(identity)
            if e["result"] == "PASS":
                kinds.add(e["type"])
        required = {"IMPLEMENTED": "implementation", "BUILD_PASS": "build",
                    "TEST_PASS": "test", "REVIEW_PASS": "review", "ACCEPTED": "acceptance"}
        if item["state"] in required:
            require(required[item["state"]] in kinds, "state lacks claimed evidence: " + key)
        if item["state"] == "ACCEPTED":
            require({"test", "review", "acceptance"} <= kinds,
                    "ACCEPTED lacks test/review/acceptance evidence: " + key)
            require(all(e["result"] == "PASS" for e in ev),
                    "ACCEPTED contains unresolved active non-PASS evidence: " + key)
        if item["state"] == "BLOCKED":
            nonempty(item.get("blocker"), "blocker")
    return data


def protected(path):
    p = PurePosixPath(path)
    return (path.casefold() in {p.casefold() for p in CANONICAL} or path.casefold() in {
        "readme.md", ".gitattributes", ".gitignore", ".gitmodules",
        "tools/native_review.py", "tests/test_native_review.py", "codeowners",
    } or p.name.casefold() in {"agents.md", "claude.md", "codeowners"} or
        any(part.casefold() in {".agents", ".claude"} for part in p.parts) or
        path.casefold().startswith((".github/", ".githooks/",
                                    "docs/adr/", "docs/adr-")))


def changed_paths(base, target):
    return names("diff", "--no-ext-diff", "--no-textconv", "--no-renames",
                 "--ignore-submodules=none", "--name-only", "-z", base, target)


def read_record(view, parent):
    r = json_data(RECORD, view)
    require(r.get("schema") == 2 and r.get("kind") in ("development", "policy"), "review schema/kind")
    require(r.get("acknowledgement") == ACK, "explicit acknowledgement required")
    require(r.get("baseline_commit") == parent, "review must bind the exact parent HEAD")
    require(r.get("documents_sha256") == hashes(view), "reviewed document hashes differ")
    require(r.get("status_before_sha256") == sha(content(STATUS, parent)), "stale STATUS baseline")
    content(STATUS, view)
    for field in ("session_id", "recorded_at_utc", "reviewed_by", "task",
                  "review_note", "design_constraints", "uncertainties", "design_revision"):
        nonempty(r.get(field), field)
    try:
        require(str(uuid.UUID(r["session_id"])) == r["session_id"],
                "review UUID must be canonical lowercase")
        when = dt.datetime.fromisoformat(r["recorded_at_utc"].replace("Z", "+00:00"))
        require(when.utcoffset() == dt.timedelta(0), "UTC required")
    except (ValueError, TypeError) as exc:
        raise GateError("invalid review identity/time") from exc
    revision = re.search(r"^Policy revision: ([0-9]+\.[0-9]+)$",
                         content("docs/DEVELOPMENT_GATE.md", view).decode("utf-8"), re.M)
    require(revision and r["design_revision"] == revision.group(1), "wrong policy revision")
    for field in ("scope", "allowed_paths", "planned_tests"):
        strings(r.get(field), field)
    for path in r["allowed_paths"]:
        safe_path(path)
    # Existing requirements are authoritative. New IDs require a policy change.
    require(set(r["scope"]) <= ids(view), "unknown requirement ID")
    if r["kind"] == "development":
        require(set(r["scope"]) <= ids(parent), "scope not in approved catalog")
    return r


def previous_state(parent):
    # Only the original design-only root may lack schema-1 requirement state.
    if git("cat-file", "-e", parent + ":" + STATE, check=False).returncode:
        require(parent == BOOTSTRAP_ROOT and not parents(parent) and
                names("ls-tree", "-r", "--name-only", "-z", parent) == BOOTSTRAP_FILES,
                "missing parent requirements state")
        return {"phase": "BOOTSTRAP", "items": {}}
    return state(parent)


def before_industrial(phase):
    return PHASES.index(phase) < PHASES.index("INDUSTRIAL")


def industrial_path(path):
    value = path.casefold()
    return any(value == root or value.startswith(root + "/") for root in INDUSTRIAL_PATHS)


def check_phase(old, new, substantive, policy):
    before, after = old["phase"], new["phase"]
    if before_industrial(before):
        # Even the phase-entry proposal cannot advance deferred work or add product files.
        for items in (old["items"], new["items"]):
            for key in INDUSTRIAL_REQUIREMENTS:
                item = items.get(key)
                if item is not None:
                    require(item["state"] in {"PLANNED", "BLOCKED"} and not item["evidence"],
                            "Industrial requirement deferred until approved INDUSTRIAL entry: " + key)
        require(not any(industrial_path(p) for p in substantive),
                "Industrial implementation path deferred until approved INDUSTRIAL entry")
    if before != after:
        require(policy and PHASES.index(after) == PHASES.index(before) + 1,
                "phase transition must be consecutive and separately approved")
        for phase in PHASES[:PHASES.index(after)]:
            for key in EXIT_REQUIREMENTS.get(phase, ()):
                require(old["items"].get(key, {}).get("state") == "ACCEPTED" and
                        new["items"].get(key, {}).get("state") == "ACCEPTED",
                        "cumulative phase prerequisite not accepted in both states: " + key)
    if policy:
        require(all(protected(p) or p in {STATE, STATUS} for p in substantive),
                "policy proposal must not contain product or experiment changes")
    elif before == "BOOTSTRAP":
        require(substantive <= {STATUS, STATE}, "BOOTSTRAP blocks product and experiment changes")
    elif before == "PHASE_0":
        allowed = ("vendor/", "experiments/", "dependencies/", "tools/benchmark/", "docs/evidence/")
        require(all(p in {STATUS, STATE} or p.startswith(allowed) for p in substantive),
                "Phase 0 allows isolated upstream/benchmark/experiment evidence only")


def validate_change(parent, view, changed, proposal=False, approved=False):
    substantive = changed - {RECORD}
    require(substantive, "review-only or empty development commit not permitted")
    require(RECORD in changed and STATUS in substantive, "fresh review and STATUS update required")
    r = read_record(view, parent)
    old_record = json_data(RECORD, parent)
    require(r["session_id"] != old_record.get("session_id"), "review session reused")
    require(set(r["allowed_paths"]) == substantive, "actual changes differ from declared exact paths")
    old, new = previous_state(parent), state(view)
    state_changes = {k for k in set(old["items"]) | set(new["items"])
                     if old["items"].get(k) != new["items"].get(k)}
    require(state_changes <= set(r["scope"]), "changed requirement outside review scope")
    # Evidence is only structurally checked here. Accepted state is an approval boundary.
    for k in state_changes & set(new["items"]):
        for e in new["items"][k]["evidence"]:
            require(ancestor(e["commit"], parent), "evidence not tied to a prior reachable commit")
    # Invalidate affected accepted requirements during ordinary repair; never
    # auto-promote an acceptance or replace its evidence without approval.
    content_changes = {p for p in substantive - {STATE, STATUS}
                       if not protected(p) and not p.startswith("docs/evidence/")}
    if content_changes:
        if before_industrial(old["phase"]):
            require(not (set(r["scope"]) & INDUSTRIAL_REQUIREMENTS),
                    "Industrial implementation scope deferred until approved INDUSTRIAL entry")
        for k in r["scope"]:
            if old["items"].get(k, {}).get("state") == "ACCEPTED":
                item = new["items"].get(k, {})
                require(item.get("state") in {"PLANNED", "BLOCKED"} and not item.get("evidence"),
                        "affected ACCEPTED requirement must be invalidated: " + k)
    acceptance_change = any(
        new["items"].get(k, {}).get("state") == "ACCEPTED" for k in state_changes)
    policy = (any(protected(p) for p in substantive) or old["phase"] != new["phase"]
              or acceptance_change)
    require((r["kind"] == "policy") == policy, "incorrect review classification")
    if policy:
        require(proposal or approved, "protected change needs independent exact-head approval")
        require(any(p.startswith(("docs/ADR-", "docs/adr/")) and p.endswith(".md")
                    for p in substantive), "policy proposal requires changed ADR")
    check_phase(old, new, substantive, policy)
    return policy


def range_check(base, target, proposal=False, approved_head=None):
    require(base != target and ancestor(base, target), "base must be a strict ancestor")
    require(not proposal or approved_head is None, "proposal and approval are exclusive")
    if approved_head is not None:
        require(oid(approved_head) and approved_head == target, "approval must bind exact candidate HEAD")
    commits = gittext("rev-list", "--reverse", "--ancestry-path", base + ".." + target).split()
    last = base
    policy = False
    sessions = set()
    for past in gittext("log", "--format=%H", "--full-history", base, "--", RECORD).split():
        sid = json_data(RECORD, past).get("session_id")
        if sid:
            sessions.add(str(uuid.UUID(sid)))
    for commit in commits:
        require(parents(commit) == [last], "feature history must be linear and based on exact base")
        changes = changed_paths(last, commit)
        sid = json_data(RECORD, commit).get("session_id")
        require(isinstance(sid, str) and str(uuid.UUID(sid)) == sid and sid not in sessions,
                "review session invalid or already used in history")
        sessions.add(sid)
        git("diff", "--check", "--no-ext-diff", "--no-textconv", last, commit)
        policy |= validate_change(last, commit, changes, proposal, approved_head is not None)
        last = commit
    require(last == target, "incomplete range")
    if policy:
        require(len(commits) == 1, "policy changes require a dedicated single-commit PR")
    elif approved_head is not None:
        raise GateError("ordinary development does not need policy approval")
    return policy


def verify_merge(base, feature, merge):
    require(parents(merge) == [base, feature], "merge parents do not match event base/head")
    require(ancestor(base, feature), "feature must be up to date with base")
    require(gittext("rev-parse", merge + "^{tree}") == gittext("rev-parse", feature + "^{tree}"),
            "merge tree differs from reviewed up-to-date feature tree")


def show():
    for path in READ_REQUIRED:
        b = content(path)
        print("\n" + "=" * 72 + "\n" + path + " SHA256=" + sha(b))
        print(b.decode("utf-8"))
    print("READ_REQUIRED_DISPLAYED; no acknowledgement was recorded.")


def record(args):
    require(args.ack == ACK, "explicit acknowledgement after actual reading required")
    for path in READ_REQUIRED:
        content(path)
    parent = head()
    revision = re.search(r"^Policy revision: ([0-9]+\.[0-9]+)$",
                         content("docs/DEVELOPMENT_GATE.md").decode("utf-8"), re.M)
    require(revision is not None, "policy revision missing")
    data = {
        "schema": 2, "kind": args.kind, "session_id": str(uuid.uuid4()),
        "recorded_at_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "baseline_commit": parent, "reviewed_by": args.reviewed_by,
        "task": args.task, "scope": args.scope, "review_note": args.review_note,
        "planned_tests": args.test, "acknowledgement": ACK,
        "documents_sha256": hashes(), "status_before_sha256": sha(content(STATUS, parent)),
        "design_revision": revision.group(1), "design_constraints": args.constraints,
        "uncertainties": args.uncertainties, "allowed_paths": sorted(args.path),
    }
    for f in ("reviewed_by", "task", "review_note", "design_constraints", "uncertainties"):
        nonempty(data[f], f)
    for f in ("scope", "planned_tests", "allowed_paths"):
        strings(data[f], f)
    require(set(data["scope"]) <= ids("worktree"), "unknown requirement ID")
    for path in data["allowed_paths"]:
        safe_path(path)
    p = ROOT / RECORD
    temp = p.with_suffix(".tmp")
    require(not p.is_symlink() and not temp.exists() and not temp.is_symlink(), "invalid review record path")
    with temp.open("x", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(data, ensure_ascii=False, indent=2, sort_keys=True) + "\n")
    temp.replace(p)
    print("REVIEW_RECORDED " + data["session_id"] + " baseline=" + parent)


def check(args):
    current = head()
    if args.base:
        base, target = resolve(args.base), resolve(args.head or current)
        if args.merge:
            verify_merge(base, target, resolve(args.merge))
        policy = range_check(base, target, args.proposal, args.approved_head)
    elif args.integration:
        require(not args.head and not args.merge, "integration options conflict")
        base, merge = resolve(args.integration), current
        pp = parents(merge)
        require(len(pp) == 2, "integration requires merge commit; direct/squash/rebase push prohibited")
        verify_merge(base, pp[1], merge)
        policy = range_check(base, pp[1], args.proposal, args.approved_head)
    else:
        require(not args.head and not args.merge and not args.approved_head, "range options require base")
        if args.staged:
            view = "staged"
            changes = names("diff", "--cached", "--no-renames", "--ignore-submodules=none", "--name-only", "-z", current)
        else:
            view = "worktree"
            changes = names("diff", "--no-renames", "--ignore-submodules=none", "--name-only", "-z", current)
            changes |= names("ls-files", "--others", "--exclude-standard", "-z")
        policy = validate_change(current, view, changes, args.proposal)
    if policy and args.proposal:
        print("NATIVE_POLICY_PROPOSAL_PASS (candidate only; external approval still required)")
    else:
        print("NATIVE_DESIGN_GATE_PASS (metadata only; trusted execution and real evidence required)")


def main():
    global ROOT
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--repo", type=Path, help="Explicit repository for externally trusted validator")
    sub = p.add_subparsers(dest="cmd", required=True)
    sub.add_parser("show")
    r = sub.add_parser("record")
    for flag in ("reviewed-by", "task", "review-note", "constraints", "uncertainties", "ack"):
        r.add_argument("--" + flag, required=True)
    for flag in ("scope", "path", "test"):
        r.add_argument("--" + flag, action="append", required=True)
    r.add_argument("--kind", choices=("development", "policy"), default="development")
    c = sub.add_parser("check")
    group = c.add_mutually_exclusive_group()
    group.add_argument("--staged", action="store_true")
    group.add_argument("--base")
    group.add_argument("--integration")
    c.add_argument("--head")
    c.add_argument("--merge")
    auth = c.add_mutually_exclusive_group()
    auth.add_argument("--proposal", action="store_true")
    auth.add_argument("--approved-head", help="Exact approval supplied ONLY by independent trusted operator")
    args = p.parse_args()
    if args.repo:
        ROOT = args.repo.resolve()
    try:
        if args.cmd == "show":
            show()
        elif args.cmd == "record":
            record(args)
        else:
            check(args)
    except (GateError, OSError, UnicodeError, ValueError, KeyError, TypeError) as e:
        print("NATIVE_DESIGN_GATE_FAIL: " + str(e), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
