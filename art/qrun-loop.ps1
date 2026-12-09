# qrun-loop.ps1: draw this project's jobs on the local art queue with the 4070, 6 pictures a turn, each turn its own RAM-gate job
# (like artgen-local\ninefall\artq-loop.ps1), so other sessions' jobs get in between. Stops when none of our jobs are left,
# on the STOP file, or after three failing turns.
param([string]$Batch = 'watchy')
$env:HEAVY_MARGIN_GB = '4'
$bad = 0
$Art = [IO.Path]::GetFullPath("$PSScriptRoot\..\..\artgen-local\ninefall")   # beside this repo
while (-not (Test-Path "$Art\STOP")) {
  powershell -NoProfile -ExecutionPolicy Bypass -File "$env:USERPROFILE\valheim-testbed\heavy.ps1" 9G watchy-art python -I "$PSScriptRoot\qrun.py" --max 6 --batch $Batch
  $rc = $LASTEXITCODE
  if ($rc -eq 5) { break }
  if ($rc -eq 0) { $bad = 0 } else { $bad++; if ($bad -ge 3) { "qrun-loop: three failing turns, stopping"; break } }
}
"qrun-loop: done (last exit $rc)"
