# 01 — 제품 기획 및 요구사항 Rev.1.1 R3 후보

기준일 2026-12-08. 상태: 합의된 개발 방향 및 제안 설계, 구현 결과 아님.
이 문서는 이전 31개 항목 상세 기획의 제품·범위·기능·목표를 보존한다.
성능과 안정성을 검증하기 전 수치와 기능은 달성 사실이 아닌 목표이다.

## 1. 목적과 우선순위

TJ.RemoteAccess를 TightVNC 기반 경량 독립 제품으로 먼저 완성한다. Standalone 실제 사용자 수용(STABLE) 이후 별도 승인으로 PIE.FileTransfer에 동일 Native 원격 엔진을 연동한다. ADR-0003 참조.
우선순위는 기본 보안 및 원격 안정성, 화면 응답·선명도, UAC/잠금 화면, ID 접속 편의, 유지보수, 설치 크기이다. 검사 상태 연동은 선택 기능이며 기본 OFF이다.
AnyDesk급 외부 연결 성공률이나 독자 영상 코덱은 목표가 아니다. TightVNC 수준 응답과 자원 사용을 기준으로 한다.
Windows 클라이언트에는 .NET 런타임을 요구하지 않는다. 기존 Cloud Directory와 FileTransfer의 C# 코드는 계속 사용 가능하다.

## 2. 제품 및 네이밍

| 항목 | 계획 |
|---|---|
| 제품 | TJ.RemoteAccess (TJRA) |
| 엔진 | TJRA Native / Minimal Native Fork |
| 우선 기반 | TightVNC 2.8.91 GPL (2026-11-27 출시로 앞선 설계에서 검토; 공식 ZIP 및 라이선스 재확인) |
| 언어 | C++ Native, 신규 모듈 C++20 후보; 원본 문법/빌드 유지 |
| 개발 브랜치 | development/native (독립 root commit) |
| 개별 기능 | feature/chatgpt-tjra-native-* (개발 도구 허용 범위) |
| 최초 버전 | 0.6.0-preview |
| 목표 | Standalone 1.0.0 (실기 및 승인 후), FileTransfer 연동 후속 |

기존 main 및 0.5.x 개발 브랜치는 그대로 보존한다. `legacy/managed-0.5` 보존 참조 및 `vendor/tightvnc` 원본 관리 참조는 필요 시 별도 검토한다.
독립 브랜치에서 기존 main을 무조건 병합하거나 기존 커밋을 재작성하지 않는다. 기존 C# 구현 재사용은 요구하지 않는다.

## 3. 운영 프로필

| 기능 | Standalone (우선) | Industrial (후속) | Portable (우선) |
|---|---|---|---|
| IP | 사용 | 사용 | 사용 |
| ID/QR | 사용 | 선택 | 사용 |
| 외부 P2P/Directory | 사용자 명시 허용 | 기본 OFF / LAN Only | 선택 |
| Service | 지원 | 지원 | Viewer만, 없음 |
| 보호 화면 | 정책에 따라 | 정책에 따라 | Server 정책 |
| 서버 목록/자동 접속 | 사용 | 사용 | 선택 |
| 검사 상태 연동 (InspectionAwareModeEnabled) | 초기 미제공/OFF | 후속 제공, 기본 OFF / 선택 | Server 정책 |
| 파일/클립보드 | 정책 | 정책 | 정책 |
| 업데이트 | TJRA | FileTransfer Update Center | 수동 |
| 관리자 설치 | Server 필요 | 필요 | Viewer 불필요 |

Portable은 Viewer의 설치 형태이며 엔진을 별도로 개발하지 않는다.
Industrial은 Standalone 수용 후 개발하며 관리자 소유 정책을 사용한다. 사용자 변경으로 외부 제한을 해제하지 못하게 한다.

## 4. 요구 기능

### 원격 화면 및 입력 (REQ-010~014)
- 원본 TightVNC 캡처, 변경 영역, Tight/CopyRect, 디코딩 및 렌더링 유지. 불필요한 자체 영상/압축 알고리즘 개발 금지.
- 키보드·마우스, 커서 동기화, 원본 해상도, 선명한 문자/검사 영상, 배율 1:1/자동 맞춤/확대·축소/전체화면.
- 동적 해상도 변경 시 이전 Framebuffer 제거 및 재동기화, 검은 여백/잔상 회귀 검증.
- 다중 모니터(전체/선택), DPI, 고해상도(4K 목표), 한글 키 입력 검증.
- 끊김 상태 및 재접속. 인증/권한 재검증 없는 기존 제어권 복구 금지.

### Windows 시스템 (REQ-020~023)
- Windows Service 자동 시작 및 복구, 로그인 전·후, 로그아웃/사용자 전환, 잠금 화면, UAC 예/아니오, 관리자 프로그램, 지원되는 Windows 보안 입력 경로 검증.
- UAC를 끄거나 Windows Secure Desktop 정책을 약화하는 방식 금지.
- 보호 화면은 별도 관리자 정책 및 실제 OS별 검증 통과 후 허용. 미지원/미검증이면 차단/상태 안내.
- 일반 UI 종료와 서버 서비스 종료 분리.

### 연결 및 편의 (REQ-030~036)
- IP/ID 단일 Connect, LAN 우선, 동일 LAN/허용 내부망, 외부 STUN 직접 P2P, Relay 금지.
- 기존 Directory/인증서 등록 및 Heartbeat, 10자리 ID/QR/자동 등록, 전체 신원 검증, Directory 장애에도 직접 IP 유지.
- 비밀번호 무인 접속 또는 서버 승인; Approval Only, Password Only, Approval or Password, Trusted Device, Disabled.
- 서버 목록/별명/즐겨찾기/최근 기록/검색/카드·목록 전환/저장 비밀번호/자동 접속. 저장 비밀번호는 DPAPI 또는 Credential Manager.
- Server/Viewer 제목 버전 표기. 접속 경로, 상태, 품질, 지연, 전송량 및 진단 복사, 업데이트/롤백.

### 인증 및 권한 (REQ-040~045)
- TLS 1.2 이상, 서버 신원 확인 및 P2P 피어 인증. ID는 공개 식별자이지 인증 수단이 아님.
- 첫 승인/거부/성공 비밀번호 결정은 원자적으로 확정, 명시적 거부 이후 동일 요청 재활성화 금지.
- Normal 1 Viewer, Maintenance 최대 3 Viewer, Controller는 1대. 거부/회수/연결 해제 시 권한 즉시 회수.
- View Only / Control / Privileged Control; 파일·클립보드·보호 화면 별도 허용. 설정 변경은 별도 관리자 권한.
- 외부 비인증 일반 VNC 차단. 무제한 인증·파일·IPC 권한 금지.
- 비밀번호 장문 지원, 서버 검증 정보 Salt/KDF, 반복 실패 제한, 보안 저장소, 비밀 로그 금지.

### 파일 및 클립보드 (REQ-050~052)
- TightVNC Transfer Files 창 기반 양방향 파일/폴더, 진행률·속도, 취소, 덮어쓰기 확인, 완료 후 확정.
- 전송 재개와 SHA-256 무결성은 추가 구현/검증 목표. 범위 제한과 사용자 권한 사용; LocalSystem 임의 파일 접근 금지.
- 양방향 Unicode 텍스트 자동 동기화(권한 및 양쪽 설정 기반), 한글·줄바꿈·반복 방지·크기 제한·연결 종료 시 중지.
- 클립보드 이미지/파일은 초기 제외, Transfer Files 사용. 대용량/일괄 배포는 FileTransfer gRPC 엔진 유지.

### Standalone 성능·설치 및 후속 연동 (REQ-060~073)
- 일반 Adaptive/성능 프로필은 Standalone의 REQ-071에서 검증한다. 접속 없을 때 캡처/인코딩 최소화. 검사 상태 연동은 후속 REQ-060/061이며 자동 제한은 제공 이후 InspectionAwareModeEnabled가 ON일 때만 적용한다.
- 후속 검사 상태 연동은 관리자 선택 설정, 모든 프로필 기본 OFF. OFF에서는 상태 조회/의존성/자동 제한 없이 일반 인증·권한·성능 정책으로 동작한다. ON에서는 읽기 전용 신뢰 상태 확인, 검사 중/상태 불명확·만료 시 저부하 + View Only(입력/파일/클립보드 차단), 정지 확인 및 명시 승인된 유지보수에서만 일반 권한에 따라 제어 허용. 검사 프로그램/PLC 직접 제어 금지. ON 실장비 적용 전 별도 수용 시험; 일반 OFF 제품 출시는 실장비 검사 연동 시험에 의존하지 않는다. ADR-0002 참조.
- Standalone 수용 후에만 공통 Native 엔진을 FileTransfer Master/Slave와 연동하고 기존 TightVNC Provider를 롤백용 유지(REQ-062/063).
- Server/Viewer/Full/Portable 설치, 무결성·제작자 신원 확인, 롤백, GPL 대응 소스, SBOM.

## 5. 초기 범위 제외

자체 캡처/압축/영상 코덱·암호 알고리즘·신뢰성 UDP, 별도 엔진 플러그인 프레임워크, 새 UI 프레임워크, C# 구현 이식, 새로운 Cloud 구축, TURN/Relay, 녹화, 영상/음성 통화, USB, 프린터, 웹 Viewer, 자체 Android 앱은 초기 제외.
초기 Standalone 범위에는 FileTransfer Provider/Configurator/Update Center 연동, 검사 상태 Provider, Industrial 전용 패키지가 포함되지 않는다. Android는 기존 VNC 앱과 안전한 호환을 후속 검토하되 자체 인증 규격 때문에 자동 호환되지 않는다. 암호화 없는 VNC 포트를 인터넷에 개방하지 않는다.

## 6. 기존 작업 참고 (보존, 신규 구현 아님)

- 기존 main 관측 HEAD: 7d3eb044f25cd98deb85404981da48500a4c7aef (2026-12-08 확인 당시).
- `feature/chatgpt-display-quality`: 2c61f04904ea287841d67e04150c963fe64bed41, 0.5.17 해상도 변경/자동 클립보드.
- `feature/chatgpt-short-server-id`: 980c7dd419138476e83d877e677459c479cda94d, 0.5.17 숫자 ID/QR.
- M2 Native 분석/빌드 이력은 있으나 RFB 인증·입력 연결 및 실제 원격 제어 수용 완료가 아니다.
- FileTransfer v1.2.291 관련 소스 확인 이력: MasterRemoteAccessCoordinator, ITightVncViewerLauncher, TightVncViewerLauncher. 실제 현행 버전은 연동 직전에 새로 확인한다.
- 기존 설계에 쓰인 0.5.x 성능/패키지 수치는 새 엔진 실측값이 아니다.

상세 모듈/보안: `02_ARCHITECTURE.md`. 제품 화면/연동: `03_PRODUCT_INTEGRATION.md`. 단계별 합격: `04_VALIDATION_RELEASE.md`.
