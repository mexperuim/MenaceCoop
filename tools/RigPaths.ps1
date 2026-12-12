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

# Starts a rig's game. Its windows stay behind everything and the keyboard goes back
# to whoever is at the PC (user rule). Every rig start goes through here.
function Start-RigGame([string]$rig, [string[]]$GameArgs = @()) {
    $splat = @{}
    if ($GameArgs.Count -gt 0) { $splat.ArgumentList = $GameArgs }   # Start-Process refuses an empty list
    $p = Start-Process (Join-Path $rig "Menace.exe") -WorkingDirectory $rig -PassThru @splat
    $tool = Join-Path $GameDir "_Tools\Keep-RigBack.ps1"
    if (-not (Test-Path -LiteralPath $tool)) { Write-Host "No $tool -- $(Split-Path $rig -Leaf) may come to the front." -ForegroundColor Yellow; return }
    Start-Process powershell -WindowStyle Hidden -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$tool`"", '-RigPid', $p.Id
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
