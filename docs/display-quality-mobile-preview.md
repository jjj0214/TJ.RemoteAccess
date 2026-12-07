# Display quality and mobile interoperability (development candidate)

Base: 0.5.15-preview, commit 24a9ec8f9f59bdd7f2243d5139f476356031aac0.
Branch: feature/chatgpt-display-quality. Candidate: 0.5.16-preview (unsigned CI artifact, isolated testing only).

## Windows Viewer
- Quality presets: Performance (bounded JPEG), Balanced (native-resolution JPEG with bounded write-delay adaptation), Sharp Text (default lossless tiles, 8 FPS), Lossless (lossless tiles, 6 FPS).
- Actual capture is bounded to 4096 x 2304 and 9 million transmitted pixels; larger desktops are reduced proportionally. 100% display uses unscaled pixels.
- ALPN tjra-health/3 opts both peers into the display extension. Older peers keep JPEG and existing capture settings.
- Tile transactions are ordered and bounded; each new connection/size change requests a complete baseline. Deltas contain only changed 256 x 256 tiles. A dropped UI frame does not drop a wire delta.
- Server-side capture settings are shared and only the authorized Controller can change them. Adaptive quality measures write delay, not actual network throughput or RTT. It never silently downgrades a lossless preset.
- Per-monitor V2 DPI awareness is enabled for the standalone Windows Server/Viewer; mixed-DPI coordinates and live resource consumption require acceptance testing.

## Remote Ripple / standard RFB
The optional experimental VNC LAN button is disabled by default (no listener until explicit local enablement). Select the private LAN interface, exact phone IP and port (default 5901), acknowledge unencrypted transport, then use the generated eight-character password and approve the incoming request at the Server. A standard RFB client can request raw framebuffer updates.
- One approved session per lease, 15 minutes maximum, up to five connection attempts; shared existing viewer and Controller limits.
- No router forwarding, firewall changes, external Directory/STUN route, persistent VNC password, clipboard sync, or file transfer.
- Lease retires on protected desktop, Server stop, loss of eligible local subnet, lossless preset change, expiry, or approved-session termination.
- RFB 3.3/3.7/3.8 and VNC type 2 password authentication were tested over loopback. Raw encoding and basic key mappings only; Unicode/punctuation compatibility, phone UX, third-party client interoperability and live input remain unverified.
- VNC is not encrypted. Do not use across untrusted networks. Do not deploy the experimental listener to production before device acceptance.

## Portable Viewer
TJ.RemoteAccess.Portable.csproj targets net9.0 without Windows UI dependencies. ViewerSession supports direct IP password TLS with independently verified full SHA-256 server certificate pin, server EKU/validity, server-granted role, JPEG/PNG tile messages, heartbeat, refresh and authorized input. It is a reusable protocol library, not an Android app. A mobile UI must implement ordered tile composition, platform image decoding, lifecycle, secure local storage and explicit trust enrollment. No Android APK, ID-directory mobile transport or mobile P2P carrier has been delivered.

## Verification
- Product and Lab Release builds: PASS, zero compiler warnings/errors.
- Portable Release build: PASS, zero compiler warnings/errors.
- Lab: 391 passed, 0 failed.
- Preview: 68 passed, 0 failed.
- Directory Manager: 57 passed, 0 failed.
- Directory: 57 passed, 0 failed.
- Python: 150 discovered, 141 passed, 9 skipped, 0 failed.
- Local validation repeated after the 0.5.16 version changes: 714 passed total, 0 failed, 9 skipped.
- git diff --check: PASS.
- Tests include native PNG pixel round-trip, delta assembly and recovery, legacy/new ALPN negotiation, malformed frames, adaptive bounds, RFB loopback password and role checks, portable pinned TLS and wrong-pin rejection.

Remaining acceptance: mixed-DPI/multi-monitor live sessions; CPU, RAM, bandwidth and latency at FHD/UHD; simultaneous viewers and reconnect; Remote Ripple on Android; actual Android app and ID/P2P; hardware capture/encoding; signed privileged Windows service secure-desktop design and real UAC tests. The protected-desktop guard remains fail-closed. UAC Yes/No remote control is NOT implemented. Do not claim deployment or production verification from unit tests. The versioned candidate leaves Directory/Manager and the existing trusted assisted-update channels unchanged. Build/install evidence must be matched to the exact CI revision; use the manually selected candidate artifact rather than widening the updater trust allowlist. No live infrastructure or production deployment is authorized.
