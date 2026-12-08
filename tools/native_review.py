"""Design review record and integrity gate. Python 3.8+, standard library only."""
import argparse
import datetime as dt
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[1]
RECORD = ".tjra/review.json"
CANONICAL = (
    "AGENTS.md", "CLAUDE.md", ".agents/rules/native-development.md",
    "docs/01_PRODUCT_PLAN.md", "docs/02_ARCHITECTURE.md",
    "docs/03_PRODUCT_INTEGRATION.md", "docs/04_VALIDATION_RELEASE.md",
    "docs/05_REQUIREMENTS_TRACEABILITY.md", "docs/DEVELOPMENT_GATE.md",
)
READ_REQUIRED = CANONICAL + ("docs/STATUS.md",)
ACK = "REVIEWED_ALL_REQUIRED_DOCS"
BOOTSTRAP_FILES = set(READ_REQUIRED) | {
    RECORD, "README.md", ".gitattributes", ".gitignore",
    "tools/native_review.py", "tests/test_native_review.py",
    ".githooks/pre-commit", ".github/workflows/native-design-gate.yml",
}

class GateError(Exception):
    pass

def git(*args, check=True):
    p = subprocess.run(["git", "-C", str(ROOT), *args], stdout=subprocess.PIPE,
                       stderr=subprocess.PIPE, stdin=subprocess.DEVNULL)
    if check and p.returncode:
        raise GateError("git failed: " + p.stderr.decode("utf-8", "replace").strip())
    return p

def gittext(*args):
    return git(*args).stdout.decode("utf-8").strip()

def content(path, view="worktree"):
    if view == "worktree":
        try:
            p = ROOT / path
            if not p.is_file() or p.is_symlink():
                raise GateError("missing or invalid required file: " + path)
            return p.read_bytes()
        except OSError as e:
            raise GateError(str(e)) from e
    ref = ":" + path if view == "staged" else "HEAD:" + path
    return git("show", ref).stdout

def hashes(view="worktree"):
    return {p: hashlib.sha256(content(p, view)).hexdigest() for p in CANONICAL}

def names(*args):
    return set(s.decode("utf-8") for s in git(*args).stdout.split(b"\0") if s)

def head():
    return gittext("rev-parse", "--verify", "HEAD")

def nonempty(value, label):
    if not isinstance(value, str) or not value.strip():
        raise GateError("missing " + label)

def ancestor(old, new):
    return git("merge-base", "--is-ancestor", old, new, check=False).returncode == 0

def read_record(view):
    try:
        data = json.loads(content(RECORD, view))
    except (ValueError, OSError) as e:
        raise GateError("invalid review record: " + str(e)) from e
    if not isinstance(data, dict):
        raise GateError("review record is not an object")
    if data.get("schema") != 1 or data.get("kind") not in ("development", "bootstrap"):
        raise GateError("invalid review schema/kind")
    for key in ("session_id", "recorded_at_utc", "reviewed_by", "task", "review_note"):
        nonempty(data.get(key), key)
    try:
        uuid.UUID(data["session_id"])
        when = dt.datetime.fromisoformat(data["recorded_at_utc"].replace("Z", "+00:00"))
        if when.tzinfo is None or when.utcoffset() != dt.timedelta(0):
            raise ValueError("UTC timestamp required")
    except (ValueError, TypeError) as e:
        raise GateError("invalid review identity/time: " + str(e)) from e
    for key in ("scope", "planned_tests"):
        values = data.get(key)
        if not isinstance(values, list) or not values:
            raise GateError("missing " + key)
        for value in values:
            nonempty(value, key)
    if data.get("documents_sha256") != hashes(view):
        raise GateError("document hashes differ; read all current documents and record again")
    # STATUS is mandatory reading but deliberately not hash-locked.
    content("docs/STATUS.md", view)
    return data

def show():
    for path in READ_REQUIRED:
        b = content(path)
        print("\n" + "=" * 72)
        print(path + "  SHA256=" + hashlib.sha256(b).hexdigest())
        print(b.decode("utf-8"))
    print("READ_REQUIRED_DISPLAYED; no acknowledgement was recorded.")

def record(args):
    if args.ack != ACK:
        raise GateError("explicit acknowledgement after actual reading required")
    for field in ("reviewed_by", "task", "review_note"):
        nonempty(getattr(args, field), field)
    for value in args.scope + args.test:
        nonempty(value, "scope/test")
    for path in READ_REQUIRED:
        content(path)
    data = {
        "schema": 1, "kind": "development", "session_id": str(uuid.uuid4()),
        "recorded_at_utc": dt.datetime.now(dt.timezone.utc).isoformat(),
        "baseline_commit": head(), "reviewed_by": args.reviewed_by,
        "task": args.task, "scope": args.scope, "review_note": args.review_note,
        "planned_tests": args.test, "acknowledgement": ACK,
        "documents_sha256": hashes(),
    }
    p = ROOT / RECORD
    p.parent.mkdir(parents=True, exist_ok=True)
    if p.is_symlink():
        raise GateError("refusing symlink review record")
    temp = p.with_suffix(".tmp")
    if temp.exists() or temp.is_symlink():
        raise GateError("review temp already exists")
    with temp.open("x", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps(data, ensure_ascii=False, indent=2, sort_keys=True) + "\n")
    temp.replace(p)
    print("REVIEW_RECORDED " + data["session_id"] + " baseline=" + data["baseline_commit"])

def check(args):
    view = "staged" if args.staged else "head" if args.base else "worktree"
    r = read_record(view)
    current = head()
    parents = gittext("rev-list", "--parents", "-n", "1", current).split()
    if args.staged:
        changed = names("diff", "--cached", "--name-only", "-z", "HEAD")
    elif args.base:
        base = gittext("rev-parse", "--verify", args.base)
        base_type = gittext("cat-file", "-t", base)
        if base_type == "tree":
            empty = git("hash-object", "-t", "tree", "--stdin").stdout.decode().strip()
            if base != empty:
                raise GateError("only empty tree may be used as non-commit base")
        elif base_type != "commit" or not ancestor(base, current):
            raise GateError("comparison base must be an ancestor commit or empty tree")
        changed = names("diff", "--name-only", "-z", base, current)
        git("diff", "--check", base, current)
    else:
        changed = names("diff", "--name-only", "-z", "HEAD")
        changed |= names("ls-files", "--others", "--exclude-standard", "-z")
    substantive = changed - {RECORD}
    if r["kind"] == "bootstrap":
        if len(parents) != 1 or args.staged or (not args.base and changed):
            raise GateError("bootstrap acknowledgement cannot authorize further changes")
        tracked = names("ls-tree", "-r", "--name-only", "-z", current)
        if tracked != BOOTSTRAP_FILES or r.get("baseline_commit") is not None:
            raise GateError("bootstrap is only valid for the exact design-only root tree")
        if r.get("acknowledgement") != "DESIGN_BOOTSTRAP_ONLY":
            raise GateError("invalid bootstrap marker")
        print("NATIVE_DESIGN_GATE_PASS (bootstrap only; no product acceptance)")
        return
    if r.get("acknowledgement") != ACK:
        raise GateError("invalid development acknowledgement")
    baseline = r.get("baseline_commit")
    if not isinstance(baseline, str) or len(baseline) != 40 or any(c not in "0123456789abcdef" for c in baseline):
        raise GateError("invalid baseline commit")
    if not ancestor(baseline, current):
        raise GateError("record baseline is not an ancestor of current HEAD")
    if substantive and (args.staged or args.base) and RECORD not in changed:
        raise GateError("fresh staged/committed review record required for changes")
    if args.staged and substantive and baseline != current:
        raise GateError("refresh review against current HEAD before commit")
    if args.base and substantive:
        if baseline == current:
            raise GateError("record baseline cannot be the resulting commit")
        if base_type == "commit" and not ancestor(base, baseline):
            raise GateError("review baseline is older than comparison base")
    print("NATIVE_DESIGN_GATE_PASS (record and hashes only)")

def main():
    p = argparse.ArgumentParser(description=__doc__)
    sub = p.add_subparsers(dest="cmd", required=True)
    sub.add_parser("show")
    r = sub.add_parser("record")
    r.add_argument("--reviewed-by", required=True)
    r.add_argument("--task", required=True)
    r.add_argument("--scope", action="append", required=True)
    r.add_argument("--review-note", required=True)
    r.add_argument("--test", action="append", required=True)
    r.add_argument("--ack", required=True)
    c = sub.add_parser("check")
    group = c.add_mutually_exclusive_group()
    group.add_argument("--staged", action="store_true")
    group.add_argument("--base")
    args = p.parse_args()
    try:
        if args.cmd == "show":
            show()
        elif args.cmd == "record":
            record(args)
        else:
            check(args)
    except (GateError, OSError, UnicodeError) as e:
        print("NATIVE_DESIGN_GATE_FAIL: " + str(e), file=sys.stderr)
        return 1
    return 0

if __name__ == "__main__":
    sys.exit(main())
