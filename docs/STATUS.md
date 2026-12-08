# Current status — TJRA Native

- 기준: 2026-12-08, 설계 Rev.1.0.
- 현재 Phase: **BOOTSTRAP / Phase 0 착수 전**.
- 독립 `development/native` 루트 commit: 설계, AI 규칙, 검토 가드 및 테스트만 포함.
- 기존 `main` 및 Managed branch는 그대로 유지. 기존 소스 또는 비밀을 신규 브랜치로 복사하지 않음.
- Native 제품 소스, vendor ZIP, 설치 파일, 서비스, 운영 Cloud 변경 없음.
- 실제 TightVNC 2.8.91 원본 다운로드/해시 확인, Windows Native build, Zero-Fork, UAC, LAN/WAN, FileTransfer/검사 장비 수용 시험: **NOT RUN**.
- 신규 검토 가드의 단위/통합 테스트 결과는 해당 commit의 CI 또는 bootstrap 전달 시 검증 결과 참조. 제품 성능 증거가 아님.

## 다음 작업
1. 매 작업 AGENTS 및 필수 문서 전체 열람, 새 review 기록.
2. 기존 브랜치 및 exact HEAD 보존 여부 확인.
3. Phase 0: 공식 2.8.91 source/archive/license 검증, dependency/license inventory, baseline test plan.
4. 승인된 격리 Windows 환경에서 원본/Zero-Fork 성능 및 보안 요구 비교.
5. 합격 증거 이후에만 Native Foundation 구현.

## 상태 갱신 규칙
각 개발 작업 종료 시 Phase, REQ ID, 실제 변경 파일, commit 또는 작업 트리 상태, 검증 명령과 PASS/FAIL/SKIP/NOT RUN, evidence 경로, blocker, 다음 작업을 추가한다. 실행하지 않은 테스트를 통과로 표시하지 않는다.
설계 변경은 별도 승인 및 ADR 필요.
