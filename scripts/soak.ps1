[CmdletBinding()]
param([ValidateSet('Short','Extended')][string]$Mode='Short',
      [ValidateRange(10,3600)][int]$Seconds=90)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
if (-not (Test-Path -LiteralPath 'out/FrameBridge.dll')) {throw 'Build FrameBridge first.'}
$times = if ($Mode -eq 'Extended') { @(28800,86400) } else { @($Seconds) }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$folder = New-Item -ItemType Directory -Force -Path artifacts
foreach ($duration in $times) {
    $log = Join-Path $folder.FullName "soak-$stamp-$duration.log"
    & dotnet out/FrameBridge.dll --soak $duration *> $log
    if ($LASTEXITCODE -or -not (Select-String -Path $log -Pattern '^PASS  synthetic soak')) {
        throw "Interrupted or failed. Inspect $log"
    }
    Get-Content -LiteralPath $log -Tail 2
}
