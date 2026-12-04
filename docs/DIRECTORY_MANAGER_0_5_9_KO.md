# TJ.RemoteAccess Directory Manager 0.5.9-preview

## 범위
0.5.8 Manager 실기에서 EXE/SSH/패키지 조회 및 Oracle 0.5.6 → 0.5.7 업데이트와 외부 HTTPS ready가 확인됐다. 재실행 직후 Check status에서 일시적으로 파이프 종료 오류가 있었고 이후 정상화됐다. SSH 원인은 확정되지 않았다. 본 버전은 관리 프로그램만 개선한다. Server, Viewer, Directory는 0.5.7 유지. 기존 운영 Oracle 서버의 설정, 인증서, 등록 상태와 방화벽은 바꾸지 않는다.

## 안정성 및 편의성
- Check status는 기존 전체 preflight 검증의 inspect 부분만 고정 명령 인수로 전달한다. 업데이트용 stdin 파이프에 의존하지 않는다. 서비스 계정/파일 권한/릴리즈/등록 상태/내부 HTTPS/pending/previous 검증은 유지한다.
- SSH stdout/stderr를 동시에 읽고 stdin 오류가 생겨도 프로세스 종료 코드 및 stderr를 우선 수집한다. 출력과 실행 시간은 제한한다. 원격 변경 중 로컬 연결이 끊긴 경우 UNKNOWN으로 표시하고 반복 실행하지 않는다.
- Check status, 등록 목록, 로그 조회와 읽기 전용 preflight에만 인식 가능한 일시적 SSH 오류를 최대 3회(최초 1회+재시도 2회, 1초/3초 간격) 허용한다. 호스트 키/인증/권한 오류나 서버 명시적 거부는 자동 재시도하지 않는다.
- Update/Rollback/Restart/Issue/Revoke는 자동 재실행하지 않는다. Update/Rollback 후 실제 current SHA, 내부 HTTPS ready, pending 부재, 외부 HTTPS ready를 모두 확인해야 성공 이력을 남긴다.
- 현재/선택 패키지 버전과 SHA 일부, 일치 여부를 표시한다. 최신 성공 워크플로우 조회는 Channel 선택 및 Run ID 공란으로 수행한다. ZIP이 검증되기 전에는 패키지 버전을 추정하지 않는다. x64/arm64 metadata의 버전 일치 및 .NET 10 확인을 추가했다.
- Remember key path 체크 시에만 SSH 키의 파일 경로를 기억한다. 개인키 원문이나 토큰은 저장하지 않는다. Channel, Run ID, 마지막 ZIP 폴더를 저장한다. 재시작 후 ZIP은 다시 선택하고 SHA-256을 검증한다.
- Open history에서 사용자별 LocalAppData\TJ.RemoteAccess\DirectoryManager 폴더를 연다. manager-history.jsonl에는 UTC 시각, 작업/결과, 검증된 리비전만 남긴다. 최대 약 1 MiB에서 이전 로그 한 개로 회전한다. SSH stderr/원문 명령/키/등록 코드/토큰/원격 로그 전문은 자동 저장하지 않는다. 오류 화면은 민감 코드/토큰을 가능한 범위에서 마스킹한다. 공유 전 결과를 검토한다.
- 업데이트 단계는 SSH 상태 확인 → SHA 확인 → SCP 전송 → 서버 검증·전환 → 내부/외부 상태 확인 순서로 표시한다. 실제 전송률을 측정하지 않으므로 가짜 퍼센트는 표시하지 않는다.
- Manager downloads는 관리 프로그램의 GitHub Actions 페이지를 연다. EXE 자체 자동 교체는 아직 적용하지 않았다.

## 배포
성공한 동일 커밋의 Directory Manager Actions에서 다음 중 하나를 받는다.
- TJ.RemoteAccess-0.5.9-Directory-Manager-win-x64: 기존 단일 self-contained EXE.
- TJ.RemoteAccess-0.5.9-Directory-Manager-Folder-win-x64: 일반 폴더형 self-contained 배포. 런타임 DLL 포함. 전체 압축을 풀고 폴더 구조 그대로 EXE 실행. 단일 EXE 번들 자체 추출을 사용하지 않는다.

두 배포본은 .NET 10 LTS, Windows x64, unsigned preview이다. 기존 OpenSSH Client와 known_hosts를 요구한다. GitHub CLI는 선택 사항이다. exe.sha256(단일형), SHA256SUMS(폴더형), manifest 및 승인된 Actions SHA를 확인한다. CI Defender 검사는 활성 스캐너가 확인되는 경우에만 실시하고 탐지된 패키지는 배포를 차단한다. 미가용/실패는 NOT_AVAILABLE/UNCONFIRMED로 기록한다. 탐지 미보고는 안전 보증이 아니며 로컬 악성코드 검사와 Chrome 위험 파일 경고에 대한 별도 판단이 필요하다. 보안 설정 예외/비활성화는 하지 않는다. 코드 서명은 별도 신뢰된 인증서 확보가 필요하다.

## 운영 인수 시험
1. Manager 0.5.9를 실행하고 기존 키 선택, Remember key path 체크, Check status 실행. 종료 후 재실행하여 키 경로/Channel/Run ID 유지, 반복 조회 확인. 인증 실패/일시적 네트워크 오류 시 단계 및 종료 코드 확인.
2. 현재 0.5.7-preview / df8af156… / HEALTH=READY / EXTERNAL_HTTPS=READY 및 PREVIOUS=031399f3… 확인. 새로운 Directory를 설치하지 않아도 Manager 검증 가능하다.
3. 운영자가 승인한 점검 시간에 기존 이전 버전으로 Rollback → 현재 0.5.6-preview / 031399f3… / Health 확인, 등록 목록 및 기존 연결 확인. 다시 Rollback은 직전 0.5.7로 전환하는 동작이며 업데이트 ZIP을 다시 설치하지 않는다. 서비스 재시작과 lease 재등록 시간이 필요하다. 실제 원격 연결은 별도 확인한다.
4. 실제 LAN/외부망 연결, 승인·거절, 보기 전용, 파일 송수신, 등록 코드 처리의 회귀를 확인한다.
5. CI Linux fixture는 실제 Bash/ZIP/파일 시스템으로 검증하되 systemd/HTTPS/admin CLI는 모킹한다. 실제 Oracle 롤백 성공을 대신하지 않는다. 현장 GUI DPI와 다운로드 차단 여부도 별도 인수 시험이다.
