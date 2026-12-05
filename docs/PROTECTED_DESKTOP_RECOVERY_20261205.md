# TJ.RemoteAccess protected-desktop recovery candidate

Base: 0.5.14-preview, 68fd778c1cb8c1cc7864149bbdb7f48dafefd450.
Branch: feature/chatgpt-protected-desktop-recovery.
Candidate: 0.5.15-preview. DEVELOPMENT ONLY. Not an implementation of elevated UAC or Winlogon control.

## Implemented recovery
- The interactive Server observes the input desktop without changing desktop ACLs or Windows UAC settings. A non-Default or inaccessible desktop invalidates the shared frame generation, clears cached JPEGs and retires existing authenticated sessions. It does not stop the listener simply because a protected desktop is observed.
- Normal desktop recovery permits only new authentication after old sessions drain. Existing TLS pins, passwords, local approval, role checks, file share policy and directory/STUN-only transport policy are unchanged. No queued input or old capture generation is authorized after recovery.
- A new optional TLS ALPN tjra-health/2 adds one fixed protected-desktop status code. Health/1 and legacy peers retain their original protocol. The status is best effort: a busy/broken transport or Windows session revoke can prevent delivery. Viewer does not treat this diagnostic as permission to reconnect automatically.
- The Server includes the session identifier in both capture/authorization and connection-ended logs. A separate P2P heartbeat timeout still requires carrier evidence.
- The separately installed Service Preview keeps its existing status-only authenticated IPC and explicit operator/user enrollment. If an already-running supervised Server encounters a protected desktop, the Agent closes its Job and waits for actual child exit; on timeout it fails closed. After the same enrolled user returns to the normal desktop, a newly launched child repeats enrollment and desktop checks. Unexpected child exit or consent revocation does not trigger recovery. The service still revokes on lock/logoff/session changes, and the new suspended status is not transport or privilege readiness.
- A separate desktop monitor detects protected desktop transitions independently of capture and network writes. Per-connection invalidation wakes the transport retirement task; the blocked and restored desktop epochs are distinct.
- Service operator policy is checked on launch, during supervision and before supervised desktop recovery. Invalid, missing, oversized or reparse-point policy files are denied. The installation directory still requires administrator-owned ACLs.

- The desktop epoch observer now starts before TLS admission, so a protected-desktop transition also cancels pending owner/password authentication. Status is never sent to a peer before application authentication. Viewer handles the negotiated fixed status separately from timeout/password errors and suppresses automatic retry for that notice.

## Service package protection and preflight
- Installer validates native x64 Program Files path, each installation/staging directory, every extracted file and the operator policy. Unexpected owner, DACL, unprivileged write/delete rights or reparse point fails closed. Existing ACLs are not modified; unusual legitimate owner/ACL configurations can be rejected. Live install/upgrade/rollback must be verified in a disposable Windows VM.
- The service package manifest and runtime diagnostic explicitly report SecureDesktopControlAvailable=false. CI rejects an automatically installed elevated-access-policy.json; no elevated opt-in is created by the installer.
- Test-TJRemoteAccess-ServicePreview.ps1 reports a read-only UAC registry policy snapshot. This is not a classifier for the live dialog.
- Measure-TJRemoteAccess-DesktopTransition.ps1 observes Default -> ProtectedOrUnavailable -> Default from the interactive user session. No screenshots, input injection, credentials or UAC setting changes. It is a read-only diagnostic included in the Service Preview package configuration; NOT_OBSERVED and NOT_INTERACTIVE are not passing evidence.

## M4 authorization foundation (not enabled)
- M4ElevatedAccessPolicy.cs is a service-only, in-memory policy contract with explicit certificate identity, local administrator approval, active console/connection/desktop binding, expiry, replay protection and revocation. Service-owned generation and policy revision invalidate pending and previously used approvals at lifecycle boundaries.
- M4ElevatedAccessPolicyStore.cs checks a bounded, exact JSON schema and conservative administrator-owned ACLs in the fixed Program Files ServicePreview directory. Valid policy is only StagedNotActive. The service resets the gate on start/session change/stop and reports diagnostic state; no live grant caller or privileged capture/input worker exists. Synthetic unit-test evidence is not proof of Windows identity or live consent.
- Both credential and consent prompts can use the same protected Windows desktop. Desktop name or a registry snapshot cannot establish an actual consent-only dialog. This remains a design/VM gate; do not expose secure desktop pixels or input based on those observations alone.

## Development validation (2026-12-05)
- Release build: product solution, Lab solution, M3 Agent and M3 ControlService PASS.
- Lab .NET tests: 358/358 PASS; includes policy, generation, protocol and PowerShell AST regression.
- Preview .NET tests: 66/66 PASS.
- Directory tests: 57/57 PASS; Directory Manager tests: 57/57 PASS (unchanged components).
- Python unittest: 150 collected, 141 passed, 9 skipped.
- P2P integration: NOT RUN (test target explicitly requires a freshly built carrier via P2pCarrierPath; generic MCP test does not accept this build property).
- Windows interactive UAC, real Service installation/recovery and external two-PC P2P acceptance: NOT TESTED.
- Desktop/Service/installer version bumped to 0.5.15-preview. This is the pre-commit validation record; no package or live installation has yet been verified. Directory/Manager versions and live infrastructure unchanged.

## Full secure-desktop support: separate design/acceptance gate
A service wrapper alone does not enable secure desktop capture or input. The current user-session agent and Server intentionally reject these operations. Do not run the whole existing Viewer-facing Server as LocalSystem, weaken UAC, grant elevated access based only on the existing short ID password, or automate Yes/No responses.

Required before a privileged desktop feature can be activated:
1. Administrator-controlled, default-off enrollment for elevated access, separate from ordinary screen-sharing credentials; independently verified controller identity, explicit permissions and revocation.
2. Service-owned authentication/session boundary, isolated desktop worker with only bounded capture/input operations, authenticated local IPC and OS session/desktop binding. No generic command execution or arbitrary process launch requests. Protected settings and signed/verified binaries; audit privileged activity without credential or screenshot logging.
3. State transitions for default desktop, UAC, lock/logoff, user switch and service stop; retire pending input/file/clipboard on transitions; no background approval or credential caching.
4. Isolated Windows 10/11 VM acceptance with UAC enabled, administrator and standard user, Yes/No/cancel, credential prompt, lock/unlock/logon, stop/revoke, reboot, three-viewer roles, negative-auth cases and rollback. Verify LAN and actual external direct P2P separately.
5. Review the privilege model, run adversarial IPC/authentication tests and a reproducible release/package build before enabling installation on an operating PC.

## Recovery acceptance checklist
- Normal direct/LAN/external session, trigger installer UAC, wait more than 60 seconds, select Yes or No locally; new authorized connection must work without manual Server restart.
- Verify no protected pixels/remote key/pointer/file/clipboard actions are accepted, no stale frame generation survives, and unauthorized/old sessions cannot gain controller role.
- With new Viewer verify explicit status when transport is healthy; with an old Viewer verify graceful disconnect, no unrecognized status packet.
- Repeat 10 times and separately test true network failure, local stop, session lock/unlock, logoff and remote disconnect. Distinguish protected-desktop recovery from ICE failure using the same session ID and timestamps.
- In an isolated Service Preview installation, verify child Job exit before fresh child creation, same-user enrollment/revocation, status suspension, cancellation, upgrade/uninstall and coexistence. Do not infer these results from compile/unit tests.
- Run the developer observation script from the signed-in test Server console: `powershell.exe -NoProfile -File .\tools\Measure-TJRemoteAccess-DesktopTransition.ps1 -DurationSeconds 120 -IntervalMilliseconds 200 -RequireTransition`. While it runs, use a known benign local UAC prompt, wait at least 60 seconds, then select Yes or No locally. Correlate transition UTC timestamps and Server/Viewer session IDs, confirm new authenticated connection. Repeat lock/unlock separately. No live UAC action was executed by MCP.
- For Service installation, verify inherited ACL on fresh and upgraded paths and negative fixtures with an untrusted writable ACE/reparse point. The new installer requires SecureDesktopControlAvailable=false in its corresponding manifest. Older packages retain their original scripts.


## 0.5.15 package integration checkpoint
- Both Compact and Service Preview use tools/Build-TJRemoteAccess-P2pCarrier.ps1. It resolves and verifies Go dependencies in a new isolated work folder, vendors dependencies, runs actual local ICE Go tests, compiles the carrier, runs the .NET P2P integration against that exact binary, checks at least five executed/passed tests and checks copied EXE hashes. The vendored source, module identities and third-party notices accompany the binaries. This gate was reviewed and AST-parsed, not executed locally.
- Service Preview includes TJ.RemoteAccess.P2p.exe beside Server/Viewer, p2p-dependencies.zip, THIRD_PARTY_NOTICES.md and the read-only desktop transition measurement script. Installer manifest and exact allowlist reject incomplete or secure-desktop-enabled claims. No new relay, firewall rules, or privileged input path.
- Compact, Service Preview, legacy GUI and P2P CI workflows include this feature branch. The recovery branch is a separate development candidate, not a new automatic-update channel. CI publishes only development artifacts under the existing workflow permissions after authorized commit/push and successful build/test.
- Product build PASS; 358 Lab + 66 Preview + 57 Directory + 57 Manager + 141 Python = 679 passing cases, 9 Python skipped. Actual native P2P build, packaged install/upgrade/uninstall, and interactive UAC acceptance still NOT RUN. Previous 0.5.14 recovery test reports remain historical evidence.
- Before any installation: verify CI on the exact candidate commit, verify package SHA-256 and matching source, and test in a disposable Windows VM. Service Preview ZIP upload requires successful smoke checks and cleanup. Do not advertise UAC Yes/No remote control. The separate privileged worker/real consent path remains unimplemented.
