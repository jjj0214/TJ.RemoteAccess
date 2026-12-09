# Current status — TJRA Native

- 현재 작업: Rev.1.1 R4 문서 보완 초안 (2026-12-10 사용자 제공 R3 독립 검토 CHANGES_REQUIRED 대응; ADR-0004). Standalone 먼저 완성·실환경 사용자 수용, FileTransfer와 선택적 검사 상태 연동은 후속 단계(ADR-0002/0003); 기본 OFF. R2 검토/증거·보안 정책 유지.
- 현재 Phase: **BOOTSTRAP / Phase 0 착수 전**.
- 기준 native root: a5afda0ea66cfac1496e91a9c9db2f4d17d218da.
- 이전 R2 후보: a3f34190813c5644b1cfb2902c2ad298b78af9af. CI run 48089128005 completed/success (R2의 역사적 결과; R3 시험 아님). R2는 그대로 보존한다.
- R3 보존: b4bc6724e72afb1c69893312c66403de0b90da16, CI 48231493826 completed/success. 현재 R4 worktree: TJ.RemoteAccess-ChatGPT-NativeGateRev11R4 / feature/chatgpt-tjra-native-gate-rev11-r4; 동일 root에서 파생한 별도 단일 정책 후보 초안. R4 commit/push/CI 및 독립 승인 미완료.
- 변경 범위: R3의 검증 코드·테스트·workflow·상태·기능 정책 보존. 추가 변경은 README, DEVELOPMENT_GATE의 G01~G10/G14 정의 및 외부 증거 경로, STATUS, review record, ADR-0004. 기존 R2 정책/검증 보존 및 Standalone-first phase/후속 경로·scope·상태 차단 유지. AGENTS, 01~05, DEVELOPMENT_GATE, STATUS, README, ADR-0001/0002/0003, review record, native_review.py 및 regression tests 갱신. 39개 REQ PLANNED(Standalone 35, 후속 4)와 BOOTSTRAP 유지. 제품 코드 및 기존 FileTransfer 변경 없음.
- R3 검증: 기존 발췌본 격리 시험 10개 PASS에 추가하여, 현재 원본 validator/test/requirements/.gitattributes/.gitignore 5개 파일과 SHA-256 일치하는 복사본에서 Linux x86_64, Python 3.13.5, Git 2.47.3 실제 disposable Git fixture 회귀 시험 39/39 PASS(실패/생략 0, 23.513초). 첫 venv 실행은 4개 완료 후 timeout; 시스템 Python 전체 재실행 성공. 시험용 문서와 Git 이력 사용(실제 R3 tree 검증 아님). 회귀 로그 SHA-256: f581ad775488dc276fd713701d17c25d16369d15b2c5e2c23f190ee277c48673. 이전 기록 시점의 staged gate/CI 미실행 상태는 이후 결과로 갱신: R3 exact-head CI 48231493826 success, 사용자 전달 독립 검토는 Windows Python 3.14.7/Git 2.55.0.windows.3에서 39 발견/39 실행/39 PASS(실패·오류·생략 0, 199.121초), 실제 range/staged proposal PASS 및 승인 없는 거부, diff check PASS로 보고. 20개 변경 파일 전체 검토 및 정책 동작 확인. 단 판정 CHANGES_REQUIRED: P1 독립 승인 주체/신뢰된 검증 경로 미확보, P2 G 체크리스트 정의 누락, P3 README 원본 상태 불일치. R3 독립 리뷰 원본 로그/해시를 본 작업에서 직접 확보하거나 재실행하지 않음. R4는 P2/P3 문서 보완; R3 시험을 R4 신규 시험으로 간주하지 않음. R4 정확한 후보 CI/독립 검토/실제 Ruleset 차단 시험 NOT RUN. Native profile 없음(VALIDATION_PROFILE_NOT_FOUND).
- Windows 빌드 환경 준비: 기존 M2 HEAD f9166ec6f12c5041a5894973ebfb33ae62f0da53에서 고정 MCP core Release x64 build exit 0, 경고/오류 0, Core 54 checks 및 EngineGate 231 checks PASS(두 EXE exit 0). 로그 out/m2-evidence/M2-Core-MSBuild.log SHA-256 72f1fe0891256cfb94a6411156dc0739b07e8b10335e3e072d8bb28dd2dab4d6. 증분 빌드 가능, 예상 경로에서 EXE 해시 조회 미완료. M2 소스 clean 유지. 도구 환경 smoke test일 뿐 신규 Native/2.8.91 원본 제품 검증 아님.
- 2.8.91 사용자 첨부 원본 ZIP 확보 및 사전 검증: 3057791 bytes, SHA-256 08aca9161675f081856a34dd4f217cf547e861c0865ca3560ec367c1b968932c, Fossies 공개 미러와 일치(https://fossies.org/windows/misc/tightvnc-2.8.91-src-gpl.zip/index_o.html). 1311 항목/1267 파일/44 디렉터리, 10256746 bytes, CRC 및 기본 경로/entry 검사 PASS. GPL v2 문서 및 확인한 소스 GPL-2.0-or-later 헤더, JPEG 9e, zlib 1.2.13 확인. SAS DLL 재배포 및 전체 라이선스 검토 미완료. 원본/1267 파일 manifest는 채팅 sandbox에 보존했고, 사용자 Windows 사전 점검에서 동일 해시 및 파일 검증 결과가 보고됨. 아직 Git vendor 미반입. TJRA_TightVNC_2.8.91_Upstream_Manifest.json SHA-256 6d4dd7c9ebc4093cd568ad0ea48f3764a0b9fad10f51869781b34dcde18be35e. 전체 목록 해시 재대조 PASS.
- 원본 구조: 35 vcxproj 모두 v141_xp/Windows SDK 8.1, tightvnc2017.sln, win-event-log XamlTaskFactory. 기존 M2의 8개 선택 파일 해시와 비교 5개 동일/3개 변경. Viewer 외부 gate 및 Channel 인터페이스 유지, Server는 SocketIPv4 의존. transport 수명·취소/인증/권한 검증 필요. Git eol 정규화로 원본 bytes 변형되지 않도록 향후 승인된 import 정책 확인. 원본 빌드와 현대 toolset retarget 빌드는 별도 증거.
- Windows 사용자 첨부 사전 점검: TJRA_Phase0_Preflight_20261209T044631479501Z.json (UTC 2026-12-09T04:46:31.479501Z), SHA-256 882107c2cb3ef04f56670aba3a42e5864bbae2060910de9951150c30277efea8. 동일 ZIP/manifest 해시, 1267 파일 CRC/SHA-256 PASS 보고. VS2022 Professional 17.14.37710.0, MSVC 14.44.35207, v143 및 SDK 10.0.26100.0 headers/libs/rc/mc 존재. v141/v141_xp Toolset.props 및 SDK 8.1 필수 파일 미확인. MSBuild Current 실행 파일 존재, MSBuild/CMake/CTest PATH 미확인. x86/x64 sas.dll Authenticode Valid, Microsoft signer/timestamp 확인 보고. 제작자 원본 서명 검증 및 재배포 검토 미완료. 이 결과는 사용자 제공 inventory이며 빌드 또는 실환경 수용 아님. Phase 0 승인 이후 기존 원본은 보존하고 v143/SDK 10.0.26100.0 별도 retarget 빌드를 우선 시도할 계획. 원본 무수정 legacy toolset 빌드와 혼동하지 않는다.
- 사용자 제공 독립 R3 검토에서 Ruleset 29024172 Active, PR/승인/최신 기준/merge-only/force push·삭제 제한 및 빈 bypass를 확인했다고 보고. 실제 독립 PR 작성자·마지막 push·승인 주체, PR 가상 merge tree, 독립 필수 체크 출처, 실제 차단 시험 미확보. G01~G10/G14 전체 외부 증거 index 미생성/미수용. GitHub App 연동과 보호 브랜치 통합 미완료. 설정 또는 실제 원격 PR을 본 작업에서 직접 변경/조회하지 않음. 2.8.91 원본/retarget build, Zero-Fork, UAC, LAN/WAN, 제품 구현 및 runtime 시험 NOT RUN. REQ-001/002는 사전 확인만 완료, 상태 PLANNED 유지.
- main, development/native 및 기존 후보 commit 유지. 운영 설치/서비스/Cloud 변경 없음.

## 다음 작업

1. R4 문서 보완 범위 및 원본 R3 파일 해시 일치 확인; 별도 승인 후 단일 commit/push, exact-head CI 및 독립 검토.
2. 실제 독립 승인 주체 및 신뢰된 검증 경로 확보, G01~G09 사전 증거 및 별도 병합 승인으로 최초 정책 통합; G05/G10 통합 후 확인.
3. G14에 따른 REQ-005 ACCEPTED 별도 승인/통합 및 다음 Phase 0 전환 승인.
4. 확인된 2.8.91 ZIP과 파일 manifest를 승인된 격리 Windows 빌드 환경에 반입·재검증, 원본 보존 및 별도 v143/SDK 10.0.26100.0 retarget 빌드, 원본 legacy build 및 Zero-Fork 실험.
5. Standalone 개발 및 RC 실측/독립 검토 후 실제 사용자 승인(35개 REQ ACCEPTED)으로 STABLE 수용.
6. 별도 승인된 INDUSTRIAL 진입 후 FileTransfer 및 선택적 검사 연동 구현/격리 시험. ON 실장비 적용 수용은 별도 진행. 전체 39개 REQ 재검증 후 INTEGRATED.

각 작업 종료 시 실제 결과, 정확한 commit 또는 worktree, REQ, 증거, PASS/FAIL/SKIP/NOT RUN, blocker 및 다음 작업을 갱신한다.
