# qrun-loop.ps1: draw this project's jobs on the local art queue with the 4070, 6 pictures a turn, each turn its own RAM-gate job
# (like artgen-local\ninefall\artq-loop.ps1), so other sessions' jobs get in between. Stops when none of our jobs are left,
# on the STOP file, or after three failing turns.
param([string]$Batch = 'watchy')
$env:HEAVY_MARGIN_GB = '4'
$bad = 0
while (-not (Test-Path 'C:\Users\rglmo\WubarrkCODING\artgen-local\ninefall\STOP')) {
  powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\rglmo\valheim-testbed\heavy.ps1 9G watchy-art C:\Users\rglmo\AppData\Local\Programs\Python\Python312\python.exe -I "$PSScriptRoot\qrun.py" --max 6 --batch $Batch
  $rc = $LASTEXITCODE
  if ($rc -eq 5) { break }
  if ($rc -eq 0) { $bad = 0 } else { $bad++; if ($bad -ge 3) { "qrun-loop: three failing turns, stopping"; break } }
}
"qrun-loop: done (last exit $rc)"
