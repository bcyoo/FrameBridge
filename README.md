# FrameBridge

**화면의 일부만 바뀌었을 때, 얼마나 적게 보내도 같은 장면을 볼 수 있을까?**

Windows에서는 원본과 수신 화면을 나란히 비교합니다. 왼쪽 노란 선은 이번에 보낸 영역이고, 오른쪽은 로컬 TCP로 받은 JPEG를 WPF에서 복원한 결과입니다. Android에서는 실제 화면에서 바뀐 영역을 기기 안에서 확인합니다.

[개발 명세서](docs/specification.md) · [버전별 체크리스트](docs/checklist.md) · [동작 원리와 검증 결과](docs/design.md) · [변경 이력](CHANGELOG.md)

![합성 파형에서 전송한 영역을 왼쪽에 강조하고 전체 전송량과 실제 전송량, 수신 결과를 비교하는 Windows 화면](docs/preview.png)

## Android → Windows

연결을 승인한 다음 태블릿에서 **화면 캡처 시작**을 누릅니다. Android 공유 창에서 대상을 선택하고 **PC로 보내기**를 눌러야 실제 전송이 시작됩니다. WPF 오른쪽 패널이 Android 수신 화면으로 바뀝니다. **PC 송신 중지**를 누르면 전송을 멈추고, **캡처 중지**를 누르면 기기 미리보기도 종료됩니다.

## Windows → Android

기기 연결을 승인한 다음 Windows에서 **PC 송신**을 누릅니다. 처음에는 합성 파형을 보냅니다. 실제 창을 보낼 때는 먼저 대상을 선택해 캡처를 시작하고 송신을 켭니다. Android가 JPEG를 복원하고 OpenGL ES 텍스처에 반영한 뒤 승인한 프레임을 다음 비교 기준으로 사용합니다.

![Windows 시험 창을 Android 기기에서 복원한 실제 OpenGL ES 출력](docs/windows-to-android.png)

## 기기 연결

Windows에서 **USB · 로컬 → 연결 대기**를 누릅니다. USB 디버깅을 허용한 기기 한 대에 `adb -d reverse tcp:47258 tcp:47258`을 설정하고 Android의 기본 주소 127.0.0.1 옆에 PC의 16자리 코드를 입력합니다. 연결 요청 후 양쪽 확인 번호 6자리가 같을 때만 PC에서 승인합니다. 종료 후 `adb -d reverse --remove tcp:47258`로 매핑을 지웁니다.

Wi-Fi에서는 Windows 주소 목록에서 같은 사설망의 IPv4 주소를 선택합니다. Android에 직접 입력하거나 **찾기**로 후보를 조회합니다. TCP 47258은 세션에, UDP 47258은 선택적 탐색에 사용합니다. 공개망으로 포트를 노출하지 마세요. 세션은 TLS 1.2 이상이며 재접속할 때 다시 승인합니다.

## Android 실시간 화면 캡처

앱을 열면 합성 화면이 먼저 나옵니다. **화면 캡처 시작**을 누르고 Android에서 공유할 화면을 선택하면 해상도, 프레임 수, 행·픽셀 간격, 변경 영역 수가 표시됩니다. 앱의 **캡처 중지**, 알림의 중지 버튼 또는 시스템 공유 표시에서 종료할 수 있습니다. 새로 시작할 때는 다시 동의해야 합니다.

| 단계 | 구현 |
| --- | --- |
| 입력 | MediaProjection 세션 하나에 VirtualDisplay 하나. 긴 변을 최대 1,280픽셀로 맞추고 비율 유지 |
| 버퍼 | ImageReader에서 최신 RGBA 이미지를 읽고 RowStride와 PixelStride를 반영해 JNI에서 실제 픽셀만 복사 |
| 비교와 표시 | C++로 32×32 타일 비교 후 기기 안의 미리보기에 변경 영역 표시. 미리보기 자체는 다시 캡처되지 않도록 보호 |
| 회전과 종료 | 크기가 바뀌면 기존 VirtualDisplay의 출력을 교체하고 전체 화면부터 비교. 종료 시 캡처 작업과 네이티브 버퍼 정리 |

**Android 16 실기기**에서 1280×800과 800×1280 사이를 전환했습니다. 별도 시험에서는 행 패딩이 있는 색상 패턴 96장의 채널 순서와 마지막 픽셀까지 대조했습니다. 화면 공유 동의와 기기 전송은 독립적인 동작입니다.

[Android 캡처 구조와 실기기 시험](docs/android-capture.md) · [Java · JNI](android/src/main/java/lab/frame/NativeFrameBridge.java) · [C++ 버퍼 처리](native/bridge.cpp)

## Windows · 모니터와 창 선택

| 대상 | 캡처 방식 | 장애가 발생했을 때 |
| --- | --- | --- |
| 모니터 한 대 선택 | 자동 또는 DXGI·Windows Graphics Capture·GDI 직접 선택 | 자동 모드에서는 같은 방식으로 한 번 재연결한 후 DXGI → WGC → GDI 순으로 전환 |
| 개별 창 선택 | Windows Graphics Capture(WGC) | 최소화하면 대기하고 복원하면 전체 화면부터 다시 수신. 창이 닫히거나 권한이 거부되면 캡처 중지 |

모니터 세 대에서 각 방식을 직접 실행해 **9개 조합**을 확인했습니다. 왼쪽 모니터의 음수 좌표, 창 크기 변경과 최소화·복원·종료도 시험했습니다. 장치 손실은 오류를 주입해 실제 DXGI 연결을 다시 열고 수신 화면의 복구 여부를 확인했습니다.

[캡처 구조와 장애별 동작](docs/windows-capture.md) · [실화면 시험 코드](src/LiveChecks.cs)

## 전송 엔진

- **중간 화면을 건너뛰어도 복구** · 대기 중인 원본은 한 장만 유지합니다. 이미 압축한 프레임을 버렸다면 다음에는 전체 화면을 보냅니다. 비교 기준은 수신 화면에 반영된 뒤에 바뀝니다.
- **재사용하는 입력 버퍼** · 캡처, 대기, 처리에 원본 세 장을 돌려 씁니다. 종료할 때 진행 중인 작업을 기다린 뒤 소켓과 네이티브 핸들을 정리합니다.
- **C++ JPEG 엔진** · 두 플랫폼에서 같은 타일 비교기와 JPEG 코덱을 사용합니다. Android 송신 경로는 로컬 캡처 원본에서 RGBA를 BGRA로 변환하고 화면 비율을 유지해 768×432로 맞춥니다.
- **기준 측정 전환** · 전송량을 비교하지 않을 때는 부분 전송용 JPEG만 만듭니다. 전체 전송량과 절감률은 측정을 다시 켜면 표시됩니다.

상단의 바이트와 처리 시간은 **같은 Windows PC 안의 루프백** 측정값입니다. 기기 연결은 별도 세션이며 초기 상태는 송신 꺼짐입니다.

## Android에서 실행하기

Android 8.0 이상, arm64-v8a 또는 x86_64를 지원합니다. 빌드 환경은 JDK 17, Gradle 8.10.2, SDK 35, NDK 27.3.13750724, CMake 3.22.1입니다.

```powershell
pwsh -File ./android/check.ps1
adb -d install -r ./artifacts/FrameBridge-debug.apk
adb -d shell am start -n lab.frame.simulator/lab.frame.PreviewActivity
```

실기기에서 자동 검사까지 실행하려면 USB 디버깅을 허용한 기기 한 대를 연결하고 `pwsh -File ./android/check.ps1 -Device`를 실행합니다. 앱과 검사 APK를 설치한 뒤 합성 프레임으로 검증합니다. 실제 화면 공유는 직접 시작합니다.

## Windows에서 실행하기

Windows 10 1903 이상 또는 Windows 11 x64, .NET 8 SDK, Visual Studio 2022의 C++ 데스크톱 개발 도구와 Windows SDK 10.0.22621 이상(C++/WinRT 헤더 포함), CMake 3.20 이상, PowerShell 7을 사용합니다. 처음 빌드할 때 [libjpeg-turbo 3.2.2](https://github.com/libjpeg-turbo/libjpeg-turbo/releases/tag/3.2.2) 소스를 받아 SHA-256을 확인합니다.

```powershell
git clone https://github.com/bcyoo/FrameBridge.git
cd FrameBridge
pwsh -File ./build.ps1 -Check -Run
```

1. **일시 정지**로 변경 영역과 수신 화면을 살펴봅니다. **전체 전송으로 전환**을 누르면 두 바이트 수가 같아집니다.
2. **부분 전송으로 전환**하고 **기준 측정 끄기**로 비교용 인코딩을 생략합니다. **전체 프레임 복구**를 누르면 다음 입력이 전체 화면으로 전송됩니다.
3. **캡처 대상**에서 모니터 또는 창을 선택합니다. 새로 열린 창이 보이지 않으면 **새로고침**을 누릅니다. 원하는 **방식**을 선택하고 **캡처 시작**을 누릅니다.
4. 같은 모니터에서 방식을 바꾸면 자동으로 다시 연결합니다. 대상을 바꾸면 캡처가 종료됩니다. 새 대상을 확인한 뒤 다시 시작합니다. **캡처 종료**는 이전 이미지를 지우고 합성 입력으로 돌아갑니다.

모니터 전체를 공유할 때는 FrameBridge 창도 포함될 수 있습니다. 다른 모니터에 앱을 두거나 필요한 창 하나만 선택하세요.

[Windows 배포 파일과 버전 목록](https://github.com/bcyoo/FrameBridge/releases) · ZIP은 압축을 풀고 같은 폴더의 `FrameBridge.exe`를 실행합니다. [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)과 [Visual C++ x64 런타임](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist)이 필요합니다. v0.4.0은 main 브랜치의 소스로 빌드합니다. 이전 ZIP은 해당 태그의 기능만 제공합니다.

## 전송량 비교

동일한 합성 파형을 768×432, JPEG 품질 82, 타일 32×32로 60프레임 전송했습니다. 같은 Windows 환경에서 헤더를 포함한 애플리케이션 바이트를 합산한 결과입니다.

| 버전 | 전체 JPEG | 실제 전송 | 절감률 |
| --- | ---: | ---: | ---: |
| v0.1.0 · WPF JPEG | 2,824,814 B | 679,224 B | 76.0% |
| v0.2.0 · C++ JPEG | 2,824,814 B | 679,224 B | 76.0% |
| v0.3.0 · C++ JPEG | 2,824,814 B | 679,224 B | 76.0% |
| v0.4.0 · Windows 회귀 시험 | 2,824,814 B | 679,224 B | 76.0% |

절감률은 **같은 입력에서 전체 전송과 부분 전송을 비교한 값**입니다. 화면과 렌더링 환경에 따라 달라집니다. 앱 상단은 한 프레임 기준이며 처리 시간에는 타일 비교, 압축, 로컬 전송, 복원과 수신 화면 갱신이 포함됩니다.

## 검증

일반 검사는 합성 입력만 사용합니다. 실제 모니터를 한 대씩 읽는 검사는 민감한 창을 닫은 뒤 `pwsh -File ./build.ps1 -LiveCheck`로 별도 실행합니다. 모니터 중앙에 색상 창이 잠시 나타납니다. 캡처 이미지는 파일로 저장하지 않습니다.

```powershell
# 기본 검증과 배포 폴더 생성
pwsh -File ./build.ps1 -Check -Snapshot -Publish

# C++/CLI, Android APK, FFmpeg까지 포함한 로컬 검증
pwsh -File ./build.ps1 -Check -Snapshot -Publish -Interop -Android -VerifyDemo
```

| 옵션 | 검증 내용과 추가 환경 |
| --- | --- |
| `-Check` | C++ 수명 1,000회와 WPF·TCP 회귀 시험. JAVA_HOME에 JDK 8 이상이 있으면 Windows JVM에서 JNI 검사도 실행 |
| `-LiveCheck` | 실제 모니터·창의 색상과 수신 픽셀 대조, 창 수명 및 장치 재생성 검증 |
| `-Snapshot` | 합성 화면으로 docs/preview.png 생성 |
| `-Publish` | out 폴더에 Windows x64 실행 파일과 네이티브 라이브러리, 외부 라이선스 복사 |
| `-Interop` | Visual Studio 2022 C++/CLI v143으로 배열 고정과 동시 종료 검증 |
| `-Android` | JDK 17, Gradle 8.10.2, ANDROID_HOME, SDK 35, NDK 27.3.13750724, CMake 3.22.1. arm64-v8a와 x86_64가 포함된 디버그 APK 생성 |
| `-VerifyDemo` | PATH의 FFmpeg와 ffprobe로 6초 합성 MP4의 H.264 영상과 무음 AAC 확인 |

한글 경로에서 Windows용 Ninja가 실패할 경우 [Android 검사 스크립트](android/check.ps1)가 임시 경로에서 빌드하고 APK만 artifacts 폴더에 남깁니다. 인터넷 연결 없이 빌드하려면 Gradle 의존성을 미리 준비하고 `FB_JPEG_ARCHIVE`에 동일한 공식 tar.gz의 로컬 경로를 지정합니다. Android 단독 검증은 `pwsh -File ./android/check.ps1 -Offline`으로 실행합니다.

[입력 큐와 전송 순서](src/Core/FramePipeline.cs) · [후보 확정](native/tiles.cpp) · [영역 검사](src/Core/FrameAssembler.cs) · [테스트 코드](src/Checks.cs) · [개발 규칙](AGENTS.md)

This software is based in part on the work of the Independent JPEG Group. [Third-party notices](third-party/NOTICE.txt) · [License](third-party/LICENSE.md)
