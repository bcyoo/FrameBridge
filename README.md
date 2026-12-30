# FrameBridge

움직인 픽셀만 보내면 실제 전송량은 얼마나 달라질까?

**C# · WPF · C++20 · DXGI · TCP · JPEG · JNI**

[Windows x64 다운로드](https://github.com/bcyoo/FrameBridge/releases/latest)　·　[설계와 동작 원리](docs/design.md)　·　[테스트 코드](src/Checks.cs)

![파형의 바뀐 부분은 노란 사각형으로, 수신한 결과는 오른쪽에 표시한 비교 화면](docs/preview.png)

## 직접 확인하기

1. **일시 정지**를 눌러 왼쪽 노란 영역과 오른쪽 수신 화면을 비교합니다. 노란 표시는 원본 위에 그린 안내선입니다.
2. **전체 전송으로 전환**을 누르면 두 바이트 수가 같아집니다. 부분 전송으로 돌아가서 면적과 전송량의 차이를 확인합니다.
3. **전체 프레임 복구**로 기준 화면을 다시 만듭니다. **주 화면 캡처 시작**은 직접 눌렀을 때만 기본 모니터를 가져옵니다. 화면은 이 PC 안에서만 이동합니다.

## 검증 결과

합성 파형 60프레임의 전체 JPEG 패킷은 **2,824,814 B**, 부분 전송은 **679,224 B**였습니다. 이 실행에서는 약 **76.0%** 줄었습니다. 헤더를 포함한 앱 데이터 기준이며 화면 내용과 렌더링 환경에 따라 달라집니다. 화면의 수치는 한 프레임 기준입니다.

WPF 앱은 C ABI와 SafeHandle을 사용합니다. C++/CLI와 Android JNI는 같은 비교 엔진을 호출하는 별도 예제입니다. TCP는 같은 PC 안에서만 동작합니다. Android 화면을 다른 기기로 보내는 기능은 포함하지 않았습니다.

## 실행

Windows x64와 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)이 필요합니다. Microsoft Visual C++ 2015–2022 재배포 패키지(x64)

[Releases](https://github.com/bcyoo/FrameBridge/releases)에서 ZIP을 받아 압축을 푼 다음 `FrameBridge.exe`를 실행합니다. 서명되지 않은 개인 프로젝트이며 실행 파일과 지원 파일은 같은 폴더에 둡니다.

## 소스에서 빌드하기

Windows x64, PowerShell 7, .NET SDK 8 이상을 사용합니다. Visual Studio 2022의 C++ 데스크톱 개발 도구와 Windows SDK, CMake 3.20 이상

```powershell
git clone https://github.com/bcyoo/FrameBridge.git
cd FrameBridge
pwsh -File ./build.ps1 -Check -Run
```

| 옵션 | 동작 |
| --- | --- |
| `-Check` | 마지막 타일의 크기와 행 패딩, 처리 중 종료, 중복 프레임, 누락된 기준 프레임, 복구, 잘린 입력 검증 |
| `-Run` | 데스크톱 앱 시작 |
| `-Snapshot` | 예제 데이터로 README의 미리보기 PNG 다시 생성 |
| `-Publish` | out 폴더에 Windows x64 배포 파일 생성 |

## 코드 읽는 순서

[타일 비교](native/tiles.cpp) · [프레임 규격과 복원](src/Transport.cs) · [수명 시험](native/tests.cpp)

[화면 구성](src/Dashboard.xaml) · [상태와 명령](src/Workspace.cs) · [변경 이력](CHANGELOG.md)
