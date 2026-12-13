<# DOES A PLAY CLICK STOP THE TEST RUNNER? No game is started: two stand-in programs named Menace.exe in a
   temp folder, and a stand-in for Steam's console log. Run-Tests.ps1 itself runs, unchanged.
     1. Another app's launch line: both rigs and the runner must go on.
     2. MENACE's own launch line: both rigs close, the runner exits with 2 and starts nothing more.
   Exit 0 = both hold. #>
param([int]$Minutes = 6)
$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
$root = Join-Path ([IO.Path]::GetTempPath()) "coop-yield-$PID"
$src = @'
using System; using System.IO; using System.Threading;
class P { static void Main(string[] a) {
  string d = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MelonLoader"); Directory.CreateDirectory(d);
  File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "starts.txt"), "x");
  int i = Array.IndexOf(a, "-coop_run"); string run = i < 0 ? "" : a[i + 1];
  File.WriteAllText(Path.Combine(d, "Latest.log"), "[SAVEGUARD] [DEVTOOLS] OK run=" + run + "\nloaded. AutoMode=x\nargs " + string.Join(" ", a) + "\n");
  Thread.Sleep(600000); } }
'@
foreach ($n in 1, 2) {
    $r = "$root\MenaceM$n"; New-Item -ItemType Directory "$r\Mods", "$r\UserData" -Force | Out-Null
    if ($n -eq 1) { Add-Type -TypeDefinition $src -OutputAssembly "$r\Menace.exe" -OutputType WindowsApplication } else { Copy-Item "$root\MenaceM1\Menace.exe" "$r\Menace.exe" }
}
function Mine { @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" }) }
$console = "$root\console_log.txt"; "start" | Set-Content $console -Encoding ascii
$env:MENACE_RIG_ROOT = $root; $env:MENACE_STEAM_CONSOLE = $console
$ok = $false
try {
    $run = Start-Process powershell -PassThru -WindowStyle Hidden -RedirectStandardOutput "$root\out.txt" -RedirectStandardError "$root\err.txt" -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$repo\Run-Tests.ps1`"", 'smoke,pass'
    $null = $run.Handle
    $until = (Get-Date).AddMinutes($Minutes)
    while ((Mine).Count -lt 2) { if ($run.HasExited -or (Get-Date) -gt $until) { throw "the runner never had both rigs up" }; Start-Sleep 1 }
    Start-Sleep 5
    Add-Content $console "GameAction [AppID 999, ActionID 1] : LaunchApp changed task to Completed"; Start-Sleep 8
    $goesOn = (Mine).Count -eq 2 -and -not $run.HasExited
    Add-Content $console "GameAction [AppID 2432860, ActionID 2] : LaunchApp changed task to WaitingPrevProcess"; $t = Get-Date
    while ((Mine).Count -and ((Get-Date) - $t).TotalSeconds -lt 30) { Start-Sleep -Milliseconds 100 }
    $closed = ((Get-Date) - $t).TotalSeconds
    [void]$run.WaitForExit(60000); Start-Sleep 5
    $starts = @(1, 2 | ForEach-Object { (Get-Item "$root\MenaceM$_\starts.txt").Length })
    "another app's launch: rigs and runner go on = $goesOn"
    "Play click: rigs closed after {0:0.0} s, runner exited = {1} with code {2}, starts per rig = {3}, rigs running = {4}" -f $closed, $run.HasExited, $run.ExitCode, ($starts -join '/'), (Mine).Count
    $ok = $goesOn -and $closed -lt 5 -and $run.HasExited -and $run.ExitCode -eq 2 -and ($starts -join '/') -eq '1/1' -and -not (Mine).Count
} catch { "ERROR: $_" }
finally {
    if ($run -and -not $run.HasExited) { $run | Stop-Process -Force }
    Mine | Stop-Process -Force; Start-Sleep 1
    Get-Content "$root\MenaceM1\MelonLoader\Latest.log" -ErrorAction SilentlyContinue | Select-Object -Last 1
    Get-Content "$root\out.txt", "$root\err.txt" -ErrorAction SilentlyContinue | Where-Object { $_ } | Select-Object -Last 12
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
if ($ok) { "YIELD OK"; exit 0 } else { "YIELD FAILED"; exit 1 }
