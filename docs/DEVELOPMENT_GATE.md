# Mandatory design-review gate — Rev.1.1

Policy revision: 1.1

## 1. Authority and scope

제품 설계 Rev.1.0 아키텍처(01~05) 및 R2 검증 규칙 Rev.1.1을 유지한다. R3 후보는 검사 상태 연동을 선택적 기본 OFF로 하고 Standalone 수용 우선 순서를 강제한다. ADR-0001(검증 정책), ADR-0002(검사 연동), ADR-0003(Standalone 우선)을 함께 검토한다.
승인된 개발 기준은 보호된 development/native의 정확한 커밋과 관리자 승인이다. PR 내부의 해시, 기록, 코드 또는 PASS는 그 자체로 승인 증거가 아니다.
일반 구현·리팩토링·테스트는 요청 범위 내 자동 진행한다. 설계, 보안 정책, 검증 기준, Phase 전환, ACCEPTED 상향·승인 증거 교체 및 운영 배포는 별도 승인 경계이다.

## 2. 작업 시작 및 커밋

AGENTS.md 및 필수 문서 전체를 새 작업·재개·커밋 전에 읽고, HEAD와 dirty 상태를 확인한다. STATUS의 열람 당시 기준은 부모 commit의 SHA-256으로 기록하고 작업 결과는 STATUS에 갱신한다.
review.json schema 2는 정확한 부모 HEAD, 정규형 소문자 UUID(이전 기록과 중복 금지), 문서 해시, 정책 revision, 실제 REQ ID, 정확한 변경 파일 목록(삭제 포함), 설계 제약, 불확실성 및 검증 계획을 기록한다. 파일 범위는 실제 변경과 일치해야 한다. 기록만 바꾸는 빈 커밋은 금지.
MCP처럼 실행 제한이 있는 환경은 실제 열람 및 해시 확인 후 같은 형식으로 기록한다. 실행하지 않은 테스트는 NOT RUN.

```powershell
py -3 tools/native_review.py show
py -3 tools/native_review.py record --reviewed-by "Developer" --task "actual task" --scope REQ-005 --path docs/STATUS.md --review-note "actual review" --constraints "applicable design constraints" --uncertainties "remaining uncertainty" --test "actual test plan" --ack REVIEWED_ALL_REQUIRED_DOCS
py -3 tools/native_review.py check
py -3 tools/native_review.py check --staged
py -3 -m unittest discover -s tests -p "test_*.py" -v
```

정책 변경은 --kind policy 및 --proposal을 사용해 후보를 검증한다. --proposal은 승인 또는 병합 권한이 아니다.
Python 3.9 이상 및 SHA-1 Git repository를 지원한다. 독립 clone에서만 승인 후 git config --local core.hooksPath .githooks; 공유 worktree의 훅 설정 변경 금지.
훅은 생략 가능하며 보안 경계가 아니다.

## 3. Git 및 독립 검증

기능 브랜치 feature/chatgpt-tjra-native-*는 정확한 최신 native 기준에서 파생한다. 공개 개발 커밋은 선형이고 부모마다 새 review가 필요하다. 기준이 변경되면 rebase 후 달라진 부모를 기준으로 새 검토 기록을 작성하고 재검증한다.
development/native는 Merge Commit만 허용하는 방향으로 보호한다. 직접 push, squash/rebase merge, force push 및 삭제 금지. 기존 main 정책은 변경하지 않는다.
PR 전체 커밋, 정확한 head/base, GitHub 가상 병합 commit 부모 및 tree를 확인한다. 최신 base가 head의 조상이어야 하며 통합 tree는 검증한 head tree와 동일해야 한다.
CI push의 후보 검사와 PR 검사, native 통합 후 검사는 모두 metadata/test 실행 증거이며 실제 제품 수용이 아니다. PR의 검증 스크립트 및 workflow 변경 가능성을 별도로 통제한다.
신뢰된 관리자가 승인된 base에서 추출한 validator를 별도 디렉터리에 보존하고, 깨끗한 Git 환경에서 다음처럼 실행한다. 후보 코드/테스트를 신뢰된 권한으로 실행하지 않는다.

```text
python -I /trusted/native_review.py --repo /candidate check --base BASE_SHA --head HEAD_SHA --merge MERGE_SHA
```

정책 변경은 전용 단일 commit PR, ADR, 정확한 base/head 및 변경 범위에 대한 독립 승인 필요. 신뢰된 운영자가 승인 기록을 외부에서 확인한 후에만 같은 명령에 --approved-head HEAD_SHA를 추가한다. 이 옵션은 인증 수단이 아니라 외부 승인의 전달 인자이다. 후보 브랜치나 자기 승인 JSON에서 자동으로 가져오지 않는다.
최초 Rev.1.1 전환은 Rev.1.0 verifier가 새 형식을 모르므로 관리자가 최초 root와 후보를 정확히 비교하고 새 테스트를 별도로 실행한 뒤 수동 승인한다. 이후 보호된 기준으로 검증한다. 최초 root 예외는 정확한 root SHA 및 검토된 tree에만 적용한다. 정책 승인 없는 자동 병합은 금지한다.
통합 후에는 --integration 이전 보호 HEAD로 검증하고, 정책 PR이라면 동일한 외부 승인 head를 재확인한다. 통합 후 테스트를 통과한 정확한 commit에서만 패키징한다.
GitHub 자동화는 읽기 전용 일반 pull_request를 사용한다. pull_request_target에서 후보 코드 실행 또는 비밀 제공 금지.

## 4. 관리자 설정 및 활성화 (현재 미확인)

GitHub Ruleset 대상은 refs/heads/development/native, Active. PR 및 최신 기준 필수, Merge Commit만, 직접 push/force push/삭제 제한, stale approval 무효화, 관리자 상시 bypass 금지. native-design-review를 후보 CI 필수 체크로 설정한다.
CODEOWNERS는 저장소 소유자 @jjj0214 기준 후보 설정이다. 실제 접근 권한과 독립 리뷰 가능 계정을 확인한다. 일반 STATUS/requirements 갱신은 코드 소유자 특수 경로에 포함하지 않는다.
가능하면 외부 보호된 required workflow 또는 별도 신뢰된 GitHub App의 정확한 check를 필수로 지정한다. GitHub Actions의 일반 check 이름만으로 workflow 독립성을 보장하지 않는다.
독립 required workflow/App이 없다면 관리자에게 exact-head 독립 검증과 정책 PR 승인 확인을 필수 수동 절차로 요구한다. PR 작성자는 자기 PR 승인 불가. 독립 계정이 없으면 보호 설정을 거짓 활성화하거나 임의 우회하지 않는다. 정상 PR이 막히면 관리자에게 보고한다.
정책 PR의 독립 승인 없는 자동 병합 차단은 실제 보호 설정과 신뢰된 승인 주체가 존재해야 성립한다. 본 저장소 파일만으로 보장하지 않는다.
안전한 disposable 시험 브랜치/PR과 동일 정책으로 정상/실패 CI, 오래된 승인, 보호 파일 변경, 직접 push/force push/삭제 차단, merge 결과, skipped/neutral 필수 체크를 시험한다. production/native에 파괴적 시험 금지.
G01~G10/G14의 실제 보호 및 독립 검토 완료 전 BOOTSTRAP 유지.

## 5. 요구사항, Phase, 검증 증거

.tjra/requirements.json은 상태의 단일 기계 판독 기준. 05 요구사항 카탈로그와 ID가 정확히 일치하며 STATUS는 진행 상황 요약이다.
PLANNED, IMPLEMENTED, BUILD_PASS, TEST_PASS, REVIEW_PASS, ACCEPTED, BLOCKED. 주장된 단계의 evidence type/result, 이전 정확한 commit, 실행 ID, test ID, 환경, source, SHA-256을 연결한다. ACCEPTED는 최소 test/review/acceptance의 PASS 및 실제 요구별 증거를 요구한다. 활성 증거 목록에는 동일 type/test_id/environment의 중복과 미해결 FAIL/SKIP/NOT_RUN을 허용하지 않는다. 역사적 실패·생략은 STATUS/외부 로그에 보존한다. 검증 도구는 형식과 조상 관계를 검사할 뿐 실제 외부 시험 로그의 진실성을 인증하지 않는다.
독립 리뷰어가 CI/LOCAL 실행 원본과 해시/실행 ID/실행 개수, 필요한 보안 및 실환경 결과를 확인한 뒤 ACCEPTED 전환 승인. 요구사항별 필수 검증은 05 및 04 기준; 적용 불가 시험은 사유와 승인 기록. 변경으로 증거가 낡으면 상태를 낮추고 재검증한다. 승인된 요구사항에 영향 주는 일반 코드 변경은 해당 REQ를 검토 범위에 포함하고 기존 ACCEPTED를 BLOCKED 또는 PLANNED로 낮추고 활성 증거를 제거한다(기존 증거는 외부 이력으로 보존). 상향 ACCEPTED 또는 ACCEPTED 증거 교체만 독립 승인 경계이며, 일반적인 안전 상태 하향은 제품 수정과 함께 허용한다. 영향 관계 자체는 독립 리뷰가 검증한다.
Phase 전환은 지금까지의 모든 선행 단계 필수 REQ가 부모와 후보 양쪽에서 ACCEPTED 상태임을 검증하고 별도 ADR/승인을 요구한다. 이전 수용 상태가 무효화되면 다음 Phase 진입 및 릴리즈를 차단하되 현재 단계의 안전한 수정·재검증은 허용한다. BOOTSTRAP에서는 정책 준비 및 상태만. PHASE_0에서는 vendor, dependencies, experiments, tools/benchmark, docs/evidence 등 격리된 원본/Zero-Fork 실험만 허용한다. src/patches/installer 제품 개발은 FOUNDATION 이후. 운영 설치/Cloud 변경 금지.
정확한 산출물 provenance, 서명/해시, SBOM, GPL, 실기 수용 및 배포 승인은 RC/Stable에서 별도 검증. Artifact attestation은 지원 시 사용하되 보안성 증명으로 취급하지 않는다.

## 6. 제한 및 출처

해시와 기록은 실제 이해를 증명하지 않는다. 필요한 도구/권한/증거가 없으면 BLOCKED 또는 NOT RUN으로 기록한다.
- GitHub rulesets: https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets
- Required checks: https://docs.github.com/en/pull-requests/how-tos/merge-and-close-pull-requests/troubleshooting-required-status-checks
- Secure workflows: https://docs.github.com/en/actions/reference/security/securely-using-pull_request_target
- AI 도구의 AGENTS/CLAUDE/.agents 자동 발견은 실제 환경별 확인.

## 7. R2 독립 재검토 보완

- 모든 선행 Phase의 상태를 부모/후보 양쪽에서 검증한다. 이전 단계가 BLOCKED면 다음 Phase 전환 금지.
- 보호 대상에는 Claude 및 Antigravity 프로젝트 규칙 디렉터리와 중첩 AGENTS/CLAUDE를 포함한다. 승인된 검증은 후보 CI와 별도로 실행한다.
- 후보 회귀 테스트는 격리된 Python 실행 및 0개 시험 실패 처리를 사용한다. 이 실행 자체는 독립 승인으로 취급하지 않는다.
- R2는 기존 정책 후보 ba02e1d의 대체 단일 커밋 후보이다. 기존 후보를 force push하거나 병합하지 않는다.

## 8. R3 사용자 요구 변경

R3는 R2를 보존하는 별도 단일 commit 정책 후보로 준비한다. `InspectionAwareModeEnabled` 기본 OFF 및 ON 동작은 ADR-0002, 03, 04, 05를 따른다. ADR-0003에 따라 검사 상태 연동과 FileTransfer 통합은 후속 INDUSTRIAL로 이관한다. 기존 보안·검토·증거 검증 정책은 유지하고 Phase 순서 및 후속 범위 차단 검증을 개정한다. 이전 R2/R1 후보의 CI는 R3의 exact-head CI/승인을 대체하지 않는다.

## 9. Standalone 우선 단계 게이트

순서: BOOTSTRAP → PHASE_0 → FOUNDATION → SECURE_LAN → WINDOWS_SESSION → DIRECTORY_P2P → PRODUCT_UX → PACKAGE_UPDATE → RC → STABLE → INDUSTRIAL → INTEGRATED. v0.8.x 성능 최적화는 Standalone RC 준비 범위이며 별도 기계 상태를 추가하지 않는다.

STABLE 진입은 35개 Standalone REQ의 누적 수용 및 REQ-073의 실제 사용자 실환경 승인(정확한 commit/산출물 해시 및 결과)을 요구한다. 공개 Publish는 별도 승인이다. 이후 INDUSTRIAL 진입도 별도 승인된 정책 전환이며 모든 Standalone REQ가 부모/후보 양쪽에서 ACCEPTED여야 한다. 060~063은 진입 전까지 PLANNED 또는 증거 없는 BLOCKED만 허용한다. 연동 전용 경로(src/TJRA.Integration, src/TJRA.Adaptive/Inspection, tests/FileTransferIntegration, tests/InspectionIntegration, installer/FileTransfer, tools/FileTransfer, experiments/FileTransfer)와 일반 구현의 후속 REQ scope를 진입 전 차단한다. 일반 Standalone Transfer Files 구현은 허용한다. 메타데이터/경로 검증은 모든 소스 의미를 판단하지 않으므로 공유 파일에 숨은 연동 구현과 범위 정확성은 독립 검토가 확인한다. 별개 FileTransfer 저장소의 개발도 시작하지 않는다.

INTEGRATED 진입은 전체 39개 요구사항 수용, 실제 통합 산출물 REQ-062/063 수용 및 회귀 증거를 요구한다. Standalone 승인된 기능이 변경되면 기존 증거 무효화·재수용 규칙을 적용한다. 후속 연동 미완료는 Standalone 출시를 막지 않는다. 단계와 ACCEPTED는 실제 외부 증거 및 승인으로만 확정한다.
