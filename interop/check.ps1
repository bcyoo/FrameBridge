$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -products '*' -version '[17,18)' -requires Microsoft.VisualStudio.Component.VC.CLI.Support -find 'MSBuild/Current/Bin/MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'Install VS 2022 C++/CLI support for v143.' }
& $msbuild wrapper/FrameCli.vcxproj /p:Configuration=Release /p:Platform=x64 /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw 'C++/CLI build failed' }
dotnet run --project InteropCheck.csproj -c Release
if ($LASTEXITCODE -ne 0) { throw 'Managed interoperability test failed' }
