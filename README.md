# TJ.RemoteAccess Native

**설계 기준 Rev.1.1 R5 보완 후보 · 2026-12-10 · development/native**

TightVNC의 검증된 원격 제어 기능을 최대한 보존하고, 필요한 접속·인증·보안·편의 기능만 C++ Native로 추가하는 독립 개발 브랜치이다. 기존 TJRA 0.5.x와 별개의 Git 최초 커밋으로 시작한다.

현재 상태: **BOOTSTRAP — 기획/설계 및 개발 규칙 준비, 독립 보호 체계 수용 대기.** TightVNC 2.8.91 사용자 첨부 원본 ZIP 확보 및 SHA-256/CRC/1,267개 파일 사전 검증 완료(STATUS 참조). Git vendor 반입 미실행. 원본 무수정/현대 Toolset 전환 빌드, Zero-Fork, UAC/P2P/성능 검증 및 실제 운영 배포는 미실행. R3/R4 독립 회귀 각각 39/39 PASS는 사용자 제공 검토 결과이며 통합 승인 아님. R4 잔여 G14 완료 조건 모호성을 보완한 R5는 새 CI/독립 검토가 필요하다.

## 필수 시작 절차

1. `AGENTS.md`를 먼저 읽는다.
2. 아래 문서를 **매 개발 작업 및 새 채팅/재개 시마다 전체 열람**한다.
3. 현재 Git 브랜치, HEAD, 작업 트리, 미완료 검증을 확인한다.
4. `python tools/native_review.py show`로 문서 및 현재 해시를 출력한다.
5. 실제 열람 후 `record`로 작업 범위, 적용 요구사항, 검증 계획 및 설계 검토 의견을 기록한다.
6. 변경 후 테스트 및 `python tools/native_review.py check`를 수행한다. 커밋/푸시 승인과 배포 승인은 별도이다.

## 필수 문서

- [제품 기획 및 요구사항](docs/01_PRODUCT_PLAN.md)
- [상세 기술 아키텍처 및 보안](docs/02_ARCHITECTURE.md)
- [UI/UX 및 FileTransfer 연동](docs/03_PRODUCT_INTEGRATION.md)
- [검증·개발·배포 계획](docs/04_VALIDATION_RELEASE.md)
- [요구사항 추적표](docs/05_REQUIREMENTS_TRACEABILITY.md)
- [현재 진행 상태](docs/STATUS.md)

개발 규칙의 유일한 기준은 `AGENTS.md` 및 위 설계 문서이다. `CLAUDE.md`와 `.agents/rules/native-development.md`는 도구별 진입점이며 독립적인 대체 설계가 아니다.

개발 가드 상세: [docs/DEVELOPMENT_GATE.md](docs/DEVELOPMENT_GATE.md).

## 예시 명령 (Windows PowerShell)

```powershell
py -3 tools/native_review.py show
py -3 tools/native_review.py record --reviewed-by "Developer" --task "Actual task" --scope REQ-005 --path docs/STATUS.md --review-note "실제 검토" --constraints "적용 제약" --uncertainties "미확인 사항" --test "실제 검증 계획" --ack REVIEWED_ALL_REQUIRED_DOCS
py -3 tools/native_review.py check
py -3 -m unittest discover -s tests -p "test_*.py" -v
```

`record`는 실제 읽은 후에만 사용한다. 문자열을 그대로 복사해 매 작업의 검토를 가장하지 않는다.
Python 3는 개발 검증 도구에만 필요하며, 제품의 Windows 런타임 의존성이 아니다.

## 기존 개발과의 관계

기존 `main`, 0.5.x 브랜치 및 작업 트리는 변경하지 않는다. Native의 개발 기준은 기존 제품의 기능과 검증 시나리오이며 C# 구현의 재사용은 요구하지 않는다. 기존 Oracle Cloud Directory 및 PIE.FileTransfer는 현재 기술 스택을 유지한다. Native 브랜치를 기존 main으로 병합하지 않는다. 향후 정식 전환 전략은 별도 승인한다.

Rev.1.1: 후보 CI와 독립 exact-head 검증을 구분한다. 정책 변경은 ADR 및 별도 승인, 일반 작업은 최신 기준으로 자동 진행. `docs/DEVELOPMENT_GATE.md`와 `docs/ADR-0001.md` 참조. BOOTSTRAP에서는 제품 개발 미착수.

R3 후보: Standalone/Portable 우선 완성 및 사용자 실환경 수용(STABLE), 이후 별도 승인으로 FileTransfer/Industrial 개발. 후속 검사 상태 연동(InspectionAwareModeEnabled)은 기본 OFF, 명시적 선택 시에만 ON. 일반 보안 및 R2 검증 정책은 유지. `docs/ADR-0002.md`, `docs/ADR-0003.md` 참조. 아직 독립 승인·통합되지 않음.

R4 보완: ADR-0004 및 DEVELOPMENT_GATE §4.1의 G01~G10/G14 외부 증거 체크리스트로 BOOTSTRAP 해제 조건을 명시한다. 실제 승인 주체 및 신뢰된 검증 경로는 아직 미확보; 기존 Ruleset을 약화하거나 우회하지 않는다.

R5 보완: G14는 REQ-005 수용 승인 기록까지만 완료 조건으로 한다. 별도 수용 PR 통합 및 REQ-005 ACCEPTED 확인 후 별도 Phase 0 전환 PR의 승인·통합을 수행한다. 후속 전환 증거는 G14 완료에 포함하지 않는다(DEVELOPMENT_GATE §4.2). P1 독립 승인 주체/검증 경로는 미해결이며 BOOTSTRAP 유지.
