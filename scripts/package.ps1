# Requires the published win-x64 build and a signed release APK.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$dist = Join-Path $PWD 'artifacts'
$app = "FrameBridge-v$version"
$zip = Join-Path $dist "$app-win-x64.zip"
$apk = Join-Path $dist "$app-android.apk"
if ((Get-Item out/FrameBridge.exe).VersionInfo.FileVersion -ne "$version.0") { throw 'Unexpected app version' }
$tools = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
$tools = Join-Path $tools 'build-tools/35.0.1'
& "$tools/apksigner.bat" verify $apk
if ($LASTEXITCODE) {throw 'Invalid APK signature'}
# aapt on Windows cannot open some non-ASCII absolute paths.
$info=& "$tools/aapt.exe" dump badging "artifacts/$app-android.apk"
if ($LASTEXITCODE -or $info -match '^application-debuggable' -or !$info[0].Contains("versionName='$version'") -or !$info[0].Contains("name='lab.frame.simulator.release'")) {throw 'Unexpected Android release identity'}
$expected = @('FrameBridge.exe','FrameBridge.dll','FrameBridge.runtimeconfig.json','FrameBridge.deps.json',
    'framecore.dll','third-party/NOTICE.txt','third-party/LICENSE.md','third-party/README.ijg')
$stage = New-Item -ItemType Directory -Path (Join-Path $dist ('package-'+[guid]::NewGuid().ToString('N')))
$package = Join-Path $stage 'input'
$null=New-Item -ItemType Directory -Path (Join-Path $package 'third-party') -Force
foreach ($item in $expected) {
    Copy-Item -LiteralPath (Join-Path out $item) -Destination (Join-Path $package $item)
}
$candidate = Join-Path $stage 'windows.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($package,$candidate)
$unpacked=Join-Path $stage 'unpacked'
[IO.Compression.ZipFile]::ExtractToDirectory($candidate,$unpacked)
foreach ($item in $expected) {
    if ((Get-FileHash (Join-Path $unpacked $item)).Hash -ne (Get-FileHash (Join-Path out $item)).Hash) {throw "Changed file $item"}
}
$entry=Join-Path $unpacked 'FrameBridge.dll'
& dotnet $entry --check
if ($LASTEXITCODE) {throw '720p verification failed'}
& dotnet $entry --sd --check
if ($LASTEXITCODE) {throw 'SD verification failed'}
Copy-Item -LiteralPath $candidate -Destination $zip -Force
$hashes = foreach ($file in $zip,$apk) {
    (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($file)
}
$hashes | Set-Content (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
$hashes
