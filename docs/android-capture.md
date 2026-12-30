# Android 화면 캡처와 JNI 버퍼 수명

[README](../README.md) · [버전별 검증](checklist.md) · [Windows 캡처](windows-capture.md)

이 문서는 v0.4에서 만든 Android 로컬 미리보기 경로를 다룬다. v0.5부터 기기 연결에 인터넷 권한을 사용한다. v0.7부터 별도로 PC 송신을 켜면 미리보기용 RGBA 사본에서 전송용 프레임을 만든다. 화면 캡처만 시작한 상태에서는 전송하지 않는다.

## 사용자가 화면을 선택한 뒤

```mermaid
sequenceDiagram
    actor U as 사용자
    participant A as PreviewActivity
    participant S as CaptureService
    participant P as ProjectionSession
    participant R as ImageReader
    participant J as JNI와 C++ 엔진
    U->>A: 화면 캡처 시작
    A->>U: Android 화면 공유 선택창
    alt 취소
        A->>A: 합성 화면 유지
    else 승인
        A->>S: 이번 세션의 승인 결과
        S->>S: 서비스 알림과 포그라운드 전환
        S->>P: MediaProjection
        P->>P: 콜백 등록과 VirtualDisplay 생성
        loop 최신 이미지
            R->>P: acquireLatestImage
            P->>J: 직접 버퍼와 행 및 픽셀 간격
            J-->>P: 앱 소유 RGBA 버퍼와 변경 영역
            P->>R: Image.close
            P->>A: 보호된 미리보기 표면에 그리기
            S-->>A: 로컬 Binder로 통계 전달
        end
        P->>P: 중지 신호 처리와 자원 반환
        P->>S: 종료 완료
        S->>A: 합성 화면으로 복귀
    end
```

| 책임 | 코드와 실행 조건 |
| --- | --- |
| 사용자 입력 | [PreviewActivity](../android/src/main/java/lab/frame/PreviewActivity.java)가 표시될 때 서비스에 연결한다. 최초 화면은 기존 [합성 신호](../android/src/main/java/lab/frame/TileSurface.java)다. Android 13 이상에서 알림 허용 여부와 화면 공유 동의는 별개다. |
| 세션 시작 | [CaptureService](../android/src/main/java/lab/frame/CaptureService.java)는 앱 내부 전용이다. 승인 결과를 받으면 mediaProjection 유형의 포그라운드 서비스를 시작하고 MediaProjection을 얻는다. 토큰을 저장하거나 같은 세션에서 VirtualDisplay를 다시 생성하지 않는다. |
| 프레임 처리 | [ProjectionSession](../android/src/main/java/lab/frame/ProjectionSession.java)의 HandlerThread에서 콜백, ImageReader, JNI, 미리보기 그리기와 해제를 직렬화한다. UI 객체 갱신은 메인 스레드에 전달한다. |
| 화면 표시 | [PreviewRenderer](../android/src/main/java/lab/frame/PreviewRenderer.java)가 화면 비율을 유지한 채 Bitmap과 영역 테두리를 그린다. 미리보기 자체는 보호된 SurfaceView여서 화면을 다시 캡처할 때 검게 보일 수 있다. 직전 테두리를 지운 뒤 같은 이미지의 반복 그리기를 생략한다. |
| 활동 전환 | Activity가 보이지 않으면 로컬 Binder에서 콜백과 표면을 분리한다. 공유 중에는 포그라운드 서비스가 계속 처리한다. 새 표면이 준비되면 보유 중인 최신 이미지로 다시 그린다. Binder로 픽셀 배열을 보내지 않는다. |
| 통계 | [FrameReports](../android/src/main/java/lab/frame/FrameReports.java)가 연속 변경을 500ms 단위로 모은다. 입력이 끊겨도 마지막 예약을 실행하고 세대가 바뀌면 이전 예약을 취소한다. 프레임 수는 현재 크기에서 처리한 누적 장수다. |

## 패딩이 다른 기기에서 같은 픽셀 읽기

[RgbaFrame.readLatest](../android/src/main/java/lab/frame/RgbaFrame.java)는 최대 세 장을 보유하는 ImageReader에서 최신 이미지를 빌린다. 형식과 crop을 검사하고 [NativeFrameBridge.scanRgba](../android/src/main/java/lab/frame/NativeFrameBridge.java)를 동기 호출한다. 반환된 Image의 주소는 이후에 접근할 수 없으므로 [JNI](../native/bridge.cpp)는 호출 중에만 원본을 읽는다.

```text
시작 위치     = buffer.position + top × rowStride + left × pixelStride
한 행의 끝    = (width - 1) × pixelStride + 4
필요한 바이트 = (height - 1) × rowStride + 한 행의 끝
출력 크기     = width × height × 4
```

1. 직접 버퍼의 position·remaining·capacity, 행 크기, 픽셀 간격, 출력 용량과 메모리 중첩을 검사한다. 마지막 행 뒤에 패딩이 없더라도 마지막 RGBA 4바이트까지 있으면 유효하다.
2. 연속된 RGBA면 한 번에 복사한다. 행 끝에만 패딩이 있으면 행 단위로 복사하고, 픽셀 간격이 4보다 크면 각 픽셀의 유효한 4바이트만 옮긴다. 4보다 작은 간격과 다른 포맷은 거부한다.
3. 앱이 보유한 연속 버퍼를 공통 C++ 엔진에 전달한다. 처음에는 전체 한 장, 이후에는 32×32 타일을 비교한다. 로컬 비교는 호출 종료 시 기준을 확정한다. Windows 송수신의 티켓 확정 방식은 그대로 유지한다.
4. try-with-resources로 정상·오류 경로 모두 Image를 반환한다. 바뀐 내용이 있을 때만 재사용 Bitmap에 복사한다. 1280×800 한 장의 유효 크기는 4,096,000바이트다. 직접 버퍼와 Bitmap, 네이티브 기준·후보 두 장 외에 ImageReader와 디스플레이용 메모리도 필요하다.

## 회전과 중지

- 긴 변은 최대 1,280픽셀이고 작은 화면은 확대하지 않는다. Android 14 이상은 공유 영역의 크기 콜백을, 이전 버전은 기본 디스플레이 변경 이벤트를 사용한다.
- 크기를 바꿀 때 기존 Surface를 분리하고 이전 리더·JNI 이력과 통계 예약을 정리한다. 기존 VirtualDisplay에 resize와 setSurface를 적용한다. 이전 리더의 지연 콜백을 무시하고 새 크기의 첫 입력이 전체인지 검사한다.
- 앱·알림·시스템 중지와 최근 앱에서의 작업 제거는 같은 종료 요청으로 모인다. 새 입력을 차단하고 작업 스레드에서 콜백, 디스플레이, 리더, 네이티브 이력, Bitmap, 프로젝션을 정리한다. 서비스는 종료 알림을 UI에 보낸 뒤 시작 상태를 해제한다. Activity가 표시되는 동안에는 다음 시작을 위해 바인딩만 남을 수 있다.

## 검증 순서

```powershell
# 호스트 JVM 검사와 기존 Windows 회귀 시험
pwsh -File ./build.ps1 -Check -Snapshot -Publish -Interop -Android -VerifyDemo

# USB 기기 한 대에 디버그 앱과 별도 검사 APK 설치 후 합성 입력 검사
pwsh -File ./android/check.ps1 -Device

# 위 시험이 끝나면 직접 동의하는 화면 공유 시험
adb -d shell am start -n lab.frame.simulator/lab.frame.PreviewActivity
adb -d shell dumpsys activity service lab.frame.simulator/lab.frame.CaptureService
```

자동 검사는 화면 공유를 시작하지 않는다. 실제 캡처 시험에서는 민감한 화면을 닫고 다음 순서로 확인한다.

1. 합성 화면을 탭해 정지와 재생을 확인한다. 화면 캡처를 요청한 뒤 Android 동의 창을 취소한다. 실제 화면이 열리지 않아야 한다.
2. 다시 시작해 직접 동의하고 알림과 미리보기를 확인한다. 기기를 가로·세로로 전환한다. 크기가 바뀌면 generation이 증가하고 frames와 rendered가 다시 증가해야 한다.
3. 시스템 공유 표시에서 종료한다. 다음 세션에 다시 동의하고 앱 버튼으로 중지한다. 중지 후 active와 attached는 false이며 합성 화면이 보인다.

### v0.4에서 확인한 결과

| 종류 | 조건 | 확인 결과 |
| --- | --- | --- |
| [공통 JNI 시험](../android/checks/lab/frame/PlaneChecks.java) | 호스트 JVM과 Android 16 arm64. 35×33, PixelStride 4·5·8, 마지막 유효 픽셀 뒤 여분 0·1·28바이트 | 9개 조합의 모든 픽셀, 마지막 부분 타일, 잘린 범위·출력 겹침·읽기 전용 출력 거부 및 해제 후 호출 확인 |
| [Android 검사 APK](../android/src/androidTest/java/lab/frame/DeviceChecks.java) | Canvas → 실제 ImageReader → JNI → Bitmap. 131×75와 75×131 각 48장 | 실제 RowStride 576·320, PixelStride 4. 각 장의 시작·끝 색상 확인. 8회 연속 크기 오류에도 이미지 반환 |
| 합성 화면과 통계 | 앱 시작과 종료 2회, 탭 정지·재생, 마지막 통계 예약 및 취소 | 정상. 회전 직후 입력이 멎어 첫 통계만 남는 현상을 재현하고 마지막 값 반영 검사 추가 |
| 실제 전체 화면 공유 | Android 16 태블릿 1대, 물리 해상도 1440×2304. 방향 설정을 바꾼 뒤 원래 상태로 복원 | 가로 1280×800, 세로 800×1280. 최종 시험의 크기 세대 1~5에서 모두 표시 횟수 증가. 두 방향의 RowStride는 5120·3200, PixelStride는 4 |
| 동의와 종료 | 취소 후 재동의, 알림 등록, 시스템 중지와 앱 중지를 각각 시험 | 중지 후 실제 공유 종료 및 합성 화면 복귀. 최종 앱 중지 뒤 캡처 작업 스레드 0개 |

실제 기기에서 픽셀 간격 5·8은 합성 버퍼로만 시험했다. 단일 앱 공유, 알림 중지 버튼 직접 조작, 다른 제조사와 Android 13 이하의 회전은 추가 확인이 필요하다. 위 결과는 기기 간 처리량이나 장시간 메모리 안정성 측정에 해당하지 않는다.

[Android 화면 공유](https://developer.android.com/media/grow/media-projection) · [포그라운드 서비스 유형](https://developer.android.com/develop/background-work/services/fgs/service-types#media-projection) · [크기 변경 콜백](https://developer.android.com/reference/android/media/projection/MediaProjection.Callback) · [ImageReader](https://developer.android.com/reference/android/media/ImageReader) · [Image.Plane](https://developer.android.com/reference/android/media/Image.Plane)
