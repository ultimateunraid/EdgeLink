# Builds and runs the WoW folder test (tests\WowFinderTest.cs) with the .NET Framework compiler.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $env:TEMP 'edgelink-wowfinder-build'
New-Item -ItemType Directory -Force $out | Out-Null
& $csc /nologo /target:exe /out:"$out\WowFinderTest.exe" /r:System.dll /r:System.Core.dll "$root\tests\WowFinderTest.cs" "$root\companion\WowFinder.cs"
if ($LASTEXITCODE) { exit 1 }
& "$out\WowFinderTest.exe"
exit $LASTEXITCODE
