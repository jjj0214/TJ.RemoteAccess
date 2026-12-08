# 03 — 제품 UI/UX·Adaptive·FileTransfer 연동 Rev.1.1

## 1. Server UI

목업의 구성과 상태를 아래처럼 구현한다. 모든 상태 및 측정값은 실제 상태에서 가져온다.
```text
TJ.RemoteAccess Server v0.6.0-preview
[Server Running / Stopped] [Start/Stop Server]
Your Server ID: 482-731-5963 (예시) [Copy] [QR]
Directory: Ready / Unavailable    Route: LAN / P2P
Viewers: 0/3   Controller: None   Performance: Balanced
LAN Access | External P2P | Authentication | Auto Start | Protected Desktop
Active Connections: device / route / role [Disconnect]
[Settings] [Diagnostics] [Update]
```
Server UI 닫기/최소화는 트레이; 실제 서비스 중지와 구분. 중복 실행 방지, 트레이 상태 및 접속 수 표시. Server의 시작 자동화는 서비스 설치 및 관리자 정책에 따른다.

| 설정 | 내용 |
|---|---|
| General | 이름, 자동 실행, 트레이 |
| Connection | IP/포트, LAN/P2P |
| Security | 비밀번호, 승인, 신뢰 장치 |
| Access Policy | 제어권, 파일, 클립보드, 보호 화면 |
| Performance | 품질 및 자원 상한 |
| Directory | 등록, 숫자 ID, QR |
| Diagnostics | 접속/실패 원인/자원 |
| Update | 버전 확인, 업데이트/롤백 |

Viewer 비밀번호 입력창과 Server 승인창을 동시에 표시할 수 있다. Server 요청 창은 Allow Control / View Only / Reject. 명시적 거부 이후 동일 요청을 재활성화하지 않는다. 미설정 비밀번호는 승인만. 정책에 따라 승인창·비밀번호 입력을 표시하고 최초 확정된 인증 결과를 원자적으로 처리한다.
Viewer 권한과 실제 승인된 요청 신원을 정확히 표시한다. 승인창 자동 종료·시간 초과·취소·중복·트레이 미실행 상태를 검증한다.

## 2. Viewer UI

```text
TJ.RemoteAccess Viewer v0.6.0-preview
Server ID / IP Address [                         ] [Connect]
Saved Servers [Search] [Grid/List] [+ Add]
Office Workstation | 192.168.0.100 | LAN | [Star] [Connect]
Inspection PC 01  | (IP/ID)      | Industrial
Home PC           | (ID)         | External P2P
Secure Connection | Directory status | Settings
```
예시 IP/ID는 실제 제품 초기값이 아니다. Online/Offline은 실제 확인된 상태와 확인 시점을 표시하고, 확인 불가와 오프라인을 구분한다.
별명, IP/ID, 확인된 장치 신원, 즐겨찾기, 마지막 성공 경로, 배율/화질, 인증 방식 저장. DPAPI/Credential Manager로 비밀번호를 사용자와 장치 신원에 바인딩하고 일반 설정 파일과 분리. 저장 여부 선택 및 삭제 기능.
IP/ID 자동 구분, QR 표시, 한 번 저장 후 안전한 자동 접속, 최근 목록/검색 및 편한 카드/리스트 전환.

### 접속 중 Toolbar
Full Screen | Fit | Monitor | Keys | Files | Clipboard | Quality | Info | Disconnect.
서버 별명·경로·암호화·권한 상태, 실제 해상도/배율, 측정한 FPS/RTT/전송량/입력 반응 지연을 구분 표시. 상태가 불명확한 값을 임의 생성하지 않음.
원본 해상도 표시, DPI 및 고해상도 대응, 모니터 선택/전체, 해상도 변경시 이전 framebuffer 제거, 좌표/배율 재계산, 검은 영역 회귀 테스트.
설정 창, 목록, 메시지, 오류 코드의 글꼴/여백/잘림을 100~200% DPI 등 실환경에서 검증. 원본 엔진 UI 최대 활용, 새 UI 프레임워크 불필요.

## 3. Performance Profiles / TJRA Adaptive

| 모드 | FPS 상한 초기 후보 | 화질 | 부하 | 파일 |
|---|---:|---|---|---|
| Inspection | 10 | 선명도 우선 | 최소화 | 제한/중지 |
| Balanced | 30 | 자동 | 균형 | 동적 제한 |
| Performance | 60 | 응답 우선 | 허용 자원 | 일반 |
| Standby | 0 (전송 목표) | 해당 없음 | 최소화 | 없음 |

FPS는 측정값/보장값이 아닌 초기 제한 후보. 실제 원본의 RFB 갱신 구조에 맞춰 부하와 선명도를 검증. 화면 변경이 없으면 전송 최소화. CopyRect/Tight 유지, 네트워크 정체에는 버퍼 제한 및 정상 재동기화, 다중 Viewer의 캡처 공유 가능성 검증.
검사 중 원격 프로세스 자신의 캡처·인코딩·파일 처리만 제한한다. 검사 앱/PLC 설정과 실행 상태에 직접 개입하지 않는다. GPU/CPU 점유, 전송 정체, 신뢰된 검사 상태를 고려하고 실제 검사 상태 불명확/정보 만료 시 Inspection 유지. Industrial은 검사 가동 중 또는 상태 미확인/만료 시 저부하 + View Only 기본(입력·파일·클립보드 차단). 신뢰된 검사 중단 확인 및 명시 승인된 유지보수에서만 정책에 따라 제어/파일 허용. 상태 변경 즉시 권한 회수, 입력 상태 해제 및 진행 작업 안전 중지. 실장비 검증 전 활성화하지 않는다.
검사 중/중단/상태 불명확/Viewer 없음의 전환을 실제 검증한다. 정책을 일반 사용자가 변경하여 안전 상한을 해제하지 못하게 한다.
원본 대비 성능을 비교하고, 입력 응답과 검사 사이클 안전성을 파일 전송 처리량보다 우선한다.

## 4. Transfer Files / Clipboard

```text
TJRA File Transfer (Secure Session)
Local PC [path]            Remote PC [approved path]
[folders/files]            [folders/files]
[Upload ->] [<- Download] [Cancel]
progress / bytes / speed / result / reason
```
TightVNC 창/기능을 활용해 파일·폴더 업다운로드, 진행률/속도, 취소, 덮어쓰기 확인, 완료 전 임시 파일, 무결성 검증(SHA-256 후보), 전송 재개 후보를 구현한다.
파일 경로 및 재분석점·권한 경계를 검사하고, 임의 LocalSystem 접근을 허용하지 않는다. 권한 회수 시 안전하게 작업을 종료. 부분 파일 처리, 복구, 중복, 저장 공간 부족을 검증.
Unicode 텍스트 클립보드 자동 양방향 동기화는 별도 설정과 제어권/정책을 확인하고 한글, 줄바꿈, 크기 제한, 반복 동기화 방지, 세션 종료 및 권한 회수 시 중지를 시험한다. 이미지/파일 클립보드는 초기 제외.
FileTransfer gRPC를 사용하는 일괄 배포와 TJRA 대화형 파일 창을 분리한다.

## 5. PIE.FileTransfer 공통 엔진 연동

기존 Master (.NET 10 WPF) 및 Slave (.NET 서비스)의 gRPC 전송/상태/장비 운영 구조를 변경하지 않는다.
v1.2.291에서 MasterRemoteAccessCoordinator, ITightVncViewerLauncher, TightVncViewerLauncher를 확인했다. 현재 버전은 연동 전 재검토한다.

```text
IRemoteAccessProvider
  TightVncRemoteAccessProvider (Legacy rollback)
  TjraRemoteAccessProvider
```

| 계약 | 책임 |
|---|---|
| Validate | 설치 경로, 제작자/해시/버전/manifest 검증 |
| Launch | 정확히 검증된 Viewer 실행 |
| Connect | 해당 장비 접속 요청 |
| GetStatus | 현재 세션 및 상태 조회 |
| Disconnect | 정상 접속 종료 |
| GetCapabilities | 기능 및 프로토콜 호환 |
| CheckVersion | 설치 버전/업데이트 확인 |

기존 Viewer 프로세스 식별 및 검증을 유지하고 비밀번호/장기 토큰을 명령줄이나 로그로 넘기지 않는다. 제한된 독립 실행 연동 계약을 사용한다.
GPL 적용 범위와 통신 인터페이스 결합 정도를 배포 전에 별도 검토. FileTransfer와 직접 DLL 링크하지 않는다.
Master에는 동일 TJRA Viewer, Slave에는 동일 TJRA Server/Tray 배포. 독립 제품과 다른 엔진을 만들지 않는다.

### Configurator 설정
Remote Access Provider: TJRA Native / TightVNC Legacy / Disabled.
LAN Only, Automatic Startup, Adaptive Inspection Mode, External P2P, Protected Desktop Access, Normal/Maintenance.
Industrial 기본: LAN Only, 외부 P2P/Directory OFF, Adaptive ON 목표. LAN Only가 외부 허용보다 우선. 보호 화면은 관리자 정책 및 검증에 따라 제한.
기존 TightVNC와 신규 Native가 동시에 기본 서버로 실행되지 않도록 사전 조사, 전환, 정상 상태 확인, 롤백. 레거시 제거·서비스 변경은 별도 승인 후 진행.

### Update Center
FileTransfer 관리 설치에서는 Update Center가 업데이트 권한을 단독 관리. TJRA 자율 업데이트와 중복 실행하지 않는다. 활성 접속/검사 상태에서 기본 연기, 운영자 승인된 유지보수 시간에 전환. 실패 시 검증된 이전 Provider 복구.
기존 WOL, 장비 모니터링, 최적화, gRPC 및 응용프로그램 일괄 배포 로직은 유지.

## 6. 설치 및 Windows 식별자

| 항목 | 계획 |
|---|---|
| 서비스 | TJRA.NativeServer |
| 표시명 | TJ Remote Access Service |
| 설치 경로 | C:\Program Files\TJ.RemoteAccess |
| 공용 설정 | C:\ProgramData\TJ.RemoteAccess\Native |
| 사용자 설정 | %LOCALAPPDATA%\TJ.RemoteAccess\Native |
| 레지스트리 | HKLM\SOFTWARE\TJ\RemoteAccess\Native |
| 로그 | C:\ProgramData\TJ.RemoteAccess\Logs\Native |
| 방화벽 규칙 | TJ Remote Access Native |
| IPC namespace | TJRA.Native |
| 설치 제품 ID | 독립 Native 제품 ID |

이름/포트/경로는 Phase 0 충돌 조사 및 권한 확인 후 확정. 기존 TightVNC와 TJRA 0.5.x의 Mutex, pipe, 공유 메모리, hook DLL, 서비스 및 패키지 ID를 분리. 임의 방화벽/서비스 변경 없음.
설치: Server Only, Viewer Only, Full, Portable Viewer. Viewer 휴대용은 서비스·관리자 설치 불필요 목표. 일반/공용 설정 분리 및 ACL, 사용자별 비밀번호 저장.

## 7. 진단 및 상태 코드

Server, Connection, Security, Session, Directory, P2P, Desktop, Performance, File Transfer, Update 로그를 구분. 진단 복사 버튼으로 버전/서비스/경로/오류/자원 요약. 비밀번호, 개인키, 인증 토큰, 클립보드 및 민감 본문 제외. 불필요한 개인정보 최소화 및 로그 보존량 제한.

| 코드 | 표시 |
|---|---|
| DIRECTORY_UNAVAILABLE | ID 서버 연결 실패 |
| SERVER_OFFLINE | 서버 미등록 또는 종료 |
| IDENTITY_CHANGED | 인증 정보 변경 |
| AUTH_REJECTED | 접속 인증 거부 |
| AUTH_TIMEOUT | 인증/승인 시간 초과 |
| P2P_UNAVAILABLE | 직접 P2P 불가 |
| SESSION_LIMIT | 최대 접속 수 초과 |
| PROTECTED_DESKTOP_DENIED | 보호 화면 정책/권한 부족 |
| CAPTURE_UNAVAILABLE | 화면 캡처 불가 |
| UPDATE_ROLLED_BACK | 업데이트 실패 및 복구 |

실제 오류 원인과 원본 오류 코드를 보존하되 민감 정보는 제외한다. Ready/Online과 실제 접속 성공을 혼동하지 않는다.
