# TJ.RemoteAccess 0.5.6-preview — Server 등록 및 운영 가이드

## 적용 범위

- 기존 0.5.5 인증서 및 비밀번호/승인 정책, 직접 P2P 전송과 수동 pin 등록은 유지한다.
- 신규 등록은 관리자가 발급한 128비트 일회용 코드(32 hex, 30분)와 Server 인증서 개인키 서명으로 이루어진다. 코드는 원격 접속 비밀번호가 아니다.
- 등록 코드는 원문 저장하지 않는다. 동일 인증서의 응답 유실 재시도는 만료 전 허용하며 다른 인증서에는 재사용할 수 없다.
- HTTPS 등록 요청만 허용한다. 코드 발급, 등록 목록 조회, 등록 해제는 Linux 로컬 관리자 CLI에 한정한다. 공개 관리자 API는 제공하지 않는다.
- 영구 등록 상태와 120초 수명의 온라인 lease는 별개다. Directory 재시작 후에도 등록 상태는 남으며 Server heartbeat가 온라인 lease를 다시 발행한다.
- 서버당 신규 접속 요청 제한, 승인 전 데이터 접근 차단 및 기존 비밀번호 정책은 변경하지 않는다. 공개 방화벽 전환은 별도 운영자 조치다.

## 1. 업데이트 전 준비

같은 커밋으로 성공한 ID Directory 및 Compact Installer CI 산출물을 확보한다. 현재 0.5.6 로컬 검증은 .NET 9 기준이며 신규 .NET 10 패키지 CI, Linux 실제 설치 및 GUI DPI 인수 시험은 별도다.

기존 Oracle 서버의 /etc/tjra-directory/directory.env, /etc/systemd/system/tjra-directory.service 및 drop-in, 인증서 갱신 hook, current 링크 대상을 기록한다. 설정 백업은 root 전용 0700 디렉터리에 보관한다. 기존 허용 목록, 인증서, 비밀번호, coturn, SSH 및 방화벽을 변경하지 않는다.

기존 /opt/tjra-directory/releases/<commit> 경로에는 덮어쓰지 않고 새 검증 릴리즈를 별도 배치한다. 새 바이너리의 버전 및 ZIP SHA-256, Linux x64/arm64 일치를 확인한 다음 current 링크를 전환한다. 기존 서비스에 현재 진행 중인 연결이 없는 운영 시간에 수행한다. HTTPS 인증서 검증을 우회하지 않는다.

## 2. 일회용 코드 등록 기능 활성화

새 Directory 실행 파일이 배치된 상태에서 관리자 SSH 터미널로 진행한다. 아래 예시는 현재 설치 위치 및 서비스 계정(tjra-directory)에 한정한다.

```bash
sudo install -d -m 0700 -o tjra-directory -g tjra-directory /var/lib/tjra-directory
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --enrollment-admin /var/lib/tjra-directory/enrollment.json init
```

init은 새 상태가 없는 최초 1회만 실행한다. 이미 파일이 있으면 초기화하거나 덮어쓰지 말고 list로 기존 등록 상태를 확인한다. 손상/유실된 경우 자동 재생성하지 않는다. 기존 상태 백업을 복구하거나 운영자가 재등록 계획을 수립한다.

기존 systemd 서비스가 ProtectSystem=strict를 사용하므로 StateDirectory 설정이 필요하다. 기존 서비스 파일을 유지하며, 검토된 drop-in을 추가한다. 동명의 기존 drop-in이 존재하면 덮어쓰지 말고 내용을 먼저 검토한다.

```ini
[Service]
StateDirectory=tjra-directory
StateDirectoryMode=0700
```

파일 위치: /etc/systemd/system/tjra-directory.service.d/enrollment.conf

기존 directory.env에 다음 항목을 추가한다. 기존 항목이 존재할 경우 중복 없이 수정하며 환경 파일은 root:root 0600을 유지한다.

```text
Directory__EnrollmentStatePath=/var/lib/tjra-directory/enrollment.json
Directory__AllowOpenRegistration=false
```

기존 Directory__AllowedServerPins 항목은 유지한다. 관리 등록과 공개 무제한 등록을 동시에 활성화하면 시작을 거부한다.

```bash
sudo systemctl daemon-reload
sudo systemctl restart tjra-directory
sudo systemctl is-active tjra-directory
```

승인된 Windows PC에서 인증서 신뢰를 유지하고 /health를 확인한다.

```powershell
Invoke-RestMethod -Uri "https://161.33.174.88:8443/health" -TimeoutSec 15
```

정상 기준: status=ready, relay=False, enrollment=True. 이 결과만으로 P2P 연결이 증명되지는 않는다.

## 3. 신규 Server 등록

관리자 SSH 터미널에서 코드를 생성한다.

```bash
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --enrollment-admin /var/lib/tjra-directory/enrollment.json issue
```

생성된 코드는 비밀로 취급하고 해당 Server 담당자에게 안전한 경로로 전달한다. 채팅, Git, 일반 로그에 복사하지 않는다. 30분 이내에 사용한다.

Windows에서 Server ID... → Enroll server...를 열고 Directory URL을 확인한 뒤 코드 입력 → Enroll을 실행한다. 등록 성공 후 HTTPS directory 및 External P2P 설정을 확인하고 Save → Stop/Start 한다. 메인 화면 Directory 상태가 registered인지 확인한다. Check connection은 HTTPS health, 서명된 Server ID lease, 실제 UDP STUN Binding 응답을 확인한다. STUN 성공은 P2P 성공과 구분한다.

Viewer의 Connect by ID...에서 Server ID만 입력하여 접속한다. 기본 Directory/STUN 값이 사용되며 Advanced...에서 기존 연결 모드 및 사용자 지정 주소를 선택할 수 있다. 승인/비밀번호 인증을 통과하기 전에는 화면이나 파일에 접근할 수 없다.

## 4. 등록 관리 및 해제

```bash
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --enrollment-admin /var/lib/tjra-directory/enrollment.json list
```

등록 해제는 위 명령의 전체 64자리 SHA-256 pin을 검토한 뒤 명령 마지막에 revoke <full-pin>을 지정한다. 동적 등록 목록의 pin만 해제한다. 기존 환경 파일의 정적 허용 목록에 있는 같은 pin은 별도로 제거해야 한다. 해제 후 신규 lease 및 Directory 기반 연결 협상을 차단하지만 이미 수립된 직접 연결을 중앙 서버가 강제로 종료하지는 않는다. 필요하면 원격 대상 PC에서 Server를 Stop한다.

## 5. 백업 및 실패 시 복구

- 업그레이드 전 이전 current 링크 대상, 서비스 설정 및 환경 파일을 보관한다. 영구 등록 상태를 백업하려면 등록 코드 발급을 중지하고 Directory 서비스를 잠시 정지한 후 /var/lib/tjra-directory/enrollment.json을 root 전용 백업 디렉터리에 복사한다. 복구 시 소유자 tjra-directory와 모드 0600을 유지한다.
- 새 릴리즈 실행 또는 trusted HTTPS health 확인이 실패하면 새 서비스 정지, 이전 링크 및 환경 파일/변경한 drop-in 복원, daemon-reload 및 서비스 재시작을 수행한다. 이전 0.5.5에는 동적 등록 기능이 없으므로 신규 동적 등록 Server는 구버전으로 롤백한 동안 접속할 수 없을 수 있다. 등록 상태 파일은 보존한다.
- 정상 운영 중 유실된 파일을 빈 상태로 자동 대체하지 않는다. 오래된 백업으로 상태를 되돌릴 경우 이미 폐기된 등록이 복원될 수 있으므로 관리자가 등록 목록 및 미사용 코드를 검토한다.
- 인증서 재발급으로 Server ID가 변경되면 신규 인증서 등록이 필요하다. 기존 pin의 등록 해제는 별도 작업이다.

## 6. 인수 시험

1. 기존 정적 pin Server가 업데이트 후에도 접속 가능한지 확인한다.
2. 신규 PC의 코드 등록, 동일 인증서 재실행, Directory 재시작 후 재등록을 확인한다.
3. 만료/오입력/다른 인증서 재사용/등록 해제 이후 거부를 확인한다.
4. Server 등록 실패와 Viewer 연결 단계별 오류가 화면에 표시되는지 확인한다.
5. Windows 100/125/150/200% 배율 및 창 크기 변경에서 메뉴, 버튼, 상태표시줄을 확인한다.
6. 서로 다른 승인된 네트워크에서 비밀번호와 사용자 승인, 거절, 취소, 보기 전용, 파일 양방향 전송을 확인한다.
7. 모든 실기 시험과 운영 부하/보안 검토 전에는 기존 IP 접근 제한을 유지한다. 최종 공개 목표는 HTTPS TCP 8443 및 STUN UDP 3478이며 SSH TCP 22는 관리자 IP만 허용한다. TURN/Relay는 사용하지 않는다.
