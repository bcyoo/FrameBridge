param([string]$Gradle = 'gradle', [switch]$Offline)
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
try {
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
    foreach ($name in 'build.gradle','settings.gradle','gradle.properties','src') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $project.FullName -Recurse
    }
    $options = @('-p', $project.FullName, 'assembleDebug', 'testDebugUnitTest')
    if ($Offline) { $options += '--offline' }
    & $tool @options
    if ($LASTEXITCODE -ne 0) { throw 'Android build failed' }
    $apk = Get-ChildItem -LiteralPath (Join-Path $project.FullName 'build/outputs/apk/debug') -Filter '*.apk' |
        Select-Object -First 1
    $zip = [IO.Compression.ZipFile]::OpenRead($apk.FullName)
    try {
        foreach ($item in 'lib/arm64-v8a/libframecore.so','lib/x86_64/libframecore.so','assets/NOTICE.txt','assets/LICENSE.md') {
            if (!$zip.GetEntry($item)) { throw "APK missing $item" }
            Write-Host "PASS  $item"
        }
    } finally { $zip.Dispose() }
    $outDir = New-Item -ItemType Directory -Path (Join-Path $root artifacts) -Force
    Copy-Item -LiteralPath $apk.FullName -Destination (Join-Path $outDir.FullName 'FrameBridge-debug.apk')
} finally {
    $env:FB_JPEG_ARCHIVE = $originalArchive
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $stage -Parent) -eq $temp -and (Split-Path $stage -Leaf) -like 'fb-*') {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
