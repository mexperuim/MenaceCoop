<#
MenaceCoop focused tests + regression battery, driven by small LAUNCH ARGUMENTS
(MenaceCoopMelon\LaunchArgs.cs), the way the DD and OGSR co-op mods do it.

    .\Run-Tests.ps1                    # the whole battery, one test after another
    .\Run-Tests.ps1 smoke              # one test
    .\Run-Tests.ps1 rally,oci -Lag     # these, over a simulated 250+150 ms link
    .\Run-Tests.ps1 -List

Each test starts the rigs fresh (host MenaceM1, guest MenaceM2[, M3..]) with e.g.
    Menace.exe -coop_host  -coop_test rally -coop_rounds 4 ...
    Menace.exe -coop_guest -coop_test rally ...
waits on LOG STATE (every expected line seen on its machine, a failure line, the
round cap, the mission ending, or a game exiting), then kills the rigs. The
watchdog (-WatchdogMin, max 10; a long test has its own Minutes) only reports a run that never got there; it is
not a pass condition. Logs: _runs\tests-<date>\<test>\m1.log, m2.log ...
Summary: _runs\tests-<date>\summary.txt. Exit code 0 = all PASS,
2 = the user pressed Play (or needed the graphics card): both rigs are closed, nothing
more is started and the cut test is not a result.

The shared Saves folder is backed up before the battery. Afterwards only files our
games provably wrote are removed or put back (tools\Test-Saves.ps1;
DeveloperDocs/06-TESTING.md section 5).
#>
param(
    [Parameter(Position = 0)][string[]]$Tests = @(),
    [switch]$List,
    [switch]$Shots,               # pictures of every screen and round, and a ground check each round (RigShots.cs)
    [switch]$Lag,                 # 250+150 ms simulated link on every machine (dev build)
    [switch]$OldSave,             # every test on building_test (made before 0.8): do old campaigns still work?
    [int]$WatchdogMin = 10
)
$ErrorActionPreference = "Stop"
. "$PSScriptRoot\tools\RigPaths.ps1"

# ---- the battery --------------------------------------------------------------
# Scenario = -coop_test value. Host/Guest = regexes that must ALL appear in that
# machine's log. Rounds = -coop_rounds cap (the run also ends there).
$Catalog = [ordered]@{
    smoke     = @{ Scenario = "none";  Rounds = 3; Save = "coop_start"; Note = "mod loads, every patch applies, both enter the battle, round 3 on both"
                   Host = @('\[TRACE:H\] r=3'); Guest = @('\[TRACE:G\] r=3') }
    pass      = @{ Scenario = "pass";  Rounds = 4; Save = "coop_mid"; Note = "PASS TURN hands the phase over (#72)"
                   Host = @('scenario pass: round \d+,.*pressing PASS TURN', '\[TRACE:H\] r=3'); Guest = @('\[TRACE:G\] r=3') }
    rally     = @{ Scenario = "rally"; Rounds = 4; Save = "coop_mid"; Note = "a rally restores morale + AP on both (#101c)"
                   Host = @("\[RALLY\] '.*' rallied here"); Guest = @("\[RALLY\] '.*' rallied here") }
    gpanic    = @{ Scenario = "gpanic"; Rounds = 4; Save = "coop_mid"; Note = "a guest unit panics; its owner recovers it (#101)"
                   Host = @('scenario gpanic: broke seat'); Guest = @('\[TRACE:G\] r=3') }
    oci       = @{ Scenario = "oci";   Rounds = 4; Save = "coop_mid"; Note = "ship-support budget spent on one side is charged on the other (v0.8.0 ChangeRemainingUses)"
                   Host = @("scenario oci \(host\): spending", "\[OCI\] Partner spent"); Guest = @("\[OCI\] Partner spent") }
    strike    = @{ Scenario = "strike"; Rounds = 4; Save = "coop_mid"; Note = "a ship-support strike is replayed on the partner"
                   Host = @('scenario strike \(host\): after .*: uses \d+ -> \d+'); Guest = @("\[OCI\] Replayed partner's") }
    acid      = @{ Scenario = "acid";  Rounds = 4; Save = "coop_mid"; Note = "an acid spitter is spawned on both and acts (#85)"
                   Host = @("scenario acid: spawning 'enemy\.alien_acid"); Guest = @("\[SPAWNED\] enemy\.alien_acid") }
    mgburst   = @{ Scenario = "mbt,mgburst"; Rounds = 4; Save = "building_test"; Old = $true; Note = "twin-MG suppressive burst from a guest-owned tank (#90)"
                   Host = @("PERKPROBE:H\] use 'active\.mod\.twin_heavy_machinegun"); Guest = @("scenario mgburst: '.*' from our tank") }   # the tank is the guest's
    rejoin    = @{ Scenario = "rejoin"; Rounds = 6; Save = "coop_mid"; Note = "guest drops mid-battle and rejoins"; Allow = @('SYNC PAUSE')
                   Host = @('\[TRACE:H\] r=3'); Guest = @('scenario rejoin: guest RECONNECTING', "Guest caught up with the host's battle") }
    # First = a stage before the normal one: the guest starts with GuestArgs, must be
    # refused with none of Deny logged, then restarts without them and must get in.
    vermismatch = @{ Scenario = "none"; Rounds = 3; Save = "coop_start"; Note = "a guest on another game version is refused, then joins and plays once it matches"
                   First = @{ GuestArgs = @("-coop_fakever", "v0.0.1+1"); Host = @('\[VERSION\] REFUSED link', '\[VERSION\] Closed refused link'); Guest = @('\[VERSION\] BLOCKED', '\[VERSION\] Left the session')
                              Deny = @('Sync save requested', '\[PEER\] .* -> seat', '\[FILE\] Incoming', '\[TRACE:G\]') }
                   Host = @('\[TRACE:H\] r=3'); Guest = @('\[TRACE:G\] r=3') }
    # Two refusals, then both sides have AllowDifferentModVersions on (the host turns it on after
    # the second). 1: the guest judges for itself. 2: the guest allows it, the host does not.
    modmismatch = @{ Scenario = "none"; Rounds = 3; Save = "coop_start"; Note = "a guest on mod v5.4.0 is refused, and let in with a red warning once both allow it"
                   HostArgs = @("-coop_allowmodver", "2")
                   First = @(
                       @{ GuestArgs = @("-coop_fakemodver", "5.4.0"); Host = @('\[VERSION\] REFUSED link .*M2-guest must update', '\[VERSION\] Closed refused link'); Guest = @('\[VERSION\] BLOCKED: .*YOU must update the co-op mod to 5\.4\.1', '\[VERSION\] Left the session')
                          Deny = @('Sync save requested', '\[PEER\] .* -> seat', '\[FILE\] Incoming', '\[TRACE:G\]') },
                       @{ GuestArgs = @("-coop_fakemodver", "5.4.0", "-coop_allowmodver", "0"); Host = @('(?s)\[VERSION\] REFUSED link.*\[VERSION\] REFUSED link', 'AllowDifferentModVersions turned ON'); Guest = @('\[VERSION\] REFUSED BY HOST: .*YOU must update', '\[VERSION\] Left the session')
                          Deny = @('\[PEER\] .* -> seat', '\[FILE\] Incoming', '\[TRACE:G\]') })
                   GuestArgs = @("-coop_fakemodver", "5.4.0", "-coop_allowmodver", "0")
                   Host = @('let in by the setting', '\[NET\] Mod version mismatch: partner 5\.4\.0', '\[TRACE:H\] r=3'); Guest = @('let in by the setting', '\[NET\] Mod version mismatch: partner .*, you 5\.4\.0', '\[TRACE:G\] r=3') }
    # GuestAfter = start the guest only when the host's log shows this. NoBattleSave = the
    # normal battle-start exchange does not happen here. Fail = extra failure lines.
    alonehost = @{ Scenario = "none"; Rounds = 12; Save = "coop_mid"; Note = "the host starts a battle alone while hosting; the guest joins it and has the same map"
                   HostArgs = @("-coop_alone", "hosting"); GuestAfter = 'Host battle started with nobody connected'; NoBattleSave = $true; Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', ' [1-9]\d* matched without id')
                   Host = @('recording its entry', 'Hosting alone: \d+ unit'); Guest = @("Guest caught up with the host's battle", 'Map fingerprints MATCH') }
    destroyobj = @{ Scenario = "destroyobj"; Rounds = 5; Save = "coop_start"; Note = "every target of a destroy objective goes down as a host kill the guest saw: all counted once, completed on both (#76)"
                   Host = @('scenario destroyobj: objective #\d+ is [1-9]\d*/0 Completed'); Guest = @('asking the host to destroy', 'scenario destroyobj: objective #\d+ is [1-9]\d*/0 Completed') }
    # The original #71 report: trucks drove and unloaded before the join, and the fight goes on after it.
    alonetrucks = @{ Scenario = "trucks"; Rounds = 8; Save = "coop_start"; Note = "a player joins after enemy trucks have driven and unloaded; every crew is the same unit on both"
                   HostArgs = @("-coop_alone", "hosting"); GuestAfter = "(?s)(?:Journaled unload: 'enemy\..*?){5}"; NoBattleSave = $true; Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', ' [1-9]\d* matched without id', 'Could not determine target pos')
                   Host = @('Hosting alone: \d+ unit', '\[TRACE:H\] r=6'); Guest = @("Guest caught up with the host's battle", '\[TRACE:G\] r=6') }
    # A saved battle is resumed after enemy trucks have unloaded: every crew is the same unit on both (#71).
    battlesave = @{ Scenario = "battlesave,trucks"; Rounds = 7; Minutes = 14; Save = "coop_start"; Note = "save a battle in round 3, resume it, the guest is brought in again"
                   Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', ' [1-9]\d* matched without id', 'Shared ids after catch-up:.* [1-9]\d* (only|without)', 'unresolvable', 'Could not determine target pos', 'GAMEERR\].*Element\.Update')
                   # The host loads out of a running battle here: its old units must stop too (#107).
                   Host = @('scenario battlesave: saved at round \d+: ok', 'scenario battlesave: resuming at round \d+: started', 'Old battle removed: stopped [1-9]', 'Host resumed after .*caught up and ready', '\[TRACE:H\] r=6'); Guest = @("Guest caught up with the host's battle", 'Shared ids after catch-up', '\[TRACE:G\] r=6') }
    # Each side gets an order after its own battle has ended (#105). RunOn: the host's result screen is not the end of the run.
    lateorders = @{ Scenario = "lateorders"; Rounds = 12; Minutes = 10; Save = "coop_mid"; RunOn = $true; Note = "an order that arrives after the battle ended is ignored, on the guest and on the host"
                   Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', 'GAMEERR\] #\d+ Exception: NullReference', 'scenario lateorders: FAILED')
                   Host = @('\[SYNC\] Late (skill|move) .* ignored', 'scenario lateorders: nothing more to come on the host'); Guest = @('\[SYNC\] Late skill .* ignored', 'scenario lateorders: nothing more to come on the guest') }
    # The same with a ship ability still on its way at the save (#36).
    battlesaveoci = @{ Scenario = "battlesave,ocimix"; Rounds = 7; Save = "coop_mid"; Note = "a ship ability on its way survives saving and resuming"
                   Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', ' [1-9]\d* matched without id', 'Shared ids after catch-up:.* [1-9]\d* (only|without)', 'unresolvable', 'could not be scheduled on this board', 'Rebuilding pending .* threw')
                   Host = @('scenario battlesave: saved at round \d+: ok', '\[OCI\] Pending abilities rebuilt', '(?s)Host resumed after .*\[TRACE:H\] r=6')
                   # An enemy that came in round 2 or 3 must still get its orders on the guest after the resume (#113).
                   Guest = @('\[OCI\] Pending abilities rebuilt', '(?s)Shared ids after catch-up.*First order for a late arrival found its unit: [^\n]*enemy\.', '(?s)Shared ids after catch-up.*\[TRACE:G\] r=6') }
    # The joiner's enemy crews are first put in the wrong buildings; the restore must move them (#71).
    wrongbuilding = @{ Scenario = "wrongbuilding"; Rounds = 12; Save = "coop_mid"; Note = "a joiner whose enemy crews sit in the wrong buildings gets the host's"
                   HostArgs = @("-coop_alone", "hosting"); GuestAfter = 'Host battle started with nobody connected'; NoBattleSave = $true; Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', ' [1-9]\d* matched without id', 'Could not determine target pos')
                   Host = @('Hosting alone: \d+ unit'); Guest = @("(?s)aboard something else on the host [^\n]*taken out.*boarding 'structure at [^\n]*accepted", "Guest caught up with the host's battle") }
    # Every squad of one player runs away: the turn must end by itself, no hourglass (#81).
    allrout = @{ Scenario = "allrout"; Rounds = 6; Save = "coop_mid"; Note = "all squads of the host (round 2), then of the guest (round 4) flee: the battle goes on"
                   Host = @('scenario allrout: [1-9]\d* of our', '\[TRACE:H\] r=6'); Guest = @('scenario allrout: [1-9]\d* of our', '\[TRACE:G\] r=6') }
    # A player joins after whole ground features were flattened (#102; staged, no vehicle needed).
    alonecrush = @{ Scenario = "crush"; Rounds = 12; Save = "coop_mid"; Note = "a player joins after the enemy has crushed ground features: they are gone there too"
                   HostArgs = @("-coop_alone", "hosting"); GuestAfter = 'scenario crush: [1-9]\d* ground'; NoBattleSave = $true; Allow = @('SYNC PAUSE'); Fail = @('MAPS DIFFER', ' [1-9]\d* matched without id')
                   Host = @('Ground feature removed at'); Guest = @('and [1-9]\d* ground feature', "Guest caught up with the host's battle", 'Map fingerprints MATCH') }
    # Enemy autocannons hit a squad: the relayed shrapnel effect must not hurt it twice (#110).
    shrapnel  = @{ Scenario = "none"; Rounds = 8; Save = "coop_mid"; Note = "a squad hit by shrapnel loses the same soldiers on both"
                   Fail = @("ROSTER DIFFERS 'player_squad", "DEATH .* by 'shrapnel.*remote=True")
                   Host = @("\[EFX\] 'shrapnel.*' added to 'player_squad.*here -> partner"); Guest = @("swallowed a relayed effect's own damage -\d+ on player_squad") }
    alonelater = @{ Scenario = "none"; Rounds = 12; Save = "coop_mid"; Note = "the host starts a battle with co-op off and hosts during it: both are told it cannot be joined"
                   HostArgs = @("-coop_alone", "later"); GuestAfter = 'hosting started in a battle begun alone'; NoBattleSave = $true; Fail = @('MAPS DIFFER')
                   Host = @('Partner joined during a battle the host started alone'); Guest = @('Host notice: The host is in a battle that started before') }
    # Solo = M1 only, co-op off. Is an error in the game's red window ours or the game's own?
    solosound = @{ Scenario = "none"; Rounds = 2; Save = "coop_mid"; Solo = $true; NoBattleSave = $true; Note = "control: co-op off, sound on, a battle left in round 3"
                   HostArgs = @("-coop_alone", "solo", "-coop_sound"); Host = @('ResultNext worked'); Guest = @() }
    solomuted = @{ Scenario = "none"; Rounds = 2; Save = "coop_mid"; Solo = $true; NoBattleSave = $true; Note = "control: co-op off, muted like every rig, a battle left in round 3"
                   HostArgs = @("-coop_alone", "solo"); Host = @('ResultNext worked'); Guest = @() }
    structure = @{ Scenario = "structure"; Rounds = 4; Save = "coop_mid"; Note = "a structure destroyed on the host also goes on the guest, and the maps still match afterwards"; Fail = @('MAPS DIFFER')
                   Host = @("\[STRUCT\] '.*' at .* destroyed here -- relayed", '\[TRACE:H\] r=3'); Guest = @("(?s)\[STRUCT\] '.*' at [^\n]* destroyed \(partner's shot\).*Map fingerprints MATCH", '\[TRACE:G\] r=3') }
    verunknown = @{ Scenario = "none"; Rounds = 3; Save = "coop_start"; Note = "a guest whose game version cannot be read is NOT refused"
                   GuestArgs = @("-coop_fakever", "unknown"); Host = @('\[VERSION\] Cannot compare', '\[TRACE:H\] r=3'); Guest = @('\[TRACE:G\] r=3') }
}
# Seen anywhere = FAIL, whatever else happened.
$FailPatterns = @(
    'MissingMethodException', 'Method not found', 'MissingFieldException', 'TypeLoadException', 'EntryPointNotFound',
    'mbt: no vehicle leader', 'NOT APPLIED', 'DID NOT APPLY', 'patch report could not complete', '\[TICK\] ', 'SYNC PAUSE', 'never resolved'
)
# The run is over (judge it now) once any of these appear on the host.
$EndPatterns = @('Mission finished', 'abandoning it so the run can move on')   # not just 'abandon': a resume logs abandoned trucks

if ($List) {
    $Catalog.GetEnumerator() | ForEach-Object { "{0,-9} {1}" -f $_.Key, $_.Value.Note }
    return
}
if ($Tests.Count -eq 0) { $Tests = @($Catalog.Keys) }
$Tests = @($Tests | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
foreach ($t in $Tests) { if (-not $Catalog.Contains($t)) { throw "Unknown test '$t' (-List shows them)" } }
$WatchdogMin = [Math]::Min($WatchdogMin, 10)

# ---- preflight ------------------------------------------------------------------
$rigs = @(1, 2) | ForEach-Object { Get-RigPath $_ }
foreach ($r in $rigs) { if (-not (Test-Path "$r\Menace.exe")) { throw "No rig at $r (tools\New-Rig.ps1)" } }
if ($OldSave) { foreach ($t in $Tests) { $Catalog[$t].Save = "building_test" } }
foreach ($s in @($Tests | ForEach-Object { $Catalog[$_].Save } | Select-Object -Unique)) {
    # Old = the test needs a crew no current save has: mgburst needs a vehicle leader.
    Assert-CurrentSave (Join-Path $PSScriptRoot "testsave\$s.save") $rigs[0] -Old:($OldSave -or @($Tests | Where-Object { $Catalog[$_].Save -eq $s -and $Catalog[$_].Old }).Count -gt 0)
}
if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { throw "Steam is not running -- no mods would load." }
$coopPort = 27555
$reserved = @(netsh int ipv4 show excludedportrange protocol=tcp |
    ForEach-Object { if ($_ -match '^\s*(\d+)\s+(\d+)') { ,@([int]$Matches[1], [int]$Matches[2]) } })
while ($reserved | Where-Object { $coopPort -ge $_[0] -and $coopPort -le $_[1] }) { $coopPort++ }

$stamp = Get-Date -Format "yyyy-MM-dd-HHmmss"
& (Join-Path $PSScriptRoot "tools/Test-Saves.ps1") -Backup | Out-Host
$saveBackup = (Get-ChildItem (Join-Path $PSScriptRoot "_SaveBackups") -Directory -Filter "pre-run-*" | Sort-Object Name | Select-Object -Last 1).FullName
$outRoot = Join-Path $PSScriptRoot "_runs\tests-$stamp"
New-Item -ItemType Directory -Force $outRoot | Out-Null

function Stop-Rigs { Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[1-4]\\Menace\.exe$' } | Stop-Process -Force; Start-Sleep 2 }
function Read-Log($p) {
    if (-not (Test-Path $p)) { return "" }
    $fs = [IO.File]::Open($p, 'Open', 'Read', 'ReadWrite')
    try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
}
# Name + hash of every shared file a rig could change, to see what a run did to them.
function Get-SavesState {
    $h = @{}
    $shared = "$env:USERPROFILE\AppData\LocalLow\Overhype Studios\Menace"
    foreach ($f in @(Get-ChildItem -LiteralPath "$shared\Saves" -File) + @(Get-Item -LiteralPath "$shared\settings.cfg" -ErrorAction SilentlyContinue)) {
        $h[$f.Name] = try { (Get-FileHash -LiteralPath $f.FullName -ErrorAction Stop).Hash } catch { "in use" }
    }
    $h
}
function Start-Rig($rig, [string[]]$a) {
    Start-RigGame $rig (@(Get-RigGraphicsArgs low) + $a)
}
function Wait-Ready($rig) {
    $log = Join-Path $rig "MelonLoader\Latest.log"
    $until = (Get-Date).AddMinutes(5)
    while ((Get-Date) -lt $until) { Assert-NotYielded; if ((Read-Log $log) -match 'loaded\. AutoMode=') { return $true }; Start-Sleep 2 }
    return $false
}

# ---- run ------------------------------------------------------------------------
$results = @(); $abort = $false; $yielded = ""
foreach ($r in $rigs) { Install-RigGraphics $r low }
try {
foreach ($name in $Tests) {
    $t = $Catalog[$name]
    Write-Host "`n=== $name : $($t.Note)" -ForegroundColor Cyan
    Stop-Rigs
    Wait-RigPlaces $(if ($t.Solo) { 1 } else { 2 })
    # In the rigs' own UserData, never the Saves folder every MENACE shares.
    foreach ($r in $rigs) { Copy-Item (Join-Path $PSScriptRoot "testsave\$($t.Save).save") (Join-Path $r "UserData\coop_test.save") -Force }
    foreach ($r in $rigs) { Clear-RigLog $r }

    $common = @("-coop_test", $t.Scenario, "-coop_rounds", "$($t.Rounds)", "-coop_players", "2",
                "-coop_port", "$coopPort", "-coop_password", "rig-test-password")
    if ($Shots) { $common += "-coop_shots" }
    if ($Lag) { $common += @("-coop_lag", "250,150") }
    $wantH = @($t.Host); $wantG = @($t.Guest)
    # Each rig has its own save folder (SaveGuard.cs), so the mission autosave must be
    # made there and the guest must really receive it: "already identical" proves nothing.
    foreach ($r in $rigs) { Clear-RigSaves $r }
    $wantH += @('\[SAVEFILE\] wrote auto_')
    if (-not $t.NoBattleSave) { $wantH += @('\[SESSION\] Battle save ') }
    if (-not $t.NoBattleSave) { $wantG += @('\[FILE\] Wrote .*MenaceM2.*coop_rigsaves.*auto_.*\.save') }
    $noGuard = "did not prove it saves to its own folder (a dev build is needed) -- all rigs closed, battery stopped"
    $savesBefore = Get-SavesState
    $verdict = $null; $why = @(); $run = New-RunId
    Start-Rig $rigs[0] (@("-coop_host", "-coop_name", "M1-host", "-coop_run", $run) + $common + @($t.HostArgs | Where-Object { $_ }))
    if (-not (Wait-SaveGuard $rigs[0] $run)) { Stop-Rigs; $abort = $true; $verdict = "FAIL"; $why += "host $noGuard" }
    elseif (-not (Wait-Ready $rigs[0])) { $verdict = "FAIL"; $why += "host mod never reported loaded" }
    else {
        $guest = @("-coop_guest", "127.0.0.1", "-coop_name", "M2-guest") + $common
        $stage = 0
        foreach ($f in @($t.First | Where-Object { $_ })) {
            if ($verdict) { break }
            $stage++
            $run = New-RunId
            Start-Rig $rigs[1] ($guest + $f.GuestArgs + @("-coop_run", $run))
            if (-not (Wait-SaveGuard $rigs[1] $run)) { Stop-Rigs; $abort = $true; $verdict = "FAIL"; $why += "guest $noGuard" }
            $until = (Get-Date).AddMinutes(5); $ok = $false
            while (-not $abort -and -not $ok -and (Get-Date) -lt $until) {
                Start-Sleep 3; Assert-NotYielded
                $hl = Read-Log (Join-Path $rigs[0] "MelonLoader\Latest.log"); $gl = Read-Log (Join-Path $rigs[1] "MelonLoader\Latest.log")
                $ok = @($f.Host | Where-Object { $hl -notmatch $_ }).Count -eq 0 -and @($f.Guest | Where-Object { $gl -notmatch $_ }).Count -eq 0
            }
            if ($ok) { Start-Sleep 20; $hl = Read-Log (Join-Path $rigs[0] "MelonLoader\Latest.log"); $gl = Read-Log (Join-Path $rigs[1] "MelonLoader\Latest.log") }   # still quiet after it?
            $denied = @($f.Deny | Where-Object { $hl -match $_ -or $gl -match $_ })
            if ($abort) { }
            elseif (-not $ok) { $verdict = "FAIL"; $why += "refusal stage ${stage}: expected lines never appeared" }
            elseif ($denied.Count -gt 0) { $verdict = "FAIL"; $why += "refusal stage $stage logged what it must not: $($denied -join ' | ')" }
            $stageDir = Join-Path $outRoot $name; New-Item -ItemType Directory -Force $stageDir | Out-Null
            $gl | Set-Content (Join-Path $stageDir "m2-first$stage.log") -Encoding utf8
            Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM2\\Menace\.exe$' } | Stop-Process -Force
            Start-Sleep 3
            Clear-RigLog $rigs[1]
        }
        if (-not $verdict -and $t.GuestAfter) {
            $until = (Get-Date).AddMinutes(5)
            while ((Read-Log (Join-Path $rigs[0] "MelonLoader\Latest.log")) -notmatch $t.GuestAfter) {
                if ((Get-Date) -gt $until) { $verdict = "FAIL"; $why += "host never logged: $($t.GuestAfter)"; break }
                Start-Sleep 2; Assert-NotYielded
            }
        }
        if (-not $verdict -and -not $t.Solo) {
            if ($t.GuestArgs) { $guest += $t.GuestArgs }
            $run = New-RunId
            Start-Rig $rigs[1] ($guest + @("-coop_run", $run))
            if (-not (Wait-SaveGuard $rigs[1] $run)) { Stop-Rigs; $abort = $true; $verdict = "FAIL"; $why += "guest $noGuard" }
            elseif (-not (Wait-Ready $rigs[1])) { $verdict = "FAIL"; $why += "guest mod never reported loaded" }
        }
    }

    $limit = if ($t.Minutes) { $t.Minutes } else { $WatchdogMin }
    $start = Get-Date
    while (-not $verdict) {
        Start-Sleep 3; Assert-NotYielded
        $hl = Read-Log (Join-Path $rigs[0] "MelonLoader\Latest.log")
        $gl = Read-Log (Join-Path $rigs[1] "MelonLoader\Latest.log")
        $bad = @($FailPatterns + @($t.Fail | Where-Object { $_ }) | Where-Object { $t.Allow -notcontains $_ } | Where-Object { $hl -match $_ -or $gl -match $_ })
        $missH = @($wantH | Where-Object { $hl -notmatch $_ })
        $missG = @($wantG | Where-Object { $gl -notmatch $_ })
        $round = 0; foreach ($m in [regex]::Matches($hl, '\[TRACE:H\] r=(\d+)')) { $round = [Math]::Max($round, [int]$m.Groups[1].Value) }
        $alive = @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[12]\\' }).Count
        $need = if ($t.Solo) { 1 } else { 2 }
        $over = (-not $t.Solo -and (($round -gt $t.Rounds) -or (-not $t.RunOn -and @($EndPatterns | Where-Object { $hl -match $_ }).Count))) -or ($alive -lt $need)
        if ($alive -lt $need) { Start-Sleep 2; Assert-NotYielded }   # closed for the user, or did it crash?
        if ($bad.Count -gt 0) { $verdict = "FAIL"; $why += "failure line(s): $($bad -join ' | ')" }
        elseif ($missH.Count + $missG.Count -eq 0) { $verdict = "PASS" }
        elseif ($over -or ((Get-Date) - $start).TotalMinutes -gt $limit) {
            $verdict = "FAIL"
            if ($alive -lt $need) { $why += "a game exited" }
            elseif (-not $over) { $why += "watchdog: nothing decided in $limit min (round $round)" }
            else { $why += "run ended at round $round" }
            if ($missH) { $why += "host never logged: $($missH -join ' | ')" }
            if ($missG) { $why += "guest never logged: $($missG -join ' | ')" }
        }
    }
    if ($hl -notmatch '\[PATCHES\] OK: all' -and $verdict -eq "PASS") { $verdict = "FAIL"; $why += "host has no [PATCHES] OK line" }
    if (-not $t.Solo -and $gl -notmatch '\[PATCHES\] OK: all' -and $verdict -eq "PASS") { $verdict = "FAIL"; $why += "guest has no [PATCHES] OK line" }

    $dir = Join-Path $outRoot $name; New-Item -ItemType Directory -Force $dir | Out-Null
    Stop-Rigs
    Copy-Item (Join-Path $rigs[0] "MelonLoader\Latest.log") "$dir\m1.log" -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $rigs[1] "MelonLoader\Latest.log") "$dir\m2.log" -ErrorAction SilentlyContinue
    $secs = [int]((Get-Date) - $start).TotalSeconds
    # Nothing of ours may reach the shared files, and nothing there may disappear.
    $savesAfter = Get-SavesState
    $changed = @(@($savesBefore.Keys) + @($savesAfter.Keys) | Sort-Object -Unique | Where-Object { $savesBefore[$_] -ne $savesAfter[$_] })
    # The user may be playing and saving meanwhile. Then only what our logs say we wrote or deleted counts as ours.
    if ($changed.Count -gt 0 -and @(Get-UserGame).Count) {
        $said = "$hl`n$gl"
        $ours = @($changed | Where-Object { ($savesAfter[$_] -and $said -match "sha256=$($savesAfter[$_])") -or (-not $savesAfter[$_] -and $said -match "\[SAVEFILE\] deleted $([regex]::Escape($_))") })
        Write-Host "  shared files changed while the user plays, not by us: $(@($changed | Where-Object { $ours -notcontains $_ }) -join ', ')" -ForegroundColor DarkYellow
        $changed = $ours
    }
    if ($changed.Count -gt 0) { $abort = $true; $verdict = "FAIL"; $why += "SHARED FILES CHANGED (save guard bypassed, or another MENACE wrote them): $($changed -join ', ')" }
    elseif (-not $abort) { Write-Host "  shared files unchanged: $($savesBefore.Count) files" -ForegroundColor DarkGray }
    if ($verdict -eq "PASS" -and -not (Test-Path (Join-Path $rigs[0] "UserData\coop_rigsaves\latest.save"))) { $verdict = "FAIL"; $why += "no latest.save in the host's own folder: where did it go?" }
    $results += [pscustomobject]@{ Test = $name; Result = $verdict; Seconds = $secs; Why = ($why -join '; ') }
    Write-Host ("{0} {1} ({2}s) {3}" -f $verdict, $name, $secs, ($why -join '; ')) -ForegroundColor $(if ($verdict -eq "PASS") { "Green" } else { "Red" })
    if ($abort) { break }
}
} catch {
    $yielded = Get-Yield
    if (-not $yielded) { throw }
} finally {
    Stop-Rigs
    foreach ($r in $rigs) { Install-RigGraphics $r off }
}
if ($yielded) {
    # The user's game may be starting: leave the shared folder alone.
    Write-Host "YIELDED: $yielded. Test '$name' was cut and is not a result; nothing more is started. Run these again later: $(@($Tests | Where-Object { @($results.Test) -notcontains $_ }) -join ',')" -ForegroundColor Yellow
    $results | Format-Table -AutoSize -Wrap | Out-String -Width 220 | Write-Host
    Write-Host "Logs: $outRoot"
    exit 2
}

# ---- clean up saves + summary ------------------------------------------------------
# Only what these runs' logs prove our games wrote (Test-Saves.ps1 explains).
# Stopped early? tools\Test-Saves.ps1 -Restore does the same from the rigs' logs.
& (Join-Path $PSScriptRoot "tools/Test-Saves.ps1") -Restore -From $saveBackup -Logs $outRoot | Out-Host
$summary = $results | Format-Table -AutoSize -Wrap | Out-String -Width 220
$summary | Set-Content (Join-Path $outRoot "summary.txt") -Encoding utf8
Write-Host $summary
Write-Host "Logs: $outRoot"
if (@($results | Where-Object { $_.Result -ne "PASS" }).Count -gt 0) { exit 1 } else { exit 0 }
