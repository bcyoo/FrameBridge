# Run using PowerShell 7 on Windows. No password, key, or build credentials go into Gradle.
[CmdletBinding()]
param([switch]$Initialize, [switch]$IncludeTests,
      [string]$BuildTools='35.0.1')
$ErrorActionPreference = 'Stop'
if (!$IsWindows) {throw 'The local signing store requires Windows DPAPI.'}
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { Join-Path $env:LOCALAPPDATA 'Android/Sdk' }
$tools = Join-Path $sdk "build-tools/$BuildTools"
$align = Join-Path $tools 'zipalign.exe'
$sign = Join-Path $tools 'apksigner.bat'
$dir = Join-Path $env:LOCALAPPDATA 'FrameBridgeSigning'
$store = Join-Path $dir 'android-release.p12'
$sealed = Join-Path $dir 'android-release.dpapi'
$alias = 'framebridge'
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
if (!(Test-Path -LiteralPath $align) -or !(Test-Path -LiteralPath $sign) -or
    !(Test-Path -LiteralPath 'artifacts/release-unsigned.apk')) {throw 'Build the unsigned release and install Android Build Tools first.'}
if ($Initialize) {
    if ((Test-Path -LiteralPath $store) -or (Test-Path -LiteralPath $sealed)) { throw 'Refusing to replace a signing identity.' }
    $null = New-Item -Path $dir -ItemType Directory -Force
    $random = [Security.Cryptography.RandomNumberGenerator]::GetBytes(32)
    $secret = ConvertTo-SecureString ([Convert]::ToHexString($random)) -AsPlainText -Force
    [Array]::Clear($random)
    $secret | ConvertFrom-SecureString | Set-Content -LiteralPath $sealed -NoNewline
} else {
    if (!(Test-Path -LiteralPath $store) -or !(Test-Path -LiteralPath $sealed)) {throw 'Missing signing identity. Initialize a new one only for the first release.'}
    $secret = Get-Content -LiteralPath $sealed -Raw | ConvertTo-SecureString
}
try {
    $env:FRAMEBRIDGE_STORE_PASS = [Net.NetworkCredential]::new('', $secret).Password
    if ($Initialize) {
        & keytool -genkeypair -keystore $store -storetype PKCS12 -alias $alias -keyalg RSA -keysize 3072 -validity 11000 -dname 'CN=FrameBridge' -storepass:env FRAMEBRIDGE_STORE_PASS -noprompt
        if ($LASTEXITCODE) {throw 'Key initialization failed'}
    }
    $items = @(@{Input='release-unsigned';Name="FrameBridge-v$version-android"})
    if ($IncludeTests) {$items+=@{Input='release-test-input'; Name='release-validation'}}
    foreach ($item in $items) {
        $out = Join-Path $PWD ("artifacts/"+$item.Name+".apk")
        $infile = Join-Path $PWD ("artifacts/"+$item.Input+".apk")
        $aligned = Join-Path $PWD ("artifacts/"+$item.Name+"-aligned.apk")
        & $align -P 16 -f 4 $infile $aligned
        if ($LASTEXITCODE) {throw 'Alignment failed'}
        & $sign sign --ks $store --ks-key-alias $alias --ks-pass env:FRAMEBRIDGE_STORE_PASS --v4-signing-enabled false --out $out $aligned
        if ($LASTEXITCODE) {throw 'Signature failed'}
        & $sign verify --verbose --print-certs $out
        if ($LASTEXITCODE) {throw 'Signature verification failed'}
        & $align -c -P 16 4 $out
        if ($LASTEXITCODE) {throw 'Alignment verification failed'}
    }
} finally {
    Remove-Item Env:FRAMEBRIDGE_STORE_PASS -ErrorAction SilentlyContinue
    $secret.Dispose()
}
