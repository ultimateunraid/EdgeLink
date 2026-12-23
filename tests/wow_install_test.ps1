# Builds and runs the WoW install detection test (tests\WowInstallTest.cs) with the .NET Framework compiler.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $env:TEMP 'edgelink-wow-install-build'
New-Item -ItemType Directory -Force $out | Out-Null

& $csc /nologo /target:exe /main:WowInstallTest /out:"$out\WowInstallTest.exe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
    "$root\tests\WowInstallTest.cs" "$root\companion\EdgeLinkApp.cs" "$root\companion\Updater.cs" "$root\companion\EdgeLinkCore.cs"
if ($LASTEXITCODE) { exit 1 }
& "$out\WowInstallTest.exe"
exit $LASTEXITCODE
