# Windows 캡처와 장치 복구

[실행 방법](../README.md) · [전송과 복원](design.md) · [회귀 시험](../src/CaptureChecks.cs) · [실제 화면 시험](../src/LiveChecks.cs)

## 대상을 고르고 첫 화면을 받기까지

```mermaid
flowchart TD
    A["캡처 대상 선택"] --> B{"캡처 시작"}
    B -->|모니터 자동| C["DXGI · 선택한 출력의 어댑터"]
    B -->|창| D["WGC · 지정한 창"]
    B -->|모니터 수동| E["지정한 한 가지 방식"]
    C -->|복구 실패| F["WGC · 같은 모니터"]
    F -->|복구 실패| G["GDI · 같은 모니터 영역"]
    C --> H["768 × 432 비율 유지"]
    D --> H
    E --> H
    F --> H
    G --> H
    H --> I["C++ 타일 비교와 JPEG 압축"]
    I --> J["로컬 TCP와 WPF 부분 갱신"]
```

[대상 목록](../src/Interop/CaptureCatalog.cs)은 모니터와 화면에 표시되는 일반 창을 구분한다. 모니터는 주 화면을 먼저 표시한다. 창 제목은 로컬 선택란에서만 사용한다. 셸, 숨긴 창, 도구 창, 가상 데스크톱에서 가려진 창과 현재 프로세스의 창은 제외한다.

1. [Dashboard](../src/Dashboard.xaml)의 두 선택란을 [Workspace](../src/CaptureSelection.cs)에 연결한다. 대상 선택만으로 캡처를 시작하지 않는다. 다른 대상을 선택하면 진행 중인 캡처를 끝내고 사용자가 다시 시작할 때까지 기다린다.
2. 캡처 시작 명령은 기존 화면을 지우고 세대를 갱신한다. [캡처 스레드](../src/Interop/CaptureWorker.cs)가 WinRT를 MTA로 초기화한다. 생성·읽기·해제를 같은 스레드에서 차례로 처리한다.
3. [선택 및 복구 로직](../src/Interop/DesktopCapture.cs)이 허용된 방식으로 네이티브 리더를 연다. 입력 버퍼는 읽기가 끝나기 전까지 캡처 측의 소유다. 새 입력은 한 번에 한 장만 요청한다.
4. 이전 세대에서 끝난 읽기는 큐에 넣지 않는다. 이미 전송 중인 이전 세대의 프레임도 Dispatcher에서 거절한다. 복구한 화면의 첫 패킷은 기준 순번 0으로 보낸다.

## 세 가지 캡처 경로

| 방식 | 대상 선택과 픽셀 처리 | 자원 수명 |
| --- | --- | --- |
| [DXGI](../native/desktop.cpp) | 어댑터와 출력을 열거해 HMONITOR가 일치하는 출력에 D3D11 장치를 만든다. 12ms 동안 새 화면이 없으면 건너뛴다. | 성공한 AcquireNextFrame은 모든 경로에서 ReleaseFrame과 짝을 이룬다. |
| [Windows Graphics Capture](../native/windows/wgc.cpp) | HWND 또는 HMONITOR로 캡처 항목을 만들고 CreateFreeThreaded 풀에서 최신 프레임을 꺼낸다. | 크기가 바뀌면 이전 프레임을 반환한 후 Recreate를 호출한다. 종료 시 Closed 구독, 세션, 풀과 장치를 정리한다. |
| [GDI](../native/desktop.cpp) | 선택한 모니터의 부호 있는 원점과 크기로 StretchBlt를 호출한다. 창 모드에서는 사용하지 않는다. | 메모리 DC와 DIB를 재사용하고 종료할 때 원래 비트맵을 선택한 후 해제한다. |

[GPU 읽기](../native/windows/graphics.cpp)는 스테이징 텍스처를 재사용한다. Map이 반환한 RowPitch로 행 시작점을 계산한다. [좌표 변환](../native/windows/fit.h)은 DXGI 출력의 회전을 반영한다. WGC와 GDI가 이미 화면 방향으로 제공한 픽셀에는 회전을 중복 적용하지 않는다. 16:9와 화면 비율이 다르면 검은 여백을 둔다.

## 장애별 동작

| 상황 | 처리 |
| --- | --- |
| 첫 프레임 전 대기 | 연속 34회 대기하면 연결 실패로 처리한다. 실제 시간은 처리 주기에 따라 달라진다. |
| 정상 수신 후 정지 화면 | 새 프레임이 없으면 세션과 기존 이미지를 유지한다. |
| 접근 손실·장치 제거·재설정 | 현재 리더를 해제하고 같은 방식으로 한 번 재생성한다. 연속 실패 시 자동 모드만 다음 방식으로 이동한다. |
| 지원되지 않는 방식 | 자동 모드는 다음 후보로 이동한다. 직접 지정한 방식은 중지한다. |
| 접근 거부·선택한 창 종료 | 세션을 닫고 화면을 지운다. 다른 캡처 방식으로 우회하지 않는다. |
| 최소화·복원 | 최소화하면 미리보기를 지우고 복원을 기다린다. 복원 후 전체 프레임부터 시작한다. |
| 모니터 구성·배율 변경 | 디스플레이 변경 메시지에서 대상을 다시 열거한다. 같은 모니터의 장치 경로를 찾지 못하면 중지한다. 화면 좌표와 대상 창의 DPI도 읽기 전에 점검한다. |
| 사용자가 일시 정지한 상태 | 화면 구성이나 방식이 바뀌어도 자동 재개하지 않는다. |

## 실환경 검증

```powershell
pwsh -File ./build.ps1 -Check -LiveCheck
```

이 옵션은 잠금이 해제된 대화형 Windows 세션에서만 실행한다. 모니터 가운데에 작은 색상 창이 잠시 나타나며 실제 모니터 전체를 읽는다. 민감한 창은 닫고 실행한다. 검사는 수신 화면의 기준 픽셀을 메모리에서 대조한다. 캡처 이미지를 저장하지 않고 동일 PC의 루프백만 사용한다. 일반 `-Check`와 GitHub Actions는 합성 입력만 사용한다.

| 시험 | 확인 결과 |
| --- | --- |
| 주 화면 1920×1200과 좌우 1920×1080 | 세 모니터에서 DXGI·WGC·GDI 9개 조합 통과. 음수 X 좌표 포함 |
| DXGI 복구 | 모니터별로 읽기 실패를 한 번 주입하고 실제 출력 복제 객체 재생성과 첫 전체 화면 복원 확인 |
| 창 선택 | 실제 창 목록과 WPF 바인딩, WGC 수신 픽셀, 가로에서 세로로 변경한 뒤 여백 확인 |
| 창 수명 | 실제 최소화·복원·종료와 잔여 화면 삭제 확인 |
| 모의 시험 | 출력 제거와 핸들 변경, 반복 오류, 접근 거부, 늦은 응답, 중복 종료, 행 패딩과 네 방향 회전 확인 |

실제 그래픽 드라이버 재시작, 케이블 분리, 물리 디스플레이 회전과 배율 설정 변경은 수행하지 않았다. 실제 모니터의 화면 내용에서 대역폭이나 지연 시간 목표를 측정한 결과도 포함하지 않는다.

## 구현 참고

[Desktop Duplication의 회전 처리](https://learn.microsoft.com/windows/win32/direct3ddxgi/desktop-dup-api) · [출력별 D3D 장치](https://learn.microsoft.com/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutput1-duplicateoutput) · [AcquireNextFrame](https://learn.microsoft.com/windows/win32/api/dxgi1_2/nf-dxgi1_2-idxgioutputduplication-acquirenextframe) · [CreateForWindow](https://learn.microsoft.com/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createforwindow) · [CreateForMonitor](https://learn.microsoft.com/windows/win32/api/windows.graphics.capture.interop/nf-windows-graphics-capture-interop-igraphicscaptureiteminterop-createformonitor) · [CreateFreeThreaded](https://learn.microsoft.com/uwp/api/windows.graphics.capture.direct3d11captureframepool.createfreethreaded)
