param([string]$Gradle = 'gradle', [switch]$Offline, [switch]$Device, [switch]$Release)
if ($Release -and $Device) {throw 'Use the signed APKs for release validation.'}
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Gradle -eq 'gradle' -and !(Get-Command gradle -CommandType Application -ErrorAction SilentlyContinue)) {
    $dists = Join-Path $HOME '.gradle/wrapper/dists'
    $cached = Get-ChildItem -Path "$dists/gradle-8.10.2-*/*/gradle-8.10.2/bin/gradle.bat" -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (!$cached) { throw 'Install Gradle 8.10.2 or specify -Gradle with the path to gradle.bat.' }
    $Gradle = $cached.FullName
}
$tool = (Get-Command $Gradle -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
# The NDK's Windows Ninja may fail to open paths containing non-ASCII characters.
$stage = [IO.Directory]::CreateTempSubdirectory('fb-').FullName
$originalArchive = $env:FB_JPEG_ARCHIVE
$originalSdk = $env:ANDROID_HOME
try {
    if (!$env:ANDROID_HOME -and !$env:ANDROID_SDK_ROOT -and $env:LOCALAPPDATA) {
        $defaultSdk = Join-Path $env:LOCALAPPDATA 'Android/Sdk'
        if (Test-Path -LiteralPath $defaultSdk -PathType Container) { $env:ANDROID_HOME = $defaultSdk }
    }
    if ($stage -match '[^\x00-\x7F]') { throw 'Use a temporary directory with an ASCII path.' }
    $localArchive = Join-Path $root 'build/tj/src/libjpeg-turbo-3.2.2.tar.gz'
    if ($originalArchive) { $localArchive = $originalArchive }
    if (Test-Path -LiteralPath $localArchive -PathType Leaf) {
        $env:FB_JPEG_ARCHIVE = Join-Path $stage 'libjpeg-turbo-3.2.2.tar.gz'
        Copy-Item -LiteralPath $localArchive -Destination $env:FB_JPEG_ARCHIVE
    } elseif ($Offline) { throw 'Set FB_JPEG_ARCHIVE to the pinned archive before an offline build.' }
    $project = New-Item -ItemType Directory -Path (Join-Path $stage android)
    foreach ($name in 'native','third-party') {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $stage -Recurse
    }
    foreach ($name in 'build.gradle','settings.gradle','gradle.properties','src','checks') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $project.FullName -Recurse
    }
    $options = @('-p', $project.FullName, 'assembleDebug', 'assembleDebugAndroidTest', 'testDebugUnitTest')
    $variant = 'debug'
    if ($Release) {
        $variant = 'release'
        $options = @('-p', $project.FullName,'-PverifyRelease','assembleRelease','assembleReleaseAndroidTest')
    }
    if ($Offline) { $options += '--offline' }
    & $tool @options
    if ($LASTEXITCODE -ne 0) { throw 'Android build failed' }
    $apk = Get-ChildItem -LiteralPath (Join-Path $project.FullName "build/outputs/apk/$variant") -Filter '*.apk' |
        Select-Object -First 1
    $zip = [IO.Compression.ZipFile]::OpenRead($apk.FullName)
    try {
        foreach ($item in 'lib/arm64-v8a/libframecore.so','lib/x86_64/libframecore.so','assets/NOTICE.txt','assets/LICENSE.md') {
            if (!$zip.GetEntry($item)) { throw "APK missing $item" }
            Write-Host "PASS  $item"
        }
    } finally { $zip.Dispose() }
    $outDir = New-Item -ItemType Directory -Path (Join-Path $root artifacts) -Force
    $appName = if ($Release) {'release-unsigned.apk'} else {'FrameBridge-debug.apk'}
    $testName = if ($Release) {'release-test-input.apk'} else {'FrameBridge-test.apk'}
    Copy-Item -LiteralPath $apk.FullName -Destination (Join-Path $outDir.FullName $appName)
    $tests = Get-ChildItem -LiteralPath (Join-Path $project.FullName "build/outputs/apk/androidTest/$variant") -Filter '*.apk' |
        Select-Object -First 1
    if (!$tests) { throw 'Test APK not found' }
    Copy-Item -LiteralPath $tests.FullName -Destination (Join-Path $outDir.FullName $testName)
    if ($Device) {
        # Never approve permissions or start a capture here. Select exactly one USB device.
        $adb = (Get-Command adb -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
        if ((& $adb -d get-state) -ne 'device') { throw 'Connect one authorized Android USB device.' }
        $running = & $adb -d shell dumpsys activity services lab.frame.simulator
        if ($LASTEXITCODE -ne 0 -or $running -match 'isForeground=true') {
            throw 'Stop the active capture before installing the test build.'
        }
        foreach ($file in $apk, $tests) {
            & $adb -d install -r -t $file.FullName
            if ($LASTEXITCODE -ne 0) { throw 'APK installation failed' }
        }
        $report = & $adb -d shell am instrument -w -r lab.frame.simulator.test/lab.frame.DeviceChecks
        $report | Write-Host
        if ($LASTEXITCODE -ne 0 -or $report -notcontains 'INSTRUMENTATION_CODE: -1' -or
                @($report -match '^INSTRUMENTATION_RESULT: (jni|reader|sample)=PASS ').Count -ne 3) {
            throw 'Android instrumentation checks failed'
        }
    }
} finally {
    $env:FB_JPEG_ARCHIVE = $originalArchive
    $env:ANDROID_HOME = $originalSdk
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $stage -Parent) -eq $temp -and (Split-Path $stage -Leaf) -like 'fb-*') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
