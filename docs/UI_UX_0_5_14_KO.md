# TJ.RemoteAccess 0.5.14-preview - Desktop UI/UX 개선

## 적용 범위
- Server / Viewer / Setup / Compact installer: 0.5.14-preview.
- Directory Manager: 0.5.12-preview. Oracle Directory 0.5.7은 그대로 사용한다.
- 0.5.13의 TLS 인증, ID 비밀번호, 승인, DPAPI 저장, direct P2P 및 파일 전송 권한을 유지한다. 네트워크 노출 범위와 인증 정책 변경은 없다.

## Server
- Running / Stopped, Viewers 0..3, Controller, bind endpoint를 첫 줄에 표시한다.
- Server ID는 읽기 전용 복사 가능한 필드로 표시한다. ID password 버튼과 IP password 버튼을 분리한다.
- Access & transfers에서 기존 인증서/파일 권한을 관리한다. ID 비밀번호 변경에 따른 활성 세션 종료 정책은 그대로다.
- Activity & diagnostics에는 기존 로그와 Copy diagnostics, Select log, Follow latest 옵션을 제공한다. 전체 진단에는 기존 네트워크 정보가 보존된다.

## Viewer
- 접속 전에는 Connect (ID or IP), 최근 서버 목록, 업데이트와 프로파일 설정을 표시한다.
- Saved TLS profiles 버튼을 누르면 기존 인증서/별도 IP 비밀번호 프로파일 관리 기능을 펼칠 수 있다.
- 최근 서버는 Cards / List 전환, 별명 또는 ID 검색, Favorites only 필터, 비밀번호 저장 여부, 마지막 연결 경로/시간 및 Directory 등록 상태를 표시한다. 등록 상태는 실제 P2P/LAN 접속 가능 여부가 아니다.
- 연결 중 Cancel connection, 연결 후 Disconnect, Reconnect, Transfer Files, Connection info, Full screen, 배율, Pause/Refresh 및 상세 진단을 표시한다. 인증과 파일 권한에 따라 사용 가능 여부가 달라진다.
- 접속 후 원격 화면 영역을 우선 확보하며 Connection details로 진단을 확장할 수 있다. View 메뉴에서 스냅샷, 배율, 전체화면 및 Pause/Resume을 사용할 수 있다. Send keys / Clipboard / Files 메뉴는 기존 권한 검사를 유지한다. F8은 툴바 표시 전환이다.
- 전체화면을 나갈 때 이전 창 위치/크기 및 최대화 상태를 복원한다.

## Manager / Setup / Transfer Files
- Manager 로컬 앱 업데이트와 원격 Oracle Directory 운영을 구분한다. 현재/대상 버전과 ZIP 검증 상태를 표시하고 키/패키지 선행 조건에 따라 버튼을 활성화한다. 원격 조작 확인과 검증은 기존 그대로다.
- GUI 설치창에는 작업 진행률과 완료/실패 상태를 구분한다. Compact 설치본의 네이티브 설치 절차와 보안 확인은 유지한다.
- 파일 송수신 창은 로컬/원격 폴더 경로를 탐색 버튼 위에 따로 표시하고 파일 이름/종류/크기/시간 열 너비를 창 폭에 맞춘다.
- 공통 WinForms 스타일은 Segoe UI, 버튼 여백과 최소 높이, 고대비 팔레트 대응, 작업 영역에 맞춘 초기 창 크기 및 자동 줄바꿈을 사용한다. 일부 기존 작은 대화상자는 여전히 별도 실기 확인이 필요하다. UI 언어는 영어를 유지한다.

## 최종 사용자 확인 체크리스트
1. Server와 Viewer를 종료한 뒤 동일한 0.5.14 Compact 설치본으로 업데이트한다. Server의 기존 ID와 비밀번호, Viewer 최근 서버 및 저장 비밀번호가 유지되는지 확인한다.
2. Server 타이틀 버전, 실행 상태, ID 복사, ID/IP 비밀번호 버튼, 승인 방식, 로그 선택/복사 및 트레이 복귀를 확인한다.
3. Viewer Cards/List, Favorites only, 검색, 저장 비밀번호 자동 접속, 접속 취소, 연결 후 역할/경로/RTT, 툴바 F8, Full screen/Esc, Connection details, Transfer Files 및 Disconnect를 확인한다.
4. Windows 100%, 125%, 150%, 200% 배율 및 작은 창, 최대화 상태에서 버튼/글자 잘림이 없는지 확인한다. 실제 다중 모니터 DPI 전환도 확인한다.
5. Manager 0.5.12의 Check status, 기존 키 경로, Current/Package 표시 및 로컬 업데이트를 확인한다. 이 UI 확인을 위해 운영 Oracle Directory를 변경할 필요는 없다.
6. Windows Service Preview는 별도의 CI/승인 범위이며 일반 Server/Viewer 설치와 동일하지 않다. 잠금 화면/UAC/secure desktop 제어는 지원하지 않는다.

## 검증 범위
로컬 Release 빌드 및 기존 회귀 시험과 신규 WinForms 공통 레이아웃 시험을 사용한다. 실제 Windows 화면 스크린샷과 설치 PC에서의 사용자 조작 검증은 별도로 확인해야 한다. unsigned preview 패키지는 출처와 SHA-256을 검토한 후 사용한다.
