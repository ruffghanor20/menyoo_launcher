param(
    [string]$Out = "Menyoo_Universal_Launcher.exe"
)

$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw ".NET Framework 4.x csc.exe nao encontrado em $csc"
}

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root "src\Menyoo_Universal_Launcher.cs"
$ico = Join-Path $root "assets\launcher.ico"
$outPath = if ([System.IO.Path]::IsPathRooted($Out)) { $Out } else { Join-Path $root $Out }

& $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output `
    /win32icon:"$ico" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /out:"$outPath" "$src"

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Build concluido: $outPath" -ForegroundColor Green
