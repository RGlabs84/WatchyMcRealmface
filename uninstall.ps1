<#
uninstall.ps1: takes Watchy McRealmface off this PC: closes it, removes start with Windows, the desktop shortcut and the
installed exe. Keeps your settings (%APPDATA%\WatchyMcRealmface\settings.json) unless -Settings.
#>
param([switch]$Settings)
$dir = Join-Path $env:LOCALAPPDATA 'Programs\WatchyMcRealmface'
Get-Process WatchyMcRealmface -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir*" } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(5000) | Out-Null }
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name WatchyMcRealmface -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) "Watchy McRealmface.lnk") -ErrorAction SilentlyContinue
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
if ($Settings) { Remove-Item (Join-Path $env:APPDATA 'WatchyMcRealmface') -Recurse -Force -ErrorAction SilentlyContinue }
"Watchy McRealmface removed" + ($(if ($Settings) { ", settings too" } else { "; settings kept in $env:APPDATA\WatchyMcRealmface" }))
