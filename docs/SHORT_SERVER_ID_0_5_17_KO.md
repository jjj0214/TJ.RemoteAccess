# TJ.RemoteAccess 숫자 Server ID (0.5.17-preview)

## 범위
- Windows Server/Viewer/Setup/Installer/Service/Agent/Portable 0.5.17-preview.
- Linux Directory 0.5.8-preview (운영 배포는 .NET 10 LTS).
- 기존 Directory Manager 및 신뢰 브랜치 정책은 변경하지 않는다.
- 기존 32자리 인증서 기반 ID, 64자리 SHA-256 핀, 서명된 lease, STUN-only P2P 및 TLS 인증은 변경하지 않는다.

## 사용 방법
Server가 새 Directory에 등록되면 9자리 난수 + Luhn 검증 1자리의 10자리 접속 ID가 자동 발급된다. 예: 482-731-5963. Copy ID / QR 버튼은 숫자 ID를 공유한다. Server ID 설정의 Full Server identity와 Copy SHA-256에서 기존 정보를 확인할 수 있다.
Viewer는 숫자 ID의 하이픈과 공백을 무시한다. 오타는 연결 전에 거부한다. 최초의 짧은 ID 접속은 Directory HTTPS와 서명된 기존 lease를 검증하고, 사용자가 별도 경로로 확인한 인증서 지문과 일치하는지 확인한 후 계속한다. 이 확인을 취소하면 재접속 시 다시 확인한다. 기존 Server 승인 또는 비밀번호 정책은 그대로다.
Recent servers는 기존 전체 핀 및 Directory/인증 방식으로 암호화된 비밀번호를 유지한다. 성공한 연결에서 확인한 짧은 ID만 추가 저장한다. 기존 서버 목록은 순차적으로 갱신된다. LAN-only 기존 접속은 전체 ID를 사용한다. 처음 접속하는 짧은 ID와 기존 interactive ID 경로는 Directory 연결이 필요하다. 짧은 ID는 인증 수단이 아니며 공개 식별자다. QR에는 숫자만 포함된다. Android APK나 QR 스캐너는 아직 제공하지 않는다.

## 운영 저장소
별도 경로: /var/lib/tjra-directory/short-ids.json
기존 enrollment.json과 분리한다. 승인된 Server 핀만 발급 가능하다. 파일은 기존 tjra-directory 서비스 전용 0700 상태 디렉터리 아래에 저장하고 Linux 파일 권한 0600을 사용한다. 파일 잠금, 중복 검사, 동일 경로 임시 파일 작성, 디스크 flush 및 atomic move로 저장한다. 발급 후 등록 해제/lease 만료 때도 기록은 보존한다. 발급 공간은 10억 조합이지만 현 구현은 소규모 운영용으로 누적 100,000개 바인딩 및 12MiB 파일 제한을 둔다. 조회는 별도 전역 120회/분 제한, 기존 Directory 전역 제한도 적용된다. 모든 대량 탐색 또는 분산 서비스 거부를 막는다는 보장은 없다.

## 배포 및 최초 활성화
1. GitHub Actions의 id-directory.yml과 Compact Installer 등 해당 정확한 커밋의 모든 검증이 성공했는지 확인한다. Linux x64/arm64 패키지는 tjra-id-directory-linux artifact다. 운영 호스트는 Linux x64 기준. artifact SHA-256을 GitHub metadata와 일치 검증한다.
2. 기존 Manager의 신뢰 채널은 main 및 feature/chatgpt-id-relay-connection이다. 신규 feature/chatgpt-short-server-id 후보를 자동 신뢰하지 않는다. 검토 및 승인 후 기존 신뢰 채널로 통합한 정확한 revision의 성공 artifact를 Manager의 검증된 업데이트/롤백 경로로 적용한다. 별도 관리자 승인 없는 신뢰 채널 변경, main 병합, 운영 배포는 금지한다.
3. Directory 0.5.8이 활성화된 뒤 먼저 기존 /health (ready, relay=false, enrollment=true, shortIds=false)와 기존 전체 ID 조회가 정상인지 확인한다. 신규 alias 기능은 설정 전에는 비활성화된다.
4. 승인된 점검 시간에 SSH 관리 콘솔에서 최초 한 번만 새 ledger를 초기화한다. 이전에 활성화한 적이 있는 저장소라면 init을 실행하지 말고 기존 ledger를 validate한다. 파일을 잃어버린 경우에도 init 금지.

```bash
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --short-id-admin /var/lib/tjra-directory/short-ids.json init
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --short-id-admin /var/lib/tjra-directory/short-ids.json validate
```

5. 기존 root 전용 /etc/tjra-directory/directory.env 파일의 권한을 유지해 별도 백업 후 sudoedit으로 아래 항목을 한 번만 추가한다. 기존 enrollment, TLS, SSH, STUN, IP, 방화벽 설정은 변경하지 않는다.

```ini
Directory__ShortIdStatePath=/var/lib/tjra-directory/short-ids.json
```

6. sudo systemctl restart tjra-directory.service. 신뢰된 HTTPS /health에서 status=ready, relay=false, enrollment=true, shortIds=true 확인. 실패하면 추가한 설정을 제거하거나 정확한 이전 설정을 복원한 뒤 서비스를 다시 시작하고 이전 health를 확인한다. ledger 파일은 삭제하지 않는다. 서비스 재시작에 따라 기존 lease는 다시 등록된다. 기존 연결의 무중단은 보장하지 않는다.
7. Server/Viewer 0.5.17-preview를 설치한다. Server가 기존 인증서를 유지한 채 정상 등록하면 ID를 발급한다. 처음에는 Server를 Stop/Start 하거나 다음 30초 주기 등록을 확인한다. 기존 32자리 ID와 신규 ID로 같은 핀이 조회되는지 비교한다.

## 백업, 복구 및 롤백
정상 상태에서 아래 백업 명령으로 읽기 검증된 일관된 사본을 새 파일에 작성한다. 이미 존재하는 백업 파일은 덮어쓰지 않는다.

```bash
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --short-id-admin /var/lib/tjra-directory/short-ids.json backup /var/lib/tjra-directory/short-ids.backup.json
```

최신 ledger를 안전한 별도 저장소에 백업한다. 백업 이후 발급된 ID가 없는지 확인할 수 없다면 오래된 백업을 운영 복구용으로 사용하지 않는다. 파일 손실/전원 장애/디스크 장애 또는 오래된 백업으로의 복구 이후에도 절대 재사용되지 않는다고 보장하지 않는다.
파일이 손실되면 서비스 중지 상태에서 최신 검증된 백업을 restore-missing으로 복원한다. 기존 파일이 있으면 명령은 실패한다. 손상 파일을 보존하고 정확한 원인과 최신 백업을 검토한 후에만 관리자 조치한다. 기존 파일 자동 덮어쓰기나 자동 재초기화 없음.

```bash
sudo -u tjra-directory /opt/tjra-directory/current/TJ.RemoteAccess.Directory --short-id-admin /var/lib/tjra-directory/short-ids.json restore-missing /var/lib/tjra-directory/short-ids.backup.json
```

바이너리 롤백 시 ledger는 유지한다. Directory 0.5.7은 짧은 ID 기능을 사용하지 않으므로 Server는 전체 ID를 표시한다. 기존 TLS/비밀번호 경로를 유지한다. 다시 0.5.8+로 전환하면 같은 ledger를 사용한다.

## 최종 사용자 수용 시험
- 신규 10자리 표시, QR 휴대폰 스캔, 오타 거절.
- Server와 Directory 재시작 전후 동일 ID, 인증서와 저장 비밀번호 유지.
- 기존 전체 ID로 접속 및 신규 숫자 ID로 접속; 최초 신원 확인 취소/재접속 시 확인 유지.
- LAN/외부 P2P 각각에서 화면과 입력 정상, 기존 승인/비밀번호 방식과 View-only 권한 유지.
- 기존 Viewer와 새 Directory, 신규 Viewer와 이전 Directory 호환 및 Directory 미사용 시 전체 ID/기존 직접 IP 경로 확인.
- 운영 배포, Linux CI 결과, 실제 Windows GUI/QR 및 다중 PC 수용 검증은 로컬 단위 테스트와 분리한다.
- 2026-12-07 로컬 Release 검증: Product, Lab, Directory, Portable 빌드 성공 (오류/경고 0).
- .NET Lab 398, Preview 68, Directory 63, Manager 57: 총 586 PASS.
- Python 151 수집, 142 PASS, 9 Skip, 0 Fail. git diff --check PASS.
- 별도 Linux .NET 10 LTS CI, Windows 설치/업데이트, P2P carrier 및 운영 수용 시험은 해당 커밋의 검증 결과를 확인해야 한다.
