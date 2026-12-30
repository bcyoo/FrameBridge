# FrameBridge v0.8.0 · 양방향 전송 실기기 시험

[첫 화면](../README.md) · [구현 구조](design.md) · [체크리스트](checklist.md)

**PC의 파형은 태블릿에, 태블릿의 막대 그래프는 PC에 표시됐다.** 한쪽에서 송신을 멈추면 반대편 화면은 계속 움직였다. 연결을 끊고 새로 승인했을 때는 양쪽 모두 전체 화면을 먼저 받은 뒤 변경 영역만 갱신했다.

| 시험 환경 | 조건 |
| --- | --- |
| Windows | x64, .NET 8 WPF, Windows Graphics Capture로 전용 시험 창 하나만 선택 |
| Android | Galaxy Tab S9 FE 한 대, Android 16, arm64, 사용자가 전체 화면 공유에 직접 동의 |
| 연결 | USB 통신 경로에 ADB reverse 설정, 로컬 TCP 한 개와 TLS 세션 한 개로 동시 전송 |
| 전송 규격 | 양쪽 모두 768×432, 타일 32×32, JPEG 품질 82, 화면 비율 유지 |
| 판정 | 수신 측 표시 버퍼 갱신, 색상 위치, 회전 후 기준 복구, 방향별 중지와 재승인 |

## 1. 수신 측에서 확인한 두 화면

### Windows → Android

PC에서 노란 점이 곡선을 따라 움직이는 창을 띄웠다. 태블릿에서 [타일을 복원](../android/src/main/java/lab/frame/TileDecoder.java)하고 [OpenGL ES](../android/src/main/java/lab/frame/PeerView.java)로 그린 직후 시험 코드가 해당 출력 영역을 읽었다. 왼쪽의 빨간색과 오른쪽의 파란색으로 채널 순서와 상하 방향을 검사했다.

![태블릿의 OpenGL ES 수신 영역. Windows 창에 표시한 파형과 노란색 위치 표시가 보인다.](windows-to-android.png)

### Android → Windows

태블릿에서는 노란 막대가 이동하는 [시험 카드](../android/src/androidTest/java/lab/frame/TestCard.java)를 표시했다. MediaProjection으로 받은 프레임을 JNI에서 정리하고 전송했다. PC의 [WriteableBitmap](../src/Rendering/Receiver.cs)에서 보라색 경계와 두 색상 위치가 일치하는 카드만 잘라냈다.

![PC의 WPF 수신 버퍼에서 확인한 Android 시험 카드. 보라색 테두리와 막대 그래프가 보인다.](android-to-windows.png)

두 이미지는 같은 실행에서 서로 다른 시점에 얻은 결과다. 숫자는 각 시험 장면의 자체 카운터다. 이미지 크기도 수신 측 표시 배율과 잘라낸 영역에 따라 전송 해상도와 다르다. 공개 자료에서 바탕화면, 앱 밖의 알림, 기기 식별자와 연결 정보를 제외했다.

## 2. 두 방향이 독립적으로 동작했는가

| 관찰 구간 | Windows → Android | Android → Windows |
| --- | --- | --- |
| 동시 송신 중, 첫 가로 화면 | 전체 4장 · 부분 22장 | 전체 1장 · 부분 5장 |
| 세로 전환 후 다시 가로 | 전체 7장 · 부분 36장 | 전체 15장 · 부분 41장 |
| 태블릿 송신 일시 중지 | 부분 36 → 42장 | 종료 신호 1회, PC에서 이전 화면 제거 |
| PC 송신 일시 중지 | 부분 42장 유지, 태블릿에서 종료 확인 | 부분 43 → 47장 |
| 양쪽 재개 후 연결을 끊기 직전 | 전체 8장 · 부분 48장 | 전체 16장 · 부분 59장 |
| 새 연결 승인 후 시험 종료까지 | 전체 1장 · 부분 12장 | 전체 1장 · 부분 20장, 캡처 종료 신호 1회 |

**읽는 방법**　한 차례의 USB 시험에서 각 연결의 시작부터 누적한 수치다. PC 송신은 태블릿이 표시를 확인한 수, Android 송신은 WPF가 적용한 수다. 변경 영역이 0개인 패킷은 표에서 뺐다. 첫 구간은 Windows 단독 송신과 표시 표면 복구부터 포함한다. 회전 중 화면 대부분이 바뀌면 전체 프레임이 여러 장 나올 수 있다. 이 표로 초당 프레임 수나 두 방향 사이의 지연을 비교할 수 없다.

## 3. 장애와 종료

- **승인 전**　틀린 인증서 지문과 PC에서 거절한 요청을 각각 차단했다. 정상 접속 후 사용자가 연결을 종료하고 새 세션을 여는 경로도 확인했다.
- **표시 복구**　태블릿에서 수신용 표시 표면을 제거했다가 다시 만들었다. 전체 화면으로 기준을 복구한 뒤 부분 갱신이 이어졌다.
- **회전**　가로 → 세로 → 가로로 전환했다. PC에서 시험 카드의 폭과 비율, 색상 위치를 확인했다. 패딩과 마지막 픽셀은 별도의 ImageReader 색상 패턴 96장으로 대조했다.
- **연결 단절**　PC 시험 코드가 활성 TLS 스트림을 닫았다. 다시 연결할 때 확인 번호를 새로 대조했다. 태블릿에서 송신이 꺼져 있음을 확인한 뒤 별도로 켰다. 시험 창의 PC 송신은 시험 코드가 시작한다.
- **종료**　태블릿 캡처 중지 후 PC에서 송신 종료를 받았다. 검사 후 Android 화면 공유 세션, 캡처 서비스, 시험 프로세스와 시험용 USB 매핑이 남아 있지 않음을 확인했다.

## 4. 재현 방법

승인된 Android USB 기기 한 대, 대화형 Windows 세션, adb가 필요하다. 직접 설정해 둔 같은 포트의 USB 매핑이 있으면 먼저 정리한다. 검사기는 기존 매핑을 덮어쓰지 않는다.

```powershell
pwsh -File ./build.ps1 -Check -Publish
pwsh -File ./android/check.ps1 -Device
dotnet out/FrameBridge.dll --device-check window
dotnet out/FrameBridge.dll --device-check mobile
dotnet out/FrameBridge.dll --device-check duplex
```

| 모드 | 입력 및 검사 |
| --- | --- |
| 인수 없음 | 인증서 불일치, 요청 거절, 승인과 재접속 |
| `window` | Windows 시험 창 하나만 캡처, 태블릿의 수신 표면 재생성 및 색상 검사 |
| `mobile` | 태블릿 내부에서 생성한 10장을 전송, 전체 2장·부분 8장과 중지 2회 확인 |
| `duplex` | 두 기기의 실제 캡처, 회전, 한쪽만 중지·재개, 연결 단절과 재승인 |

**공유 동의는 본인이 직접 한다.** 마지막 모드는 태블릿에서 다른 앱과 민감한 알림을 닫고 시스템 동의 창에서 전체 화면을 선택한다. 시험 도중에는 다른 앱을 열지 않는다. 원할 때 시스템 공유 표시에서 중지할 수 있다.

[Windows 검사기](../src/Peer/DeviceCheck.cs)와 [Android 검사 APK](../android/src/androidTest/java/lab/frame/PeerChecks.java)는 USB 시험에서만 확인 번호를 대조한다. 일반 실행 시 직접 승인해야 한다. 시험 이미지 출력은 Android 앱 캐시의 `window-test.png`와 PC의 `artifacts/mobile-proof.png`로 한정한다. [경계 검사](../src/Peer/ReportProof.cs)를 통과한 그림도 직접 열어 보고 공개 여부를 결정한다.

## 5. 남은 검증

Wi-Fi 탐색, 케이블을 물리적으로 분리한 경우, 다른 제조사의 기기, 모니터 전체 송신 중 미리보기 제외, 단일 앱 공유와 장시간 부하는 이번 실험에 포함하지 않았다. 처리량과 지연 분포는 [다음 단계](checklist.md)에서 별도로 측정한다.
