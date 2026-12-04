# TJ.RemoteAccess 0.5.11-preview — 통합 연결 / 라우팅 가능한 내부망 / 제거 개선

## 현장 재현 및 범위

0.5.10에서 Viewer 192.168.110.103/24(유선), Server 192.168.193.115/24(Wi-Fi)의 TCP 15544 및 15546 도달은 성공했다. UDP 15546 탐색은 sent=6/replies=0/rejected=0이며, Server NIC 목록에 Viewer와 동일한 서브넷이 없었다. 따라서 기존 same-subnet-only 경로는 적용되지 않는다. 외부 P2P의 정확한 실패 원인(NAT 등)은 아직 확정되지 않았다.

0.5.11은 기존 동일 서브넷 경로를 유지하고, **명시적으로 허용한 사설 IPv4 대역**의 직접 TCP 경로를 추가한다. Oracle Directory 0.5.7 / Manager 0.5.9는 유지한다. 기존 Directory lease 필드와 서명 형식을 사용하므로 Directory 재배포가 필요하지 않다. Windows 서비스, 방화벽, 라우터, 기존 인증서/ID, 등록 상태는 자동 변경하지 않는다.

## Server 설정 (최초 1회)

1. 양쪽 PC에 동일한 0.5.11 Compact 설치본을 설치한다. Server를 포함하여 업데이트 전에 트레이에서 Exit TJ.RemoteAccess로 완전히 종료한다.
2. Server ID...에서 HTTPS directory, LAN discovery (IPv4), Allow approval/password by ID on local subnet을 활성화한다. External P2P는 필요할 때만 활성화한다.
3. Allowed routed CIDRs에 실제 Viewer 주소를 명시한다. 현장 검증은 **192.168.110.103/32**부터 권장한다. 관리자가 전체 Viewer 서브넷 접근을 승인했을 경우 192.168.110.0/24도 가능하다. 여러 CIDR은 쉼표/세미콜론/공백으로 구분한다. RFC1918 이외, 전체 인터넷 범위, 비정규 네트워크 주소는 거부한다. 기존 설정이 없으면 routed access는 OFF이다.
4. Save 후 Stop → Start. TCP 15546 listening 및 Routed private LAN enabled 로그를 확인한다.
5. 기존 Advertised IP는 변경하지 않아도 된다. Viewer에서 최초 연결에 실제 Server private IPv4를 지정하면 된다. Server의 Advertised IP에 192.168.193.115를 명시적으로 지정하는 선택지도 있다. 이 경우 기존 Directory에 해당 사설 주소가 서명된 endpoint로 공개되므로 관리자가 이를 허용한 경우에만 사용한다. 이 설정은 여러 NIC 주소를 자동 공개하지 않는다.

## Viewer 통합 연결

- 메인 툴바 또는 Connection 메뉴의 Connect (ID or IP)...에 Server ID 또는 IP/hostname을 입력한다. 정상 Server ID는 32자리 hex(구분용 하이픈/공백 허용)로 구분한다.
- ID 모드: Server ID + Internal IPv4(선택) → Connect. 현장 최초 시험은 Internal IPv4 = 192.168.193.115. 별도 IP 접속용 비밀번호 입력란은 숨긴다. 연결된 후 기존 승인/비밀번호 선택 창에서 인증한다.
- Advanced ID settings...에서 Try verified local LAN ON / External direct P2P OFF를 선택하면 외부 P2P 없이 검증한다. LAN IP는 정확한 사설 IP를 입력한다. 기존 ID connection check / advanced... 메뉴의 HTTPS/UDP/TCP/STUN 진단은 유지한다.
- IP 모드: Host = 192.168.193.115, Password TLS port = 15545, Server에서 미리 활성화한 비밀번호. 최초에는 전체 SHA-256 fingerprint 확인이 필요하다. 비밀번호는 저장하지 않는다. 15545의 실제 통신 가능 여부는 별도 확인한다.
- 기존 paired TLS 프로파일은 Connect saved로 접속한다.
- 인증 성공한 ID 연결에서 마지막 성공한 LAN/routed IPv4와 전체 SHA-256 pin을 최근 서버 이력에 저장한다. 별명/즐겨찾기 유지. 이후 동일 ID에 저장된 정확한 주소를 다시 사용한다. Directory 서명과 TLS/승인은 매번 필요하다. 주소가 바뀌면 새 주소를 지정한다.

## 경로 및 보안

- 기존 same-subnet: NIC별 UDP 15546 signed discovery → endpoint-bound 15초 one-use ticket → TCP 15546 → mutual TLS → local approval 또는 password. 그대로 유지.
- Routed: Directory에 등록된 ID/full pin + 정확한 private IPv4(사용자 지정, 성공 이력 또는 서명된 기존 Advertised IP)를 사용한다. Server에서 source CIDR이 승인된 실제 cross-subnet TCP 연결에만 fresh nonce / Viewer pin / Server ID를 묶은 TCP challenge를 허용한다. Server가 해당 TCP endpoint의 signed lease를 응답한다. 같은 stream에서 mutual TLS를 수행하며 Viewer cert pin이 challenge와 일치해야 한다. 기존 interactive rate limit, desktop guard, approval/password 정책을 통과한 후에만 Welcome 및 화면/입력/파일 사용을 허용한다. TCP challenge 동시 처리 최대 3, 새 routed challenge 5회/초 이하, 짧은 deadline. 같은 서브넷에서는 기존 UDP ticket을 계속 요구한다.
- Auto: signed same-subnet discovery → 정확한 승인된 cross-subnet private route → 외부 direct P2P. 연결 전 경로 도달 실패/서명 응답 미수신에만 외부 경로 시도를 허용한다. 잘못된 signed response, pin, TLS 또는 승인 실패는 terminal이다. LAN-only는 외부 시도 금지.
- 내부망 주소 범위를 스캔하지 않는다. 기존 공인 IPv4 ICE 제한, TURN/relay 금지 유지. 정확한 내부 주소가 없고 Directory에 공인 주소만 등록되어 있으면 cross-subnet 자동 발견은 불가능하다. 사용자 지정/이력/명시적 Advertised IP가 필요하다.
- 네트워크 관리자 허용 범위를 넘어서는 경로는 열지 않는다. 현장의 방화벽/라우팅/실제 2PC 승인은 별도 검증이다.

## 제거 개선

- Compact Inno Setup은 Server의 전체 tray lifetime mutex와 Win32_Process 확인을 통해 실행 중 Server/Viewer/Setup/P2P 및 별도 Service/Agent가 있으면 파일 변경을 차단한다. 강제 종료/서비스 중지/방화벽 수정은 하지 않는다. Exit 후 다시 설치/제거한다. 서비스 감독이나 별도 Preview 시작 예약 작업을 사용한다면 별도 관리 절차로 비활성화한다.
- 추가 작업 Remove obsolete Lab Server / Viewer / Setup (keep certificates and settings)를 명시적으로 체크하면 신규 설치 완료 후 Lab을 정리한다. 체크하지 않은 설치 및 silent /TASKS= 에서는 정리하지 않는다. 실패하면 로그와 비정상 종료 코드(20)를 남기고 신규 설치는 유지한다.
- Lab 정리는 현재 사용자 Programs\\TJ.RemoteAccess.Lab, 해당 계정/실행 경로의 root logon task와 실제 대상이 정확히 일치하는 시작 메뉴/바탕화면 .lnk만 처리한다. 공용 링크의 권한 부족 또는 reparse-point 등은 무시하지 않고 실패/보류한다. 다른 사용자/Preview/타 프로그램 링크와 인증서/설정/최근 서버 이력은 보존한다. 작업 표시줄/시작 고정은 수동 고정 해제한다.
- Lab 빌드/소스/테스트는 공용 엔진 회귀 검증에 필요하므로 제거하지 않는다.

## 인수 테스트

1. 동일 0.5.11 Server/Viewer에서 위 현장 설정, Advanced LAN-only + exact 192.168.193.115 연결 → Server signed challenge, TLS, 승인 후 Welcome 및 화면 표시. Viewer 상태 ID / Routed LAN / direct TLS 확인.
2. 동일 ID를 재접속하여 최근 이력 IP/별명/즐겨찾기 유지. Server 허용 CIDR 제거 후 Stop/Start하여 routed 접근 거부 확인. 잘못된 Server ID/인증서, 승인 거부 시 접속 불가 확인.
3. 기존 same-subnet, external P2P, IP+password, paired TLS, ViewOnly/Controller, 파일 송수신 회귀 확인.
4. Server가 실행 중인 상태에서 제거 시 차단 → 트레이 Exit 후 제거 → Server/Viewer/P2P 잔류 프로세스 없음, 프로그램/바로가기 제거, 인증서/ID/이력 보존 확인.
5. Lab cleanup 체크/미체크 및 실제 Lab 바로가기/예약 작업 삭제, 현재 Preview 링크 보존, 고정 아이콘 수동 정리. CI에서는 disposable fixture를 사용한다. 실기 PC의 제거를 자동화 테스트가 대신하지 않는다.

## 검증 경계

로컬 .NET Release 빌드와 실제 로컬 TCP/서명/mutual TLS fixture, CIDR/잘못된 pin 회귀는 검증 대상이다. 실제 Windows 두 PC(유선/Wi-Fi) 사이 승인 및 GUI DPI, Inno Setup의 실제 패키징 및 설치/제거 CI는 별도 완료 여부를 확인해야 한다. 코드 서명, Manager 자체 업데이트, 실시간 온라인 상태는 본 변경 범위에 포함하지 않는다.
