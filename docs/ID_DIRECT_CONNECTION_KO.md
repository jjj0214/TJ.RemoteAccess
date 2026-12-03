# TJ.RemoteAccess 외부망 ID 직접 연결 개발 / 배포 가이드

## 1. 목적 및 현재 상태

서로 다른 인터넷망의 Server와 Viewer가 고유 ID로 연결한다. 중앙 서버는 등록, 주소 확인(STUN), 연결 협상만 담당한다. 화면, 키 입력, 클립보드, 파일 데이터는 ICE로 선택한 직접 UDP 경로의 WebRTC Reliable Ordered DataChannel 및 기존 TLS 인증 세션을 통해 양 PC 사이에서 전달한다. TURN/Relay는 사용하지 않는다. 직접 연결 실패 시 실패를 표시하며 포트포워딩, 방화벽 자동 변경, 중계 서버로의 자동 전환은 하지 않는다.

- Server ID: 인증서 SHA-256 앞 128비트(32 hex, 8자씩 4그룹). IP 변경에도 인증서가 같으면 유지된다. 인증서 재발급 시 ID도 변경된다.
- 기존 IP/TLS 접속 및 선택적 LAN ID 검색(IPv4 동일 서브넷 UDP 15546)은 유지한다.
- Directory: 서명된 lease, 30초 heartbeat, 120초 expiry. 정상 Stop 시 서명된 등록 해제 시도. P2P 가능 여부(ExternalP2p)도 서명에 포함하며 엔진이 없거나 P2P가 비활성화되면 Viewer가 외부 연결을 시작하지 않는다. 등록은 직접 연결 성공을 보장하지 않는다.
- P2P: 서명된 offer/answer/reject/poll/fetch, 일회성 세션 ID, 90초 만료, pin과 세션 일치 확인, 제한된 mailbox 및 HTTP 요청 제한. P2P 요청은 Server 측 명시적 승인 후 기존 인증서 또는 비밀번호 TLS 인증을 거친다.
- IPv4/UDP만 지원한다. NAT 유형, CGNAT, UDP 차단, 네트워크 정책에 따라 직접 연결 불가능할 수 있다.
- 신규 Pion carrier 소스와 .NET 통합 및 설치 패키지 스크립트는 반영했다. .NET 테스트는 통과했다. Go 의존성 복원/빌드, 실제 ICE 전송 시험, .NET 10 배포 빌드, 신규 설치본, 물리 PC 간 외부망 검증은 아직 완료되지 않았다. 검증된 출시본으로 간주하지 않는다.

## 2. 중앙 서비스 준비 (승인된 Linux VM 또는 자체 서버)

ID Directory와 STUN을 같은 공인 접속 가능 서버에 구성할 수 있다. 계정, VM, 도메인, 공인 HTTPS 인증서는 운영자가 준비한다. 무료 VM은 선택지이며 실제 비용/쿼터/가용성은 공급자 조건에 따른다. 회사 네트워크의 외부 연결은 사전 승인된 환경에서 검증한다.

### ID Directory

id-directory.yml CI에서 .NET 10 LTS self-contained Linux x64/arm64 publish를 수행한다. 직접 빌드 예시(.NET 10 SDK 필요):

```bash
dotnet publish src/TJRemoteAccess.Core/TJ.RemoteAccess.Directory.csproj -c Release -p:TjraIdTargetFramework=net10.0 -r linux-arm64 --self-contained true -o out/id-directory/linux-arm64
```

x64 VM은 linux-x64를 지정한다. 비관리자 서비스 계정과 보호된 설정 파일을 사용한다. 공인 인증서의 개인키/비밀번호는 소스나 로그에 넣지 않는다. 설정 예시:

```text
ASPNETCORE_URLS=https://0.0.0.0:8443
ASPNETCORE_Kestrel__Certificates__Default__Path=/etc/tjra/tls/directory.pfx
ASPNETCORE_Kestrel__Certificates__Default__Password=<보호된 환경 파일에서 제공>
Directory__AllowedServerPins=<Server 전체 SHA-256 64hex, 복수이면 쉼표 구분>
```

Server 등록은 명시적 allowlist를 기본으로 유지한다. AllowOpenRegistration은 공개 운영에서 활성화하지 않는다. HTTPS 인증서의 도메인 일치와 신뢰 체인을 확인하고 전달 헤더를 무조건 신뢰하지 않는다. GET /health의 relay=false를 확인한다. 전역 HTTP 요청 제한은 1200/분, 등록 상한은 10000이나 heartbeat와 약 4초 간격 P2P poll 등의 실제 부하 때문에 동시 운영 가능 수는 이보다 낮다. 운영 부하에 맞춰 용량/제한을 검증한다.

### STUN (중계 기능 없이)

운영자가 승인한 STUN endpoint를 사용한다. 자체 coturn 배포 시 예시:

```text
listening-port=3478
stun-only
no-tcp
no-tls
no-dtls
no-udp-relay
no-tcp-relay
no-cli
```

설치된 coturn 버전의 설정 지원 여부를 확인하고, 서비스 계정/접근 정책/요청 제한 및 모니터링을 구성한다. 공개 STUN 서비스의 악용과 비용을 방지한다. TURN 할당이 불가한지 별도 확인한다. 중앙 호스트에는 승인된 HTTPS TCP 포트(예: 8443) 및 STUN UDP 3478만 필요한 범위에서 허용한다. Server/Viewer PC의 라우터에 새로운 포트포워딩은 설정하지 않는다. 양 PC에서 HTTPS 및 ICE/STUN에 필요한 UDP 통신이 허용되어야 한다.

예시 주소: https://directory.example.com:8443 및 stun:directory.example.com:3478. 예시는 실제 배포 주소로 교체한다. 클라우드 생성/설치/인증서 발급/방화벽 설정을 프로그램이 자동 수행하지 않는다.

## 3. 설치본 생성 및 검증 게이트

- tools/go.mod의 Pion WebRTC v4.2.29(MIT)와 tools/p2p_sidecar.go를 사용한다. 직접 ICE 후보(host/srflx/prflx), UDP4, ordered reliable channel, 기존 TLS를 stdio 스트림으로 전달한다. TURN 설정/relay 후보는 거부한다.
- Go module 복원, checksum 검증, vendor source 및 라이선스 포함, 실제 carrier 양방향 1MiB 무결성/거부 시험을 CI에 구성했다.
- Compact Installer는 Go carrier 시험 및 빌드와 신규 실제 프로세스 통합시험(TJ.RemoteAccess.P2p.Tests.csproj)이 모두 성공한 경우에만 설치본을 생성한다. 신규 시험은 실제 carrier 프로세스 두 개와 로컬 HTTPS Directory, 로컬 STUN Binding 응답기, 서명된 offer/answer, 인증서/비밀번호용 TLS 경로, 양방향 1 MiB 이상 데이터 비교를 수행한다. 테스트 바이너리 누락 또는 TRX 테스트 수 부족/실패 시 설치본 생성을 차단한다. 비밀번호 모드는 TLS 전송 경로 시험이며 실제 GUI 비밀번호 로그인 검증과는 구분한다. Server/Viewer 양쪽의 P2p.exe, SHA-256 및 대응 소스/의존성 산출물을 확인한다.
- 개발 PC의 .NET SDK는 9.0.318이며 .NET 10 빌드는 NETSDK1045로 실패했다. Go 모듈 서버의 DNS/네트워크 접근이 불가능하여 go.sum 생성 및 Go 컴파일/실행 검증도 남아 있다. 인터넷 연결 가능한 승인된 CI에서 p2p-transport-probe.yml, id-directory.yml, compact-installer.yml을 실행하고 결과를 확인한다.
- 2026-12-03 후속 검증: .NET Release build 및 P2p.Tests 프로젝트 compile 0 warnings/0 errors, Lab 238/238, Preview 62/62, Directory 18/18(공유 시험 별도 재실행), Python 회귀 PASS, git diff --check PASS. P2p.Tests에서 실제 carrier 누락 시 의도한 빌드 차단 오류를 확인했다. Go 바이너리 미생성으로 실제 프로세스 통합시험 2건은 미실행이다. 실제 외부망 화면 전송 PASS를 의미하지 않는다.
- 최초 CI(26e5f97): Windows/Linux Core CI 및 Linux P2P 시험/빌드 PASS, Windows Go P2P 시험/빌드 PASS. .NET 10 Directory/Windows 통합 시험 실패, Compact Installer Go module 복원 실패. .NET 10 대상 프레임워크 선택 및 별도 복원 경로를 명시하고, 패키징 Go 실행 작업 디렉터리를 명시하는 후속 수정으로 재검증한다. 신규 설치 EXE 및 Linux 운영 산출물은 CI 성공 전까지 사용하지 않는다. 실제 외부망 접속 인수 시험은 별도다.

## 4. 외부망 최종 검증 (가장 중요한 인수 시험)

1. 서로 다른 인터넷망에 연결한 테스트 PC 2대를 준비한다. 예: Server는 가정용 공유기, Viewer는 모바일 핫스팟. 같은 LAN이나 VPN이 아닌지 확인한다. 승인된 환경의 중앙 Directory 및 STUN이 동작해야 한다.
2. 동일한 신규 설치본 설치 후 Server UI의 Server ID...를 연다. Copy ID로 고유 ID를 복사하고 Copy SHA-256으로 전체 pin을 확보한다. Directory 등록 allowlist에는 전체 pin을 추가한다.
3. Server에서 HTTPS directory와 External P2P (no relay)를 활성화한다. 실제 Directory URL과 승인된 STUN URL을 지정한다. LAN discovery는 OFF. Save 후 Stop/Start하여 등록 상태를 확인한다. Advertised IP는 별도 직접 TCP 접속에 필요한 경우만 지정한다.
4. Viewer의 Connect by ID...에서 같은 Directory URL, STUN URL, Server ID를 입력한다. 외부 P2P를 활성화하고 LAN 검색은 OFF로 한다. 인증서 Pair 또는 비밀번호 TLS를 선택한다.
5. Server에 표시되는 해당 접속 요청을 확인하고 승인한다. Viewer에서 최초 비밀번호 접속 시 독립적으로 전달받은 Server 전체 SHA-256 pin과 비교한 후 인증한다.
6. Connection info에서 ID / External P2P / direct TLS 경로를 확인한다. 실제 화면, 입력, View-only, 파일 양방향 전송과 SHA-256, 클립보드 승인 정책을 확인한다. 중앙 호스트에서 화면/파일 데이터가 중계되지 않는지 네트워크 사용량으로 확인한다.
7. 승인 거부, 틀린 비밀번호, 잘못된 ID/pin, 만료/재생, Server Stop, 네트워크 변경/재접속, Directory 장애, UDP 차단과 CGNAT 환경을 검증한다. 불가능한 경로는 명시적 실패로 종료되어야 한다. 자동 Relay 전환은 없다.
8. 장시간 CPU/RAM/네트워크 부하 및 검사 PC Tact 영향은 별도 측정한다. 기존 IP 연결 및 LAN ID 연결의 회귀도 최종 확인한다.

LAN ID 호환 검증은 Directory/외부 P2P OFF, LAN discovery ON, Viewer Search local LAN ON으로 수행한다. 동일 subnet에서 승인된 UDP 15546 범위와 기존 TLS 포트를 확인한다. 기존 IP 접속은 종전 방식대로 사용한다.

## 5. 출시 조건

Go 엔진 빌드 및 실제 carrier 시험, .NET 10/installer CI, 승인된 외부망 실기(최소 2개 NAT), 연결 실패/보안/성능 시험이 모두 통과할 때 출시한다. P2P-only 정책으로 모든 NAT에서 접속을 보장할 수는 없다. 상용 원격 프로그램 수준의 접속 성공률이 필수이면 향후 별도 비용/정책 승인을 받아 Relay 도입을 검토한다.

참고: https://www.rfc-editor.org/info/rfc8445/ , https://www.rfc-editor.org/info/rfc8489/ , https://github.com/pion/webrtc , https://github.com/coturn/coturn
