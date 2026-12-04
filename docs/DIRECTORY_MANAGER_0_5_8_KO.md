# TJ.RemoteAccess Directory Manager 0.5.8-preview

## 적용 범위
- Windows PowerShell 0.5.7 Manager의 독립 C# WinForms EXE 전환이다. Server/Viewer/Directory 제품 버전은 0.5.7을 유지한다.
- .NET 10 LTS self-contained EXE를 CI에서 제공한다. PowerShell 실행 정책 변경은 필요하지 않다. 아직 코드 서명은 하지 않았다.
- 기존 Windows OpenSSH Client(ssh.exe/scp.exe), 기존 검증된 known_hosts, SSH key와 sudo -n 권한을 사용한다. 새 SSH 사용자, SSH 설정, 인증서, 방화벽, coturn 및 HTTP 관리자 API는 생성하지 않는다.
- 현재 관리 대상은 기존 Ubuntu Oracle Directory(161.33.174.88:8443) 한 대로 고정한다. 다른 호스트 지원은 별도 검증이 필요하다.

## 실행
1. 성공한 Directory Manager Actions에서 TJ.RemoteAccess-0.5.8-Directory-Manager-win-x64 다운로드 후 압축을 해제한다.
2. EXE SHA-256을 동봉된 보고서 및 승인한 CI와 대조한다. 미서명 Preview이므로 사내 실행 정책을 따른다.
3. TJ.RemoteAccess.DirectoryManager.exe 실행, Choose SSH key에서 기존 로컬 SSH 키를 선택한다. 키를 복사하거나 저장하지 않는다.
4. Check status, Registered Servers, Issue code, Recent logs를 확인한다. 등록 목록은 동적 pin만 해당하고 정적 허용 목록과 구분된다. 코드는 별도 팝업에서 복사하고 일반 로그에 기록하지 않는다.

## 업데이트
1. Channel을 명시적으로 선택한다. Run ID 공란은 해당 채널에서 최근 성공한 ID Directory 실행을 조회한다. 특정 실행을 지정할 수 있다.
2. Find package는 고정 GitHub 저장소, workflow 경로, branch, 성공 여부, 원본 repository, run ID, commit SHA, artifact ID, 만료 및 SHA-256 digest를 검증한다.
3. 이미 인증된 GitHub CLI가 표준 경로에 설치되어 있으면 Download (GitHub CLI)를 사용한다. 로그인이나 토큰 저장은 Manager가 수행하지 않는다. 실패하거나 CLI가 없으면 Open download page에서 원래 ZIP을 받은 뒤 Choose ZIP을 클릭한다. 재압축 ZIP은 거부한다. GitHub metadata digest가 제공되지 않으면 업데이트할 수 없다.
4. Update Directory는 SSH로 root-owned 배포 경로, 서비스 계정, 등록 상태 권한, 현 버전/아키텍처, HTTPS health 및 pending 기록을 읽는다. 현재 SHA와 신규 SHA, digest를 확인하고 서비스 재시작을 명시적으로 승인한다.
5. 원격 SHA-256 재검증 후 root 전용 staging에 아키텍처별 파일을 안전하게 배치하고 .NET 10 runtime/ELF/version 및 기존 등록 데이터 조회를 검증한다. 기존 current 링크를 새 release로 원자적 전환하고 service restart와 인증서 신뢰가 유지된 로컬 HTTPS health를 확인한다.
6. 로컬 서비스 health 실패 시 이전 current 복구를 시도한다. Windows 외부 HTTPS만 실패하면 성공으로 판정하지 않고 상태 및 로그 확인을 요구한다. 자동 원복은 서버 내부 health 실패에 한정한다.
7. Rollback은 Manager가 기록한 직전 release와 현재 SHA를 확인한 뒤 승인하여 전환한다. 이전 release의 등록 상태 읽기와 health를 검증한다. 등록 상태를 과거 백업으로 되돌리지 않는다. 기존 0.5.6의 수동 업데이트 경로는 Manager의 자동 이전 기록이 없을 수 있다.

## 실패 정책
- 0.5.6 이상 등록 기능이 있는 .NET 10 preview 및 기존 설치 경로/권한에 한정한다. 상태 파일/서비스 설정을 생성하거나 덮어쓰지 않는다.
- 다른 작업이 진행 중이면 flock으로 차단한다. 적용 중 SSH 연결이 끊어지거나 서버가 강제 종료되면 실행 결과를 UNKNOWN으로 취급한다. root-only pending 기록이 남을 수 있으며 다음 Update는 차단한다. Rollback은 pending의 현재/이전 SHA가 명확히 일치할 때만 허용한다.
- 잘못되거나 이미 존재하는 release에 덮어쓰지 않는다. 실패 후보는 운영자 검토를 위해 보존될 수 있다. 자동 삭제하지 않는다.
- 기존 service env, TLS 인증서, 정적/동적 등록, 방화벽 및 STUN 설정을 변경하지 않는다. 운영 중인 PC 연결 성공을 health만으로 판단하지 않는다.
- GUI 실행, 실제 OpenSSH/SCP 및 GitHub CLI 다운로드, 실제 Ubuntu 서비스 전환/복구, 0.5.7 LAN/외부 P2P 회귀는 물리 환경 인수 시험에서 확인한다. CI Linux fixture는 실제 Bash/ZIP/파일 시스템을 사용하지만 service, TLS health, enrollment CLI를 모킹한다. 실제 운영 서버를 테스트하지 않는다.
