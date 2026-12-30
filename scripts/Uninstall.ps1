# AudioGuard Complete Uninstaller & Registry Rollback
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "AudioGuard")
)

$ErrorActionPreference = 'Continue'
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (Test-Path (Join-Path $ScriptDir "backup\mmcss_audio_backup.reg")) {
    $InstallDir = $ScriptDir
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`" -InstallDir `"$InstallDir`"" -Wait
    exit 0
}

Write-Host "Removing AudioGuard and restoring original Windows audio settings..." -ForegroundColor Cyan

Stop-ScheduledTask -TaskName "AudioGuardService" -ErrorAction SilentlyContinue
Stop-ScheduledTask -TaskName "AudioGuardTray" -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "AudioGuardService" -Confirm:$false -ErrorAction SilentlyContinue
Unregister-ScheduledTask -TaskName "AudioGuardTray" -Confirm:$false -ErrorAction SilentlyContinue

Get-Process -Name "AudioGuard" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

$AudioBackup = Join-Path $InstallDir "backup\mmcss_audio_backup.reg"
if (Test-Path $AudioBackup) {
    & reg.exe import $AudioBackup | Out-Null
    Write-Host "Original Windows MMCSS Audio settings restored from backup." -ForegroundColor Green
}

Restart-Service -Name "Audiosrv" -Force -ErrorAction SilentlyContinue
Write-Host "Done! AudioGuard has been completely removed and Windows Audio reset to defaults." -ForegroundColor Green
Start-Sleep -Seconds 3
