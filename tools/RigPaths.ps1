# WHERE THE GAME AND THE TEST RIGS LIVE -- one answer for every script.
#
# Dot-source it:   . "$PSScriptRoot\tools\RigPaths.ps1"   (from the repo root)
#                  . "$PSScriptRoot\RigPaths.ps1"         (from tools\)
#
# Resolution, first match wins:
#   1. rig.local.ps1 at the repo root (gitignored) -- set $env:MENACE_GAME_DIR /
#      $env:MENACE_RIG_ROOT there once and forget about it.
#   2. The environment variables MENACE_GAME_DIR and MENACE_RIG_ROOT.
#   3. The repo checked out INSIDE the game folder (<game>\_CoopModDev) -- the
#      original layout: the game is the repo's parent.
#   4. Steam's default library.
# The rigs are siblings of the game by default (<steamapps>\common\MenaceM1..M4):
# New-Rig.ps1 hardlinks the game files, and hardlinks only work on one drive.

$RepoRoot = Split-Path $PSScriptRoot -Parent
$local = Join-Path $RepoRoot "rig.local.ps1"
if (Test-Path $local) { . $local }

$GameDir = $env:MENACE_GAME_DIR
if (-not $GameDir) {
    $parent = Split-Path $RepoRoot -Parent
    if (Test-Path (Join-Path $parent "Menace.exe")) { $GameDir = $parent }
    else { $GameDir = Join-Path ${env:ProgramFiles(x86)} "Steam\steamapps\common\Menace" }
}
$RigRoot = $env:MENACE_RIG_ROOT
if (-not $RigRoot) { $RigRoot = Split-Path $GameDir -Parent }

# Rig n (1 = host, 2-4 = guests): <RigRoot>\MenaceM<n>.
function Get-RigPath([int]$n) { Join-Path $RigRoot "MenaceM$n" }

# ---- rigs keep out of the shared Saves folder (SaveGuard.cs) ----
function New-RunId { [guid]::NewGuid().ToString("N").Substring(0, 8) }

# A new run must not read the last run's log. A closing game can keep it locked a while.
function Clear-RigLog([string]$rig) {
    $log = Join-Path $rig "MelonLoader\Latest.log"
    $until = (Get-Date).AddSeconds(30)
    while (Test-Path -LiteralPath $log) {
        try { Remove-Item -LiteralPath $log -Force -ErrorAction Stop }
        catch { if ((Get-Date) -gt $until) { throw "$log is still locked after 30 s; not starting on an old log." }; Start-Sleep -Seconds 1 }
    }
}

# ---- the user's game goes first ----
# A checkout without the shared _Tools can still build; Start-RigGame refuses there.
$RigTools = Join-Path $GameDir "_Tools"
$HaveRigTools = Test-Path -LiteralPath (Join-Path $RigTools "Beside-User.ps1")
if ($HaveRigTools) { . (Join-Path $RigTools "Beside-User.ps1"); . (Join-Path $RigTools "RigGraphics\RigGraphics.ps1") }
New-Item -ItemType Directory -Force (Join-Path $RepoRoot "_runs") | Out-Null   # the watcher cannot write without it
$YieldLog = Join-Path $RepoRoot "_runs\yield-$(Get-Date -Format 'yyyy-MM-dd-HHmmss')-$PID.log"
$SteamConsole = Join-Path (Get-ItemProperty HKCU:\Software\Valve\Steam -ErrorAction SilentlyContinue).SteamPath "logs\console_log.txt"
if ($env:MENACE_STEAM_CONSOLE) { $SteamConsole = $env:MENACE_STEAM_CONSOLE }   # tools\Test-Yield.ps1 only: a stand-in
$SteamConsoleFrom = if (Test-Path -LiteralPath $SteamConsole) { (Get-Item -LiteralPath $SteamConsole).Length } else { 0 }

$YieldWhy = ""; $GuestWaitMinutes = 5

# Why this launcher must stop, or "": the user pressed Play since it began, a watcher closed a rig, or
# the user opened another game before all our rigs were up.
function Get-Yield {
    if ($YieldWhy) { return $YieldWhy }
    if (Test-Path -LiteralPath $SteamConsole) {
        $fs = [IO.File]::Open($SteamConsole, 'Open', 'Read', 'ReadWrite,Delete')
        try {
            if ($fs.Length -ge $SteamConsoleFrom) { [void]$fs.Seek($SteamConsoleFrom, 'Begin') }   # shorter = Steam began a new log
            $text = (New-Object IO.StreamReader($fs)).ReadToEnd()
        } finally { $fs.Dispose() }
        if ($text -match 'GameAction \[AppID 2432860, [^\]]*\] : LaunchApp') { return "the user pressed Play" }
    }
    if (-not (Test-Path -LiteralPath $YieldLog)) { return "" }
    $closed = Select-String -LiteralPath $YieldLog -Pattern "rig pid \d+ closed.*" | Select-Object -First 1
    if ($closed) { return $closed.Matches[0].Value }
    return ""
}
function Assert-NotYielded { $y = Get-Yield; if ($y) { throw "YIELDED: $y" } }

# Why no rig may start now, or "". Beside a game the user has open a rig may start, but only on the hidden desktop
# (hard rule, 2026-12-13): Beside-User.ps1's own Start-Process sends it there, unless rigs-visible.flag is set.
function Get-UserReason {
    $p = @(Get-UserPlaying)
    $hidden = (Get-Command Start-RigHidden -ErrorAction SilentlyContinue) -and (Get-Command Start-Process).CommandType -eq "Function"
    if ($p.Count -and (-not $hidden -or (Test-Path -LiteralPath (Join-Path $RigTools "rigs-visible.flag")))) { return "the user is playing $($p -join ', ')" }
    if (Test-Path -LiteralPath (Join-Path $RigTools "rigs-hold.flag")) { return "rigs-hold.flag is set" }
    return ""
}

# Proof that a rig we just started leaves the user's keyboard alone. Keep-RigBack writes its count only when the rig
# closes, so look for ourselves while the window appears. Took it = our rigs close and the battery stops.
Add-Type 'using System;using System.Runtime.InteropServices;public static class CoopFront{[DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();[DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);public static uint Pid(){uint p;GetWindowThreadProcessId(GetForegroundWindow(),out p);return p;}}'
function Assert-KeyboardFree([int]$RigPid, [int]$Seconds = 25) {
    if (-not @(Get-UserPlaying).Count) { return }
    $until = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $until) {
        if ([CoopFront]::Pid() -eq $RigPid) { Stop-OurRigs; throw "KEYBOARD TAKEN by rig pid $RigPid while the user plays: our rigs are closed" }
        Start-Sleep -Milliseconds 25
    }
    Write-Host "  keyboard stayed with the user for $Seconds s"
}

# Call it BEFORE a run takes its "before" picture of the shared files or sets a deadline. Waits until ALL rigs of a
# test have a place, so the host never sits there without its guest: four games in all (three while the user plays),
# and memory for all of them (Wait-BesideUser's limit for the first, 4 GB for each next one; 11 GB for a pair beside the user).
# None of our rigs runs yet, so a Play click here only means: wait. Start-RigGame still checks every single start.
function Wait-RigPlaces([int]$Need = 2, [int]$Minutes = 60) {
    if ((Get-RigPath 1).StartsWith([IO.Path]::GetTempPath())) { return }   # tools\Test-Yield.ps1's stand-ins need no room
    if (-not $HaveRigTools) { throw "NOT STARTED: $RigTools is missing" }
    Assert-NotYielded      # a click during the test before this one still stops the battery
    $until = (Get-Date).AddMinutes($Minutes); $said = ""
    while ($true) {
        $pause = 5
        $why = Get-Yield
        if ($why -eq "the user pressed Play") {
            $script:SteamConsoleFrom = (Get-Item -LiteralPath $SteamConsole).Length; $pause = 60   # their game needs a moment to appear
        }
        elseif ($why) { throw "YIELDED: $why" }
        else { $why = Get-UserReason }
        if ($why) { $until = (Get-Date).AddMinutes($Minutes) }
        else {
            # One place in the shared line for all our rigs. Waiting outside it for several free places at
            # once never ended while one-rig jobs kept taking them (2026-12-30).
            $slot = Join-SlotQueue -Mod Coop -Rig @(1..$Need | ForEach-Object { Get-RigPath $_ }) -Graphics low
            Wait-Slot $slot -Minutes $Minutes
            $why = Get-Yield
            if (-not $why) { $why = Get-UserReason }
            if (-not $why) { return }
            Leave-SlotQueue $slot      # the user came first meanwhile: give the places back and look again
            continue
        }
        $kind = $why -replace '\d+', '#'
        if ($kind -ne $said) { $said = $kind; Write-Host "$(Get-Date -Format HH:mm:ss) waiting: $why" }
        Start-Sleep -Seconds $pause
    }
}

# The guest's start while the user plays and our host already runs on low graphics. Wait-BesideUser would ask for 9 GB on top
# of what the host took; the pair's room was checked before the host started. Its other limits are kept.
function Wait-GuestPlace([string]$rig, [int]$Minutes, [int]$MinFree = 7168, [int]$MaxBusy = 70) {
    $until = (Get-Date).AddMinutes($Minutes); $said = ""
    while ($true) {
        Assert-NotYielded
        $games = @(Get-Process Menace -ErrorAction SilentlyContinue)
        if ($games | Where-Object { $_.Path -like "$rig\*" }) { throw "NOT STARTED: this rig is already running" }
        $free = Get-GpuFree; $busy = (Get-CardBusy 5).Total
        $why = Get-UserReason
        if ($why) { }
        elseif ($games.Count -ge 3) { $why = "$($games.Count) games are running" }
        elseif ($free -lt $MinFree) { $why = "$free of $MinFree MB graphics memory free for the guest" }
        elseif ($busy -lt 0) { $why = "Windows gives no number for the graphics card" }
        elseif ($busy -gt $MaxBusy) { $why = "the graphics card is $busy % busy" }
        else { Write-Host "Guest may start beside the user's game: $free MB free, card $busy % busy, $($games.Count) game(s) running."; return }
        if ((Get-Date) -gt $until) { throw "NOT STARTED: after $Minutes minutes, $why" }
        $kind = $why -replace '\d+', '#'
        if ($kind -ne $said) { $said = $kind; Write-Host "$(Get-Date -Format HH:mm:ss) guest waits: $why" }
        Start-Sleep -Seconds 5
    }
}

function Stop-OurRigs { Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[1-4]\\Menace\.exe$' } | Stop-Process -Force }

# Every rig start goes through here: it waits for a place beside the user's game, runs on the lowest
# graphics unless the arguments say -riggraphics high, keeps the windows in the background, and
# starts the watcher that closes this rig when the user presses Play.
function Start-RigGame([string]$rig, [string[]]$GameArgs = @()) {
    if (-not $HaveRigTools) { throw "NOT STARTED: $RigTools is missing, so nothing would close this rig when the user presses Play" }
    if ($GameArgs -notcontains "-riggraphics") {
        Install-RigGraphics $rig low
        # Its helper makes the window; with -screen-* the rig would write the size into the shared registry.
        $rest = for ($i = 0; $i -lt $GameArgs.Count; $i++) { if ($GameArgs[$i] -like "-screen-*") { $i++ } else { $GameArgs[$i] } }
        $GameArgs = @(Get-RigGraphicsArgs low) + @($rest | Where-Object { $_ })
    }
    $mode = $GameArgs[[array]::IndexOf($GameArgs, "-riggraphics") + 1]
    # With a rig of ours already in the battle, a long wait would only spoil the run.
    $ours = @(Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -match '\\MenaceM[1-4]\\Menace\.exe$' }).Count
    # The user opened a game between our host and its guest: no start, and no host idling for hours beside their game.
    if ($ours) {
        $until = (Get-Date).AddMinutes($GuestWaitMinutes); $said = $false
        while ($why = Get-UserReason) {
            Assert-NotYielded
            if ((Get-Date) -gt $until) {
                Stop-OurRigs
                $script:YieldWhy = "$why, $(Split-Path $rig -Leaf) could not start in $GuestWaitMinutes minutes; our rigs are closed"
                throw "YIELDED: $script:YieldWhy"
            }
            if (-not $said) { $said = $true; Write-Host "$(Get-Date -Format HH:mm:ss) $(Split-Path $rig -Leaf) waits: $why" }
            Start-Sleep -Seconds 5
        }
    }
    # tools\Test-Yield.ps1 starts small stand-ins from the temp folder: they need no room.
    if (-not $rig.StartsWith([IO.Path]::GetTempPath())) {
        try {
            if ($ours -eq 1 -and $mode -eq "low" -and @(Get-UserPlaying).Count) { Wait-GuestPlace $rig $GuestWaitMinutes }
            else { Wait-BesideUser $rig $mode -Minutes $(if ($ours) { $GuestWaitMinutes } else { 60 }) }
        }
        catch {
            if (-not $ours) { throw }
            Stop-OurRigs      # no room for the guest is not a test result
            $script:YieldWhy = "$($_.Exception.Message), $(Split-Path $rig -Leaf) could not start; our rigs are closed"
            throw "YIELDED: $script:YieldWhy"
        }
    }
    Assert-NotYielded
    $offset = if (Test-Path -LiteralPath $SteamConsole) { (Get-Item -LiteralPath $SteamConsole).Length } else { 0 }
    $p = Start-Process (Join-Path $rig "Menace.exe") -WorkingDirectory $rig -PassThru -ArgumentList $GameArgs
    Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$(Join-Path $GameDir '_Tools\Watch-YieldToMain.ps1')`"", '-RigPid', $p.Id, '-ConsoleLog', "`"$SteamConsole`"", '-StartOffset', $offset, '-Log', "`"$YieldLog`""
    # No watcher, no rig: the user's Play click would stay blocked.
    $until = (Get-Date).AddSeconds(30)
    # Read only after the file has grown: the watcher's Add-Content fails, and its line is lost,
    # while the log is open for reading (2027-01-01: 8 of 300 lines survived a polling reader).
    $seen = -1; $runs = $false
    while (-not $runs) {
        $len = if (Test-Path -LiteralPath $YieldLog) { (Get-Item -LiteralPath $YieldLog).Length } else { 0 }
        if ($len -gt 0 -and $len -ne $seen) {
            $seen = $len
            $runs = [bool](Select-String -LiteralPath $YieldLog -SimpleMatch "(pid $($p.Id)) runs" -Quiet)
            if ($runs) { break }
        }
        if ((Get-Date) -gt $until) {
            Stop-OurRigs
            Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
            throw "NO WATCHER for $rig after 30 s: our rigs are closed"
        }
        Start-Sleep -Milliseconds 500
    }
    Write-Host "  $(Split-Path $rig -Leaf) started (pid $($p.Id)), its watcher runs"
    Assert-KeyboardFree $p.Id
}

# True once this start of the rig has proven its saves go to its own folder. Callers
# must close the rigs on $false: a release or older build never proves it.
function Wait-SaveGuard([string]$rig, [string]$run, [int]$Minutes = 4) {
    $log = Join-Path $rig "MelonLoader\Latest.log"
    $exe = Join-Path $rig "Menace.exe"
    $n = 0; $gone = 0
    $until = (Get-Date).AddMinutes($Minutes)
    while ((Get-Date) -lt $until) {
        Start-Sleep -Seconds 1
        Assert-NotYielded
        if (Test-Path -LiteralPath $log) {
            $fs = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite,Delete')
            try { $text = (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
            if ($text.Contains("[SAVEGUARD] [DEVTOOLS] OK run=$run")) { return $true }
            if ($text.Contains("[SAVEGUARD] [DEVTOOLS] FAILED")) { return $false }
            # Loaded, but without the guard line a moment later: not a dev build.
            if ($text -match 'loaded\. AutoMode=') { $n++; if ($n -gt 60) { return $false } }
        }
        if (-not (Get-Process Menace -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })) { $gone++; if ($gone -gt 15) { return $false } } else { $gone = 0 }
    }
    return $false
}

# Rigs test on a campaign made on the game version they run (user rule). -Old: the
# caller wants an old save on purpose, to check that existing campaigns still load.
function Assert-CurrentSave([string]$save, [string]$rig, [switch]$Old) {
    if (-not (Test-Path -LiteralPath $save)) {
        throw "No test save $save. Make it: _Tools\TestSaveMaker\New-TestSave.ps1 -Rig $(Split-Path $rig -Leaf) -Name $([IO.Path]::GetFileNameWithoutExtension($save)) [-Stage Mid], then copy the .save AND .json to testsave\."
    }
    if ($Old) { Write-Host "Old test save on purpose: $(Split-Path $save -Leaf)" -ForegroundColor Yellow; return }
    $tool = Join-Path $GameDir "_Tools\TestSaveMaker\Test-SaveVersion.ps1"
    if (-not (Test-Path -LiteralPath $tool)) { throw "Cannot check the game version of $(Split-Path $save -Leaf): $tool is missing. -OldSave runs without the check." }
    . $tool
    Assert-TestSaveCurrent -Save $save -Rig (Split-Path $rig -Leaf)
}

# Empty a rig's own save folder (nothing else lives there).
function Clear-RigSaves([string]$rig) {
    $dir = Join-Path $rig "UserData\coop_rigsaves"
    if (Test-Path -LiteralPath $dir) { Get-ChildItem -LiteralPath $dir -File | Remove-Item -Force }
}

# A dotnet that actually has an SDK: a runtime-only dotnet on PATH cannot build.
# Tries PATH, then DOTNET_ROOT, then the per-user install (%LOCALAPPDATA%\Microsoft\dotnet).
function Get-Dotnet {
    $candidates = @()
    $onPath = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if ($onPath) { $candidates += $onPath }
    if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT "dotnet.exe") }
    $candidates += (Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe")
    foreach ($c in $candidates) {
        if (-not (Test-Path $c)) { continue }
        $sdks = & $c --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and $sdks) { return $c }
    }
    throw "No .NET SDK found (tried: $($candidates -join ', ')). Install the .NET 6+ SDK."
}
