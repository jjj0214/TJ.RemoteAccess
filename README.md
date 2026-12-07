# TJ.RemoteAccess

**Status: M2 guarded native fork remains development-only; a separate interactive .NET 9 Lab Server/Viewer is available for isolated-PC testing.**

A standalone, GPL-2.0-or-later project intended to evolve into a Windows remote-access product based on **TightVNC 2.8.90 GPL**. It is independently buildable and contains no proprietary product source code.

The native foundation includes a C++17 session-policy core, EngineSessionGate and guarded GPL source transformations. **The native fork has no deployable authenticated Gateway, privileged input agent or service installer.** The separately implemented Lab Server/Viewer uses mutual TLS certificate pinning and a current-user interactive desktop, not the native fork. Never deploy either as a production remote-control service.

See docs/M2_IMPLEMENTATION.md for the Windows Release x64 compile evidence and the outstanding original TightVNC fork acceptance gates.

Windows 개발 PC에서 빌드와 테스트를 진행하려면 docs/M2_WINDOWS_TEST_KO.md를 참고하세요. 파생 Server/Viewer 시험 빌드는 tools/Build-M2Fork.ps1이 원본 GPL ZIP을 검증한 후 별도 작업 폴더에 생성합니다.

Windows M2 progress (2026-11-11): source-only `NativeInputBridge` and Win32 namespace
transformation tests compile/pass, and the derived Server/Viewer compile with MSBuild.
**Neither RFB authentication nor actual screen/input transport has passed runtime QA.**
See `docs/M2_RFB_INTEGRATION_REVIEW.md` and `tools/audit_m2_fork_security.py`
for concrete implementation blockers. The static audit never approves deployment.

## Independent TJ.RemoteAccess preview (Windows x64, isolated test PCs only)

- Product-facing solution: `TJ.RemoteAccess.sln` builds **0.5.22-preview** `TJ.RemoteAccess.Server.exe`,
  `TJ.RemoteAccess.Viewer.exe`, `TJ.RemoteAccess.Setup.exe`, an authenticated
  `TJRA.ControlService` + per-user Agent, and regression tests. It uses its
  own user configuration (`%LOCALAPPDATA%\\TJ.RemoteAccess`) and TCP 15544/
  optional 15545 rather than Lab 15444/15445 or TightVNC 5900.
- Standalone Viewer **Connect (ID or IP)...** automatically distinguishes Server IDs from IP/host input. Direct password TLS uses port 15545:
  no Viewer PFX/certificate needed. The Viewer first probes a self-signed
  Server's SHA-256 fingerprint over TLS WITHOUT sending its password, closes
  the probe, requires explicit verification against the real Server PC,
  then opens a SECOND exact-pinned TLS channel to authenticate. Only a
  successful Server Welcome remembers the endpoint's public SHA pin.
  Changed identities fail closed; 0.5.13 supports optional DPAPI-protected passwords
  in Recent servers (never in plaintext or ordinary Viewer profiles).
  The original certificate/pinned TLS mode and 3-Viewer/1-Controller policy
  remain intact. Server tray > Password access is opt-in and ViewOnly by
  default. Guide: `docs/QUICK_PASSWORD_ACCESS_0_5_2_20261116_KO.md`.
- Windows Server **system tray UI**: live gray/blue/green status icon,
  up to 3 Viewer/controller count, Open/Start/Stop, Client access, Password
  access and explicit Exit. Window X/minimize hides to tray, not disconnects.
  A second launch restores the existing Server rather than duplicating icons.
  Tray menu also allows the local user to opt in/out of service supervision;
  it does not bypass the independent administrator policy.
- Updated `Measure-TJRemoteAccess-Preview.ps1` performs read-only CPU,
  memory, handle/GDI/USER sampling for Server/Viewer/Agent/Service without
  running or reconfiguring remote-access components. Long-running 270 PPM
  and GPU/tact impact acceptance still requires real inspection systems.
- A user-approved visible desktop Server can be supervised by a Windows Service:
  both administrator-owned `desktop-host-policy.json` AND current-user TLS
  certificate-bound `service-host enable --confirm-local-owner` enrollment are
  required. Default is status-only, and a Job object kills the Server if its
  user Agent dies. Winlogon, lock screen, UAC/secure desktop are **denied**.
- **0.5.22-preview compact offline installer:**
  Native Inno Setup 6 produces ONE install EXE (no managed Installer runtime).
  Server/Viewer/Setup are .NET 10 framework-dependent, each apphost searches
  ONLY ../Runtime. Microsoft .NET 10.0.15 Core and WindowsDesktop runtime ZIPs
  are independently SHA-512 authenticated against official release metadata,
  then merged ONCE into the common private Runtime folder (no duplicate hosts).
  Component choices: Server+Setup, Viewer+Setup, Both; GPL corresponding
  source.zip is embedded in the EXE. Per-user install, update/uninstall, and
  LocalAppData TLS/profile preservation are tested in a dedicated Windows
  compact-installer.yml CI job. The separately built GUI installer remains a direct-IP fallback.
  New compact CI requires .NET 10 SDK/Inno Setup 6; the existing local machine
  currently only has SDK 9.0.318, so it validates legacy paths separately.
  Instructions: docs/COMPACT_INSTALLER_0_5_4_20261116_KO.md.
  For ID access, install the Compact package on both PCs. An existing verified
  0.5.6 HTTPS Directory remains compatible; no Directory upgrade is required for LAN access. Server ID requests use
  an identity-bound TLS channel: from 0.5.13 the independently configured ID password
  (minimum six characters) is required if set, otherwise local approval is required. Explicit denial is terminal; no desktop, input
  or file access before authorization. Direct UDP only, no TURN/relay.
  Public IPv4 candidate restrictions remain in force. 0.5.7 adds an opt-in
  same-subnet LAN approval listener: Directory pin, signed discovery reply,
  short-lived one-use Viewer identity ticket and mutual TLS are mandatory.
  The Viewer tries LAN before P2P and never falls back after authentication failure.
  0.5.10 adds NIC-bound retrying discovery, ingress-aware signed replies from UDP 15546,
  LAN-only diagnostics and optional exact LAN IP, and recent authenticated server cards
  with editable aliases, favorites, ID/alias search, card/list views, ID/pin-preserving reconnect and no saved credentials.
  See docs/ID_LAN_RECENT_0_5_10_KO.md and docs/ID_DIRECT_CONNECTION_KO.md.
  0.5.11 adds opt-in cross-subnet private TCP ID routing on the existing approval port (+2),
  explicit RFC1918 source CIDRs, a fresh signed identity challenge before mutual TLS,
  exact private address hints and successful-route reuse. No address scanning, relay,
  or fallback after a malformed/invalid identity response or failed TLS/admission.
  The installer blocks running product processes and optionally cleans verified legacy Lab
  shortcuts and binaries while preserving local settings. See docs/ID_ROUTED_UNIFIED_0_5_11_KO.md.
  0.5.12 adds opt-in Directory registration status, editable recent-server routes,
  and provenance-verified assisted updates for Server/Viewer and Manager.
  See docs/PRESENCE_UPDATE_0_5_12_KO.md.
  0.5.13 adds independent ID password settings and opt-in saved passwords bound to
  the full TLS identity and Windows user. See docs/ID_PASSWORD_SAVED_0_5_13_KO.md.
  0.5.14 reorganizes the desktop UI around connection state, readable status,
  responsive action groups and recent-server browsing.
  See docs/UI_UX_0_5_14_KO.md.
  0.5.15 is a protected-desktop recovery development candidate: retire old
  sessions, recover normal desktop availability after a local UAC decision,
  and distinguish protected-desktop notices from transport failure. The Service
  Preview and Compact builders share a direct P2P carrier acceptance gate.
  Secure-desktop viewing/control remains unavailable; no live acceptance is
  claimed. See docs/PROTECTED_DESKTOP_RECOVERY_20261205.md.
  0.5.16 adds original-resolution capture within a 9 MP budget, PNG lossless
  tile deltas, four quality presets, write-delay adaptation for Balanced mode,
  and explicit pixel scaling. The temporary opt-in private-LAN RFB adapter is
  experimental and unencrypted; third-party mobile client acceptance is pending.
  The independent net9.0 Portable Viewer library is not an Android APK.
  See docs/display-quality-mobile-preview.md.
  0.5.17 adds the optional Directory 0.5.8 persistent 10-digit Server ID,
  checksum, QR display and exact-pin recent-server migration. Full IDs and
  existing authentication remain supported. Enable the separate ledger only
  after reviewed deployment, backup and explicit initialization.
  See docs/SHORT_SERVER_ID_0_5_17_KO.md.
  0.5.18 includes opt-in Directory 0.5.9 automatic signed-lease enrollment,
  bounded consent for file transfer, explicit folder-only preapproval,
  and lower-latency frame scheduling with on-demand compatibility JPEG.
  See docs/AUTO_ENROLLMENT_FILE_TRANSFER_PREVIEW_KO.md.
  0.5.19 fixes mixed-DPI PNG tile reconstruction with direct RGB pixel copies,
  and uses explicit pixel rectangles for the Viewer canvas.
  Current ID Server/Viewer peers negotiate password or local approval in parallel;
  only a verified password result can save a newly entered password on this path.
  Older peers retain the original authentication exchange.
  Launching the installed Server starts its listener; normal launches stay visible.
  Existing passwords, permissions and Windows sign-in startup policy are retained.
  0.5.20 uses live virtual-screen geometry for capture and pointer mapping, retires
  old cached frames when resolution changes, and retries transient GDI capture errors.
  Balanced native JPEG is the default; saved legacy PNG preferences migrate once
  to Balanced (other settings retained), and PNG presets remain experimental.
  The Server groups UI logs and avoids redundant status layout. The ID settings
  dialog shows normal connection settings first, with manual enrollment and
  identity/network details under Advanced. ID and IP passwords may optionally
  be set together after confirmation; permissions and salted verifiers stay separate.
  Viewer canvas is double-buffered; Connection info reports received image size,
  decoded/presented frame counts, UI replacements, mean decode time and image bytes.
  0.5.21 reuses capture bitmaps and exact RGB comparisons to avoid re-encoding
  unchanged JPEG frames; Performance uses faster scaling and bounded JPEG adaptation.
  TightVNC 2.8.90 is the comparative performance target, not a measured claim.
  0.5.22 adds bounded recent P95/maximum timings for JPEG/PNG decode,
  Viewer UI handoff (not display scan-out), local TLS input writes (not remote
  execution), and skipped busy pointer moves. No input content or pixels
  are retained by these diagnostics. Comparative resource sampler:
  run `Measure-TJRemoteAccess-Preview.ps1 -Product TJRemoteAccess` and the same
  script with `-Product TightVNC`, using identical `-Target Server` or `-Target Viewer`,
  `-DurationSeconds 120 -IntervalSeconds 2 -WarmupSeconds 10 -RequireSteadyState`.
  Use the same machine, resolution, viewer count and workload, one product at a time.
  Report CPU mean/P95/peak, working/private memory peaks, GDI and handle deltas;
  `STEADY_STATE_SAMPLES` means stable process sampling, not performance parity.
  Missing roles, process restart or missing CPU intervals produce incomplete evidence
  (exit 2 with RequireSteadyState). Measure click-to-screen latency separately.
  Automatic clipboard: Viewer > Clipboard > Automatic text sync (this session).
  Both endpoints explicitly approve the current Controller session; newly copied
  Unicode text (up to 16 KiB) is exchanged on a 150 ms Viewer timer. Preexisting
  clipboard text is not sent when enabling. No file/image clipboard transfer,
  content logging, permanent grant or grant across reconnect/desktop transition.
  Legacy peers retain manual consent. UAC/secure desktop and lock-screen control
  remain unavailable in this build. The M4 service-only authorization model now
  binds approvals to a distinct verified consent instance, and models a one-time
  local administrator preapproval for only the next verified consent transition.
  Password, ordinary owner approval, unknown/credential/lock desktops and stale
  connection, prompt or generation evidence cannot grant access. Agent suspension
  or failure revokes the model state. Service status exposes UacControlState and
  explicitly reports no privileged worker, verified classifier or transport.
  These are synthetic policy tests and read-only diagnostics, NOT an installed
  UAC control path. A separately verified worker and isolated Windows VM
  acceptance remain mandatory before activation. After a protected-desktop
  disconnect, the Viewer offers explicit reconnect to the same verified ID
  or unchanged saved TLS profile, with a fresh authentication exchange and
  no reuse of saved passwords or prior clipboard grants. This is a new
  connection after local approval, not secure-desktop session continuity.
- Directory Manager **0.5.14-preview**: Windows x64 .NET 10 LTS single EXE
  and ordinary self-contained folder distributions. Existing trusted OpenSSH
  host/key, pipe-safe diagnostics, bounded read-only retries, optional key
  path preferences, revision comparison, verified GitHub Actions artifacts,
  reviewed update/rollback and local operation history. See
  docs/DIRECTORY_MANAGER_0_5_9_KO.md and the Directory Manager workflow.
  0.5.11 adds explicitly approved local app update/restart, separate retained copies,
  verification before each version switch, and a ready/commit/abort startup handoff.
  No remote Directory mutation or overwrite of the original Manager.
  See docs/DIRECTORY_MANAGER_APP_UPDATE_0_5_11_KO.md.
  0.5.12 separates local application updates, remote operations and package readiness.
  Existing Directory 0.5.7 remains compatible with Manager 0.5.12 and Server/Viewer 0.5.14; live LAN acceptance is separate.
  0.5.13 adds an explicitly opened interactive Windows OpenSSH terminal using the
  existing selected key and strict known-host verification. No automatic remote
  command, passphrase capture, host trust change, or credential storage.
  Check status also reports short ID and automatic enrollment health (enabled, disabled, not reported).
  Compact Installer opens a download-only product catalog, independent of the
  installed Manager version. Select a destination folder and retain the exact
  verified Actions ZIP, EXE and corresponding source. No automatic installation.
  Existing GitHub CLI login is used for direct downloads; browser ZIP verification
  is available without GitHub CLI.
  0.5.14 makes Download available even without GitHub CLI, opens the exact
  reviewed Actions page for browser downloads, and explains how to verify
  the original ZIP or use Update & Restart. No arbitrary executable search,
  credential storage, or bypass of package verification.
  0.5.6-preview adds local-admin-issued one-time Server enrollment, durable
  enrollment state, Server registration/Binding diagnostics and a compact
  ID-only Viewer dialog. Existing static pins and consent/password remain.
  See docs/ID_ENROLLMENT_0_5_6_KO.md for migration and revocation.
  This is not yet accepted for unrestricted Internet deployment.
- **Current feature work (development branch, not yet two-PC accepted):**
  authenticated Controller-only bidirectional file transfer over existing TLS,
  with individual on-device Server consent, per-user 64 MiB file cap, 48 KiB
  bounded chunks, path validation and SHA-256 before final rename. Viewer
  has Send/Receive file, Connection Options (view-only role, JPEG 25–90,
  FPS 2–20, certificate-only limited reconnect), scroll wheel, full-screen
  and Fit/50–200% scaling. This is not a full TightVNC protocol replacement.
  M3 ServicePreview is installed separately with administrator approval
  under protected Program Files. Two opt-ins are required for a visible
  signed-in user Server; Windows locked desktop, Winlogon and UAC remain blocked.
  See docs/PRODUCT_UX_M3_FOLLOWUP_20261118_KO.md and the isolated Windows
  service-preview-ci.yml gates. Do not enable this in production.
- Standalone **0.5.10-preview graphical installer**:
  `TJ.RemoteAccess.Installer.exe` is self-contained for Windows x64,
  double-clickable (no PowerShell or .NET SDK needed on the target PC).
  It accepts an offline ZIP and SHA-256, shows progress/logs/active
  TJRA process IDs, validates every manifest file before changing any
  installed component, and rolls back incomplete component swaps.
  The offline ZIP builder writes explicit forward-slash names using
  `tools/New-TJRemoteAccess-PreviewZip.ps1` (never implicit Windows
  `Compress-Archive` file names). Windows integration tests run the exact
  builder on a disposable Git repository and verify each ZIP manifest name,
  size and SHA-256 to prevent the previously reported
  `Archive missing manifested file` regression. The GUI/offline
  packaging path also avoids `Get-FileHash`: a .NET SHA-256 file-stream
  helper is tested with `Get-FileHash` deliberately unavailable, to
  prevent the GitHub Windows runner command-not-found regression.
  Build artifact is produced in GitHub Actions from
  `tools/Build-TJRemoteAccess-Preview-GuiPackage.ps1`;
  this is an **unsigned EXE setup window, not an MSI**.
  The old PowerShell offline installer remains as a fallback, now with
  streaming hash validation/progress, instead of silent full ZIP extraction.
  Instructions: `docs/GUI_INSTALLER_0_5_3_20261116_KO.md`.
- The password-mode Server minimum is **6 characters** (5 rejected;
  12+ recommended). TLS 1.2/1.3, Server pinning, lockout controls and
  Viewer password non-persistence remain unchanged.
- Developer-only `Build-TJRemoteAccess-Preview-OfflinePackage.ps1` and
  `Build-TJRemoteAccess-ServicePreviewPackage.ps1` produce GPL
  source-corresponding, unsigned, checksum-manifested ZIP artifacts.
- Development tests (Release compilation and process/IPC checks) **do not**
  prove LocalSystem SCM installation, real remote GUI from the service,
  production security, Win10/11 compatibility or unattended/secure desktop
  behavior. The standalone build is a **PREVIEW, NOT a finished TightVNC
  replacement**. Do not deploy at customer facilities.
- Release build of Product and Lab solutions and C++ native test projects, Windows xUnit **170/170**, product-preview xUnit **42/42**, and Python unittest all passed (2026-11-16). Windows PowerShell AST parsing of installer scripts passed; actual installer/SCM execution, GUI acceptance, code signing and MSI are **not tested**.
- Windows test gates and initial commands:
  `docs/STANDALONE_PREVIEW_BUILD_TEST_20261116_KO.md`. Tray-specific
  test steps and 0.5.1-preview acceptance checklist:
  `docs/TRAY_0_5_1_ACCEPTANCE_20261116_KO.md`.

## Interactive Lab remote-control prototype (Windows, test PC only)

- Solution: TJ.RemoteAccess.Lab.sln (Server, Viewer, Setup, xUnit tests).
- Build: dotnet build TJ.RemoteAccess.Lab.sln -c Release
- Install current user: powershell -NoProfile -ExecutionPolicy Bypass -File ./tools/Install-TJRemoteAccess-Lab.ps1 -Mode Both
- Create local server/client certificates with the installed Lab.Setup.exe init.
- Start Lab Server UI, click Start, then connect Lab Viewer to 127.0.0.1:15444.
- Independent .NET 9 implementation: it does NOT replace or unblock the GPL
  guarded-v4 native fork. Actual remote desktop GUI/keyboard/mouse operation
  passed user two-PC acceptance 8/8 on the previous Lab build. Further transport
  hardening requires a short recheck before broader test use.
- Full instructions and limits: docs/M2_LAB_INSTALL_TEST_KO.md.
- Multi-server Viewer update (2026-11-12): a saved server dropdown, Add/Edit/
  Remove/Identity/Refresh controls and secure per-server certificate pins.
- Existing viewer.json is auto-migrated without overwriting the original file.
- CLI Setup import-client now adds multiple independently pinned server profiles.
- Current-user installer stages every component before replacement and retains
  LocalAppData certificates/profiles across upgrades.
- **Latest two-PC acceptance guide:** docs/M2_LAB_FINAL_ACCEPTANCE_20261112_KO.md.
- **8/8 user acceptance and transport resilience updates:** see
  docs/M2_LAB_POST_ACCEPTANCE_HARDENING_20261112_KO.md.
- Per-Viewer TLS certificates, independent allow/disable and view/control rights:
  docs/M2_LAB_MULTI_CLIENT_ACCESS_20261112_KO.md.
- One shared JPEG capture producer for up to three TLS viewers, with optional
  read-only CPU/memory sampling: docs/M2_LAB_SHARED_CAPTURE_PERFORMANCE_20261112_KO.md.
- Secure Windows Service / user-session agent separation (design only):
  docs/M3_SERVICE_AGENT_ARCHITECTURE_20261112_KO.md.
- Optional **password authentication over server-pinned TLS** on separate
  port 15445 (default disabled; existing client-certificate port 15444 remains
  unchanged). Server GUI generates Viewer-2/Viewer-3 PFX bundles directly:
  docs/M2_LAB_PASSWORD_AND_GUI_PAIRING_20261112_KO.md.
- Current-user startup, trusted-profile-only external Viewer CLI, audited
  connections, M3 named-pipe authentication, and unsigned offline packaging
  have isolated tests, but do NOT constitute Windows Service/UAC completion.
  Details and remaining gates: docs/M3_M6_PROGRESS_AND_GATES_20261113_KO.md.
- The unified `TJ.RemoteAccess.Lab.sln` also builds M3 Service/Agent; SDK-style
  projects sharing `src/TJRemoteAccess.Core` use per-project intermediate `obj` folders.
- M3 Windows Service + SessionAgent **status-only** development checkpoint (2026-11-16):
  single-session revoke/rebind with exact active-console session validation,
  cross-process inherited-key Win32 IPC acceptance,
  bounded handshake, diagnostic status, checksum-verified **manual-start** Lab
  service ZIP/installer/rollback scripts. This is NOT a remote-control service;
  production MSI, code signing, unattended access and UAC/Winlogon
  are NOT complete. See docs/M3_STATUS_ONLY_LAB_PACKAGE_AND_GATES_20261116_KO.md.

## Prerequisites

- Git, CMake >= 3.18, a C++17 compiler (MSVC VS 2022 recommended for Windows)
- Python 3.10+ (for upstream import/audit and tool tests)
- TightVNC 2.8.90 GPL source ZIP downloaded from the official website

## Build and tests

```powershell
cmake -S . -B out/build -A x64
cmake --build out/build --config Release
ctest --test-dir out/build -C Release --output-on-failure
python -m unittest discover -s tests -p "test_*.py" -v
```

For Linux/gcc, omit `-A x64` and use `-DCMAKE_BUILD_TYPE=Release`.

## Import exact upstream source (offline)

Download the official GPL source ZIP from the upstream site and supply its local path. The importer accepts any location, but only the official bytes with SHA-256
`f3f76393a5865e1f1919c78c3eb43b9c937cf738927c2bfc920ecbd3913b061c`.

```powershell
python tools/vendor_upstream.py --zip "C:\Downloads\tightvnc-2.8.90-src-gpl.zip"
python tools/audit_identifiers.py --source third_party/tightvnc-2.8.90-gpl --out reports/identity-audit.json
```

Create the `reports` directory before requesting `--out`. Import is **fail-closed**: it verifies the hash, rejects unsafe ZIP names, limits archive size and never overwrites an existing source folder.

The upstream `.sln` and `.vcxproj` are older Visual Studio projects. Their Windows build is a separate M1 acceptance gate; it is **not validated** by the portable core build.

## Security and legal boundaries

- Avoid internet exposure: no public RFB listener. The experimental temporary RFB adapter is off by default, bound to an explicitly selected private LAN interface and peer, and not a production transport. Use authenticated TLS for normal remote access. Future native-fork gateways require independent authentication.
- Gateway must validate individual principals, short-lived attach authorization, rate limits and bounded stream sizes.
- RFB parser and Viewer decoder must remain untrusted even after TLS authentication.
- The privileged input agent must independently validate control rights and physically release held keys/buttons on revocation. The core requires a release acknowledgement before the next controller is activated.
- A separate public administrative protocol should allow independent software to invoke this tool as an **independent program**. Separately licensed consumers should not link/copy GPL engine classes or share internal memory structures. This separation helps, but does not itself settle the legal GPL boundary.
- Keep original copyright and license notices in imported upstream files. Do not replace attribution with TJ.
- Before publishing, verify employment/IP rights, GPL-compatible source obligations, upstream third-party licenses and source-to-binary correspondence.

See `docs/ROADMAP.md` and `docs/SECURITY_BOUNDARIES.md`.
