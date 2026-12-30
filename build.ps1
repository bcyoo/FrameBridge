param([switch]$Check, [switch]$Snapshot, [switch]$Run, [switch]$Publish,
      [switch]$Interop, [switch]$Android, [switch]$VerifyDemo, [switch]$LiveCheck)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
function Invoke-Checked {
    param([string]$Tool, [string[]]$Parameters)
    & $Tool @Parameters
    if ($LASTEXITCODE -ne 0) { throw "$Tool exited with $LASTEXITCODE" }
}
Invoke-Checked cmake @('-S','native','-B','build','-A','x64')
Invoke-Checked cmake @('--build','build','--config','Release')
if ($Check) { Invoke-Checked ctest @('--test-dir','build','-C','Release','--output-on-failure') }
$out = Join-Path $PSScriptRoot 'out'
$project = 'src/FrameBridge.csproj'
if ($Publish) {
    Invoke-Checked dotnet @('publish',$project,'-r','win-x64','--self-contained','false','-c','Release','-o',$out)
} else {
    Invoke-Checked dotnet @('build',$project,'-c','Release','-o',$out)
}
$native = Join-Path $out 'framecore.dll'
if ((Get-FileHash $native).Hash -ne (Get-FileHash 'build/Release/framecore.dll').Hash) {
    throw 'The output contains a different native build. Close running instances and rebuild.'
}
$entry = Join-Path $out 'FrameBridge.dll'
if ($Check) {
    Invoke-Checked dotnet @($entry,'--check')
    Invoke-Checked dotnet @($entry,'--sd','--check')
}
if ($LiveCheck) { Invoke-Checked dotnet @($entry,'--check-capture') }
if ($Snapshot) { Invoke-Checked dotnet @($entry,'--snapshot','docs/preview.png') }
if ($Interop) { Invoke-Checked pwsh @('-NoProfile','-File','interop/check.ps1') }
if ($Android) { Invoke-Checked pwsh @('-NoProfile','-File','android/check.ps1') }
if ($VerifyDemo) {
    $artifacts = New-Item -ItemType Directory -Force -Path 'artifacts'
    $demo = Join-Path $artifacts.FullName "synthetic-$([guid]::NewGuid().ToString('N')).mp4"
    Invoke-Checked dotnet @($entry,'--record-demo',$demo)
    $probe = & ffprobe -v error -show_streams -of json $demo | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw 'ffprobe failed' }
    $video = $probe.streams | Where-Object codec_type -eq video
    $audio = $probe.streams | Where-Object codec_type -eq audio
    if ($video.codec_name -ne 'h264' -or $video.nb_frames -ne '120' -or
        $video.r_frame_rate -ne '20/1' -or $video.width -ne 768 -or $video.height -ne 432 -or
        $audio.codec_name -ne 'aac' -or $audio.sample_rate -ne '48000' -or $audio.channels -ne 2) {
        throw 'Unexpected demo streams'
    }
    Write-Host "PASS  H.264 120 frames at 20fps, AAC 48kHz stereo. $demo"
}
if ($Run) { Invoke-Checked dotnet @($entry) }
