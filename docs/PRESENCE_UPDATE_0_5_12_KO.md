# TJ.RemoteAccess 0.5.12-preview / Directory Manager 0.5.10-preview

## 범위

- 0.5.11 Server/Viewer의 통합 ID/IP 연결, 동일 서브넷 LAN 및 허용된 CIDR의 routed LAN, 외부 direct P2P, TLS/승인, 최근 서버와 Compact 설치/제거 로직은 유지한다.
- 사용자에게 보이는 등록 상태, 최근 서버 연결 설정, 검증된 업데이트 확인 및 준비 기능을 추가한다.
- Server/Viewer/Setup/Compact/별도 Service Preview는 0.5.12-preview, Directory Manager 앱은 별도 버전 0.5.10-preview다. Oracle Directory 서비스 0.5.7과 기존 API/서명된 lease 형식은 변경하지 않는다. 자동으로 운영 서버, 방화벽, Windows 서비스 또는 등록을 변경하지 않는다.

## 최근 서버 상태

Recent servers의 Cards/List에 Directory 등록 상태 및 조회 완료 시각을 표시한다.
- Directory registered: 저장된 전체 SHA-256 pin과 ID, 유효한 서명 및 lease를 모두 검증했다. 현재 TCP 연결/승인/화면 접속 성공을 보증하는 표시는 아니다.
- Not registered: 저장된 HTTPS Directory가 현재 404를 반환했거나 올바른 서명이 검증된 offline lease를 반환했다. PC 전원 꺼짐과 동일하지 않다.
- Identity invalid: 다른 pin/인증서 또는 서명 검증 실패. 재인증/등록 확인이 필요하다.
- Status unknown: 네트워크/TLS/HTTP 429·503/잘못된 응답/시간 만료 등. Offline으로 오인하지 않는다.
- Direct IP / not monitored: Directory 연결 이력이 없는 IP/프로파일 연결. 직접 포트나 원격 데스크톱을 주기적으로 탐색하지 않는다.

Check status로 수동 확인한다. Auto status (60s idle)를 사용자가 체크하고 안내에 동의하면, 최근 서버 화면이 표시되고 연결 중이 아닐 때만 이전 완료 후 60초 간격으로 조회한다. 새 Viewer 시작 시 자동 조회는 OFF로 시작한다. 현재 저장된 Directory 주소에 등록된 ID만 HTTPS GET으로 확인한다. 비밀번호, 파일, 화면 또는 연결 승인을 요청하지 않는다. 조회당 6초, 최대 동시 3건, 라운드 전체 45초로 제한하고, 오래 전에 확인한 항목을 우선 처리한다. 오류로 완료되지 않은 항목은 시간이 지나면 unknown/not checked로 남는다. 확인 결과는 메모리에만 보존한다. 서명된 lease의 유효기간(120초)을 지나면 registered로 계속 표시하지 않는다. Server 측 heartbeat는 30초이므로 전원 단절/등록 해제 감지는 즉각적이지 않을 수 있다.

## 최근 서버 연결 설정

ID access (approval/password)로 연결에 성공한 항목에서 ... > Connection settings...를 선택한다.
- Try local LAN / authorized routed LAN: 동일 서브넷 UDP 또는 승인된 사설 routed TCP를 사용한다.
- Allow external direct P2P: 외부 P2P 허용 여부를 지정한다. 두 경로를 모두 OFF하는 것은 허용하지 않는다.
- Preferred internal IPv4: 사용자가 직접 지정하거나 성공한 연결에서 저장된 정확한 주소. 비워 두면 기존 탐색 경로를 사용한다.
- 원래 Server ID, 전체 pin, Directory, 별명/즐겨찾기, 마지막 성공 시각과 실제 경로는 변경하지 않는다. 사용자가 설정한 주소가 실제로 연결된 주소라는 의미는 아니다.
- 최근 서버 카드/리스트 재접속에 적용한다. 기존 IP/password 프로파일 및 paired 인증서 프로파일은 기존 관리 기능을 사용한다. 승인/비밀번호를 자동 저장하거나 우회하지 않는다.

## 업데이트 확인 / 검증된 설치 준비

Server 메인 화면, Viewer 툴바 및 Manager의 Check updates... 버튼에서 사용한다.
1. 현재 설치 버전과 선택 채널(기본 feature/chatgpt-id-relay-connection 또는 main)의 최신 성공 빌드를 확인한다. 제품은 compact-installer.yml, Manager는 directory-manager.yml에서 정확한 이름의 단일 EXE artifact만 선택한다.
2. Check automatically at startup을 명시적으로 켜면 각 앱이 시작할 때 읽기 전용으로 확인하며 새 버전이 발견되면 버튼에 표시한다. 기본 OFF. Product 설정은 Server/Viewer 공유, Manager는 별도 저장. 설치된 버전 이하의 패키지는 준비하지 않는다.
3. Open Actions로 원본 Actions artifact ZIP을 다운로드한다. 인증된 기존 GitHub CLI(표준 Program Files 경로)가 있으면 Download & verify (GitHub CLI)를 선택하여 다운로드와 검증을 함께 수행할 수 있다. 별도 토큰을 요구하거나 저장하지 않는다.
4. Verify downloaded ZIP... 또는 CLI 경로는 최신 조회 결과의 동일 run, branch, repo/head repo, event, 성공 status, exact revision, artifact ID/size/SHA-256 및 만료 여부를 다시 확인한다. 변조/중복/경로 탈출/잘못된 manifest/다운그레이드/동일 버전은 실패한다. 원본 ZIP SHA-256, EXE SHA-256, sidecar와 manifest의 버전/크기/커밋을 검증한 후 새 임시 폴더에 파일을 준비한다. ZIP 압축 해제 범위는 고정된 파일명과 크기로 제한한다. Windows의 인터넷 출처 표시(Zone.Identifier)는 유지하도록 새 EXE에 기록한다. 제품 패키지의 대응 source.zip SHA-256도 확인하며 runtime-provenance.json과 p2p-dependencies.zip을 함께 보존한다. Manager는 대응 소스, LICENSE 및 제공된 스캔 증빙/가이드도 보존한다.
5. Open verified folder에서 준비된 EXE와 증빙을 확인한다. unsigned preview이므로 로컬 보안 검사 및 출처 확인 후 사용한다. 제품 업데이트는 Server 트레이 Exit, Viewer/Setup 종료 이후 직접 실행한다. Manager는 기존 앱을 종료한 뒤 검증된 파일을 지속적으로 사용할 별도 폴더에 복사한다. 기존 LocalAppData 설정은 유지한다. Manager 폴더형 배포는 여전히 Actions에서 수동 선택 가능하다. 본 보조 업데이트의 자동 다운로드 대상은 단일 EXE 버전이다.
6. 사용자 동의 없이 앱 종료, 서비스 중지, 자동 설치/실행, 기존 EXE 교체, 권한 상승, 방화벽/Defender 예외 추가, 보안 경고 우회는 하지 않는다. 취소/실패하면 설치에 영향이 없다. 준비 파일은 임시 폴더이므로 원본 ZIP 및 대응 GPL 소스를 보존한다.

참고: 현재는 Actions preview이며 artifact retention은 14일이다. 만료된 빌드를 정상 최신 버전으로 표시하지 않고 확인 실패를 안내한다. GitHub 로그인/API 한도/네트워크 장애가 있으면 수동 확인 및 다음 재시도가 필요하다. 정식 릴리즈의 장기 보관 및 Authenticode 신뢰된 서명 확보 전까지 무인 교체/실행은 적용하지 않는다. 0.5.11 및 Manager 0.5.9에는 신규 확인 화면이 없으므로 첫 0.5.12/0.5.10 설치는 기존 Actions 다운로드 절차를 이용한다.

## 연결 안정화 (0.5.12 통합)

0.5.11 현장 Server 로그: External P2P/ICE 및 TLS 승인 성공 후 각각 90초(21:05:20→21:06:50), 68초(21:15:07→21:16:15)에 "The operation has timed out"으로 연결이 종료되었다. 당시 같은 서브넷 LAN 및 Routed CIDR 연결이 아닌 외부 P2P였다. 기존 Server 수신 25초 제한이 유력한 종료 지점이지만 실제 손실/정체/GUI 지연 원인은 확정되지 않았다.

- Viewer는 UI Timer 대신 인증 성공한 각 세션의 독립 PeriodicTimer 작업에서 5초마다 KeepAlive를 보낸다. 새 연결마다 stream, health, writer gate를 별도로 소유한다. 종료된 작업이 새 연결을 끊거나 writer gate를 재사용하지 않는다.
- TLS ALPN tjra-health/1을 양측에서 협상한 경우에만 8바이트 monotonic heartbeat/echo 및 RTT를 사용한다. 한쪽이 0.5.11 이하라 협상되지 않으면 기존 빈 KeepAlive와 JPEG 프로토콜을 유지한다. Hello/Welcome 및 인증서 pin/승인 절차는 변경하지 않는다.
- 수신 패킷 완료 제한은 60초, 쓰기/대기 제한은 30초다. UI에 Checking/Healthy/Delayed 및 가능한 RTT를 표시한다. 15초간 수신 또는 응답이 없으면 Delayed. 수신 타임아웃이나 부분 송신 실패 시 그 스트림을 폐기하고 진행 중 작업의 예외를 관찰한다. 다른 방향에서 발생한 후속 EOF보다 먼저 실제 deadline 원인을 기록한다. 사용자 작업 중인 파일 승인 창에서 응답이 늦으면 Delayed일 수 있으므로 실제 WAN 손실을 보증하는 지표는 아니다.
- JPEG는 writer가 바쁘거나 제어/파일 대기가 있으면 큐에 쌓지 않고 최신 프레임으로 건너뛴다. 파일 chunk 시작 전 대기 중인 제어/heartbeat에 양보한다. 이미 전송 중인 TLS packet은 중간에 자르거나 우회하지 않는다. 저속 링크에서는 한 프레임의 전송 자체가 병목일 수 있다. 파일 및 화면의 물리적 전송 채널을 분리하지 않는다.
- P2P carrier의 ICE/PeerConnection/DataChannel 상태 및 read/write 종료/timeout을 허용 목록의 고정 코드로 남긴다. SDP, 인증 정보, TLS 데이터는 로그에 남기지 않는다. 기존 negotiation 시간제한은 established session과 분리되어 있으며 native carrier의 강제 종료가 기존 원인인지 앱이 정리한 결과인지 구별한다. TURN/relay는 추가하지 않는다.
- Server diagnostics에 실행 버전, 연결 경로, 세션 ID, 마지막 수신/heartbeat 경과 시간, 구체적인 timeout 구간과 carrier 상태를 추가한다. 서버의 기존 회전 audit 파일에도 기록한다. Viewer는 종료 직후 상태와 Connection > Copy connection diagnostics에 마지막 종료 원인을 남기고 별도 Viewer audit을 저장한다. 임시 UI 메시지에 의존하지 않는다.
- Connection options에서 "Retry ID once after a transport timeout (new approval)"를 사용자 선택으로 활성화할 수 있다. 기본 OFF. 확인된 transport timeout/socket 오류에만 동일한 기존 Server full pin과 저장 경로로 한 차례 재시도하고 기존 인증/승인/비밀번호를 다시 요구한다. 단순 EOF, 인증·프로토콜 거부, 사용자 취소에는 자동 재접속하지 않는다. 저장된 인증서 프로파일의 기존 재접속은 최대 3회 및 정확한 원래 profile을 유지한다. 비밀번호 저장, 권한 승인 재사용, 보안 데스크톱 우회는 없다.
- Server/Viewer/GUI Setup/Directory Manager 창 제목은 실제 실행 어셈블리 버전에서 구성한다. 예: TJ.RemoteAccess Server v0.5.12-preview, TJ.RemoteAccess Viewer v0.5.12-preview, TJ.RemoteAccess Directory Manager v0.5.10-preview. 운영 Directory 버전은 0.5.7 유지.

### 현장 검증 절차

1. 양쪽 모두 타이틀 v0.5.12-preview 확인. Server ID 설정이 기존 IP 그대로인 경우 Allowed routed CIDRs를 정확한 Viewer IP/32로 승인하고 Stop/Start한다. 기존 사례는 Viewer 192.168.110.103, Server 192.168.193.115. 신규 로그에 Routed private LAN enabled 또는 OFF 사유가 보인다.
2. Viewer Advanced에서 LAN ON/P2P OFF, Internal IPv4 = 실제 Server 사설 주소로 Routed LAN을 30분 이상 확인한다. 외부 P2P도 LAN OFF/P2P ON으로 별도 강제 선택해서 30분 이상 확인한다. 경로, Healthy/Delayed, RTT, 화면/입력/파일전송을 구분 기록한다. 동일 ID라도 경로가 같다는 의미는 아니다.
3. 승인된 테스트 네트워크에서 짧은 Wi-Fi 끊김/일시 지연을 시험한다. 화면 프레임 지연과 RTT/Heartbeat 복구를 확인한다. 60초 이상 정체 및 연결 종료 시 양쪽 진단을 복사한다. Windows 잠금/UAC/권한 회수는 여전히 즉시 제한되어야 한다.
4. ID 자동 재접속은 OFF/ON 모두 시험한다. 실제 timeout 후 ON이면 새로운 인증만 허용되고, 접속 승인 거부/수동 Disconnect에서 반복 재시도하지 않아야 한다. 일반 EOF는 수동 Reconnect로 확인한다.
5. 로컬 자동화는 ALPN 혼합 버전 4가지, monotonic RTT/중복 echo/지연, 비협조적 stream read/write 취소 및 종료, deadline 원인 보존, 파일 chunk보다 heartbeat 우선, 프레임 skip을 시험한다. Windows P2P CI에는 실제 sidecar와 signed rendezvous/pinned TLS/승인 및 105초 이상 연속 heartbeat+프레임 교환 사례를 추가했다. 현장 라우터/NAT/무선 손실 재현은 별도이며 이 코드 변경만으로 원인 해소를 확정하지 않는다.

## 검증

- 실제 이전 0.5.11의 사용자 정상 작동 보고를 보존한다.
- 새 버전의 로컬 테스트: full pin과 서명, lease 만료, 404/429/503/잘못된 JSON, direct-only 무접속, 최근 서버 route 설정의 정체성 보존, 업데이트 provenance/버전/경로/ZIP·EXE SHA-256/취소 및 정상 staging.
- Compact와 Directory Manager CI가 업데이트 패키지 검증 테스트의 완전 실행을 확인한다. 실제 새 버전 CI와 다운로드/WinForms 화면 실기 시험은 별도다.
- 인수: 0.5.12 양쪽 설치, ID 연결→최근 서버 체크, Server Stop/Start 후 등록 여부와 시각, Auto OFF/ON, 연결 중 조회 중단, CIDR/내부 IP 편집 후 재접속, 기존 외부 P2P/IP/파일전송 회귀. Manager 0.5.10에서 기존 SSH status/rollback 유지. Check updates 화면에서 같은 버전 staging 금지, 새 빌드가 실제로 나온 후 브라우저/CLI 다운로드 및 검증, 취소와 원본 보존을 검증한다.
