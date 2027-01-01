<# One 3-player run from start to end: launch, watch, copy the logs to _runs\3p-<time>, close our rigs.
     .\tools\Run-3P.ps1 -Scenario reload -Goal "Round 5:" [-SharedLogTest] [-ShareLogM3 ask] [-LatencyMs 150]
   Waits for its places in the slot queue. Exit 0 = goal reached, 1 = not reached, 2 = closed for the user. #>
param([string]$Scenario = "reload", [string]$Goal = "Round 5:", [int]$Minutes = 25, [switch]$SharedLogTest, [switch]$SameName,
      [string]$ShareLogM3 = "", [int]$LatencyMs = 0, [int]$JitterMs = 0, [string]$Save = "coop_mid", [string]$MustHave = "", [ValidateSet(2, 3)][int]$Players = 3)
$repo = Split-Path $PSScriptRoot
. "$PSScriptRoot\RigPaths.ps1"
$out = Join-Path $repo ("_runs\$($Players)p-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
$code = 1
$started = Get-Date
try {
    $a = @{ AutoPlay = $true; Players = $Players; Save = $Save; Scenario = $Scenario; Shots = $true; LatencyMs = $LatencyMs; JitterMs = $JitterMs; SharedLogTest = $SharedLogTest; SameName = $SameName }
    if ($ShareLogM3) { $a.ShareLogM3 = $ShareLogM3 }
    & "$repo\Launch-MelonCoopTest.ps1" @a
    $until = (Get-Date).AddMinutes($Minutes)
    $log = Join-Path (Get-RigPath 1) "MelonLoader\Latest.log"
    while ($true) {
        if (Select-String -LiteralPath $log -Pattern $Goal -Quiet -ErrorAction SilentlyContinue) { Start-Sleep 10; if ($MustHave -and -not (Select-String -LiteralPath $log -Pattern $MustHave -Quiet)) { "GOAL WITHOUT THE TEST: no line matches $MustHave"; break }; "GOAL: $Goal"; $code = 0; break }
        $up = @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[1-3]\\' }).Count
        if ($up -lt $Players) { "EXIT: only $up of our games running"; break }
        if ((Get-Date) -gt $until) { "TIME: goal not reached in $Minutes min"; break }
        Start-Sleep 5
    }
} catch { "FAILED: $($_.Exception.Message)" }
finally {
    if (Get-Yield) { $code = 2; "CLOSED FOR THE USER: $(Get-Yield)" }
    Stop-OurRigs; Start-Sleep 4
    New-Item -ItemType Directory -Force $out | Out-Null
    foreach ($i in 1..$Players) {
        $r = Get-RigPath $i
        $l = Get-Item "$r\MelonLoader\Latest.log" -ErrorAction SilentlyContinue
        if (-not $l -or $l.LastWriteTime -lt $started) { "NO RESULT: rig $i did not start, its log is older than this run"; continue }
        Copy-Item $l.FullName "$out\m$i.log" -ErrorAction SilentlyContinue
        if (Test-Path "$r\UserData\MenaceCoop_Logs") { Copy-Item "$r\UserData\MenaceCoop_Logs" "$out\shared-m$i" -Recurse -ErrorAction SilentlyContinue }
        $s = Get-ChildItem "$r\UserData\coop_shots" -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($s) { Copy-Item $s.FullName "$out\shots-m$i" -Recurse -ErrorAction SilentlyContinue }
    }
    "LOGS: $out"
}
exit $code
