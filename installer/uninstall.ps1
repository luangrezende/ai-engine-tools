#requires -Version 5.1
<#
.SYNOPSIS
  Removes the app, the shortcut and the Windows startup entry. Data (database, releases, reports) stays unless
  -RemoveData is passed. The Claude Code integration is removed only with -RemoveClaudeIntegration (with a backup).
#>
param(
  [string]$Prefix = (Join-Path $env:LOCALAPPDATA 'Programs\AIEngineTools'),
  [string]$DataDir = (Join-Path $env:LOCALAPPDATA 'AIEngineTools'),
  [switch]$RemoveData,
  [switch]$RemoveClaudeIntegration
)
$ErrorActionPreference = 'Stop'
$app = Join-Path $Prefix 'app'
if ($RemoveClaudeIntegration -and (Test-Path (Join-Path $app 'aet.exe'))) {
  $env:AIET_HOME = $DataDir
  & (Join-Path $app 'aet.exe') bootstrap remove
}
foreach ($name in 'AIEngineTools', 'AIEngineTools.Worker') {
  Get-Process $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force
}
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'AIEngineTools.Worker' -ErrorAction SilentlyContinue
$task = Get-ScheduledTask -TaskName 'AIEngineTools.Worker' -ErrorAction SilentlyContinue
if ($task -and @($task.Actions | Where-Object { $_.Execute -and $_.Execute.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) }).Count -gt 0) {
  Unregister-ScheduledTask -TaskName 'AIEngineTools.Worker' -Confirm:$false
}
Remove-Item -Path 'HKCU:\Software\Classes\AppUserModelId\AIEngineTools.App' -ErrorAction SilentlyContinue
$userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
if ($userPath) {
  $kept = @($userPath -split ';' | Where-Object { $_ -and $_.TrimEnd('\') -ine $app.TrimEnd('\') })
  if ($kept.Count -ne @($userPath -split ';' | Where-Object { $_ }).Count) { [Environment]::SetEnvironmentVariable('Path', ($kept -join ';'), 'User') }
}
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'AI Engine Tools.lnk'
if (Test-Path $menu) { Remove-Item -Force $menu }
if (Test-Path $app) { Remove-Item -Recurse -Force $app }
if ($RemoveData -and (Test-Path $DataDir)) { Remove-Item -Recurse -Force $DataDir; Write-Host "Data removed: $DataDir" }
else { Write-Host "Data kept in $DataDir" }
Write-Host 'Uninstalled.'
