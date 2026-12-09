# 02 — 기술 아키텍처·통신·보안 Rev.1.1 R3 후보

## 1. 전체 구조

```text
Standalone UI (first) / Industrial FileTransfer Provider (after STABLE)
              |
TJRA Application (Server/Viewer/Tray, settings, diagnostics, update)
              |
TJRA Native Extensions
  Connect / Security / Session / Adaptive / Integration (deferred)
              |
Engine Adapter (최소 연결 경계)
              |
TightVNC Upstream Core (capture, encode, render, RFB, input, files, clipboard)
              |
TJRA Platform / Windows APIs
```

원본 엔진의 내부 구조는 최대한 보존하고 신규 기능을 별도 모듈에 둔다. 범용 엔진 플러그인이나 대규모 원본 현대화 금지. Windows 네트워크/권한 경계를 별도로 관리한다.
Oracle Cloud는 ID 등록 및 연결 협상/STUN만 담당하며 화면/파일 데이터는 Cloud에 전달하지 않는다.

## 2. 실행 파일 및 모듈

| 파일 | 책임 |
|---|---|
| TJRA.Server.exe | Native Server, 서비스 및 승인된 Worker 역할 |
| TJRA.Viewer.exe | 접속, 화면 표시, 제어, 파일 창 |
| TJRA.Tray.exe | 일반 사용자 상태·설정·접속 승인 |
| TJRA.Setup.exe | 설치/업데이트/제거 (필요 시 실행) |
| TJRA.Manager.exe | Directory 관리 (관리자 PC 선택 설치, 기존 Manager 유지 가능) |

별도 C# ConnectionHost.exe는 사용하지 않는다. 공통 C++ 라이브러리/내부 모듈로 Server 및 Viewer에 연결한다.
단, 파일 수를 줄이는 것과 프로세스 권한의 합병을 혼동하지 않는다. 한 EXE의 역할별 실행도 허용하되 토큰/권한/수명은 분리한다.

| 모듈 | 책임 |
|---|---|
| TJRA.Core | 공통 유틸리티, 제한된 설정/로그 |
| TJRA.Connect | IP/ID, LAN, P2P, Directory, 경로/상태 |
| TJRA.Security | TLS, 장치 신원, 인증, 자격증명 |
| TJRA.Session | 허용 권한, 수명, Viewer 제한, Controller |
| TJRA.EngineAdapter | 검증된 스트림과 엔진 경계 |
| TJRA.Platform | 서비스, 세션, IPC, 권한 분리 |
| TJRA.Adaptive | 일반 자원/전송 정책; 검사 상태 연동은 후속 INDUSTRIAL, 기본 OFF |
| TJRA.Integration | FileTransfer 독립 연동 (STABLE 이후 승인된 INDUSTRIAL에서만) |
| TJRA.Update | 릴리즈 검증, 전환, 롤백 |
| TJRA.Server/Viewer/Tray | 사용자 및 실행 역할 |

## 3. 저장소/빌드 구조 (구현 단계에서 생성)

```text
vendor/tightvnc/2.8.91/       # 변경하지 않는 검증된 원본, LICENSE, provenance
patches/tightvnc/             # Branding, TransportAdapter, SessionPolicy, PlatformIsolation
src/TJRA.Server/
src/TJRA.Viewer/
src/TJRA.Tray/
src/TJRA.Core/
src/TJRA.Connect/
src/TJRA.Security/
src/TJRA.Session/
src/TJRA.EngineAdapter/
src/TJRA.Platform/
src/TJRA.Adaptive/
src/TJRA.Integration/         # deferred until INDUSTRIAL
src/TJRA.Adaptive/Inspection/ # deferred until INDUSTRIAL
src/TJRA.Update/
dependencies/                 # manifest, lock, license inventory
tests/                        # Unit, Integration, Security, Performance, WindowsAcceptance, FileTransferIntegration
tools/                        # Build, Benchmark, Package, Diagnostics
installer/                    # TJRA.Setup, component manifest
docs/
```

Standalone에서 필요한 공통 모듈만 구현하고 위 후속 경로 및 FileTransfer 전용 테스트/설치 파일은 INDUSTRIAL 진입 이후 생성한다. 별도 제품인 PIE.FileTransfer 변경도 그 이후. 원본 Visual Studio 프로젝트/MSBuild 유지, 필요 외부 모듈에만 CMake. MSVC와 Windows SDK 버전 고정. 신규 모듈 C++20 후보. 생성 out/을 권위 있는 원본으로 사용 금지.
원본 ZIP SHA-256, 공식 출처, 라이선스 및 수정 패치의 정확한 기준을 기록. 빌드 산출물은 별도 경로.

## 4. 기술 스택 및 선정 게이트

- Win32 기존 UI, Winsock TCP, Schannel TLS, WinHTTP HTTPS, CNG 암호 연산, Windows Certificate Store, Credential Manager/DPAPI.
- Windows 10 TLS 1.2, Windows 11 TLS 1.3 가능 환경; 지원 OS 및 실제 설정 확인. TLS 1.0/1.1 비지원.
- P2P 후보 libdatachannel 및 ICE(libjuice 후보; 중복 의존성 피함). 미디어/WebSocket 불필요하면 빌드에서 제외. GPL 및 모든 TLS/SCTP 의존성 라이선스, 크기, 취약점, 버퍼/취소, 실제 호환을 검토 후 선정.
- JSON 경량 라이브러리, Inno Setup, GoogleTest 또는 적합한 Native 테스트, GitHub Actions. 검증·빌드용 Python은 제품 런타임이 아님.
- 자체 암호/UDP 신뢰성 구현 금지. VC++ runtime 배포 방식은 라이선스, 패치 가능성, 용량 확인 후 확정.

## 5. Server 프로세스와 권한

Network Worker(제한된 권한): TCP/TLS/ICE/P2P 및 외부 입력 처리.
Service Supervisor(필요 시스템 권한): 서비스/세션 감독, 권한 및 수명 정책. 네트워크 데이터를 임의 시스템 명령으로 실행하지 않음.
Desktop Worker(해당 화면 세션 권한): 화면 캡처, 승인된 입력, 세션 전환.
Tray(일반 사용자): 상태, 설정 및 승인 UI.

인증되고 접근 제한된 IPC로 연결한다. 상대 프로세스/세션 신원, 허용된 명령, 크기/시간 제한, 서비스 소유 설정 및 종료 처리를 검증한다. IPC는 신뢰되지 않는 요청으로 취급한다. Worker 장애 시 권한 회수 및 안전한 종료.
네트워크·RFB 데이터 파서는 제한된 권한으로 실행한다. Service Supervisor 및 보호 Desktop Worker에는 세션에 바인딩된 허용 목록의 좁은 typed command만 전달하고 실제 입력 경계에서 재검증한다. 원본 수정이 더 필요하더라도 권한 격리를 우선한다.

| 상태 | Service | Network | Capture/Encode |
|---|---|---|---|
| 중지 | 중지/관리 대기 | 중지 | 중지 |
| 대기 | 동작 | 대기 | 최소화 |
| 인증 중 | 동작 | 동작 | 미승인 화면 전달 금지 |
| 접속 | 동작 | 동작 | 정책에 따라 |
| 마지막 Viewer 종료 | 동작 | 대기 | 대기/중지 |
| 서비스 종료 | 정상 종료 | 종료 | 종료 |

## 6. 네트워크 및 프로토콜

```text
LAN / direct IP -> TCP + TLS (Winsock / Schannel)
External ID    -> authenticated ICE/STUN, DTLS/SCTP reliable ordered channel
                        |
ITransportStream (bounded ordered stream, cancellation, backpressure)
                        |
TJRA Secure Session (peer identity + user/device authorization)
                        |
RFB/TightVNC engine
```

RFB 원본의 화면 전송 규격을 유지하고 TJRA 접속 규격 v1과 제품 버전을 분리한다. Capability 협상, 버전 불일치 시 명확한 거부. 신뢰성 P2P 스트림의 순서/프레이밍, 길이·할당·버퍼 상한, 흐름 제어/타임아웃, 연결 취소 및 재동기화 검증. RFB 변경 영역을 임의 폐기해 화면 불일치를 만들지 않는다.
LAN TCP/TLS는 Directory 없이 직접 IP 접속 가능해야 한다. 알려진/검증된 LAN 주소를 우선하고 다른 서브넷은 관리자 승인 범위. 새로운 짧은 ID 오프라인 해석은 안전한 매핑이 없으면 불가. 외부 ID는 Directory 조회 및 직접 P2P 협상. Directory/P2P 장애는 사용자에게 구분 표시.
전송 실패와 인증 실패는 구분한다. 인증 거부/신원 변경/정책 위반 시 다른 경로로 fallback하여 우회하지 않는다.
일반 미인증 RFB, reverse/HTTP VNC 등 미사용 경로 기본 OFF. 불필요 포트나 방화벽 자동 변경 금지.

상태: DISCONNECTED → RESOLVING → CONNECTING → VERIFYING → AUTHENTICATING → AUTHORIZED → ACTIVE.
실패/취소 시 FAILED 또는 제한된 RECONNECTING, 이전 세션 폐기 및 권한 회수, 재연결은 새로운 인증/권한 확인.
초기 포트는 기존 0.5.x/stock TightVNC/장비 충돌 조사 후 선정. 실환경 설치 승인 전 기존 포트 변경 금지.

## 7. 기존 Cloud / Directory 계약

기존 Oracle Cloud 도쿄 Ubuntu, Directory HTTPS 및 coturn STUN-only 인프라 유지. 운영 상태/버전은 새 작업에서 읽기 전용 확인.
기존 문서 기준 signed lease, 30초 heartbeat, 120초 expiry, 서명된 offer/answer/reject/poll/fetch, 일회성 세션 ID 및 90초 협상 만료가 설계되어 있음. 운영 버전과 호환성을 계약 테스트로 검증.
기존 P2P는 Go/Pion WebRTC Reliable Ordered DataChannel 위 TLS 인증 세션. C++ 후보로 변경하더라도 기존 신원 보장을 유지한다. 내부 TLS 제거는 등록 신원/DTLS 피어 및 실제 세션의 동일성 검증과 독립 검토 후 결정.
IPv4/UDP 직접 연결을 초기 대상으로 검토. STUN-only는 TURN/relay 할당/후보 거부, 자동 포트포워딩 및 자동 방화벽 변경 없음. CGNAT, 대칭 NAT, UDP 차단 등으로 직접 연결 실패 가능. ID 등록/health ready는 P2P 수용 성공을 뜻하지 않음.
Directory 및 STUN의 실제 용량·요청 제한·polling/heartbeat 부하를 시험하고 현재 무료 인프라의 가용성이나 비용을 보장하지 않는다.

### ID
기존 인증서 기반 전체 ID(32 hex)와 전체 SHA-256 신원(64 hex), 10자리 숫자 alias(9자리 난수+Luhn 체크 후보)의 호환 및 지속성 검증.
ID는 공개 접속 식별자, QR에는 ID만. 최초 별도 경로 신원 확인, 이후 검증된 전체 신원에 고정. 변경 시 경고/재검증.
숫자 ID ledger는 기존 enrollment와 별도 보호, 충돌 방지·백업·일관성·롤백 시 보존. 단순 초기화/오래된 백업으로 ID 재사용 금지. 짧은 ID 운영 활성화 여부는 실제 Directory 버전과 관리자 승인 확인.
인증서/장비 교체 시 안전한 재등록 및 ID/설정 마이그레이션 설계. 키를 복제하거나 저장 비밀번호를 무단 이전하지 않음.

## 8. 보안 및 인증 (필수 게이트)

승인 전 화면/입력/클립보드/파일 접근 금지. IP/ID/RFB shared flag/클라이언트가 주장한 필드를 신뢰된 신원으로 사용 금지.
TLS/피어 신원과 실제 연결·세션을 암호학적으로 결합, 만료·일회성 요청 검증. 서버 인증서 검증 및 전체 pin 유지.
Approval Only / Password Only / Approval or Password / Trusted Device / Disabled.
동시에 사용자 승인창과 Viewer 비밀번호 입력 표시 가능. 정상 승인 또는 성공 비밀번호 중 첫 확정 결과로 해당 요청만 종료. 명시 Reject는 terminal, 이후 결과 권한 확대 금지. 승인 없이 기존 비밀번호 접근을 활성화하지 않음.
비밀번호 최소 12자 권장(기존보다 강한 초기 설정 검토), salt/KDF, 길이/시도 제한 및 점진적 지연, 초기 인증 timeout 60초 후보. 정확한 KDF/제한 값은 보안 리뷰와 성능 검증 후 확정.
DPAPI/Credential Manager 사용자별 보관 및 신원에 바인딩. 로그에 자격 증명/키/토큰/클립보드 본문 금지.

| 권한 | View Only | Control | Privileged Control |
|---|---|---|---|
| 화면 | 허용 | 허용 | 허용 |
| 키보드/마우스 | 거부 | 일반 화면 허용 | 정책 허용 |
| 클립보드 | 거부 | 별도 정책 | 별도 정책 |
| 파일 | 거부 | 별도 정책 | 별도 정책 |
| 보호 화면/잠금 | 거부 | 거부 | 검증/명시 정책 |
| 서비스·인증 설정 | 거부 | 거부 | 별도 관리자 인증 필요 |

Normal=1, Maintenance=3 Viewer, 동시에 1 Controller. 새 세션 예약/승인/정리 원자적. 연결 취소/실패/회수 시 이전 권한과 입력 상태가 정리된 후 제어권 전환. 미승인/오래된 세션·잘못된 권한·재사용·종료 상태는 fail closed.
네트워크/IPC/파일/클립보드와 입력 권한은 UI 표시뿐 아니라 실제 처리 경계에서 검증한다. 파일 경로/재분석점/권한 정책 및 임시파일, 무결성 검증; 크기·시간·동시 작업 제한.
오류 시 안전하게 정지·차단한다. 보안 제한을 성능 목표와 교환하지 않는다.

후속 INDUSTRIAL에서 제공할 검사 상태 연동은 일반 권한과 별도인 관리자 소유 설정 `InspectionAwareModeEnabled`(기본 false)로 선택한다. OFF에서는 검사 Provider를 초기화/조회하지 않고 일반 정책만 적용한다. ON에서는 신뢰 상태에 따라 추가 제한하며 상태 변경 시 기존 권한을 회수한다. 설정 변경으로 기존 세션의 권한을 자동 확대하지 않는다. 세부 계약은 03 §3 및 ADR-0002. 기본 TLS·신원·인증·파일/클립보드·보호 화면 권한과 프로세스 격리는 설정과 독립적이다.

## 9. 원본 수정 범위

| 구성 | 변경 원칙 |
|---|---|
| Capture/Tight Encoder/CopyRect/Renderer | 원본 유지, 회귀 원인 입증 시만 수정 |
| RFB Transport/Auth | 인증된 전송과 세션 결합 |
| Client Manager | 1/3 Viewer, 한 Controller 정책 |
| Input Handler | 실제 입력 경계 권한 검증 |
| Clipboard/File | 별도 권한, 크기·경로 제한 |
| Service | 제품 식별자 및 권한 격리 |
| Tray/Installer | TJRA 구성 |

이전 M2 검토 문서에서 RfbServer.cpp, RfbClient.cpp, RfbClientManager.cpp, ClientInputHandler.cpp 경계를 검토한 이력 있음. 새 2.8.91에서 코드 동일성을 가정하지 않고 재분석한다. 기존 Native 컴파일이 실제 화면/입력/서비스 인증 수용을 증명하지 않는다.
원본 파서/외부 메시지 검증과 권한 경계에 대한 정적 리뷰·동적 음성(negative) 테스트 및 Fuzzing을 실시한다.

## 10. Windows 보호 화면 및 세션

서비스 모드에서 로그인 전/후, 로그아웃, 잠금, 사용자 전환, 관리자 앱, UAC, 해상도, DPI, 모니터 변경, 재부팅 후 복구를 실험실 Windows 10/11에서 검증한다.
보호 화면 기능은 Windows 지원 경로와 정책 내에서만, 별도 명시적 관리자 허용과 인증된 Controller로 제한. UAC 비활성화/보안 정책 약화 금지. 임의 운영 장비에 설치 금지.
보호 화면 진입/종료 시 상태 안내, 일반 화면 복구, 지원 불가·전환 실패 시 입력 중단 및 로컬 사용자 조치 안내. 연결 해제 시 권한 회수. 지원 여부를 OS/모드별로 기록한다.
지원되지 않는 화면은 정상 화면처럼 표시하거나 무조건 재접속을 반복하지 않는다.

## 11. 참고 공식 자료 (Phase 0에서 정확한 버전·내용 재확인)

- TightVNC 원본 및 다운로드: https://www.tightvnc.com/download.php
- TightVNC 변경 이력: https://www.tightvnc.com/whatsnew.php
- RFB: https://www.rfc-editor.org/rfc/rfc6143
- ICE: https://www.rfc-editor.org/rfc/rfc8445
- libdatachannel: https://github.com/paullouisageneau/libdatachannel
- Microsoft 서비스/UI, TLS 및 Windows API: https://learn.microsoft.com/windows/win32/services/interactive-services
- GPL 결합/배포 참고: https://www.gnu.org/licenses/gpl-faq.html

링크는 검토 출발점이며 소스 해시, 라이선스, 지원 기능이 검증되었다는 의미가 아니다.
