# 자동 Server 등록 및 파일 송수신 후속 개발

개발 후보. Windows 0.5.18-preview, Directory 0.5.9-preview, Manager 0.5.13-preview. 운영 설정은 변경하지 않았다. CI/실환경 검증은 별도다.

## 자동 등록
- Directory에 managed enrollment와 기존 짧은 ID ledger를 유지하고 Directory__AutoEnrollment=true를 명시적으로 추가한다. Directory__AllowOpenRegistration=false는 유지한다.
- 새 Server의 서명된 lease를 검증한 뒤 인증서 핀을 영구 등록한다. 별도 등록 코드는 필요 없다. Viewer 인증, 사용자 승인/비밀번호, TLS 핀, STUN-only P2P 정책은 그대로다.
- 기존 저장 설정은 보존한다. 신규 standalone Server의 미설정 ID 정책은 기본 Directory/STUN 및 P2P 사용이다. Server 실행과 네트워크 연결, 정상 Directory 상태가 필요하다. 인터넷 연결만으로 모든 NAT에서 원격 접속된다는 보장은 아니다.
- 신규 발급 전역 12회/분, 기존 등록 최대 1000개, 신규 기록된 취소 핀 최대 4000개. 기존 등록 갱신에는 신규 발급 제한을 적용하지 않는다. 공개 등록은 악의적인 장치의 용량 소진 위험을 남긴다.
- 취소한 핀은 자동 재등록하지 않는다. 이전 버전에서 이미 발급했던 별칭이 있고 등록이 없으면 자동 재등록도 거부한다. 관리자가 새로운 유효한 등록 코드를 발급한 경우에만 복구할 수 있다. 구버전이 enrollment.json을 다시 쓸 때 신규 취소 필드가 보존되지 않을 수 있으므로, 롤백/복구 전에 전체 최신 상태 파일을 보존하고 자동 등록 재활성화 전에 취소 목록을 검토한다. 이전 버전에서 별칭 없이 이미 취소한 핀은 이 기능에서 소급 식별할 수 없다.
- 정상 HTTPS health에서 enrollment=true, shortIds=true, autoEnrollment=true 확인.

## 파일 전송
- 기존 파일 탐색 및 승인 대기 시 TLS receive loop가 멈추는 구조를 분리했다. 승인/파일 목록/송수신 준비는 세션당 최대 하나의 작업으로 처리한다. 화면과 heartbeat는 계속 처리하며, 수동 승인 중 원격 입력은 차단하고 보유 키/마우스 상태를 해제한다. 동시에 파일/클립보드 승인 요청은 지원하지 않는다.
- 파일 탐색, 업로드, 선택된 파일 다운로드 승인창은 45초 후 만료되며 거절/취소/권한 상실을 구분한 메시지를 반환한다. 기존 Server 로컬 파일 선택 대화상자 경로는 별도 수용 검증 대상이다.
- Server > Client access > Remote file share...에서 명시적인 공유 폴더를 지정하고 Preapprove browse / upload / download 옵션을 선택하면 인증된 Controller가 허용된 범위 내에서 반복 승인 없이 파일 탐색/업로드/다운로드 가능. 기본 OFF이며 기존 파일 권한 및 폴더 제한, 파일 변경 개별 승인, 경로 검증과 SHA-256 검증은 유지한다.
- 실제 GUI, 트레이 숨김, 원격 파일 송수신/대용량/연결 해제 수용 시험이 필요하다.

## 반응속도 개선
- Sharp Text의 신규 기본 목표 12 FPS, Balanced 15 FPS, Performance 20 FPS, Lossless 6 FPS. 기존 사용자 저장 옵션은 유지한다. 처리 시간만큼 다음 캡처 대기 시간을 줄인다. 실제 FPS는 CPU, 화면 변화량, 네트워크 및 Viewer 디코딩 부하에 따라 다르다.
- 변경된 화면 게시 즉시 모든 송신 루프를 깨운다. 정지 화면과 중복 프레임은 재전송하지 않는다. 수동 refresh/권한 검사 대기 상한은 기존 50ms를 유지한다.
- PNG 모드에서는 호환 JPEG를 지연 생성하고 구버전 Viewer가 요청한 시점에만 스냅샷당 한번 생성한다. 원본 픽셀 및 PNG 타일의 무손실 특성을 유지한다. 마지막 Viewer가 떠난 이전 캡처 세대의 늦은 게시를 차단한다.
- PNG 배치 목표 256 KiB (단일 타일이 더 크면 기존 타일 한도를 적용). 기존 수신 프로토콜 상한과 호환성을 유지한다. 마우스 일반 이동 최대 약 60Hz, 혼잡 시 무버튼 이동만 생략한다. 버튼 down/up과 키는 기존 신뢰 가능한 전송 경로를 사용한다.
- Viewer는 이미지 크기/인코딩 변경 시에만 화면 배치 설정을 재적용한다.
- 실제 입력-화면 왕복시간, CPU 사용량, 대역폭, P2P NAT 경로별 FPS는 실환경에서 비교해야 한다. GDI 캡처, TLS/P2P 구조는 유지한다. GPU 인코더, DXGI, 영상 코덱을 추가한 것은 아니다.

## 배포 순서 (운영 관리자 수행)
1. 동일 커밋의 Manager, Compact Installer, Linux Directory 및 나머지 CI가 모두 성공한 후 적용한다. 기존 Manager의 Update Manager app에서 0.5.13을 검증 후 실행한다.
2. Manager의 Directory package에서 feature/chatgpt-id-relay-connection 채널의 0.5.9 패키지를 검증하여 Update Directory를 실행한다. 기존 enrollment 및 short-ID 저장소를 보존한다.
3. 기존 short-ID 저장소가 활성화된 것을 Check status로 먼저 확인한다. Open SSH terminal에서 기존 root 전용 directory.env의 타임스탬프 백업을 생성하고 sudoedit으로 Directory__AutoEnrollment=true를 한 번만 설정한다. 기존 Directory__AllowOpenRegistration=false 및 두 상태 경로를 유지한다. 신규 공개 자동 등록의 용량 소진 위험을 이해한 뒤 운영에 적용한다.
4. sudo systemctl daemon-reload 후 sudo systemctl restart tjra-directory.service. Manager Check status에서 EXTERNAL_HTTPS=READY, SHORT_IDS=ENABLED, AUTO_ENROLLMENT=ENABLED 확인. 실패하면 추가 설정을 원복하고 daemon-reload/restart로 복구한다. 저장소를 초기화하거나 삭제하지 않는다.
5. Manager Compact Installer에서 0.5.18의 검증된 원본 ZIP과 설치 EXE를 내려받아 Server와 Viewer에 적용한다. 기존 인증서/설정/비밀번호는 보존한다. Server 실행 후 등록 및 숫자 ID 확인.
6. Viewer Connection Options에서 Sharp Text 12 FPS 또는 Balanced 15 FPS 선택. 두 PC에서 기존/신규 ID, 비밀번호/승인, 등록 해제, 반복 파일 전송/승인 타임아웃, 정상·느린 네트워크 조작성을 검증한다.

## 로컬 검증 기록
- Product / Lab / Directory / Portable Release 빌드 PASS (오류/경고 0).
- .NET: Lab 406, Preview 69, Directory 64, Manager 73; 612 PASS.
- Python: 151 수집, 142 PASS, 9 Skip, 0 Fail. CI와 실제 PC 간 반응속도, SSH, 파일 송수신 수용 검증은 별도.
