#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-2.0-or-later
# Fixed, reviewed Ubuntu Directory deployment. No configuration or enrollment
# state changes, no remote package downloads, no firewall/SSH/certificate edits.
set -Eeuo pipefail
umask 077
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
[[ $EUID == 0 ]] || { echo 'Root via existing sudo required' >&2; exit 2; }
fail() { echo "$*" >&2; exit 2; }
base=/opt/tjra-directory
releases=$base/releases
current=$base/current
envfile=/etc/tjra-directory/directory.env
state_dir=/var/lib/tjra-directory
state=$state_dir/enrollment.json
unit=tjra-directory.service
previous=$base/.manager-previous
pending=$base/.manager-pending
for cmd in flock python3 curl systemctl runuser sha256sum stat find readlink; do command -v "$cmd" >/dev/null; done
case "$(uname -m)" in x86_64) rid=linux-x64;; aarch64) rid=linux-arm64;; *) fail 'Unsupported host architecture';; esac
isrev() { [[ $1 =~ ^[a-f0-9]{40}$ ]]; }
isrootdir() { [[ -d $1 && ! -L $1 && $(stat -c '%u' "$1") == 0 ]] && [[ -z $(find "$1" -maxdepth 0 -perm /022 -print -quit) ]]; }
isrootfile() { [[ -f $1 && ! -L $1 && $(stat -c '%u:%g:%a' "$1") == 0:0:600 ]]; }
isrootdir "$base" && isrootdir "$releases" && [[ -L $current && $(stat -c '%u' "$current") == 0 ]] || fail 'Unexpected release layout; no change'
isrootfile "$envfile" || fail 'Unexpected protected environment file; no change'
[[ -d $state_dir && ! -L $state_dir && $(stat -c '%U:%G:%a' "$state_dir") == tjra-directory:tjra-directory:700 ]] || fail 'Unexpected enrollment state directory'
[[ -f $state && ! -L $state && $(stat -c '%U:%G:%a' "$state") == tjra-directory:tjra-directory:600 ]] || fail 'Missing or unsafe enrollment state; never reset it'
[[ $(systemctl show -p User --value "$unit") == tjra-directory &&
   $(systemctl show -p WorkingDirectory --value "$unit") == "$current" &&
   $(systemctl show -p ExecStart --value "$unit") == *"path=$current/TJ.RemoteAccess.Directory ;"* ]] || fail 'Unexpected systemd service configuration'
# Existing enrollment must already be enabled. Never edit the environment.
python3 - "$envfile" "$state" <<'PY'
import pathlib,re,sys
text=pathlib.Path(sys.argv[1]).read_text()
for key,want in (('Directory__EnrollmentStatePath',sys.argv[2]),('Directory__AllowOpenRegistration','false')):
    rows=re.findall(r'(?m)^[ \t]*'+re.escape(key)+r'[ \t]*=([^\r\n]*)',text)
    if len(rows)!=1 or rows[0].strip().strip('"\'')!=want:
        raise SystemExit('Unexpected enrollment configuration: '+key)
PY
exec 9>/run/lock/tjra-directory-upgrade.lock
flock -n 9 || fail 'Another Directory update is active'
resolve_current() {
    local real
    real=$(readlink -f "$current")
    [[ $real == "$releases/"* ]] || fail 'Current release escapes releases'
    local rev
    rev=$(basename "$real")
    isrev "$rev" && [[ $real == "$releases/$rev" ]] || fail 'Current revision is not a direct commit directory'
    printf '%s\n' "$rev"
}
verify_payload() {
    local dir=$1
    isrootdir "$dir" || fail 'Unsafe release directory'
    [[ -z $(find "$dir" -xdev \( ! -user root -o -perm /022 -o -type l -o \( ! -type f -a ! -type d \) \) -print -quit) ]] || fail 'Unsafe release ownership or type'
    [[ -x $dir/TJ.RemoteAccess.Directory ]] || fail 'Missing executable'
    python3 - "$dir" "$rid" <<'PY'
import json,pathlib,re,sys
d=pathlib.Path(sys.argv[1])
with (d/'TJ.RemoteAccess.Directory').open('rb') as f: h=f.read(20)
machine=b'\x3e\x00' if sys.argv[2]=='linux-x64' else b'\xb7\x00'
assert h[:6]==b'\x7fELF\x02\x01' and h[18:20]==machine,'ELF architecture mismatch'
assert json.loads((d/'TJ.RemoteAccess.Directory.runtimeconfig.json').read_text())['runtimeOptions']['tfm']=='net10.0','Unsupported runtime'
libs=json.loads((d/'TJ.RemoteAccess.Directory.deps.json').read_text())['libraries']
versions=[k.split('/',1)[1] for k in libs if k.startswith('TJ.RemoteAccess.Directory/')]
assert len(versions)==1,'Missing Directory version'
m=re.fullmatch(r'0\.5\.(\d+)-preview',versions[0])
assert m and int(m.group(1))>=6,'Unsupported enrollment version'
print('VERSION='+versions[0])
PY
    # Validates the existing persistent state without changing registration.
    runuser -u tjra-directory -- "$dir/TJ.RemoteAccess.Directory" --enrollment-admin "$state" list >/dev/null
}
health() {
    systemctl is-active --quiet "$unit" &&
    curl --silent --show-error --fail --noproxy '*' --max-time 5 \
      --connect-to '161.33.174.88:8443:127.0.0.1:8443' \
      'https://161.33.174.88:8443/health' |
      python3 -c 'import json,sys; x=json.load(sys.stdin); assert x.get("status")=="ready" and x.get("relay") is False and x.get("enrollment") is True'
}
retry_health() {
    for i in {1..10}; do
        if health; then return 0; fi
        sleep 2
    done
    return 1
}
read_record() {
    local file=$1
    isrootfile "$file" || fail 'Unexpected transaction record'
    mapfile -t record < "$file"
    [[ ${#record[@]} == 2 ]] && isrev "${record[0]}" && isrev "${record[1]}" &&
      [[ ${record[0]} != "${record[1]}" ]] || fail 'Invalid transaction record'
}
write_record() {
    local file=$1 old=$2 new=$3 tmp
    tmp=$(mktemp "$base/.manager-record.XXXXXXXX")
    printf '%s\n%s\n' "$old" "$new" > "$tmp"
    chmod 0600 "$tmp"
    mv -Tf -- "$tmp" "$file"
}
switch_to() {
    local rev=$1
    ln -s -- "$releases/$rev" "$linktmp" &&
        mv -Tf -- "$linktmp" "$current"
}
old=$(resolve_current)
if [[ ${1:-} == inspect && $# == 1 ]]; then
    printf 'CURRENT=%s\nARCH=%s\n' "$old" "$rid"
    verify_payload "$releases/$old"
    if health; then echo 'HEALTH=READY'; else echo 'HEALTH=UNAVAILABLE'; fi
    if [[ -e $previous || -L $previous ]]; then
        read_record "$previous"
        if [[ ${record[1]} == "$old" ]]; then printf 'PREVIOUS=%s\n' "${record[0]}"; fi
    fi
    if [[ -e $pending || -L $pending ]]; then
        read_record "$pending"
        printf 'PENDING=%s:%s\n' "${record[0]}" "${record[1]}"
    fi
    exit 0
fi
mode=${1:-}
[[ $# -ge 2 && $2 == "$old" ]] || fail 'Current revision changed since review; recheck status'
verify_payload "$releases/$old" >/dev/null
stage=
linktmp=$base/.manager-link.$$
changed=0
finished=0
owns_pending=0
recovering_pending=0
finish() {
    local rc=$?
    trap - EXIT
    set +e
    if (( rc != 0 && changed == 1 )); then
        echo 'Switch failed; restoring previous active release' >&2
        rm -f -- "$linktmp"
        if switch_to "$old" && systemctl restart "$unit" && retry_health; then
            echo "ROLLBACK_OK=$old" >&2
            if (( owns_pending == 1 )); then
                if (( recovering_pending == 1 )); then write_record "$pending" "$new" "$old"; else rm -f -- "$pending"; fi
            fi
        else
            echo 'ROLLBACK_FAILED; inspect transaction record and service before any retry' >&2
        fi
    elif (( rc != 0 && owns_pending == 1 && finished == 0 )); then
        if (( recovering_pending == 1 )); then write_record "$pending" "$new" "$old"; else rm -f -- "$pending"; fi
    fi
    rm -f -- "$linktmp"
    if [[ -n $stage && $stage == "$releases/.manager-stage."* ]]; then rm -rf -- "$stage"; fi
    exit "$rc"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP
if [[ $mode == apply && $# == 5 ]]; then
    new=$3; expected=$4; source=$5
    isrev "$new" && [[ $expected =~ ^[a-f0-9]{64}$ && $source =~ ^/tmp/tjra-manager\.[A-Za-z0-9]{8}/artifact\.zip$ ]] || fail 'Invalid deployment arguments'
    [[ ! -e $pending && ! -L $pending ]] || fail 'Unresolved previous transaction; inspect before updating'
    health || fail 'Existing trusted local HTTPS health failed; no change'
    if [[ $new == "$old" ]]; then echo "ALREADY_ACTIVE=$old"; exit 0; fi
    if [[ -e $releases/$new || -L $releases/$new ]]; then fail 'Target release already exists; refusing overwrite'; fi
    stage=$(mktemp -d "$releases/.manager-stage.XXXXXXXX")
    payload=$stage/payload
    mkdir -m 755 "$payload"
    # Copy a regular upload through no-follow directory/file handles into
    # root-owned staging, then verify its digest BEFORE opening ZIP entries.
    python3 - "$source" "$stage/artifact.zip" <<'PY'
import os,stat,sys,shutil
source,dest=sys.argv[1:3]
uid=int(os.environ.get('SUDO_UID','-1'))
assert uid>0,'Expected non-root SSH sudo operator'
fd=os.open(os.path.dirname(source),os.O_RDONLY|os.O_DIRECTORY|os.O_NOFOLLOW)
try:
    d=os.fstat(fd)
    assert d.st_uid==uid and stat.S_IMODE(d.st_mode)==0o700,'Unsafe upload folder'
    f=os.open('artifact.zip',os.O_RDONLY|os.O_NOFOLLOW|os.O_NONBLOCK,dir_fd=fd)
    with os.fdopen(f,'rb') as inp,open(dest,'xb') as out:
        s=os.fstat(inp.fileno())
        assert stat.S_ISREG(s.st_mode) and s.st_uid==uid and 0<s.st_size<=512*1024**2,'Unsafe upload file'
        remain=512*1024**2
        while chunk:=inp.read(65536):
            remain-=len(chunk)
            assert remain>=0,'Upload exceeded limit'
            out.write(chunk)
finally: os.close(fd)
PY
    [[ $(sha256sum -- "$stage/artifact.zip" | cut -d ' ' -f 1) == "$expected" ]] || fail 'Remote SHA-256 mismatch'
    python3 - "$stage/artifact.zip" "$payload" "$rid" <<'PY'
import pathlib,stat,sys,zipfile,shutil
src,dst=map(pathlib.Path,sys.argv[1:3])
rid=sys.argv[3]
seen=set(); total=0
with zipfile.ZipFile(src) as z:
    assert 0<len(z.infolist())<=20000,'Archive entry count'
    for i in z.infolist():
        name=i.filename.rstrip('/')
        parts=name.split('/')
        mode=i.external_attr>>16
        assert parts[0] in ('linux-x64','linux-arm64') and all(p not in ('','.','..') and '\\' not in p and ':' not in p and not any(ord(c)<32 or ord(c)==127 for c in p) for p in parts),'Unsafe ZIP path'
        assert name not in seen and stat.S_IFMT(mode) in (0,stat.S_IFREG,stat.S_IFDIR),'Unexpected ZIP entry'
        seen.add(name); total+=i.file_size
        assert 0<=i.file_size<=256*1024**2 and total<=1024**3,'ZIP expanded size'
        if parts[0]!=rid: continue
        if len(parts)==1:
            assert i.is_dir()
            continue
        out=dst.joinpath(*parts[1:])
        if i.is_dir(): out.mkdir(parents=True,exist_ok=True); continue
        out.parent.mkdir(parents=True,exist_ok=True)
        with z.open(i) as f,out.open('xb') as g: shutil.copyfileobj(f,g)
        out.chmod(0o755 if out.name in ('TJ.RemoteAccess.Directory','createdump') or mode&0o111 else 0o644)
for d in (dst,*[p for p in dst.rglob('*') if p.is_dir()]): d.chmod(0o755)
PY
    printf '%s\n' "$expected" > "$payload/.artifact-sha256"
    chmod 0644 "$payload/.artifact-sha256"
    # Relocate before runuser: root-only staging parents are not traversable.
    # Still no activation or configuration change.
    mv -T -- "$payload" "$releases/$new"
    verify_payload "$releases/$new"
elif [[ $mode == rollback && $# == 3 ]]; then
    if [[ -e $pending || -L $pending ]]; then
        read_record "$pending"
        [[ ${record[1]} == "$old" ]] || fail 'Interrupted transaction does not match active release; inspect manually'
        new=${record[0]}
        recovering_pending=1
    else
        read_record "$previous"
        [[ ${record[1]} == "$old" ]] || fail 'Rollback record does not match active release'
        new=${record[0]}
    fi
    [[ $new == "$3" ]] || fail 'Rollback target changed since review'
    verify_payload "$releases/$new"
else
    fail 'Only inspect, apply or rollback are supported'
fi
# Persist intent before changing current. Abrupt power loss leaves a visible
# pending record; no subsequent update silently overwrites it.
write_record "$pending" "$old" "$new"
owns_pending=1
changed=1
switch_to "$new"
systemctl restart "$unit"
retry_health
write_record "$previous" "$old" "$new"
rm -f -- "$pending"
finished=1
changed=0
printf 'SWITCH_PASS=%s\nPREVIOUS=%s\n' "$new" "$old"
