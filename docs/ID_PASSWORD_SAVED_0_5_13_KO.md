# TJ.RemoteAccess 0.5.13-preview — ID 비밀번호 및 저장된 서버 인증

## 버전과 적용 범위

- Server/Viewer/Setup/Compact Installer 및 별도 Service Preview: 0.5.13-preview.
- Directory Manager 0.5.11 개발본과 Oracle Directory 0.5.7 API는 별도다. 이번 비밀번호 기능은 클라우드 변경을 요구하지 않는다.
- 기존 0.5.12의 TLS/인증서 pin, same-subnet/routed LAN, 외부 P2P direct-only, heartbeat 및 승인·파일 권한 정책을 유지한다. 연결 방법이나 네트워크 노출 범위를 넓히지 않는다.

## Server: ID 비밀번호 설정

1. Server 메인 창의 ID access 설정을 연다.
2. ID password 행에서 현재 정책(Required / Control, Required / View only, Not set / local approval)을 확인한다.
3. Set / change ID password...에서 새 비밀번호와 확인을 입력한다. 기존 제한인 6~128 printable 문자(UTF-8 최대 256 bytes)를 사용하며 별도 복잡도 강제는 없다. 최소 길이만 쓰기보다는 충분히 긴 비밀번호를 권장한다.
4. 원격 제어 권한이 필요하면 Allow remote keyboard / mouse를 선택한다. 기본 권한은 View only. 적용 전 변경으로 기존 세션이 종료될 수 있음을 확인한다.
5. ID 비밀번호가 설정된 Server는 interactive ID 요청(LAN, routed LAN, external P2P)에 비밀번호 인증만 요구한다. 올바른 비밀번호이면 로컬 승인 팝업을 띄우지 않는다. 틀린 비밀번호나 인증 제한 시 승인을 대신 요구하지 않는다.
6. Disable password를 선택하면 해당 ID 비밀번호 인증을 해제하고 새 ID 요청에 로컬 승인을 요구한다. 실행 중 정책이 바뀌면 Server의 기존 stop/start 경로로 세션을 정리한다.
7. ID 비밀번호 설정은 기존 별도 IP password TLS 포트(+1)를 자동으로 활성화하지 않는다. IP Password access는 독립 설정이며, 기존 paired TLS도 독립이다. 일반 ID 연결은 ID access (approval or password) 방식을 사용한다. 고급 Password TLS 모드는 기존 별도 IP용 비밀번호에 해당한다.

기존 공유 password verifier가 있으면 최초 0.5.13 Server 실행에서 ID용 설정으로 한 번 복사하여 기존 비밀번호와 권한을 유지한다. 이후 ID와 IP 비밀번호는 별개로 변경·해제한다. 평문을 복구/복사하지 않는다. ID 정책이 손상되거나 읽기 실패하면 ID 인증을 차단한다. 인증서/ID 자체는 변경하지 않는다. 새로운 전용 파일은 server-id-password.json이며 서버는 랜덤 salt, PBKDF2-SHA256 600,000회 verifier와 권한만 보존한다.

## Viewer: 서버별 비밀번호 저장

- 기존 성공한 연결에서 생성된 Recent servers 카드/리스트의 ... > Save password... (또는 Change saved password...)를 선택한다. ID 항목 및 비밀번호 TLS 프로파일에서 사용 가능하다.
- 해당 서버의 전체 SHA-256, Windows 사용자 범위 저장 안내를 확인하고 비밀번호를 입력하여 Save & use automatically를 선택한다. 기존 비밀번호는 화면에 표시하지 않는다.
- ID 비밀번호 최초 입력 시 Remember entered password after successful connection 옵션을 체크해 저장할 수도 있다. 기본 OFF. 성공한 Welcome 이후 기록한다. 구버전 Server에서는 로컬 승인이 동시에 허용되므로 사용자가 입력한 비밀번호 자체의 유효성을 Welcome만으로 증명하지는 않는다.
- 이후 Connect 또는 카드/리스트 더블클릭 시 동일 인증 모드/Directory/전체 pin(직접 프로파일은 profile ID도 포함)에만 저장된 비밀번호를 사용한다. 서버의 실제 인증서 검증 성공 후 TLS 안으로 전송한다. 평문을 Directory, STUN, 로그, 설정 내보내기에 전달하지 않는다.
- ID password challenge가 없는 경우 저장된 비밀번호를 보내지 않는다. Server의 승인 정책을 따른다. ID 저장 비밀번호는 연결당 한 번 자동 전송하며 명시적 Retry 응답으로 거절된 경우 해당 저장값만 제거하고 새 비밀번호 입력을 요청한다. 다른 Viewer가 최근에 변경한 저장값을 잘못 삭제하지 않는다. IP/legacy password TLS처럼 명시적 거절 응답이 없는 경로는 실패 원인이 비밀번호인지 통신 장애인지 구별할 수 없어 자동 반복하지 않으며 Change saved password / Connect without saved password를 안내한다.
- Forget saved password 또는 Remove from history로 해당 저장값을 제거할 수 있다. 연결 경로/별명/즐겨찾기 변경에는 동일 scope의 저장값을 보존하며, identity/auth scope가 바뀌면 기존 값은 사용하지 않는다.
- 자동 저장은 명시적 사용자 선택이다. 비밀번호는 Windows DPAPI CurrentUser + 서버별 entropy로 보호한 ciphertext만 viewer-recent.json에 저장한다. 다른 Windows 사용자나 다른 identity scope에서 자동 복호화하지 않는다. 동일 Windows 계정을 사용할 수 있는 사람/프로세스는 저장된 비밀번호를 사용할 수 있으므로 공용 PC에서는 저장하지 않는다. DPAPI는 계정 침해 방어 수단이 아니다. 보호 실패 시 입력을 요구한다. 이전 Viewer의 평문 없는 프로파일 형식은 유지한다.

## 검증 항목

- 기존 공유 verifier의 1회 migration, 기본 OFF, IP/ID 정책 독립, 6자 허용, salt/hash 저장, rotation/disable에 따른 기존 인증 폐기.
- required password 모드에서 local prompt 콜백 미호출, 올바른 password 허용, 5회 실패 종료, throttled policy가 approval로 우회하지 않음. no-password local approval 기존 동작 유지.
- 실제 Windows DPAPI 저장/복호화, 평문 미저장, full pin/Directory/auth scope/프로파일 변경 시 전송 금지, rename/route 변경 보존, 삭제, 잘못된 blob 차단, 오래된 거절이 신규 저장값을 삭제하지 않음.
- 기존 P2P CI의 password-only 경로에서 approval 콜백 호출 금지 검증. 실제 현장 PC에서는 0.5.13 양쪽 설치 후 ID password 미설정/설정/오입력/변경/삭제 및 자동 접속을 각각 확인한다. 이전 0.5.12와의 wire 호환성을 위해 InteractiveStart/Challenge/Result 메시지 형식은 그대로 유지한다. 내부 LAN 실기는 별도로 검증한다.
