# Mandatory design-review gate

## 실제 규칙
`AGENTS.md`의 문서 전체 열람을 모든 작업/새 채팅/재개 및 커밋 전에 수행한다.
설계 파일과 지침은 Git으로 관리하며 `.tjra/review.json`은 마지막 확인 기록이다. `docs/STATUS.md`는 필수 열람 대상이지만 작업 결과 기록을 위해 해시 잠금 목록에서 제외한다.
검토는 해당 작업의 실제 내용으로 작성해야 하며 이전 기록 재사용이나 형식적 승인 금지.
설계 변경 또는 추가 하위 규칙은 승인된 개정과 ADR이 필요하다.

## 명령
```powershell
py -3 tools/native_review.py show
py -3 tools/native_review.py record --reviewed-by "Developer" --task "실제 작업 제목" --scope "REQ-001: 원본 검증" --review-note "읽은 설계가 작업에 미치는 구체적인 영향" --test "실제 실행 예정인 검증" --ack REVIEWED_ALL_REQUIRED_DOCS
py -3 tools/native_review.py check
```
- `show`: 모든 필수 문서 및 SHA-256 출력. 읽었다는 증거를 자동 생성하지 않는다.
- `record`: 사용자가/개발자가 실제 열람 후 명시적으로 확인한 경우만 사용. 작업명, 범위, 설계 검토 의견, 테스트 계획, UTC, session ID, 기준 commit, canonical document hashes 기록.
- `check`: 현재 기록과 필수 파일 해시의 일치를 확인.
- `check --staged`: commit 예정 index의 문서와 검토 기록을 확인. substantive 변경마다 새로운 기록을 stage하고 기준 HEAD를 일치시켜야 한다.
- `check --base <git base>`: CI에서 해당 범위의 변경 및 HEAD의 검토 기록/해시 검증.
- `python -m unittest discover -s tests -p "test_*.py" -v`: 가드 회귀 테스트.

## 커밋 전 로컬 훅 (선택 설치, Native 전용 독립 clone에서만)
기존 main과 공유하는 clone/worktree에서 global/repo hook 설정을 임의 변경하지 않는다.
Native만 checkout하는 별도 clone의 기존 core.hooksPath를 확인한 후 승인 시:
```powershell
git config --local core.hooksPath .githooks
```
Python 3가 필요하며 제품 런타임과는 무관하다. 기록과 변경 파일을 stage한 후 커밋한다.
훅은 로컬 설정이며 `--no-verify` 등으로 건너뛸 수 있어 독립적인 보안 경계가 아니다.

## GitHub Actions 및 관리자 보호
`.github/workflows/native-design-gate.yml`의 `native-design-review` job은 development/native 및 지정 기능 브랜치 push/PR에서 최신 기록과 변경 범위, 테스트를 검증한다.
GitHub 저장소 관리자가 `development/native` ruleset/branch protection에 PR 및 required status check `native-design-review`를 지정해야 한다. 직접 push/force push/삭제·관리자 bypass 제한 및 설계/가드 변경 리뷰를 설정한다. 실제 계정·CODEOWNERS와 조직 설정은 관리자가 확인 후 지정한다.
이 패키지는 규칙과 워크플로우만 포함하며 GitHub 보호 설정 자체는 변경하지 않는다.
PR의 수정 가능한 workflow/script는 독립적 강제 보안 경계가 아니므로 규칙/가드 삭제나 완화는 별도 검토가 필요하다.

## 한계와 승인
CI는 현재 문서와 기록의 해시/변경 여부를 검사할 뿐 사람이/AI가 내용을 이해했는지를 증명하지 않는다. 사람의 코드 리뷰 및 실제 test evidence가 필요하다.
로컬 훅을 강제 설치하거나 기존 Git 설정을 변경하지 않는다.
root bootstrap 기록은 설계 준비만 나타내며 제품 코드가 추가되는 다음 commit에는 새 development 기록 필요.
Git을 직접 조작할 수 없는 AI는 MCP로 문서를 읽고 해시를 검증하되 동일한 형식의 검토 기록을 작성하고 도구 승인 경계를 준수한다. 스크립트나 검증 실행이 불가능하면 차단/미실행을 명시한다.

## 공식 AI 규칙 참고
- Codex AGENTS.md: https://developers.openai.com/cookbook/examples/codex/iterating-development-workflows-with-codex
- Claude Code CLAUDE.md: https://code.claude.com/docs/en/how-claude-code-works
- Antigravity rules: https://antigravity.google/docs/rules/

도구별 진입점은 루트 규칙을 읽도록 안내한다. 자동 발견 여부와 컨텍스트 제한은 실제 사용 환경에서 확인한다.
