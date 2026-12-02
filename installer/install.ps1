#requires -Version 5.1
<#
.SYNOPSIS
  Installs AI Engine Tools for the current user (no administrator): published app, worker and CLI, a Start menu
  shortcut and, optionally, the worker at Windows startup and the Claude Code integration.
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File installer\install.ps1
  powershell -ExecutionPolicy Bypass -File installer\install.ps1 -Prefix C:\temp\aet -DataDir C:\temp\aet-data -NoShortcut
#>
param(
  [string]$Prefix = (Join-Path $env:LOCALAPPDATA 'Programs\AIEngineTools'),
  [string]$DataDir = '',
  [switch]$StartWithWindows,
  [switch]$ScheduledTask,
  [switch]$AddToPath,
  [switch]$IntegrateClaude,
  [switch]$NoShortcut
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$app = Join-Path $Prefix 'app'

function Tool($name) { $c = Get-Command $name -ErrorAction SilentlyContinue; if ($c) { $c.Source } else { $null } }
Write-Host 'Checking tools...'
foreach ($t in 'dotnet', 'node', 'git', 'claude') {
  $found = Tool $t
  Write-Host ("  {0,-7} {1}" -f $t, ($(if ($found) { $found } else { 'NOT FOUND' })))
}
if (-not (Tool 'dotnet')) { throw 'The .NET 10 SDK is required to build. Install it and run again.' }
if (-not (Tool 'node')) { Write-Warning 'Node.js is missing: the Claude Code hooks (guard) will not run until Node 20+ is installed.' }

$stage = Join-Path ([IO.Path]::GetTempPath()) ('aet-publish-' + [guid]::NewGuid().ToString('N'))
foreach ($p in 'AIEngineTools.Desktop', 'AIEngineTools.Worker', 'AIEngineTools.Cli') {
  Write-Host "Publishing $p..."
  # ReadyToRun: without it the app takes over 1 s to open (JIT); with it, about 0.7-0.9 s.
  dotnet publish (Join-Path $repo "src\$p\$p.csproj") -c Release -nologo -v quiet -r win-x64 --self-contained false -p:PublishReadyToRun=true -o $stage
  if ($LASTEXITCODE -ne 0) { throw "failed to publish $p" }
}

foreach ($name in 'AIEngineTools', 'AIEngineTools.Worker') {
  Get-Process $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($app, [StringComparison]::OrdinalIgnoreCase) } | Stop-Process -Force
}
New-Item -ItemType Directory -Force $app | Out-Null
robocopy $stage $app /MIR /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "failed to copy to $app" }
Remove-Item -Recurse -Force $stage

if (-not $DataDir) { $DataDir = Join-Path $env:LOCALAPPDATA 'AIEngineTools' }
New-Item -ItemType Directory -Force $DataDir | Out-Null
$settingsPath = Join-Path $DataDir 'settings.json'
$settings = if (Test-Path $settingsPath) { Get-Content -Raw $settingsPath | ConvertFrom-Json } else { [pscustomobject]@{} }
if (-not $settings.PSObject.Properties['repository']) { $settings | Add-Member -NotePropertyName repository -NotePropertyValue $repo }
$settings | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 $settingsPath
[Environment]::SetEnvironmentVariable('AIET_HOME', $null, 'Process')

if (-not $NoShortcut) {
  $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'AI Engine Tools.lnk'
  $shell = New-Object -ComObject WScript.Shell
  $lnk = $shell.CreateShortcut($menu)
  $lnk.TargetPath = Join-Path $app 'AIEngineTools.exe'
  $lnk.WorkingDirectory = $app
  $lnk.Save()
  Write-Host "Shortcut: $menu"
}

$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($StartWithWindows) {
  Set-ItemProperty -Path $run -Name 'AIEngineTools.Worker' -Value ('"' + (Join-Path $app 'AIEngineTools.Worker.exe') + '"')
  Write-Host 'The worker starts with Windows (HKCU, no administrator).'
}

# The worker is single-instance (mutex): the hourly task only restarts it if it died; it has no time limit so it is never killed.
$taskName = 'AIEngineTools.Worker'
if ($ScheduledTask) {
  $action = New-ScheduledTaskAction -Execute (Join-Path $app 'AIEngineTools.Worker.exe')
  $triggers = @(
    (New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME),
    (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Hours 1))
  )
  $taskSettings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
  $principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited
  Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $triggers -Settings $taskSettings -Principal $principal -Force | Out-Null
  Write-Host "Scheduled task '$taskName': at logon and every hour it restarts the worker if it is not running (no administrator)."
}

if ($AddToPath) {
  $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
  $parts = @($userPath -split ';' | Where-Object { $_ })
  if ($parts -notcontains $app) {
    [Environment]::SetEnvironmentVariable('Path', (($parts + $app) -join ';'), 'User')
    Write-Host "The user PATH now includes $app (aet is available to MCP headersHelper). New terminals see it."
  }
}

$aetExe = Join-Path $app 'aet.exe'
$env:AIET_HOME = $DataDir
$doctor = & $aetExe doctor 2>&1
Write-Host ($doctor -join "`n")
if ($IntegrateClaude) {
  & $aetExe bootstrap --channel stable --auto-mode
}
Write-Host "Installed in $app. Data in $DataDir (kept on uninstall)."
