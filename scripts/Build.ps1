# Build AudioGuard.exe locally using Windows built-in .NET Framework 4.8 compiler (zero external tools required)
$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$SrcFile = Join-Path $RepoRoot "src\AudioGuard.cs"
$OutFile = Join-Path $RepoRoot "AudioGuard.exe"

$cscCandidates = @(
    "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    Write-Error "Could not find .NET Framework 4.x csc.exe. Please make sure .NET Framework 4.8 is installed."
    exit 1
}

Write-Host "Building AudioGuard.exe from source..." -ForegroundColor Cyan
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.ServiceProcess.dll `
    /r:System.Web.Extensions.dll `
    /out:$OutFile `
    $SrcFile

if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed with exit code $LASTEXITCODE."
    exit $LASTEXITCODE
}

$sizeKb = [math]::Round((Get-Item $OutFile).Length / 1KB, 1)
Write-Host "Build succeeded: $OutFile ($sizeKb KB)" -ForegroundColor Green
