# AudioGuard Installer — Safe, backed-up, 100% reversible
param(
    [string]$TargetUser = $env:USERNAME,
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA "AudioGuard")
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$SourceExe = Join-Path $RepoRoot "AudioGuard.exe"

# Build automatically if AudioGuard.exe does not exist yet (before elevating)
if (-not (Test-Path $SourceExe)) {
    & (Join-Path $RepoRoot "scripts\Build.ps1")
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Requesting Administrator privileges (UAC)..." -ForegroundColor Yellow
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`" -TargetUser `"$TargetUser`" -InstallDir `"$InstallDir`"" -Wait
    exit 0
}

$BackupDir = Join-Path $InstallDir "backup"
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null

# 1. Stop any running AudioGuard instance before updating binary
Stop-ScheduledTask -TaskName "AudioGuardService" -ErrorAction SilentlyContinue
Stop-ScheduledTask -TaskName "AudioGuardTray" -ErrorAction SilentlyContinue
Get-Process -Name "AudioGuard" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

# 2. Copy binary, optional user config, and standalone uninstaller into %LOCALAPPDATA%\AudioGuard
$InstalledExe = Join-Path $InstallDir "AudioGuard.exe"
Copy-Item -Path $SourceExe -Destination $InstalledExe -Force

$userCfg = Join-Path $RepoRoot "config.json"
if (Test-Path $userCfg) {
    Copy-Item -Path $userCfg -Destination (Join-Path $InstallDir "config.json") -Force
}
Copy-Item -Path (Join-Path $RepoRoot "config.example.json") -Destination (Join-Path $InstallDir "config.example.json") -Force
Copy-Item -Path (Join-Path $RepoRoot "scripts\Uninstall.ps1") -Destination (Join-Path $InstallDir "Uninstall.ps1") -Force
Set-Content -Path (Join-Path $InstallDir "Uninstall.bat") -Value "@echo off`r`npowershell.exe -NoProfile -ExecutionPolicy Bypass -File `"%~dp0Uninstall.ps1`"`r`n" -Encoding ASCII

# 3. Back up original Windows MMCSS Audio settings (only once — never overwrite pristine backup)
$AudioBackup = Join-Path $BackupDir "mmcss_audio_backup.reg"
if (-not (Test-Path $AudioBackup)) {
    & reg.exe export "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio" $AudioBackup /y | Out-Null
}

# 4. Safe MMCSS Audio priority tuning (prevents games from starving Windows audio threads)
$mmcssAudioKey = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Audio"
Set-ItemProperty -Path $mmcssAudioKey -Name "Scheduling Category" -Value "High" -Type String
Set-ItemProperty -Path $mmcssAudioKey -Name "SFIO Priority" -Value "High" -Type String

# 5. Register SYSTEM background guard task (runs at boot, zero UAC prompts afterwards)
$actionGuard = New-ScheduledTaskAction -Execute $InstalledExe -Argument "--guard" -WorkingDirectory $InstallDir
$triggerGuard = New-ScheduledTaskTrigger -AtStartup
$principalGuard = New-ScheduledTaskPrincipal -UserId "NT AUTHORITY\SYSTEM" -LogonType ServiceAccount -RunLevel Highest
$settingsGuard = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -MultipleInstances IgnoreNew `
    -RestartCount 3 `
    -RestartInterval (New-TimeSpan -Minutes 1) `
    -StartWhenAvailable

Register-ScheduledTask -TaskName "AudioGuardService" `
    -Description "AudioGuard — Dynamic P-Core & High Priority protection for audiodg.exe and virtual audio engines" `
    -Action $actionGuard `
    -Trigger $triggerGuard `
    -Principal $principalGuard `
    -Settings $settingsGuard `
    -Force | Out-Null

# 6. Register user-session Tray UI task (runs at logon with standard user privileges)
$actionTray = New-ScheduledTaskAction -Execute $InstalledExe -Argument "--tray" -WorkingDirectory $InstallDir
$triggerTray = New-ScheduledTaskTrigger -AtLogOn -User $TargetUser
$principalTray = New-ScheduledTaskPrincipal -UserId $TargetUser -LogonType Interactive -RunLevel Limited
$settingsTray = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName "AudioGuardTray" `
    -Description "AudioGuard — System tray status, device switcher & instant audio reset hotkey" `
    -Action $actionTray `
    -Trigger $triggerTray `
    -Principal $principalTray `
    -Settings $settingsTray `
    -Force | Out-Null

# 7. Start both tasks immediately
Start-ScheduledTask -TaskName "AudioGuardService"
Start-Sleep -Seconds 2
Start-ScheduledTask -TaskName "AudioGuardTray"

Write-Host ""
Write-Host "AudioGuard installed and running!" -ForegroundColor Green
Write-Host "Install folder : $InstallDir"
Write-Host "Backup saved   : $AudioBackup"
Write-Host "Instant Reset  : Ctrl + Alt + Shift + A (or Tray icon right-click)"
Write-Host "Full Rollback  : Run Uninstall.bat inside $InstallDir"
Start-Sleep -Seconds 3
