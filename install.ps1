<#
install.ps1: puts Watchy McRealmface on this PC for the current user. No admin rights needed.
  1. copies the built exe to %LOCALAPPDATA%\Programs\WatchyMcRealmface\
  2. makes a desktop shortcut with the app's icon
  3. leaves "Start with Windows" OFF. Turn it on yourself: right-click the widget, Start with Windows (or run this with -Autostart).
     An update leaves your own choice as it is; -NoAutostart turns it off.
  4. starts it in the tray, unless -NoStart (a copy already running is closed first, so the new exe is used)
From a release zip: unzip it and run this file; the exe beside it is installed.
From the source:    dotnet publish app\WatchyMcRealmface.csproj -c Release, then run this file.
Undo:               uninstall.ps1 beside this file.
#>
param([switch]$Autostart, [switch]$NoAutostart, [switch]$NoStart)
$ErrorActionPreference = 'Stop'
$built = Join-Path $PSScriptRoot 'WatchyMcRealmface.exe'   # a release zip: the exe sits beside this script
if (-not (Test-Path $built)) { $built = Join-Path $PSScriptRoot 'app\bin\Release\net8.0-windows\win-x64\publish\WatchyMcRealmface.exe' }
if (-not (Test-Path $built)) { throw "No WatchyMcRealmface.exe beside this script, and not built from source: run  dotnet publish app\WatchyMcRealmface.csproj -c Release  first." }

$dir = Join-Path $env:LOCALAPPDATA 'Programs\WatchyMcRealmface'
$exe = Join-Path $dir 'WatchyMcRealmface.exe'
New-Item -ItemType Directory -Force $dir | Out-Null

# a running copy holds the exe open: ask it to leave (it saves its place), then replace the file
Get-Process WatchyMcRealmface -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object {
  $_.CloseMainWindow() | Out-Null; Start-Sleep -Milliseconds 300
  if (-not $_.HasExited) { Stop-Process -Id $_.Id -Force }
  $_.WaitForExit(5000) | Out-Null
}
Copy-Item $built $exe -Force
"installed: $exe"

$desktop = [Environment]::GetFolderPath('Desktop')
$link = Join-Path $desktop "Watchy McRealmface.lnk"
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($link)
$s.TargetPath = $exe
$s.WorkingDirectory = $dir
$s.IconLocation = "$exe,0"
$s.Description = "Watchy McRealmface: the Valheim servers at a glance"
$s.Save()
"desktop shortcut: $link"

$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($NoAutostart) { Remove-ItemProperty $run -Name WatchyMcRealmface -ErrorAction SilentlyContinue; "start with Windows: off" }
elseif ($Autostart) { Set-ItemProperty $run -Name WatchyMcRealmface -Value "`"$exe`" --tray"; "start with Windows: on (starts hidden in the tray)" }
elseif (Get-ItemProperty $run -Name WatchyMcRealmface -ErrorAction SilentlyContinue) { "start with Windows: on, as you had it" }
else { "start with Windows: off (turn it on from the widget's right-click menu)" }

if (-not $NoStart) { Start-Process $exe -ArgumentList '--tray'; "started in the tray" }
