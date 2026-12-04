# TJ.RemoteAccess 0.5.10-preview — LAN 안정화 및 최근 접속 서버

## 현장 검증 근거
0.5.9 Directory Manager의 키 경로 유지, 10회 상태 조회, 등록/로그/이력, Oracle 0.5.6↔0.5.7 롤백은 사용자 확인 PASS. 외부 P2P 연결도 확인되었다. 동일 LAN은 Server TCP 15546 및 UDP 15546 시작이 표시된 뒤에도 Viewer가 외부 ICE로 전환되어 65초 타임아웃되었다. 실제 두 PC의 IP/서브넷, Windows Firewall, UDP 도달 여부가 확인되지 않아 현장 원인은 확정하지 않는다.

## 0.5.10 변경
- IPv4 가능/활성 NIC별 UDP 소켓과 해당 서브넷 directed broadcast 및 limited broadcast를 사용한다. 탐색은 최대 3회, 전체 4초 이내, 최대 16개 subnet과 NIC당 64개 응답으로 제한한다. IPv4 미지원 NIC는 건너뛴다.
- Server는 수신 NIC/목적지 및 peer의 동일 서브넷을 확인하고, 실제 OS 응답 경로의 source IP가 일치할 때만 응답을 서명한다. 응답은 임의 포트 대신 UDP discovery 15546에서 송신한다.
- Interactive LAN TCP는 탐색을 성공시킨 Viewer local IP에 bind한다. 기존 nonce/전체 pin 서명, 만료/일회 사용 ticket, TLS/승인·비밀번호 및 desktop guard 정책을 유지한다. TCP 연결 실패까지만 외부 P2P 전환 가능하다. TLS/인증/거절 이후 우회하지 않는다.
- Server 메인 UI의 LAN UDP와 TCP 승인 상태, NIC/IP/마스크, 일치한 query에 대한 응답 및 TCP gate 로그를 확인한다. Viewer Connection > Copy connection diagnostics는 LAN 인터페이스, 송신/수신/거부 횟수, TCP 실패 및 외부 P2P 전환 사유를 제공한다. 간편 ID의 Check connection은 서명된 LAN approval 응답 확인 후 실제 TCP 연결만 별도 점검하고 종료한다. TLS/승인/원격 제어 성공과 구분한다.
- Viewer Connect by ID > Advanced: Authentication=ID access (approval or password), Try verified local LAN ON, External direct P2P OFF는 LAN-only. Directory의 기존 서명된 identity 조회는 여전히 필요하다. STUN 및 외부 ICE는 사용하지 않는다. Optional LAN IP에 Server의 실제 동일 서브넷 IPv4를 지정하면 그 주소에만 UDP query를 보내며 IP 범위 검색은 하지 않는다. 다른 서브넷 주소는 거절한다.
- 설치 및 실행 시 방화벽/라우터는 변경하지 않는다. 신뢰하는 내부 네트워크에서만 관리자의 승인된 UDP 15546 및 TCP Server port+2 정책을 확인한다. TURN/relay 없음. LAN UDP/TCP가 차단되거나 VLAN이 격리된 환경은 이 변경만으로 연결을 보장할 수 없다.

## 최근 접속 서버
Viewer의 미연결 화면에 Recent servers 카드(최대 100개)를 표시한다. 실제 인증된 Welcome 이후의 성공한 접속만 기록한다. 전체 SHA-256 pin으로 중복을 제거하고 최신 순서로 정렬한다. Rename으로 별명을 지정하거나 비워 ID를 기본 표시한다. Connect, Copy Server ID, Remove from history 지원. 기존 TLS profile/Server 등록/권한은 삭제하지 않는다. 다른 PC 또는 certificate 변경 시 기존 full pin과 다르면 실패한다. 직접 IP 접속은 저장된 profile을 다시 사용한다. ID 접속은 저장된 Directory/인증 모드/경로 설정으로 재해석하며 비밀번호/승인은 다시 필요하다. 이전 성공 LAN 주소는 현재 로컬 서브넷에서만 추가 탐색 후보로 사용한다. 오래된 IP가 현재 다른 서브넷이면 자동 탐색만 수행한다.
즐겨찾기: 카드/리스트의 ... 메뉴에서 Add to favorites / Remove favorite. 즐겨찾기를 먼저 표시하고, 같은 그룹 내에서는 최근 연결순으로 표시한다. 재연결과 별명 수정 후에도 즐겨찾기를 유지하고 최대 100개 저장 시 즐겨찾기를 우선 보존한다. Search alias or Server ID에서 별명 또는 전체/부분 ID를 검색한다. Cards/List로 보기 전환한다.
저장: %LOCALAPPDATA%\TJ.RemoteAccess\viewer-recent.json, 사용자별 lock 및 임시 파일 원자 교체. 비밀번호 문자열, 개인키, ephemeral 인증서, 원격 화면, 승인권한은 저장하지 않는다. 온라인 상태는 실제 live check를 구현하지 않았으므로 표시하지 않는다.

## 검증 순서
1. 0.5.10 Compact package로 Server와 Viewer 모두 업데이트. 기존 0.5.7 Oracle Directory 및 0.5.9 Manager는 그대로 사용 가능. Server ID 설정에서 HTTPS directory, LAN discovery, Allow approval/password by ID on local subnet, External P2P를 확인하고 Stop/Start.
2. Server UI LAN UDP/TCP listening 확인. 두 PC 실제 IPv4 및 PrefixLength 확인. Viewer Advanced의 LAN-only 모드로 동일 ID 접속. 4초 탐색 또는 최대 3초 TCP 단계 이후 경로별 진단을 확인한다(Directory 조회 시간은 별도).
3. UDP reply가 없으면 Server 로그에 signed reply sent가 있는지 비교. Optional LAN IP로 exact unicast 시도. 성공하면 브로드캐스트 경로 문제 가능성, 둘 다 실패면 승인된 UDP 경로/Firewall/VLAN 확인. TCP fail이면 TCP 15546 및 routing/firewall 확인. 인증 실패는 외부 fallback하지 않는다.
4. 성공 연결 후 disconnect → Recent servers에 ID 및 시간/경로 표시 확인. Rename, 즐겨찾기, ID/별명 검색, Cards/List 전환, 재실행, 카드 접속, 동일 ID 중복 없음, 기록 삭제, 실제 password/approval 재요구를 확인.
5. 다른 네트워크에서 기존 external P2P 연결, 거절·보기 전용·입력·파일 전송 회귀. 실제 100/125/150/200% DPI UI 확인.
6. Read-only PowerShell: Get-NetIPAddress -AddressFamily IPv4 | Select InterfaceAlias,IPAddress,PrefixLength; Get-NetConnectionProfile; Server에서 Get-NetUDPEndpoint -LocalPort 15546 및 Get-NetTCPConnection -LocalPort 15546 -State Listen. Viewer에서 Test-NetConnection <Server의 실제 LAN IPv4> -Port 15546. TCP probe는 ticket/TLS/승인 성공을 증명하지 않는다. 방화벽 전체 비활성화 금지.

## 배포
Server/Viewer/Setup/Installer 및 Service Preview 제품 버전 0.5.10-preview로 동기화한다. Directory 0.5.7 wire/등록 형식과 Manager 0.5.9는 변경하지 않는다. 개발 PC 테스트/CI와 현장 두 PC 시험은 구분한다. LAN 경로 원인과 해결 여부는 실제 성공 전 확정하지 않는다.
