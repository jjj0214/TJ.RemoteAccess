# 05 — 요구사항 추적표 Rev.1.1 R3 후보

모든 요구사항은 최초 커밋에서 PLANNED 또는 TARGET 상태이다. 구현/검증의 기계 판독 상태는 `.tjra/requirements.json`, 진행 요약은 `STATUS.md`, 실제 실행 증거는 별도로 연결한다. 요구사항 삭제/완화는 사용자 승인과 ADR 필요.

| ID | 요구사항 | 기준 문서 | 단계 / 검증 |
|---|---|---|---|
| REQ-001 | 공식 TightVNC 원본·해시·GPL 검증 | 01,02,04 | Phase 0 / provenance·build |
| REQ-002 | Zero-Fork 비교·최소 수정 원칙 | 02,04 | Phase 0 / 기준 성능 |
| REQ-003 | Native 독립 빌드·기존 브랜치 보존·.NET 제거 | 01,02 | Foundation / 패키지 |
| REQ-004 | 공통 엔진·원본 패치 추적 | 01,02 | Foundation / source review |
| REQ-005 | 개발 전 문서 전체 열람·최신 검토 기록 | AGENTS, DEVELOPMENT_GATE | 전 단계 / gate |
| REQ-010 | 화면 캡처·압축·렌더링 원본 활용 | 01,02 | Foundation / 화면·성능 |
| REQ-011 | 키보드/마우스·커서·한글 | 01,02 | Secure LAN / input |
| REQ-012 | 해상도 전환·이전 framebuffer 제거 | 03 | Windows Session / display |
| REQ-013 | DPI·다중 모니터·4K·배율 | 03 | Windows Session / display |
| REQ-014 | 안전한 자동 재접속 | 02 | Secure LAN / transport |
| REQ-020 | Windows Service 및 자동 시작·복구 | 02 | Windows Session / SCM |
| REQ-021 | UAC 보호 화면 정책 및 실환경 지원 목표 | 02 | Windows Session / desktop |
| REQ-022 | Lock·로그온 전후·사용자 세션 | 02 | Windows Session / desktop |
| REQ-023 | 제한된 권한·서비스/Worker/Tray 분리 | 02 | Secure LAN / IPC security |
| REQ-030 | IP/ID 통합·LAN 우선·오프라인 LAN | 01,02 | Secure LAN / integration |
| REQ-031 | Directory 기존 API·등록·lease 호환 | 02 | Directory & P2P / contract |
| REQ-032 | 10자리 ID·QR·신원/ledger 지속 | 02 | Directory & P2P / identity |
| REQ-033 | 직접 ICE/STUN P2P, no relay | 02 | Directory & P2P / WAN |
| REQ-034 | 승인과 비밀번호 병행·자동 접속 | 02,03 | UX / auth race |
| REQ-035 | 서버 목록·별명·즐겨찾기·저장 비밀번호 | 03 | UX / secure storage |
| REQ-036 | 타이틀 버전·트레이·오류·진단 | 03 | UX / UI |
| REQ-040 | TLS/DTLS 신원 및 세션 결합 | 02 | Secure LAN / security |
| REQ-041 | 승인 전 모든 엔진 접근 차단·거부 terminal | 02 | Secure LAN / negative |
| REQ-042 | Normal 1, Maintenance 3, Controller 1 | 02 | Secure LAN / session |
| REQ-043 | 실제 입력/파일/클립보드 경계 권한 | 02 | Secure LAN / negative |
| REQ-044 | 보호 화면 별도 허용, UAC 우회 금지 | 02 | Windows Session / negative |
| REQ-045 | 비밀번호 보호·KDF·rate limit·민감 로그 금지 | 02 | Secure LAN / security |
| REQ-050 | 양방향 파일/폴더·권한·취소·진행·덮어쓰기 | 03 | UX / transfer |
| REQ-051 | 전송 재개 및 SHA-256 목표 | 03 | UX / integrity |
| REQ-052 | 자동 Unicode 텍스트 clipboard·반복/크기 제한 | 03 | UX / clipboard |
| REQ-060 | 선택적 검사 상태 연동 기본 OFF, ON에서 상태별 저부하·권한 제한 | 03,04,ADR-0002 | 후속 INDUSTRIAL / OFF·ON 격리 검증 |
| REQ-061 | 후속 검사 연동의 성능 및 OFF 무의존 검증, ON 실장비 검사 부하/PLC 측정 별도 수용 | 04,ADR-0002 | 후속 INDUSTRIAL / 선택적 운영 적합성 |
| REQ-062 | 동일 Native FileTransfer Provider·Industrial 프로필·LAN 기본 및 통합 수용 | 03,04 | 후속 INDUSTRIAL / integration |
| REQ-063 | FileTransfer 기존 gRPC/WOL/업데이트 유지 및 통합 회귀 수용 | 03,04 | 후속 INDUSTRIAL / regression |
| REQ-064 | 독립 Standalone/Portable 배포 및 정책; Industrial은 REQ-062 후속 | 01,03 | Package / policies |
| REQ-070 | 독립 식별자, 설치·업데이트·롤백 | 03,04 | Package / installer |
| REQ-071 | Standalone Native 용량·일반 Adaptive·원본 대비 성능·검사 Provider 비의존 | 04 | RC / benchmark |
| REQ-072 | 72h/1000회/보안·독립 검토 | 04 | RC / reliability |
| REQ-073 | GPL 대응소스, SBOM, 서명·검증 및 정확한 Standalone 산출물 사용자 실환경 수용 | 04,ADR-0003 | RC → STABLE / acceptance |

## 이전 설계 31개 항목 매핑

| 이전 항목 | 현행 문서 |
|---|---|
| 1 목표, 2 네이밍 | 01 §1~2 |
| 3 전체 아키텍처 | 02 §1 |
| 4 기존 개발 현황 및 전환 | 01 §6 |
| 5 실행 파일/프로세스 | 02 §2, §5 |
| 6 소스 구조, 7 스택 | 02 §3~4 |
| 8 접속/통신, 9 Oracle Cloud | 02 §6~7 |
| 10 보안, 11 원본 수정, 12 Windows/UAC | 02 §8~10 |
| 13 Server UI, 14 Viewer UI | 03 §1~2 |
| 15 성능/해상도, 16 Adaptive | 03 §3 |
| 17 파일/클립보드 | 03 §4 |
| 18 FileTransfer, 19 공통 프로필 | 03 §5, 01 §3 |
| 20 설치 식별자, 21 패키지 | 03 §6, 04 §8 |
| 22 업데이트/롤백, 23 진단 | 04 §9, 03 §7 |
| 24 합격 기준, 25 테스트 | 04 §2~5 |
| 26 로드맵, 27 공수 | 04 §6~7 |
| 28 Git/배포, 29 위험 | 04 §8~11 |
| 30 제외 기능, 31 최종 사양 | 01 §1~5, 02~04 |

추적표는 설계 내용을 축약하는 색인이지 전체 문서 열람을 대체하지 않는다.

Standalone 35개 REQ를 먼저 완료하고 STABLE 진입 시 모두 ACCEPTED 및 실제 사용자 수용을 확인한다. REQ-060~063은 별도 승인된 INDUSTRIAL 진입 전에는 구현·증거·수용을 진행하지 않는다(PLANNED 또는 증거 없는 BLOCKED). 일반 Standalone 성능/Provider 비의존은 REQ-071에서 검증한다. 후속 REQ-060/061은 OFF 기본값/무의존, 성능 및 ON 격리 기능의 실제 검증과 독립 승인으로 판단한다. 선택적 ON 실장비 수용은 별도 증거. INTEGRATED 진입에는 전체 39개 REQ와 REQ-062/063의 실제 통합 수용·회귀 증거가 필요하다. 미실행을 PASS로 표시하지 않는다. 기본 보안·권한 조건은 유지한다. ADR-0003 참조.
