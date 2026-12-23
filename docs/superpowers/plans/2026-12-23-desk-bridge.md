# Desk Bridge Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 컴퓨터의 키보드와 마우스로 노트북까지 조작하고 클립보드를 공유하는 윈도우 트레이 앱.

**Architecture:** exe 하나가 역할(컴퓨터/노트북)에 따라 다르게 동작한다. 판단 로직(Core)은 윈도우 API(Win)와 분리해 단독 테스트하고, 통신(Net)은 스트림 위에서 동작한다.

**Tech Stack:** C# / .NET 8, WinForms, SslStream, xUnit

**Spec:** `docs/superpowers/specs/2026-12-23-desk-bridge-design.md`

## Global Constraints

- `net8.0-windows`, Per-Monitor V2, 제품 코드에 외부 NuGet 패키지 없음. UI 문구는 한국어.
- 컴퓨터 쪽 메모리 80MB 이하 목표.
- 클립보드 20MB 제한, 생존 신호 1초, 끊김 판정 3초, 등록 코드 80비트 Base32, 5분 또는 5회 실패 시 폐기.
- 키 입력과 클립보드 내용은 로그에 남기지 않는다.
- 훅 콜백 안에서 네트워크 I/O 금지.
- 포트 TCP 47811. 커밋은 작업마다 하고 `main`에 푸시한다.

## Review Focus

1. 키를 누른 채 전환하거나 복귀함: 뗌 신호는 누름을 받은 쪽으로 간다 (Task 1).
2. 복귀 직후 고정 위치 기준의 늦은 이동 이벤트: 커서가 화면 가운데로 튀지 않는다 (Task 1).
3. 단축키로 복귀한 뒤 재진입했는데 이전 세션의 Leave가 도착: 무시한다 (Task 1).
4. 큰 이미지 전송 중 마우스 이동: 입력이 먼저 나간다 (Task 2).
5. UAC나 `Ctrl+Alt+Del` 화면으로 전환되어 뗌 신호가 유실: 노트북의 키를 해제한다 (Task 4).

## 파일

| 경로 | 책임 |
|---|---|
| `src/DeskBridge/Core/EdgeMap.cs` | 화면 끝 판정과 비율 환산 |
| `src/DeskBridge/Core/Messages.cs` | 메시지 정의와 직렬화 |
| `src/DeskBridge/Core/SwitchController.cs` | 컴퓨터 쪽 전환 판단 |
| `src/DeskBridge/Core/InputReceiver.cs` | 노트북 쪽 입력 적용과 복귀 판단 |
| `src/DeskBridge/Net/{Identity,Pairing,Connection,Links}.cs` | 인증서, 등록, 전송, 접속/대기 |
| `src/DeskBridge/Win/{Native,InputHook,Injector,HostPlatform,ClipboardSync}.cs` | 윈도우 API |
| `src/DeskBridge/App/{Program,Settings,TrayApp,Forms}.cs` | 화면과 조립 |
| `tests/DeskBridge.Tests/*` | 테스트 |

### Task 1: 전환 판단

**Interfaces (Produces):**
- `enum Side { Left, Right, Top, Bottom }`
- `EdgeMap.IsBeyond(Rectangle, Side, Point): bool`, `Ratio(Rectangle, Side, Point): float`, `PointAt(Rectangle, Side, float): Point`, `Opposite(Side): Side`, `FreeSides(Rectangle[], Rectangle): IEnumerable<Side>`
- `Message` 하위 레코드와 `Message.Encode(): byte[]`, `Message.Decode(ReadOnlySpan<byte>): Message`
- `SwitchController(IHostPlatform, Action<Message>)`: `OnMove`, `OnButton`, `OnWheel`, `OnKey`는 `bool`(로컬 전달을 막을지) 반환. `OnPeerLeave(int session, float ratio)`, `SetConnected(bool)`, `ForceLocal()`, `SetLayout(Rectangle[], Rectangle, Side)`
- `InputReceiver(IInjector, Func<Rectangle>, Action<Message>)`: `Handle(Message)`, `Reset()`

- [ ] 테스트 작성: 위 모니터 왼쪽만 전환, 아래는 막힘, 30% 높이 환산, 버튼 누름/전체 화면/미연결 시 막힘, `Ctrl+Alt+Home` 복귀, `Win+L`, 끊김 복귀, Review Focus 1~3, 노트북의 해제와 복귀, 메시지 왕복과 잘못된 데이터 거부
- [ ] 실패 확인 → 구현 → `dotnet test` 통과 → 커밋, 푸시

### Task 2: 통신

**Interfaces (Produces):**
- `Identity.LoadOrCreate(string dir): X509Certificate2` (DPAPI 보호), `Identity.Fingerprint(X509Certificate): string`
- `PairingSession(TimeProvider)`: `Code`, `TryVerify(byte[] proof, string clientFp, string hostFp): bool`. `Pairing.Proof(string code, string role, string clientFp, string hostFp): byte[]`
- `Connection(Stream)`: `Send(Message)`, `SendClip(ClipKind, byte[])`, `Received`, `ClipReceived`, `RunAsync(CancellationToken)`
- `HostLink`(노트북, 대기)와 `ClientLink`(컴퓨터, 접속)

- [ ] 테스트 작성: 실제 루프백 TLS로 등록 성공, 틀린 코드, 만료, 5회 실패, 미등록 인증서 거부, 재접속, 3초 무응답 종료, 클립보드 조각 재조립, Review Focus 4
- [ ] 실패 확인 → 구현 → 통과 → 커밋, 푸시

### Task 3: 클립보드

**Interfaces (Produces):** `ClipboardSync(Action<ClipKind, byte[]> send, Action<string> notify)`: `Apply(ClipKind, byte[])`

- [ ] 받은 내용에는 전용 형식 표식을 붙여 되돌려 보내지 않는다. 제외 형식, 파일, 20MB 초과는 보내지 않는다. 판단은 `ClipboardSync.ShouldSend(IDataObject): bool`로 분리해 테스트한다
- [ ] 통과 → 커밋, 푸시

### Task 4: 윈도우 연결과 화면

- [ ] 훅은 전용 스레드에서 실행한다. 데스크톱 전환 이벤트와 세션 잠금에서 `ForceLocal()` 호출
- [ ] `Injector.ToAbsolute(int pos, int origin, int size): int` 왕복 테스트, 키 전달 방식 선택(`Injector.KeyFlags`) 테스트
- [ ] 역할 선택, 등록 창 두 개, 트레이 메뉴(화면 끝 선택, 자동 실행, 다시 등록, 종료), 방화벽 규칙
- [ ] 빌드 → 실행해 메모리 측정 → 커밋, 푸시

### Task 5: 배포와 설명서

- [ ] 자체 포함 단일 exe로 배포하는 `publish.ps1`, 한국어 `README.md`(설치, 등록, 두 기기 확인 목록)
- [ ] 배포본 실행 확인 → 커밋, 푸시
