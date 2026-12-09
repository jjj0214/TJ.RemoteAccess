# TJ.RemoteAccess Native — Mandatory development contract

적용 범위: `development/native` 및 그 후손 브랜치의 전체 저장소.
이 문서는 신규 개발, 유지보수, 버그 수정, 검토, 리팩토링, 빌드, 릴리즈 및 새 채팅에서 작업 재개할 때마다 적용한다.

## 0. 모든 개발 작업 전 필수 전체 열람

매 작업 시작/재개마다 다음 파일을 처음부터 끝까지 읽는다. 이전 채팅의 기억, 요약, 이전 세션의 기록으로 대체하지 않는다.

1. `AGENTS.md`
2. `docs/01_PRODUCT_PLAN.md`
3. `docs/02_ARCHITECTURE.md`
4. `docs/03_PRODUCT_INTEGRATION.md`
5. `docs/04_VALIDATION_RELEASE.md`
6. `docs/05_REQUIREMENTS_TRACEABILITY.md`
7. `docs/DEVELOPMENT_GATE.md`
8. `docs/STATUS.md`

현재 브랜치/HEAD/dirty 상태 및 관련 기존 소스를 확인한다.
읽기 완료 후 작업 범위, 관련 REQ ID, 설계상 제약, 검증 계획 및 불확실성을 구체적으로 정리한다.
`tools/native_review.py show`는 문서 표시 및 해시 확인용이다. 실제 읽은 후 `record --ack REVIEWED_ALL_REQUIRED_DOCS`를 실행하여 `.tjra/review.json`에 새 검토 기록을 저장한다. 기록 이전에는 제품 코드, 의존성, 설치·CI 구성 등을 수정하지 않는다. Rev.1.1 schema 2의 정확한 변경 경로, REQ ID, 제약, 불확실성 및 부모 STATUS 해시를 기록한다.
새 세션·새 작업·작업 재개·설계 변경·커밋 전에는 다시 읽고 갱신한다. 검토 기록을 자동 생성하여 열람을 가장하지 않는다.
도구 제약으로 필수 문서나 작업 트리 상태를 확인할 수 없으면 구현을 중단하고 제약을 보고한다. 읽기 전용 확인은 허용한다.

## 1. 변경 불가 기본 원칙 (사용자 명시 승인 없는 변경 금지)

- 공식 제품은 TJ.RemoteAccess, 약칭 TJRA, Minimal Native Fork, 신규 개발은 C++ Native (신규 모듈 C++20 후보).
- TightVNC 2.8.91 GPL을 우선 검증 기반으로 한다. 원본 출처·해시·라이선스 확인 전에 신뢰하지 않는다. 캡처/압축/렌더링 알고리즘은 문제가 입증되지 않으면 유지한다.
- 기존 C# 코드를 이식하지 않는다. 기존 0.5.x는 보존하고 기능 요구사항과 테스트만 참고한다. Windows 제품의 .NET 런타임 의존성은 없애되 Linux Directory 및 FileTransfer까지 변경하지 않는다.
- Standalone 및 Portable을 먼저 완성하고 정확한 산출물의 사용자 실환경 수용을 완료한다(STABLE). 별도 승인된 INDUSTRIAL 진입 이후에만 FileTransfer 및 검사 연동을 구현한다. 동일한 Native 엔진을 재사용하며 범용 플러그인 시스템을 만들지 않는다(ADR-0003).
- 별도 C# Connection Host 금지. Native 연결 모듈 사용. 네트워크 입력과 높은 권한의 작업을 분리한다. 관리자 권한에서 임의 명령 실행 인터페이스, UAC 비활성화/우회, 미인증 RFB 공개 금지.
- 기존 Oracle Cloud Directory/STUN 유지. Relay 미사용. NAT에 따라 직접 연결 실패를 허용하고 이를 명확히 진단한다. 인증 실패 후 자동으로 다른 경로에서 인증을 우회하지 않는다.
- LAN Direct는 Cloud 없이 작동해야 한다. TLS 및 신원 검증, 승인/비밀번호, 단일 Controller, 파일/클립보드 별도 정책, 보호 화면 별도 허용을 유지한다.
- 검사 상태 연동은 후속 INDUSTRIAL 단계에서만 개발한다. 제공 시 InspectionAwareModeEnabled는 모든 프로필에서 선택 기능, 기본 OFF이다(ADR-0002/0003). OFF에서는 검사 상태 조회/의존/제한 없이 일반 원격 접속 정책을 적용한다. ON에서만 검사 중 또는 상태 불명확/만료 시 저부하 + View Only 및 입력·파일·클립보드 차단을 적용한다. 일반 인증·권한·보안 정책은 항상 유지하고, 검사 프로그램/PLC를 직접 제어하거나 임의 변경하지 않는다. 선택 기능의 실장비 검증은 ON 운영 적용에 한정한다.
- Standalone의 GPL 대응 소스와 의존성 라이선스를 검토한다. 후속 FileTransfer 배포 전에는 결합 및 재배포 권한을 별도 검토한다.
- 원본 보안·성능 기준을 먼저 실측한다. 모든 PASS는 실제 실행 증거와 정확한 커밋에 연결한다. 문서/빌드 PASS를 실제 UAC/P2P/설치 수용 시험 PASS로 보고하지 않는다.
- 설계와 충돌하거나 범위를 변경하려면 ADR과 영향 분석을 먼저 기록하고 사용자 승인을 받는다. 승인 없이 이 문서, 필수 설계 문서, 검증 가드, 보안 정책을 약화·삭제하지 않는다.

## 2. 개발 실행 원칙

- 관련 요구사항 ID 및 테스트를 먼저 정한다. 작은 변경 단위로 구현하고 회귀 테스트를 추가한다.
- Native의 원본/vendor, 수정 패치, 신규 확장 코드를 구분한다. 생성된 out/ 파일을 권위 있는 원본으로 쓰지 않는다.
- 외부 통신/파일/입력은 적대적 데이터로 처리하고 길이, 할당, 수명, 취소, 권한 경계를 검사한다. 비밀·개인키·실제 비밀번호는 저장소/로그에 쓰지 않는다.
- 기존 main/legacy, 다른 개발자 작업 트리, 운영 Cloud/Windows 서비스/방화벽을 임의 변경하지 않는다.
- 저장소 내 `docs/STATUS.md`에 현재 Phase, 실제 테스트 결과, 실패/미실행, 변경 범위, 다음 단계와 증거 경로를 기록한다.
- 사용자 요청 범위 내 구현·검증을 수행한다. 커밋/푸시/병합/태그/정식 배포/운영 설치 등 승인 경계와 개발 도구의 정책은 준수한다.
- JJJ Dev가 정확한 작업을 지원하지 않으면 사용자 승인 절차를 안내한다. 제한을 우회하거나 다른 도구로 몰래 변경하지 않는다.

## 3. 완료 전 체크

- 변경 범위와 현재 설계 일치 여부, 보안 정책, 테스트 및 실패 원인 확인.
- 문서 최신 SHA-256과 실제 검토 기록 확인. 코드/정책 변경을 포함한 각 커밋 전에 fresh review record를 갱신하고 함께 stage한다.
- `python tools/native_review.py check`, `git diff --check`, 관련 테스트 및 staged gate를 실행한다. 정책 변경의 --proposal은 후보 검증일 뿐 승인 아님. 정확한 외부 승인 및 신뢰된 validator로 별도 확인한다.
- 리뷰/빌드/테스트/실환경 확인을 구분해 보고한다. 미실행 및 blocker를 숨기지 않는다.
- 설계 변경 시 승인된 개정 번호, ADR, 요구사항 추적표, 관련 테스트 및 최신 검토 기록을 함께 갱신한다.

이 문서는 개발자에게 문서 열람을 요구한다. 해시·검토 기록·CI는 문서 버전 및 기록의 정합성만 확인하며 실제 이해를 증명하지 못한다. 허위 확인은 금지한다.

## 4. Rev.1.1 통합 및 단계 게이트

- 일반 개발은 요청 범위 내 자동 진행. 보호 파일, Phase 전환 및 ACCEPTED 상향·승인 증거 교체는 단일 commit 정책 PR과 ADR, 독립 exact-head 승인 필요.
- 기능 브랜치는 최신 native 기준에서 선형으로 유지하고 모든 공개 commit을 검증한다. development/native는 Merge Commit 통합 및 병합 tree 검증. main은 변경하지 않는다.
- 상태의 단일 기계 판독 기준은 `.tjra/requirements.json`, 진행 요약은 STATUS. evidence의 형식과 실제 실행 검증을 구분한다.
- BOOTSTRAP에서 보호 체계 검증 전 제품 개발 금지. PHASE_0에서는 승인된 격리 실험만 허용. 모든 선행 단계 필수 REQ의 부모/후보 양쪽 ACCEPTED 증거 없이 전환 금지. 변경으로 영향을 받은 ACCEPTED는 해당 REQ 범위에 포함하여 BLOCKED/PLANNED 및 활성 증거 제거로 재검증 상태로 전환한다. 안전한 하향 및 수정은 일반 개발로 허용한다.
- 관리자 Ruleset/독립 검증 활성화 및 실제 차단 시험은 별도 확인. 검증 코드를 개발 브랜치가 바꿀 수 있는 후보 CI는 독립 승인으로 취급하지 않는다.
- RC → STABLE은 35개 Standalone REQ 및 실제 사용자 수용 증거를 요구한다. STABLE 이후 승인된 INDUSTRIAL 진입 전 REQ-060~063 진행, 연동 전용 경로 및 구현은 금지한다. INTEGRATED는 전체 39개 REQ와 별도 통합 수용을 요구한다.
