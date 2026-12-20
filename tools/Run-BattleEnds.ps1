<# One run for three bugs, M1 + M2, one part after the other:
     terrain    the host opens planning, then hosts: same map on both (#103), in two biomes
     loop       three battles left in a row: no unit of an old battle keeps updating (#107, guest)
     battlesave the host resumes a saved battle from inside a running one (#107, host)
     lateorders an order that arrives after the battle ended is ignored on both sides (#105)
   Build and copy first: tools\Deploy-ToRigs.ps1 -Build
   Exit 0 = all passed, 1 = a part failed, 2 = stopped for the user, nothing more was started.
   -Only terrain,loop,battlesave,lateorders runs some parts again. #>
param([string[]]$Only = @("terrain", "loop", "battlesave", "lateorders"))
$repo = Split-Path $PSScriptRoot
$Only = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$known = "terrain", "loop", "battlesave", "lateorders"
foreach ($o in $Only) { if ($known -notcontains $o) { throw "Unknown part '$o' ($($known -join ', '))" } }
. "$PSScriptRoot\RigPaths.ps1"   # Get-Yield counts from here on
$results = @()
function Invoke-Part($file, [string[]]$a) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $file @a | Select-Object -Last 25 | Out-Host
    $LASTEXITCODE
}
function Show-Result { $script:results | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Host }
function Add-Result($name, $ok, $why) { $script:results += [pscustomobject]@{ Part = $name; Result = $(if ($ok) { "PASS" } else { "FAIL" }); Why = $why } }
function Stop-ForUser($name) { Write-Host "STOPPED in ${name}: closed for the user. Not a result." -ForegroundColor Yellow; Show-Result; exit 2 }
function Get-NewRun($filter, $since) { Get-ChildItem "$repo\_runs" -Directory -Filter $filter | Where-Object { $_.CreationTime -ge $since } | Sort-Object CreationTime | Select-Object -Last 1 }
# The verdict on a loop run, from its two logs.
function Test-LoopLogs($dir, $missions = 3) {
    $why = @()
    foreach ($m in "m1", "m2") {
        if (-not (Test-Path "$dir\$m.log")) { $why += "$m has no log"; continue }
        $t = Get-Content "$dir\$m.log" -Raw
        if ($t -notmatch '\[GAMEERR\] \[DEVTOOLS\] recording') { $why += "$m did not record the game's errors" }
        if ($t -match 'GAMEERR\].*Element\.Update') { $why += "$m has Element.Update errors" }
        if ($t -match 'MAPS DIFFER') { $why += "$m maps differ" }
        if ($m -eq "m2") {
            $n = [regex]::Matches($t, 'Old battle removed: stopped [1-9]').Count
            if ($n -lt $missions) { $why += "guest left $n of $missions battles" }
        }
    }
    $why
}

if ($Only -contains "terrain") {
    foreach ($b in "forest", "rockydesert") {
        $c = Invoke-Part "$PSScriptRoot\Check-Terrain.ps1" @("-Biome", $b)
        if (Get-Yield) { Stop-ForUser "terrain $b" }
        Add-Result "terrain $b" ($c -eq 0) $(if ($c) { "exit $c (1 = maps differ, 2 = no answer)" })
    }
}
if ($Only -contains "loop") {
    $since = Get-Date
    $c = Invoke-Part "$PSScriptRoot\Run-Slot.ps1" @("-Mode", "loop", "-Missions", "3", "-Minutes", "15")
    if ($c -eq 2) { Stop-ForUser "loop" }
    $dir = Get-NewRun "loop-*" $since
    $why = @(if ($c) { "exit $c" }; if ($dir) { Test-LoopLogs $dir.FullName } else { "no logs" })
    Add-Result "loop" ($why.Count -eq 0) ($why -join "; ")
}
foreach ($t in "battlesave", "lateorders") {
    if ($Only -notcontains $t) { continue }
    $c = Invoke-Part "$repo\Run-Tests.ps1" @($t)
    if ($c -eq 2) { Stop-ForUser $t }
    $dir = Get-NewRun "tests-*" ((Get-Date).AddMinutes(-40))
    $row = if ($dir -and (Test-Path "$($dir.FullName)\summary.txt")) { Get-Content "$($dir.FullName)\summary.txt" -Raw } else { "" }
    Add-Result $t ($row -match "(?m)^$t\s+PASS") $(if ($row -notmatch "(?m)^$t\s+PASS") { "exit $c, see $($dir.Name)" })
}
Show-Result
if (@($results | Where-Object { $_.Result -ne "PASS" }).Count) { exit 1 }
exit 0
