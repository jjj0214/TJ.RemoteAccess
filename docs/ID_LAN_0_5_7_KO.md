# TJ.RemoteAccess 0.5.7-preview — 동일 서브넷 자동 연결

## 변경 이유 및 호환성
0.5.6 현장 시험에서 Directory HTTPS, Server ID, STUN, 서로 다른 네트워크 간 P2P는 정상이나 동일 공인 IP 환경의 ICE 연결이 취소되었다. NAT hairpin 문제로 추정되지만 장비별 원인은 확정하지 않았다. 동일 공인 IP는 동일 LAN의 증거가 아니다.

0.5.7 Viewer는 Directory의 서명된 Server ID 및 전체 SHA-256 pin을 확인한 뒤, 실제 동일 IPv4 서브넷에 해당 ID만 제한적으로 탐색한다. 유효한 LAN 응답이 없거나 TCP 연결 자체가 실패하면 기존 외부 P2P 경로로 전환한다. TLS 인증 실패, 승인 거절 또는 승인 단계 취소 후에는 자동 우회하지 않는다. 사설 ICE 후보를 Directory 경유로 교환하지 않으며 TURN/Relay는 사용하지 않는다.

0.5.6의 기존 Directory lease 형식 및 서명을 유지한다. 신규 LAN capability는 nonce로 서명된 LAN 응답에만 존재하며 일반 lease의 기본값은 직렬화하지 않는다. 따라서 기존 0.5.6 Directory 업데이트나 재등록이 LAN 기능의 필수 조건은 아니다. 신규 Linux 0.5.7 산출물은 별도 CI로 검증한다.

## Server / Viewer 사용법
1. 동일한 검증 완료 Compact Installer 0.5.7로 양쪽 Windows PC를 업데이트한다. 기존 인증서 및 설정을 유지한다.
2. 대상 Server > Server ID...에서 HTTPS directory 및 기존 External P2P 설정을 유지한다.
3. LAN discovery (IPv4) 및 Allow approval/password by ID on local subnet을 명시적으로 체크한다. 기존 설치에서는 두 번째 항목이 자동 활성화되지 않는다.
4. Save, 로컬 운영자의 확인, Stop/Start를 수행한다.
5. LAN approval access enabled 로그 및 LAN ID discovery listening 로그를 확인한다.
6. Viewer > Connect by ID...에서 Server ID만 입력한다. 실제 LAN 경로라면 연결 상태에 ID / LAN / direct TLS가 표시된다. LAN 탐색 또는 TCP 연결 불가 시 ID / External P2P / direct TLS를 시도한다.
7. 사용자 승인/보기 전용/거절 또는 설정된 비밀번호 정책이 동일하게 적용된다.

## 보안 경계
- 기본값은 기존 인증 정책 유지. LAN 승인형 리스너는 별도 opt-in이다.
- UDP 15546의 동일 서브넷 탐색은 기존 모드와 구분된 요청 형식으로 이루어진다.
- 전체 Server pin, nonce, Viewer pin에 결합된 서명 응답을 검증한다.
- 접속 권한은 송수신 IP와 Viewer 인증서 pin에 결합되며 15초, 일회 사용, 최대 128개로 제한된다. 인증서 개인키 소유를 TLS로 증명해야 한다. 탐색 권한은 화면 접근 권한이 아니다.
- 승인형 LAN TCP 포트는 기존 Server port + 2(기본 15546)로 격리한다. 기존 인증서 TCP 포트 및 비밀번호 TCP 포트의 정책을 바꾸지 않는다. 동일 서브넷 조건과 탐색 권한을 만족해야 TLS를 시작할 수 있다.
- LAN 승인형 포트 충돌/비활성 상태에서는 기존 P2P를 유지한다. Windows 방화벽과 공유기 정책을 자동 변경하지 않는다. 필요한 경우 운영자 승인하에 신뢰하는 Private LAN에만 UDP discovery와 TCP LAN 승인 포트를 허용한다. 공용망/인터넷으로 해당 LAN 포트를 공개하지 않는다.
- 로컬 승인/비밀번호 검증 전 화면, 입력, 파일 접근 불가. 보호된 Windows desktop은 기존과 같이 차단한다.

## 진단 및 인수 시험
Viewer 간편 ID 창 Check connection은 HTTPS, Server lease, 서명된 LAN discovery, Viewer STUN Binding을 점검한다. STUN PASS는 ICE/P2P 성공과 다르다. Connection > Copy connection diagnostics 및 Server Copy diagnostics에서 현장 로그를 복사할 수 있다. 공유 전 IP/파일 경로 등 개인정보를 검토한다.

- 동일 LAN: passwordPort=0인 상태에서 승인 창, 보기 전용, 거절, 연결 성공, 재접속 확인.
- 동일 공인 IP지만 VLAN 분리: LAN 탐색 실패 후 기존 P2P 사용 여부 확인. 직접 연결 불가능한 네트워크에서는 명확한 실패 진단 확인.
- 다른 인터넷: 기존 외부 P2P 접속, 승인 및 비밀번호 방식 회귀 확인.
- LAN approval 옵션 OFF, 잘못된 pin, 만료/다른 IP/재사용 ticket, 포트 충돌, 사용자 취소, 잠금화면을 검증한다.
- GUI 및 DPI 100/125/150/200%, 파일 송수신, 마우스/키보드, clipboard는 실제 Windows PC에서 별도 검증한다.
- 실제 운영 검증과 승인 전 main 병합 및 운영 방화벽 공개 변경을 하지 않는다.

## Directory Manager
기존 SSH 관리 계정, 검증된 호스트 키 및 로컬 키 파일을 사용하는 관리 GUI는 상태, 등록 목록, 코드 발급, 등록 해제, 로그 및 재시작을 지원하도록 별도 제공한다. 신규 HTTP 관리자 API를 만들지 않는다. 자동 패키지 다운로드/업데이트/롤백은 승인된 artifact digest와 source revision 검증, 실제 Ubuntu 인수 시험을 갖춘 뒤 정식 활성화한다.
