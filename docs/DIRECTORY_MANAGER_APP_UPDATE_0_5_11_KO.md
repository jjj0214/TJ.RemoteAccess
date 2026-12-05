# TJ.RemoteAccess Directory Manager 0.5.11-preview — 로컬 앱 업데이트

## 범위 및 버전

- 기존 Server/Viewer 0.5.12-preview의 연결 엔진과 Oracle Directory 0.5.7 API는 변경하지 않는다.
- Manager만 0.5.11-preview로 개정한다. 신규 Manager는 .NET 10 LTS Windows x64 단일 EXE 또는 기존 폴더형 패키지로 배포한다.
- 0.5.12의 사용자 정상 접속 보고 및 7개 Actions 성공을 기준으로 개발했다. 내부 LAN 실기는 보류한다. 모든 환경의 연결 성공을 보증하는 것은 아니다.
- 로컬 앱 업데이트는 Oracle Directory 서비스 업데이트/롤백과 별개다. Manager 앱의 첫 0.5.11 설치는 기존 Actions 다운로드 및 수동 실행 절차를 사용한다.

## 화면 및 사용

1. Manager app (this PC)의 Update Manager app...에서 성공한 동일 채널의 신규 버전을 조회한다. Check automatically at startup은 읽기 전용 조회 옵션이다.
2. Update & Restart...를 선택한다. 기존 GitHub CLI가 표준 경로에 설치되어 있고 로그인되어 있으면 다운로드 또는 이미 받은 ZIP을 선택할 수 있다. CLI가 없으면 브라우저 Actions에서 원본 단일 EXE artifact ZIP을 다운로드한 뒤 선택한다. 외부 토큰을 따로 저장하지 않는다.
3. 버전·커밋·미서명 Preview 위험과 로컬 앱 전환만 수행하는 내용을 확인하여 명시적으로 승인한다. 자동 또는 무인 다운로드 후 실행을 하지 않는다. 기존 검증 전용 Download & verify / Verify downloaded ZIP 경로도 유지한다.
4. 원본 Actions metadata(동일 run/repo/branch/workflow/success, artifact ID/size/SHA-256), ZIP/manifest/EXE 및 보존 파일을 확인한다. 검증본은 %LOCALAPPDATA%\Programs\TJ.RemoteAccess.DirectoryManager\Versions 아래 새 GUID 폴더에 생성된다. 기존 Manager, 다른 설치본, 설정, SSH 키 자체는 덮어쓰거나 삭제하지 않는다.
5. Internet zone marker를 유지하고 실행 직전 모든 보존 파일의 SHA-256을 다시 확인한다. 새 EXE에 읽기 잠금을 유지하여 검증 후 실행 중 변경을 제한한다. 정상 Windows ShellExecute 경로를 사용하므로 OS 보안 확인을 우회하지 않는다.
6. 새 Manager가 기존 내장 스크립트와 요청된 실제 버전을 확인하고 초기 창을 표시하면 Ready 이벤트를 보낸다. 기존 Manager가 정상 종료할 때만 Commit을 보낸다. 새 창은 그 전까지 비활성 상태여서 SSH/서비스 조작이 불가능하다. 취소 또는 시작 오류 시 기존 창을 유지한다. OS가 실행 여부를 확인하는 창을 띄우면 그 창에서 먼저 승인하거나 취소해야 한다.
7. Installed Manager versions...에서 이전 검증본을 선택하여 명시적 전환/롤백할 수 있다. 선택한 폴더의 receipt, 모든 파일 해시, 인터넷 출처 표시를 다시 검증한다. 0.5.11 미만의 원본 portable EXE는 새 전환 프로토콜이 없어 목록에서 자동 실행하지 않는다. 원래 폴더에서 수동 재실행한다. 전환 후 Open current app folder에서 신규 EXE 위치를 확인하고 필요하면 직접 바로가기를 고정한다. 기존 바로가기를 자동 변경하지 않는다.
8. 기존 Oracle Directory (remote)에서 Check status, Update Directory..., Rollback Directory... 등을 사용한다. Manager 앱 업데이트에는 SSH 접근이나 Directory 재시작이 필요 없다.

## 안전성과 제한

- 현재 미서명 Preview이므로 사용자 승인 및 Windows 보안 검사가 필요하다. HTTPS/GitHub metadata와 해시 검증은 Authenticode 서명과 동일하지 않다. 보존한 local receipt는 동일 사용자 계정의 파일 무결성 확인용이며, 로컬 계정이 이미 장악되어 receipt와 파일이 동시에 변조되는 상황까지 방어하는 신뢰 루트는 아니다.
- 저장소 최대 12개 폴더. 필요 시 사용자가 이전 버전 폴더를 검토해 정리한다. 자동 삭제 및 강제 프로세스 종료 없음. 재분석 지점, 임의 경로, 누락/추가 파일, 해시 불일치, 동일 버전 업데이트 및 자동 다운그레이드를 거부한다.
- 협력하는 새 Manager 업데이트/전환은 동일한 로컬 lock을 준비부터 handoff 종료까지 보유한다. 실제 remote operation이 진행 중이면 Manager 앱 갱신 버튼을 비활성화한다.
- 이전 버전은 항상 별도 파일로 유지한다. 새 앱 시작 후 발생하는 임의의 장애까지 자동 롤백한다고 보장하지 않는다. Ready 이전 취소/오류는 기존 창을 유지하며, 전환 후 문제가 생기면 기존 검증본을 선택하거나 원래 EXE를 다시 실행한다.
- 보존본에는 EXE, manifest, EXE SHA-256, 대응 GPL source.zip, LICENSE 및 제공된 가이드/검사 결과를 보존한다. 기존 raw Actions ZIP을 별도로 보관하는 것도 권장한다.

## 검증 계획

- 단위/fixture: 기존 파일 유지, 복수 버전/receipt, 해시/경로/파일 변조 거부, 원본 ZIP 검증 실패, 취소, 동시 업데이트 차단, 폴더 한도, Windows Zone.Identifier 유지.
- CI: Manager 전체 테스트 및 기존 Linux Directory 업데이트/롤백 fixture; 실제 새 단일 EXE --self-test와 handoff 이벤트 누락, Abort(ExitCode 3), Commit 후 UI 정상 종료(ExitCode 0) 확인. 폴더형 --self-test, source/manifest, Defender 결과의 기존 배포 gate 유지. 기존 테스트 스크립트의 PowerShell AST 파싱.
- 실기: 0.5.11을 수동 실행해 기존 SSH 경로/Check status/이력 유지, 앱 업데이트와 Directory 조작 영역 구분, 신규 버전이 발급되면 ZIP/CLI 실제 업데이트 및 재실행/이전 복사본 전환, 취소/보안 경고/변조 거부. 실제 이전 앱과 새 앱 간 전체 GUI 전환 및 DPI는 CI와 별개로 확인한다. 운영 Directory를 이 시험에서 변경하지 않는다.
