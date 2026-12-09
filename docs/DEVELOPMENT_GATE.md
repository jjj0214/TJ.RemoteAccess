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
G01~G10/G14의 실제 보호 및 독립 검토 완료, 별도 REQ-005 수용 통합 및 별도 Phase 0 전환 통합 확인 전 BOOTSTRAP 유지(§4.2). 아래 표는 기존 요구를 명확하게 식별하기 위한 최초 명시적 매핑이다. G11~G13은 이 BOOTSTRAP 체크리스트의 항목이 아니다. 누락, 실패, 미실행 또는 확인 불가 증거는 PASS가 아니며 자동 해제나 자체 승인에 사용할 수 없다.

### 4.1 BOOTSTRAP 해제 체크리스트 (REQ-005)

증거는 후보 브랜치 및 개발 Worker가 수정할 수 없는 관리자/독립 검증자 관리 증거 저장소에 보존한다. 논리 경로 `TJRA/Native/Bootstrap/<reviewed-candidate-head>/` 아래 `index.json`과 각 G 번호별 원본 로그/응답/검토 기록을 둔다. 실제 저장 위치는 관리자가 승인하고 index에 URI 또는 절대 경로, 저장소/Ruleset ID, 정확한 base/head/merge/tree SHA, 실행 ID, UTC 시각, 주체 및 권한, 시험 환경, 결과(PASS/FAIL/BLOCKED/NOT_RUN), 파일별 SHA-256을 기록한다. 아래 상대 경로는 요구되는 증거 위치이지 이미 생성된 파일이나 PASS 주장이 아니다. 비밀과 토큰은 보관하지 않는다. 보호된 원본의 해시 및 참조만 승인된 요구사항 evidence/STATUS에 연결한다.

| ID | 필수 확인 및 완료 조건 | 외부 증거 상대 경로 |
|---|---|---|
| G01 | 실제 활성 Ruleset 대상/상속/관련 규칙/빈 bypass, 최신 base, PR 필수, 승인 1건 이상, stale approval, 마지막 reviewable push 독립 승인, 리뷰 스레드 해결 및 merge-only 확인 | G01/ruleset.json, G01/effective-rules.json |
| G02 | 실제 PR 작성자, 마지막 reviewable push 수행자와 권한 있는 독립 승인자 구분. GitHub App을 개발 주체로 사용한다면 설치 ID/저장소 범위 및 실제 App push/PR 작성 증거를 확인. 커밋 author 변경만으로 충족하지 않음. 기존 @jjj0214는 실제로 독립적인 검토를 수행하고 PR 작성자/마지막 push 주체가 아닐 때 승인 가능 | G02/actors.json, G02/push-pr-audit.json |
| G03 | 동일 보호 규칙의 승인된 disposable 대상에서 PR 없는 일반 직접 push, 비 fast-forward 및 삭제가 실제 거부됨. 운영 native/main 파괴 시험 금지. 시험 전후 ref 및 규칙 확인 | G03/ref-denials.json, G03/logs/ |
| G04 | 동일 보호 규칙의 disposable PR에서 독립 승인 없는 병합, 자기 승인, 승인 이후 새 push 또는 base 변경에 따른 오래된 승인, 마지막 push 수행자만의 승인, 미해결 리뷰 스레드가 병합 조건을 충족하지 못함을 확인. 정상 별도 승인 사례 포함 | G04/review-denials.json, G04/logs/ |
| G05 | CODEOWNERS 적용은 PR base 기준. 최초 root에는 파일이 없으므로 최초 전환에 후보 CODEOWNERS의 자동 강제를 주장하지 않음. G02/G08/G09의 실제 독립 승인으로 최초 전환 검토. 후보 기준의 disposable PR에서 보호 경로 소유자 승인 강제, 일반 STATUS 갱신과 구분, 파일 오류/쓰기 권한 확인. 통합 후 실제 native 기준 CODEOWNERS 재확인 | G05/codeowners.json, G05/owner-review-tests.json, G05/post-integration.json |
| G06 | 정확한 후보와 실제 PR 가상 병합 대상의 candidate CI 성공, 전체 시험 발견/실행/성공 및 실패/생략 0 확인. 같은 정책의 disposable PR에서 실패 또는 누락 필수 체크가 병합을 막는 정상/음성 시험. push CI만으로 PR 성공이나 독립 검증을 주장하지 않음 | G06/ci-run.json, G06/regression.log, G06/check-denials.json |
| G07 | 후보와 분리된 신뢰된 검증 실행 및 승인 전달 경로를 관리자가 검증. 권장: 별도의 독립 required check(예: native-independent-review)를 개발 App과 분리된 신뢰된 발행 주체/정확한 expected source 또는 보호된 required workflow에 바인딩. 최신 base/head/merge tree 및 실제 승인 증거와 테스트가 확인될 때만 성공 발행. 누락/실패/오래된 결과/다른 발행 주체는 병합 허가 불가. GitHub는 skipped/neutral도 성공으로 인정할 수 있으므로 독립 실행이 생략/neutral을 성공 대신 사용하지 않도록 하고, 후보 체크가 skipped/neutral이어도 독립 증거가 없으면 병합 차단되는지 시험. 기존 §3/§4의 수동 독립 검증 경로를 택할 경우 별도 관리자·독립 리뷰어가 정확한 수동 절차의 실효성과 잔여 위험을 검토/승인해야 하며 자동 강제로 표현하지 않음. P1이 미해결이면 BLOCKED | G07/trust-policy.json, G07/verifier-sha256.txt, G07/verification.log, G07/source-and-skip-tests.json |
| G08 | 최초 root의 정확한 SHA/tree와 후보 단일 commit 전체 변경을 독립 검토. Rev.1.0 validator의 schema 비호환과 제한된 root 예외 확인. 격리된 정확한 후보의 전체 회귀/metadata 검사 및 승인 없는 거부 결과, 모든 CHANGES_REQUIRED 해소 또는 독립적으로 승인된 명시적 처리 기록. 후보 작성자나 후보 CI가 자기 승인하지 않음 | G08/independent-review.md, G08/source-manifest.json, G08/regression.log |
| G09 | 병합 직전 실제 PR ID, 최신 base/head, 가상 merge의 두 부모와 tree 일치, 정확한 head의 유효 독립 승인 및 필수 체크/스레드 해결 확인. G01~G09의 사전 조건 및 별도 병합 승인 확보. SHA 또는 보호 설정 변경 시 영향받는 검증/승인 무효화 후 재확인 | G09/pr-premerge.json, G09/tree-verification.log, G09/approval.json |
| G10 | 승인된 Merge Commit으로 통합된 실제 native HEAD의 부모/tree/통합 CI/기준 validator와 실제 보호 정책 재확인. G05 post-integration 확인 완료. main 및 기존 후보 보존. 병합 실패 또는 불일치는 BOOTSTRAP 유지 및 관리자 검토 | G10/integration.json, G10/postmerge-verification.log, G10/effective-rules.json |
| G14 | G01~G10의 완료 증거(G05의 통합 후 재확인 포함)를 독립 검토자와 관리자가 확인하고 정확한 최초 정책 통합 HEAD/tree에 대한 REQ-005 수용 승인 결정을 기록하면 PASS. 필수 증거는 아래 두 파일뿐이며, 이후 생성될 REQ-005 수용 커밋이나 Phase 0 전환 승인/병합의 존재·성공은 G14 PASS의 선행 조건이 아니다. G14 PASS는 수용 PR 준비의 승인 근거이지 REQ-005 상태 변경이나 제품/실환경 수용 자체가 아니다. | G14/acceptance.json, G14/evidence-index.json |

최초 정책 통합의 사전 조건(G01~G09, G05의 통합 후 재확인 제외)과 통합 후 조건(G05 post-integration, G10, G14)을 구분한다. G10/G14를 이미 충족했다고 가장해 최초 통합하지 않는다. 설정 스냅샷이나 회귀 시험만으로 실제 보호 차단을 입증하지 못한다. 실제 시험 브랜치·PR·Ruleset 생성 및 변경, App 활성화, 병합은 별도 승인 범위이다.

### 4.2 REQ-005 수용과 Phase 0 전환의 독립된 순서

아래 순서의 앞 단계 증거만 다음 단계의 선행 조건이다. 뒤 단계의 결과가 아직 없다는 이유로 앞 단계 자체를 실패 처리하지 않는다. 각 단계의 독립 승인, 정확한 SHA/tree 검증, 보호 PR 및 통합 후 확인은 유지한다.

| 순서 | 작업 및 완료 조건 |
|---:|---|
| 1 | 최초 정책 PR: G01~G09의 사전 증거 및 실제 독립 승인 확인 후 승인된 Merge Commit 통합. G05 post-integration 및 G10의 실제 통합 검증 완료. Phase는 BOOTSTRAP. |
| 2 | G14: 통합된 정책 HEAD/tree에 바인딩된 G01~G10 증거 index 및 독립 검토자·관리자의 명시적 REQ-005 수용 승인 결정 보관. G14 PASS는 이 시점에 확정 가능하다. 아직 수용 커밋 또는 전환 승인 증거가 필요하지 않다. |
| 3 | REQ-005 수용 PR: 유효한 G14 PASS 및 §5의 요구사항별 test/review/acceptance PASS 증거를 참조하여 별도 단일 정책 커밋과 ADR을 준비한다. 정확한 base/head/merge tree 독립 승인 및 보호 PR 통합을 수행하고 실제 보호 native HEAD에서 REQ-005 ACCEPTED와 유효한 증거를 확인한다. Phase는 BOOTSTRAP 그대로이며 나머지 제품 REQ는 실제 상태대로 유지한다. G14 승인만으로 상태를 직접 변경하거나 이 PR의 exact-head 승인을 대체하지 않는다. |
| 4 | Phase 0 전환 PR: 3단계 통합 및 검증이 완료된 최신 보호 native 기준에서 부모와 후보 모두 REQ-005 ACCEPTED를 확인한다. 별도 단일 정책 커밋/ADR 및 그 정확한 base/head/merge tree에 대한 독립 전환 승인을 얻고 보호 PR로 통합한다. 실제 통합된 HEAD/Phase 검증 전에는 BOOTSTRAP을 유지하며, 승인된 PHASE_0 통합 이후에만 격리 실험을 시작한다. |

3단계의 통합 확인 증거는 관리자/독립 검증자 관리 저장소의 별도 논리 경로 `TJRA/Native/REQ005Acceptance/<reviewed-acceptance-head>/integration.json`에 기록한다. 4단계의 전환 승인 증거는 별도 `TJRA/Native/Phase0Transition/<reviewed-transition-head>/approval.json`에 기록하며, 전환 병합 후 확인은 같은 경로의 `integration.json`에 기록한다. 각 기록은 정확한 base/head/merge/tree와 실제 승인/실행 증거를 연결한다. 전환 승인에는 3단계의 통합 증거가 선행해야 하고, 전환 통합 증거는 전환 승인 이후에 생성된다. 이들 후속 경로는 G14 PASS의 필수 증거 목록 또는 선행 조건에 포함되지 않는다. 기존 외부 index의 G14 증거는 2단계 승인 당시 기록으로 보존하고 후속 승인·통합 결과는 별도 참조로 연결한다. 증거가 무효화되거나 보호 기준이 변경되면 영향받는 선행 검증/승인을 다시 확인하며 전환을 차단한다. G14 PASS 또는 REQ-005 ACCEPTED 어느 하나만으로 BOOTSTRAP을 자동 해제하지 않는다.

참고: [required check의 expected source](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-rulesets/available-rules-for-rulesets), [skipped/neutral 및 최신 SHA](https://docs.github.com/en/pull-requests/how-tos/merge-and-close-pull-requests/troubleshooting-required-status-checks), [base CODEOWNERS](https://docs.github.com/en/repositories/managing-your-repositorys-settings-and-features/customizing-your-repository/about-code-owners).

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
