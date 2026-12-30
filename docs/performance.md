# 720p 양방향 전송 성능 시험

[첫 화면](../README.md) · [전송 구조](design.md) · [계측 CSV](metrics-v0.9.csv) · [v0.8 시험 장면](device-report.md)

## 측정 조건

Windows x64 WPF와 Android 16 arm64 태블릿 한 대를 USB로 연결했다. PC에서는 WGC로 움직이는 파형 창만 캡처했다. 태블릿에서는 사용자가 전체 화면 공유에 동의한 뒤 막대 그래프를 띄웠다. 1280×800 가로 입력은 1152×720 영역에 맞추고, 좌우 여백을 포함해 1280×720으로 전송했다. 세로 회전도 별도로 검사했다.

- **입력**　[Windows 시험 창](../src/Peer/TestWindow.cs)과 [Android 시험 카드](../android/src/androidTest/java/lab/frame/TestCard.java)는 약 32ms마다 갱신을 요청한다. WGC와 MediaProjection, JNI, 타일 비교, JPEG 82, TLS, OpenGL ES와 WriteableBitmap을 거친다. Windows 일반 화면의 루프백·강조선 그리기는 이 시험 경로에 포함하지 않는다.
- **표본**　각 구간은 1.8초 준비 후 약 8초간 측정한다. 단방향을 각각 한 번 측정한 후 양방향에서 기존 방식 → 개선 방식 → 개선 방식 → 기존 방식 순서로 반복한다. 두 구간 수치와 각 구간의 백분위수를 산술평균했다. 전체 프레임을 합친 백분위수와 다르다.
- **비교 대상**　동일한 720p 바이너리에서 최적화 스위치를 전환했다. 기존 방식은 행별 memcmp, 픽셀별 좌표 계산, 변경이 없는 Android 입력도 송신, PC 공용 풀 반납 시 매번 초기화하는 경로다. 개선 방식은 32픽셀 단위 SSE2·NEON 비교, X 좌표표와 여백 초기화, Android 중복 입력 생략, PC 세션 전용 버퍼 재사용을 묶었다. SIMD 하나만의 효과로 해석할 수 없다.
- **FPS**　송신자가 수신 확인을 받은 전체 화면 및 실제 변경 영역이 있는 프레임 수를 구간 시간으로 나눈 값이다. 영역이 없는 패킷은 제외한다. 수신 측 집계와 한 장 차이가 나는 경우는 구간 경계에서 전송 중인 프레임 때문이다.
- **지연**　같은 송신자 시계로 원본 큐 진입 직전부터 화면 적용 확인 응답 수신까지 잰다. 운영체제 캡처 이전과 실제 패널의 발광 시점은 측정하지 않는다. 아래 ACK 구간에는 전송과 수신 처리가 함께 들어가며 수신 측의 표시 시간과 중복된다.
- **자원**　[PC 프로세스 CPU 시간](https://learn.microsoft.com/dotnet/api/system.diagnostics.process.totalprocessortime)과 [Android 프로세스 CPU 시간](https://developer.android.com/reference/android/os/Process#getElapsedCpuTime())의 증가분을 경과 시간으로 나눴다. 논리 코어 한 개를 계속 쓰면 100%다. 메모리는 250ms 간격으로 Windows 작업 집합과 Android VmRSS를 읽었다. 시험 장면과 계측 코드가 포함되며 GPU 메모리는 따로 측정하지 않았다.

## v0.9 1차 실측 · 서명한 Android 앱

| 지표 | PC → 태블릿 기존 | 개선 | 태블릿 → PC 기존 | 개선 |
| --- | ---: | ---: | ---: | ---: |
| 양방향 갱신 FPS | 21.44 | 21.25 | 26.56 | 27.93 |
| 송신 큐부터 ACK p50 / p95 (ms) | 9.61 / 23.83 | 21.74 / 41.35 | 9.16 / 15.90 | 8.24 / 11.49 |
| 송신 측 CPU (%) | 32.5 | 28.1 | 129.3 | 104.6 |
| 송신 측 상주 메모리 중앙값 (MiB) | 221.4 | 217.9 | 229.8 | 223.6 |
| 원본 대기열 교체 | 0 / 344 | 0 / 341 | 23 / 1,093 | 0 / 448 |
| 영역 없는 패킷 | 0 | 0 | 646 | 0 |

단방향 PC → 태블릿은 21.37fps, 태블릿 → PC는 27.50fps였다. Android에서 같은 입력을 건너뛰면 변화 없는 패킷을 줄일 수 있었다. 그 대신 PC에서 ACK가 돌아오는 시간은 늘어났다. 송신 큐에서 교체한 원본은 네트워크에서 유실된 패킷과 다르다.

### PC 송신 지연을 따로 점검한 이유

첫 측정에서 PC의 인코딩 p50은 1.05ms에서 0.89ms로 감소했지만 ACK 대기의 p95는 증가했다. [PeerSession](../src/Peer/PeerSession.cs)에서 28바이트 헤더와 65,508바이트 이하의 본문을 함께 쓰도록 바꿨다. 큰 프레임은 추가 복사를 피하려고 기존 방식을 유지했다.

태블릿에서 화면 공유를 끈 채 PC 창을 안드로이드 개발용 앱에 보내는 보조 시험을 했다. 8초씩 4구간에서 헤더 분리 시 p95는 61.10·47.50ms, 함께 쓰면 28.80·27.62ms였다. 평균 속도는 20.93 → 19.55fps였다. 단방향 보조 시험 결과만으로 양방향 결과를 예측하지 않는다.

## 재현

개발용 앱에서는 다음 명령을 순서대로 실행한다. 실제 시험은 승인된 USB 기기 한 대에서만 실행한다. `benchmark.ps1` 도중에 태블릿에서 전체 화면 공유를 직접 승인해야 한다. 서명한 배포 앱과 로컬 검사용 APK를 설치한 경우에는 마지막 명령에 `-Release`를 붙인다.

```powershell
pwsh -File ./build.ps1 -Check -Publish
pwsh -File ./android/check.ps1 -Device
pwsh -File ./scripts/benchmark.ps1
```

[Windows 계측](../src/Peer/Bench.cs)과 [Android 계측](../android/src/androidTest/java/lab/frame/MetricWindow.java)은 화면 데이터를 기록하지 않는다. [검사 스크립트](../scripts/benchmark.ps1)는 전체 검사 성공과 구간별 열 수를 확인한다. 출력 CSV에서 queue·encode·ack·total·display의 단위는 ms이고 접미사는 백분위다. bytes는 확인된 데이터 패킷과 28바이트 헤더의 합계다. TLS·TCP·USB·별도 제어 메시지는 제외한다. 송신이 꺼진 방향의 0은 측정 대상이 없다는 뜻이다.

## 부하 시험

[합성 부하 시험](../scripts/soak.ps1)은 캡처 권한 없이 네이티브 버퍼, JPEG, TCP 루프백과 WPF 표시를 반복한다. 60초 단위로 연결과 인코더를 다시 만들고 TLS 승인·거절·이전 세대 차단을 검사한다. 5초 간격으로 경과 시간, 누적 프레임·바이트, 반복 횟수, CPU 시간, 작업 집합, 전용 메모리와 핸들 수를 로컬에 기록한다.

- `pwsh -File ./scripts/soak.ps1 -Seconds 90` 실행 결과는 1,785프레임, 2회 반복, 표본 최대 작업 집합 144.6 MiB다.
- `pwsh -File ./scripts/soak.ps1 -Mode Extended`는 8시간 검사에 성공한 뒤 별도 프로세스로 24시간을 시험한다. 이 두 구간은 미실행이다. 합성 시험으로 실기기 발열, Wi-Fi 상태, 장시간 누수 여부를 판단할 수 없다.
