[CmdletBinding()]
param([switch]$Release, [string]$ParseLog)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$folder=New-Item -ItemType Directory -Path artifacts -Force
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss'
if (!$ParseLog) {
    $ParseLog = Join-Path $folder.FullName "bench-$stamp.log"
    $old=$env:FB_DEVICE_RELEASE
    try {
        $env:FB_DEVICE_RELEASE=if ($Release) {'1'} else {'0'}
        & dotnet out/FrameBridge.dll --device-check bench 2>&1 | Tee-Object -FilePath $ParseLog
        if ($LASTEXITCODE) {throw 'Benchmark did not finish.'}
    } finally { $env:FB_DEVICE_RELEASE=$old }
}
$lines=Get-Content -LiteralPath $ParseLog
if (@($lines -match '^PASS  ').Count -ne 6 -or $lines -match 'Exception|failure=') {
    throw 'Not a verified run. Inspect the local log.'
}
$rows=@($lines -match '^RESULT ' -replace '^RESULT ','')
if ($rows.Count -ne 12) {throw 'Expected 6 phases on 2 devices.'}
foreach ($hostName in 'windows','android') {
    foreach ($phase in 'pc','mobile','base1','fast1','fast2','base2') {
        $match = @($rows -match "^$hostName,$phase(,[0-9]+[.][0-9]{3}){21}$")
        if ($match.Count -ne 1) { throw "Invalid row for $hostName $phase" }
    }
}
$header='device,phase,seconds,offered,replaced,updated,unchanged,fps,bytes,queue50,queue95,encode50,encode95,ack50,ack95,total50,total95,received,display50,display95,cpuOneCorePct,resident50MiB,residentMaxMiB'
$csv = Join-Path $folder.FullName "metrics-$stamp.csv"
@($header) + $rows | Set-Content -LiteralPath $csv -Encoding ascii
Write-Output $csv
