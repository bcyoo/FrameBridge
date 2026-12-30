param([switch]$Check, [switch]$Snapshot, [switch]$Run, [switch]$Publish)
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
Copy-Item -LiteralPath 'build/Release/framecore.dll' -Destination $out -Force
$entry = Join-Path $out 'FrameBridge.dll'
if ($Check) { Invoke-Checked dotnet @($entry,'--check') }
if ($Snapshot) { Invoke-Checked dotnet @($entry,'--snapshot','docs/preview.png') }
if ($Run) { Invoke-Checked dotnet @($entry) }
