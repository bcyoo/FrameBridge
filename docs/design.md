# FrameBridge v1.0 구현과 시험 조건

[개발 명세서](specification.md) · [버전별 체크리스트](checklist.md) · [README](../README.md)

## 한 세션에서 두 방향으로 전송하기

```mermaid
flowchart TB
  subgraph first["Windows → Android"]
    PC["선택한 창 또는 모니터"] --> D["DesktopStream · 최신 원본"]
    D --> J["C++ 타일 비교와 JPEG"]
    J -->|TLS 방향 1| GL["TileDecoder · OpenGL ES"]
    GL -->|ACK 또는 전체 요청| D
  end
  subgraph second["Android → Windows"]
    A["MediaProjection · ImageReader"] --> M["JNI 행 정리 · MobileStream"]
    M --> F["비율 유지 · C++ 타일 비교와 JPEG"]
    F -->|TLS 방향 2| W["MobileReceiver · WPF Dispatcher"]
    W -->|ACK 또는 전체 요청| M
  end
```

**연결과 동의**　[Workspace](../src/Peer/Pairing.cs)의 명령이 [PeerServer](../src/Peer/PeerServer.cs)를 열면 [PeerLink](../android/src/main/java/lab/frame/PeerLink.java)가 PC의 임시 인증서 지문 앞 16자리를 확인한다. 사용자가 양쪽 확인 번호를 대조하고 PC에서 승인한다. 연결 자체로 화면을 공유하지 않는다. 송신은 각각 켠다.

**통신**　한 TCP 연결에 TLS 1.2 이상을 사용한다. 처음에 28바이트로 규격을 대조한다. 승인 후에는 [PeerSession](../src/Peer/PeerSession.cs)이 메시지마다 28바이트 헤더를 읽는다. 종류·세션 번호·방향·세대·순번·페이로드 길이 순서다. 세션 번호는 64비트, 나머지는 32비트로 big-endian이다. 송신 시 헤더와 본문 사이에 다른 메시지가 끼지 않도록 직렬화한다. PC에서는 본문이 1~65,508바이트면 헤더와 묶어 한 번에 쓴다. 두 방향은 네트워크 연결 하나를 공유하므로 지연과 대역폭의 영향도 공유한다.

**Windows → Android**　[DesktopStream](../src/Peer/DesktopStream.cs)은 캡처 원본의 사본을 한 장만 대기시킨다. Android의 [TileDecoder](../android/src/main/java/lab/frame/TileDecoder.java)가 영역과 기준을 검사한다. [PeerView](../android/src/main/java/lab/frame/PeerView.java)는 GL 스레드에서 텍스처의 변경 영역을 갱신하고 그리기 호출이 성공하면 ACK를 보낸다. 표면을 재생성하면 전체 프레임을 요청한다.

**Android → Windows**　[PreviewActivity](../android/src/main/java/lab/frame/PreviewActivity.java)에서 동의를 받아 포그라운드 서비스를 시작한다. 같은 프로세스의 Binder로 [ProjectionSession](../android/src/main/java/lab/frame/ProjectionSession.java)에 송신 대상을 연결한다. Image를 반환한 뒤에 앱이 소유한 RGBA를 [MobileStream](../android/src/main/java/lab/frame/MobileStream.java)에 복사한다. [C++](../native/mobile.h)에서 비율을 맞추고 BGRA로 변환한다. PC의 [MobileReceiver](../src/Peer/MobileReceiver.cs)는 디코딩을 마친 뒤 Dispatcher에서 수신용 WriteableBitmap을 갱신해야 ACK를 보낸다.

**복구**　각 송신자는 수신 확인을 기다리는 후보 한 장과 대기 원본 한 장만 유지한다. 기다리는 동안 새 원본은 대기분만 교체한다. END는 해당 방향의 기준을 폐기한다. 세대가 지난 결과는 무시하며, 기준 불일치는 KEY로 전체 화면을 요청한다. 세션 종료 후 자동 송신하지 않는다. [실기기 검증](device-report.md)과 [합성 회귀 시험](../src/Peer/PeerChecks.cs)에서 각각 확인한다.

## PC 내부에서 한 장을 표시하기까지

| 순서 | 코드 | 처리 |
| --- | --- | --- |
| 1 | [Dashboard](../src/Dashboard.xaml) → [Workspace](../src/Workspace.cs) | 명령을 바인딩한다. 시작할 때 합성 입력 두 장을 처리하고 36ms마다 입력을 요청한다. |
| 2 | [Scene](../src/Scene.cs) · [DesktopCapture](../src/Interop/DesktopCapture.cs) | 합성 파형은 WPF에서 그린다. 사용자가 [모니터 또는 창](windows-capture.md)을 선택해 시작하면 전용 MTA 스레드에서 DXGI·WGC·GDI 중 허용된 경로를 실행한다. |
| 3 | [FrameBufferPool](../src/Core/FrameBufferPool.cs) → [FramePipeline](../src/Core/FramePipeline.cs) | 원본 세 장을 캡처·대기·처리에 나눠 쓴다. 더 최신 원본이 도착하면 대기 원본을 반납한다. 처리 중인 원본은 수신 화면 반영까지 보존한다. |
| 4 | [Encoder](../src/Core/Encoder.cs) → [Native](../src/Interop/Native.cs) → [C++ 엔진](../native/tiles.cpp) | 작업자가 순번을 부여하고 비교 후보와 티켓을 얻는다. 첫 장, 소스·세대 변경, 복구, 전체 전송 모드와 100의 배수 순번은 전체 화면을 사용한다. |
| 5 | [JPEG](../native/jpeg.cpp) → [Packet](../src/Transport/Packet.cs) → [Wire](../src/Transport/Wire.cs) | JPEG 품질 82, 4:2:0으로 압축한다. 송신 버퍼를 재사용한다. 루프백 수신자가 접속한 상대를 확인하고 길이와 본문을 각각 끝까지 읽는다. 송수신 제한은 3초다. |
| 6 | [FrameAssembler](../src/Core/FrameAssembler.cs) → [Receiver](../src/Rendering/Receiver.cs) | 준비 버퍼의 유효 영역만 디코딩한다. 전체 검사가 끝나면 WPF Dispatcher에서 WriteableBitmap을 잠그고 해당 영역만 갱신한다. |
| 7 | [FramePipeline](../src/Core/FramePipeline.cs) → [History](../native/history.h) | 화면 반영이 성공한 경우에만 티켓을 확정한다. 작업자는 다음 입력을 꺼내기 전에 원본 버퍼를 반환한다. |

### 변경 영역과 전송 비용

[비교 함수](../native/regions.h)는 패딩을 제외한 4바이트 픽셀만 비교한다. 32×32 타일에서 오른쪽 끝이나 맨 아래가 남으면 실제 크기로 자른다. 같은 행에서 연속으로 바뀐 타일은 가로로 합친다. 변경 면적이 60% 이상이거나 65번째 영역이 필요하면 전체 프레임을 만든다.

기준 측정이 켜져 있으면 같은 원본의 전체 JPEG도 만들고, 부분 패킷이 더 작을 때만 부분 전송을 선택한다. 측정을 끄면 면적과 영역 수로 결정한다. 측정하지 않은 전체 바이트와 절감률은 대시로 표시한다. 이때 부분 전송이 전체보다 클 수 있다.

타일 비교 대상은 직전에 확정된 **무손실 원본**이다. 수신기는 손실 압축을 거친 픽셀을 표시한다. JPEG 원본 바이트를 그대로 복원하는 기능은 없다.

### 중간 프레임이 사라지면

| 상황 | 다음 동작 |
| --- | --- |
| A 표시 후 B가 대기 중일 때 C 도착 | B를 반납한다. C는 A와 비교하고 A의 다음 순번을 쓴다. |
| B를 이미 압축한 뒤 전송 또는 표시 취소 | B의 티켓을 폐기한다. 다음 프레임은 전체 화면으로 복원한다. |
| 기준 순번 누락·중복·역순 | 수신 이미지와 순번을 유지한다. 확정되지 않은 송신 후보를 폐기한다. |
| 두 번째 JPEG가 손상된 패킷 | 첫 번째 영역도 화면에 쓰지 않는다. 오류가 난 연결은 닫고 일시 정지한다. 재개할 때 새 연결로 전체 화면을 보낸다. |
| 이전 세대에서 보낸 작업의 늦은 완료 | Dispatcher에서 결과를 거절한다. 네이티브 계층도 활성 티켓과 일치하지 않는 완료 요청을 거절한다. |
| 종료 중 전송 | 타이머를 해제하고 채널을 닫는다. 진행 중인 작업을 취소한 뒤 대기 버퍼·소켓·SafeHandle을 정리한다. |

## 형식과 메모리

JPEG 패킷 내부의 정수는 little-endian int32다. 길이 필드 다음에 본문이 이어진다. 루프백과 TLS의 DATA 메시지 안에서 같은 형식을 사용한다.

| 위치 | 값 |
| --- | --- |
| 0~3 | 본문 길이 12바이트~4 MiB |
| 4~15 | 순번, 기준 순번, 영역 개수 0~64 |
| 영역마다 20바이트 | X, Y, 너비, 높이, JPEG 길이 |
| 각 영역 헤더 직후 | 지정 길이의 JPEG |

기준 0은 전체 화면 한 장, 기준이 양수면 직전 수신 순번을 뜻한다. 비교 후 변경 영역이 비어 있는 패킷은 본문 16바이트다. Android는 캡처 시점에 입력이 같고 크기 변경·복구 요청도 없는 경우 송신 큐에 넣기 전 생략한다. 영역의 좌표, 중첩, 길이, JPEG 헤더의 실제 크기, 남은 바이트를 검사한다. 준비 버퍼는 다음 프레임에 재사용하므로 표시가 끝나기 전까지 새 프레임을 디코딩하지 않는다.

Windows의 기본 1280×720 입력 한 장은 3,686,400바이트다. 원본 풀 세 장, 네이티브 기준과 후보 두 장, 복원 준비 한 장에 총 22,118,400바이트가 쓰인다. `--sd`에서는 768×432 한 장에 1,327,104바이트, 여섯 장에 7,962,624바이트다. 송수신 패킷, JPEG 작업 공간, WPF 비트맵, GPU 리소스는 별도다. C++ 비교 엔진은 각 변 최대 8,192픽셀, 두 장 합산 최대 128 MiB까지 받는다. 할당에 실패하면 빈 핸들을 반환한다.

## 플랫폼별 경계

- **Windows** · WPF는 C ABI와 SafeHandle로 호출한다. [C++/CLI](../interop/wrapper/Bridge.cpp)는 같은 비교 엔진을 호출하는 별도 호환 시험이다.
- **Android 합성 입력** · [PreviewActivity](../android/src/main/java/lab/frame/PreviewActivity.java)가 [TileSurface](../android/src/main/java/lab/frame/TileSurface.java)를 연다. View 연결 시 [NativeFrameBridge](../android/src/main/java/lab/frame/NativeFrameBridge.java)를 만들고 분리 시 닫는다. 512×288의 움직이는 수직선과 행 패딩 28바이트를 사용한다. 탭하면 재생을 멈추거나 다시 시작한다.
- **Android 화면 캡처** · [세션과 버퍼 수명](android-capture.md). Activity와 포그라운드 서비스는 같은 프로세스에서 로컬 Binder로 연결된다. 별도 스레드가 [JNI](../native/bridge.cpp)로 유효한 RGBA 픽셀을 정리하고 타일을 비교한다. Android용 JPEG 구현도 빌드하지만 로컬 미리보기에서 압축과 소켓은 사용하지 않는다.
- **데모 파일** · [DemoExport](../src/DemoExport.cs)는 합성 수신 화면 120장과 무음 AAC를 FFmpeg로 저장한다. 실제 화면·마이크·시스템 소리는 입력으로 받지 않는다.

## 재현과 회귀 시험

```powershell
pwsh -File ./build.ps1 -Check -Snapshot -Publish
pwsh -File ./interop/check.ps1
pwsh -File ./android/check.ps1 -Offline
dotnet out/FrameBridge.dll --record-demo signal.mp4
```

| 검사 | 조건 | 로컬 실행 결과 |
| --- | --- | --- |
| [네이티브](../native/tests.cpp) | 부분 타일, 패딩, 동시 종료, 두 버퍼 할당 실패 주입, 활성 티켓, JPEG 출력 경계 | 매 실행 1,000회 수명 반복 및 경계 시험 통과 |
| [WPF·TCP](../src/Checks.cs) | 합성 화면 60장, 순번과 복구, 취소, 큐 교체, 명령 전환, TLS, 방향별 수신 확인 | 1280×720 및 768×432에서 각각 53개 검사 통과 |
| [실제 Windows 화면](windows-capture.md) | `-LiveCheck`로 모니터 3대와 테스트 창에서 수신 색상·수명 대조 | v0.3에서 모니터 9개 조합, 창 크기 변경과 최소화·복원·종료 통과 |
| [C++/CLI](../interop/Check.cs) | 배열 고정, 패딩 무시, 스캔과 해제 동시 요청 | 통과 |
| [Windows 호스트 JVM](../android/checks/lab/frame/BridgeChecks.java) | 직접 버퍼 offset·limit, 마지막 행, 픽셀 간격, 겹친 출력과 해제 후 호출 | 통과 |
| Android | SDK 35, NDK 27.3.13750724, CMake 3.22.1, Gradle 8.10.2, JDK 17 | 두 ABI의 디버그 APK 패키징 확인 |
| [Android 실기기](android-capture.md) | Android 16 arm64 태블릿에서 합성·실제 입력을 별도 시험 | 색상 패턴 96장, 잘못된 크기 8장, 공유 취소·회전·종료 확인 |
| [양방향 실기기](device-report.md) | 전용 창과 시험 카드, USB, 가로·세로 회전 | 한 방향만 중지·재시작, 연결을 끊고 새로 승인해 양쪽 복구 |
| FFmpeg · ffprobe | H.264 768×432, 20fps와 무음 AAC 48kHz 스테레오 | 6초·120프레임, 기존 파일 덮어쓰기 거절 |

**수동 확인이 남은 범위** · 실제 Windows GPU 장애와 물리 디스플레이 회전, 케이블 분리, 배율 변경은 별도 환경에서 검증한다. Android 13 이하의 회전 경로와 장시간 부하 시험도 남아 있다. 여기에는 실기기 양방향 성능 결과가 포함되지 않는다.

### 참고 문서

[libjpeg-turbo 3.2.2](https://github.com/libjpeg-turbo/libjpeg-turbo/releases/tag/3.2.2) · [WriteableBitmap.WritePixels](https://learn.microsoft.com/dotnet/api/system.windows.media.imaging.writeablebitmap.writepixels) · [MSVC 런타임과 이전 JDK의 호환 문제](https://github.com/microsoft/STL/issues/4978)
