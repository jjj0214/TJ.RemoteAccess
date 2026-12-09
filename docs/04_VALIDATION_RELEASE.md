# 04 — 검증·성능·로드맵·릴리즈 계획 Rev.1.1 R3 후보

## 1. Phase 0 우선 원칙

원본 TightVNC 2.8.91 공식 ZIP과 GPL 라이선스·출처·해시를 확인하고 정확한 소스의 Release x64 빌드 재현성을 확보한다. 원본의 실제 Windows Service, UAC, Lock, 해상도, 입력 및 파일/클립보드 동작을 측정한다.
원본을 무수정으로 사용하는 보안 연결(Zero-Fork) 실험을 먼저 수행하고, 모든 기능/보안 요구를 충족하지 못하는 부분만 Minimal Fork로 변경한다. 무수정 실험은 격리된 승인 테스트 환경만.
이전 설계에서 2.8.91 공식 x64 설치 파일 약 2.47MB로 검토했으나 Phase 0에서 다시 확인한다. 기존 0.5.x 100MB 이상은 과거 .NET 런타임 포함 설치 기준이지 현행 패키지 실측값이 아니다.
외부 ID/P2P 비용이 과도하거나 핵심 요구를 충족하지 못할 경우 RustDesk 등 대체 후보를 별도 검토하고 승인 후 결정한다. 검증 없이 엔진을 변경하지 않는다.

## 2. 비교 대상과 조건

A. TightVNC Original (기준)
B. 기존 TJRA Managed 0.5.x (비교)
C. Zero-Fork Prototype (원본 + 검증된 보안 연결)
D. TJRA Native (최소 수정)

같은 CPU/GPU/OS/해상도/화질/네트워크/화면 변화 및 Viewer 수 조건에서 반복 측정. 동일한 프레임 품질과 부하 조건을 명시. 평균/P95/P99/max, CPU 전체 및 프로세스, RSS/private memory, GPU, handles/GDI/USER, FPS, bitrate, RTT와 실제 입력→화면 반영 지연, 설치 크기 및 기능별 성공률. 환경과 샘플 수, 측정 도구 및 commit을 기록한다.
TightVNC 대비 현저한 차이는 원인 분석 후 다음 단계 진입.

## 3. 초기 성능 합격 목표 (실측 후 확정)

| 항목 | 제안 기준 |
|---|---|
| Native Core 설치 용량 | 10MB 이하 목표 |
| Full 설치 용량 | 15MB 이하 목표, GPL 소스 별도 |
| .NET Runtime | Windows Client 없음 |
| CPU | 원본 대비 15% 이내 상대 증가(충분한 기준 부하에서) |
| 유휴 전체 CPU 평균 | 0.5% 이하 목표, 절대값 판정 |
| 메모리 | 원본 대비 25% 이내 증가 |
| LAN 입력-화면 P95 | 원본 대비 추가 지연 10ms 이내 |
| 화면 품질 | 원본과 동등 이상 (동일 조건) |
| 승인 후 LAN 최초 표시 | 2초 이내 목표 |
| 해상도 전환 | 2초 이내 정상 복구 목표 |
| 최대 Viewer / Controller | 3 / 1 (Normal Viewer 1) |
| 장시간 | 72시간 이상 |
| 반복 연결/종료 | 1000회 이상 |
| 누수 | 지속적인 RAM/handle 증가 없음 |
| 보안 우회 | 발견된 우회 0건, 검증 범위 명시 |

측정값이 거의 0인 baseline에는 상대 증가율을 사용하지 않는다. 화질과 안전을 저하시켜 수치를 충족하지 않는다. 원본도 해당 기능/조건을 지원하는지 확인한다.

## 4. 후속 선택적 검사 상태 연동 검증 (REQ-060/061)

Standalone 수용은 REQ-071의 일반 성능 및 검사 Provider에 의존하지 않는 동작을 검증한다. REQ-060/061 및 OFF/ON 기능 구현/시험은 STABLE 이후 승인된 INDUSTRIAL에서 진행한다. 후속 기능은 `InspectionAwareModeEnabled=false`가 기본이며 OFF에서 Provider 미호출/미의존 및 일반 인증·권한·성능을 확인한다. ON 격리 시험과 실제 장비의 선택적 ON 운영 수용은 구분한다. 아래 수치는 Standalone 릴리즈 게이트가 아니다.

| 지표 | 초기 제안 |
|---|---|
| Inspection Cycle 평균 | 원격 미접속 대비 1% 이내 증가 |
| Inspection Cycle P99 | 3% 이내 증가 |
| PLC READ/WRITE P99 | 5% 이내 증가 |
| Main Process 최대 | 장비의 절대 허용 시간 이내 |
| Save Process | 기존 저장 성능 범위 |
| 검사 누락/Timeout | 원격 접속 원인 발생 0건 |
| 장시간 | 증가 추세/누수 없음 |

ON 실장비 수용 시 실제 Tact 여유 및 반복 실험으로 기준 확정. 검사 누락이나 절대 사이클 초과 시 해당 장비 적용 탈락. 승인 전 운영 검사에 영향 주는 시험 금지. 유휴/정상 검사/3 Viewer/파일 송수신/해상도 전환/부하 집중 조건 및 검사 시작·상태 만료 시 권한 회수 시험을 포함. OFF 기본값, 설정 보존 및 Provider 없이 정상 동작, ON의 Running/Unknown/Stale/Provider failure와 승인된 정지, ON/OFF 변경 시 권한 확대 방지를 격리 환경에서 검증한다. 후속 REQ-060/061은 INDUSTRIAL 단계의 일반·격리 기능 검증과 성능 검증의 실제 증거로 수용하며, 선택적 ON 실장비 수용은 별도 기록한다. 실제 장비 시험 미실행을 PASS로 표시하거나 장비 적합성을 주장하지 않는다.

## 5. 테스트 매트릭스

| 그룹 | 검증 |
|---|---|
| Unit | 설정, 상태, 인증, 예약/회수, 세션 |
| Integration | 실제 Native Server/Viewer, 연결·종료 |
| Transport | TLS/TCP, P2P ordered, packet loss, 취소·정체, 오류 |
| Security | 미인증 접근, 신원 변경, replay, 권한 오용, 거부 후 fallback |
| IPC | 상대 권한 및 프로세스, 미승인 요청 차단 |
| RFB Fuzzing | 비정상 길이·프레임·파일·클립보드 |
| Desktop | UAC/lock, 로그온·로그오프, 세션·서비스 재시작 |
| Display | 해상도, DPI, 다중 모니터, 4K, 검은 잔상 |
| Clipboard | 한글 Unicode, 반복, 크기 및 권한 |
| Files | 취소, 덮어쓰기, 권한, 경로, 무결성·재개·디스크 부족 |
| Performance | CPU/GPU/RAM, FPS, RTT, 입력 지연; 선택적 ON 운영 적용 시 검사 영향 별도 |
| Reliability | 72시간 및 1000회 연결/종료, 누수 |
| Installer | 설치/업데이트/삭제, 버전·신원 검증 |
| Rollback | 중간 실패, 설정·ID·서비스 복구 |
| FileTransfer (STABLE 이후) | Master/Slave, Provider 전환/롤백, 검사 연동 OFF/ON 격리 검증 |
| Compatibility | 실제 사용 Windows 10/11 빌드/보안 지원 범위 |

인증 실패·거부·세션 한도·이전 제어권·파일/클립보드 권한·미승인 보호 화면은 음성 시험 포함. 모든 PASS는 실행한 정확한 commit, toolchain, 테스트 환경/로그 및 실제 통과 개수와 연결. Skip/Not Run/Blocked는 PASS와 구분.
CI 빌드 PASS는 운영 설치·2PC WAN·UAC·산업 장비 수용 PASS가 아니다. 실기와 운영 배포는 별도 사용자 승인.

## 6. 개발 로드맵

| 단계 | 목표 | 완료 조건 |
|---|---|---|
| Phase 0 | 원본/Zero-Fork 분석 | 출처·라이선스·빌드·기준 성능·원본 실제 기능 확인 |
| v0.6.0-preview | Native Foundation | 독립 네이밍·원본 엔진·테스트 구조, 충돌 방지 |
| v0.6.1-preview | Secure LAN | Native Connect, TLS, 신원, 승인/비번/권한 및 음성 시험 |
| v0.6.2-preview | Windows Session | 자동 서비스, UAC/잠금/로그온·화면 전환, 권한 검증 |
| v0.6.3-preview | Directory & P2P | 기존 API/10자리 ID/QR/LAN, WAN 직접 접속 시험 |
| v0.6.4-preview | Product UX | Server/Tray/Viewer, 목록, 자동 접속, 파일/클립보드 |
| v0.7.x-preview | Package & Update | Server/Viewer/Full/Portable 설치, 전환 및 롤백 |
| v0.8.x-preview | Standalone 성능·안정화 | 일반 Adaptive, 응답 속도, 자원 및 패키지 최적화 (RC 준비) |
| v0.9.x-rc | RC (Standalone) | 독립 보안 리뷰, 장시간, 1000회 연결, 전체 Standalone 요구와 GPL 검증 |
| v1.0.0 후보 | STABLE (Standalone 수용) | 35개 REQ ACCEPTED, 정확한 산출물 SHA-256 기준 사용자 실환경 수용; 공개 배포 별도 승인 |
| 후속 (버전 별도 결정) | INDUSTRIAL | STABLE 이후 별도 승인; 동일 엔진 FileTransfer Provider, 선택적 검사 연동 기본 OFF |
| 후속 수용 | INTEGRATED | 전체 39개 REQ ACCEPTED 및 통합 산출물 수용/회귀 검증 |

Standalone 수용 후에도 FileTransfer 구현은 자동 시작하지 않는다. INDUSTRIAL 전환은 별도 정책 ADR/승인과 부모·후보의 모든 Standalone 수용을 요구한다. REQ-073의 사용자 실환경 수용은 설치·서비스·LAN/WAN·승인/비밀번호·UAC/잠금·화면/DPI·자체 파일/클립보드·업데이트/롤백 및 실제 성능/안정성 결과와 정확한 commit, 설치 산출물 SHA-256, 사용자 승인 기록에 연결한다. 실제 통과하지 않은 항목은 수용으로 보고하지 않는다. 공개 배포 승인과 사용자 수용은 구분한다. 중간 버전은 내부 검증용으로만 관리 가능. 보안 게이트 미통과 제품/기능은 외부 listener 또는 운영 배포를 활성화하지 않는다. 각 단계에서 STATUS 및 기계 판독 요구사항 상태 갱신; Phase 전환은 DEVELOPMENT_GATE의 승인된 선행 REQ를 요구한다.

## 7. 초기 예상 공수 (가정, 일정 보장 아님)

원본 및 기반 3~5인일, 연결/인증 5~10, Windows 서비스 5~10, Directory/P2P 5~10, UI 5~8, 파일/클립보드 3~5, 설치/업데이트 3~5, FileTransfer 3~5, 성능/보안 5~10, 안정화 3~5. 합계 40~73인일(초기 계획 추정). 실기 UAC, 라이선스, 보안 검토 및 WAN 시험에 따라 변동.

## 8. 설치 패키지 및 공급망

| 초기 산출물 | 내용 |
|---|---|
| TJRA-0.6.0-preview-win-x64-Setup.exe | Server/Viewer/Full 선택 |
| TJRA-0.6.0-preview-win-x64-Viewer-Portable.zip | 휴대용 Viewer |
| TJRA-0.6.0-preview-win-x64-Server.zip | 승인된 배포 경로 |
| 후속 FileTransfer 패키지 (별도 버전) | STABLE 이후 동일 Native 결과물; 초기 패키지 제외 |
| TJRA-0.6.0-preview-Source.zip | GPL 대응 소스 |
| SHA256SUMS.txt | 무결성 |
| SBOM.json | 구성/의존성 |

정확한 파일명·버전은 실제 릴리즈 단계에 확정. 원본 ZIP/패치/의존성/컴파일러/SDK/commit/빌드 설정/패키지 해시/라이선스 추적. 대응 소스에 필요한 빌드 구성 및 스크립트 포함. Standalone의 GPL과 모든 의존성 호환성을 개발 초기에 확인. FileTransfer 배포 권한과 결합 범위는 후속 연동 배포 전 확인. 독립 EXE만으로 라이선스 문제가 자동 해결되지 않음. 미확인 라이선스나 미서명 위험은 숨기지 않음.
코드/manifest의 무결성만으로 제작자 신뢰가 증명되지 않는다. Authenticode 또는 승인된 서명 및 trust-root 관리 정책을 실제 배포 전에 적용한다. 승인 없는 Git push/merge/tag/publish/운영 배포 금지.

## 9. 업데이트 및 롤백

버전 확인 → 다운로드 → 서명/해시 및 정확한 대상 검증 → 기존 버전·설정·키/ID의 안전한 보존 → 접속 종료 및 승인된 전환 → 설치 → Health/실제 기능 확인 → 확정.
실패하면 이전 검증 버전 및 설정 복구, 서비스 상태 재확인 및 오류 기록. 신원/ID ledger 손실 방지, 형식 변경 시 복원 가능성 검증.
활성 접속 중 기본 업데이트 연기. 후속 Native 검사 상태 기반 추가 연기는 ON에서만 적용한다. FileTransfer 관리 환경의 Update Center 단독 관리 연동은 STABLE 이후에만 개발하며 기존 정책은 유지한다.
서비스/방화벽/운영 Cloud 변경 및 사용자 장비 설치는 별도 승인 후 실행.

## 10. 위험 및 대응

| 위험 | 대응 |
|---|---|
| GPL 업데이트 중단 | 원본/패치 보존, 자체 보안 유지 |
| GPL 결합 및 외부 의존성 | 초기 라이선스 검토 |
| UAC 불가 | 기능 제한, 실기 지원 범위 명시 |
| NAT/UDP 차단 | 명확한 실패, relay 금지 유지 |
| 패키지 용량 초과 | 불필요 의존성 제거, 안전성 우선 |
| 검사 부하 | 선택적 검사 연동 ON 적용 시 별도 실장비 검증; OFF 일반 성능 검증 |
| 네트워크 취약점 | 권한 격리, 음성/독립 검토 |
| 제어권 충돌 | 단일 Controller, 회수 및 정리 |
| 업데이트 실패 | 롤백 |
| ID/자격증명 손실 | 안전한 마이그레이션/백업 |
| 기존 TightVNC 충돌 | 식별자/포트 분리 및 전환 |
| Android 불가 | 안전한 기존 VNC 호환 후속 검토 |

## 11. Git 및 완료 기준

`development/native`는 신규 독립 루트. 기존 main과 legacy 작업 보존. 기능 브랜치와 검증 결과는 native에서 파생, 공개 기능 commit별 부모 검토, 최신 base, Merge Commit 및 통합 tree 검증은 DEVELOPMENT_GATE Rev.1.1을 따른다. 향후 통합/정식 배포는 승인된 branch policy를 따른다. 기존 main에 orphan history를 강제 병합하지 않는다.
`AGENTS.md`, 모든 설계 문서, 추적표 및 STATUS를 매 작업 읽는다. 설계 변경은 ADR/승인/검증 기록 포함.
보안/실환경 필수 게이트 미통과는 릴리즈 불가. 자동화 테스트만으로 사용자 최종 검증을 대체하지 않는다.
