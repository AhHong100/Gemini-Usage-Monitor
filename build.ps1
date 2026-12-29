$ErrorActionPreference = "Stop"
$csc = Get-ChildItem "$env:WINDIR\Microsoft.NET\Framework64\v4.*\csc.exe" | Select-Object -First 1 -ExpandProperty FullName
if (-not $csc) { throw "Could not find .NET Framework csc.exe" }
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $here "GeminiUsageMonitor.cs"
$out = Join-Path $here "GeminiUsageMonitor.exe"
& $csc /nologo /target:winexe /optimize+ /out:$out /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $src
Write-Host "Built successfully: $out"
