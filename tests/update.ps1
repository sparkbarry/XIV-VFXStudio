# Self-update check: builds a small pretend install and update package, then lets the real vfx.exe and its updater script work on them.
# Needs no game, no network and no real install; everything happens in a temporary folder.
#   powershell -File tests/update.ps1 -Vfx <vfx.exe>
param([Parameter(Mandatory)][string]$Vfx)
$ErrorActionPreference = 'Stop'
$onWindows = $env:OS -eq 'Windows_NT'
$work = Join-Path ([IO.Path]::GetTempPath()) "vfx update [$([Guid]::NewGuid().ToString('N').Substring(0, 8))]" # a space and brackets, as users have
$script:failed = 0

function Assert([string]$name, [bool]$ok) {
    if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name"; $script:failed++ }
}
function Invoke-Vfx { if ($Vfx -like '*.dll') { & dotnet $Vfx @args } else { & $Vfx @args } }
function Write-Text([string]$path, [string]$text) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, $text)
}
function Read-Text([string]$path) { if ([IO.File]::Exists($path)) { [IO.File]::ReadAllText($path) } else { '(missing)' } }

function New-Case([string]$name) {
    $case = @{ Root = Join-Path $work $name }
    $case.Install = Join-Path $case.Root 'XIV-VFXStudio'
    $case.Cache = Join-Path $case.Root 'cache'
    foreach ($file in 'app/vfx.dll', 'app/stale.dll', 'runtime/core.dll', 'XIV-VFXStudio.exe', 'vfx.exe', 'plugins/README.md') {
        Write-Text (Join-Path $case.Install $file) 'old'
    }
    Write-Text (Join-Path $case.Install 'plugins/mine.txt') 'user'
    Write-Text (Join-Path $case.Install 'data/autosave/a.vfxproj') 'user'
    $payload = Join-Path $case.Root 'payload/XIV-VFXStudio'
    foreach ($file in 'app/vfx.dll', 'app/vfx.exe', 'app/added.dll', 'runtime/core.dll', 'XIV-VFXStudio.exe', 'vfx.exe', 'plugins/README.md', 'LICENSE') {
        Write-Text (Join-Path $payload $file) 'new'
    }
    $zip = Join-Path $case.Root 'XIV-VFXStudio-v99.0.0-win-x64.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $case.Root 'payload'), $zip)
    $case.Sha = "$zip.sha256"
    Write-Text $case.Sha "$((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash)  $([IO.Path]::GetFileName($zip))"
    $case.Feed = Join-Path $case.Root 'feed.json'
    Write-Text $case.Feed (ConvertTo-Json -Depth 5 @{ tag_name = 'v99.0.0'; assets = @(
        @{ name = [IO.Path]::GetFileName($zip); browser_download_url = $zip; size = 1 },
        @{ name = [IO.Path]::GetFileName($case.Sha); browser_download_url = $case.Sha; size = 1 }) })
    $case
}

function Start-Update($case) {
    $env:VFX_CONFIG_DIR = Join-Path $case.Root 'config'
    $env:VFXSTUDIO_CACHE_DIR = $case.Cache
    $env:VFXSTUDIO_UPDATE_FEED = $case.Feed
    Invoke-Vfx update --apply --target $case.Install | Out-Null
    $LASTEXITCODE
}
# The updater script is a process of its own and writes "Finished." last
function Wait-Update($case) {
    $log = Join-Path $case.Cache 'cache/xiv-vfxstudio-update.log'
    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        try { if ((Read-Text $log) -match 'Finished\.') { return } } catch {}
        Start-Sleep -Milliseconds 200
    }
    Write-Host (Read-Text $log)
    throw 'the updater script did not finish'
}
function Test-OldVersion([string]$name, $case) {
    foreach ($file in 'app/vfx.dll', 'app/stale.dll', 'runtime/core.dll', 'XIV-VFXStudio.exe', 'vfx.exe') {
        Assert "$name`: $file is the old one" ((Read-Text (Join-Path $case.Install $file)) -eq 'old')
    }
    Assert "$name`: nothing of the new version stays" (-not [IO.File]::Exists((Join-Path $case.Install 'app/added.dll')))
    Assert "$name`: the reason is kept for the next start" ([IO.File]::Exists((Join-Path $case.Cache 'cache/update-failed.txt')))
    Assert "$name`: no work folders left" (@(Get-ChildItem -LiteralPath $case.Install -Force -Filter 'update.*').Count -eq 0)
}

$saved = @{}
foreach ($name in 'VFX_CONFIG_DIR', 'VFXSTUDIO_CACHE_DIR', 'VFXSTUDIO_UPDATE_FEED') { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    Write-Host '== version order'
    $order = '0.3.5', '0.4.0-alpha', '0.4.0-beta', '0.4.0-beta.2', '0.4.0-beta.10', '0.4.0-beta.x', '0.4.0-rc.1', '0.4.0', '0.4.1', '0.10.0'
    for ($i = 1; $i -lt $order.Count; $i++) {
        Invoke-Vfx version --newer $order[$i] $order[$i - 1] | Out-Null
        $up = $LASTEXITCODE -eq 0
        Invoke-Vfx version --newer $order[$i - 1] $order[$i] | Out-Null
        Assert "$($order[$i - 1]) < $($order[$i])" ($up -and $LASTEXITCODE -eq 1)
    }
    Invoke-Vfx version --newer v0.4.0+build.7 0.4.0 | Out-Null
    Assert 'build metadata is not a newer version' ($LASTEXITCODE -eq 1)

    Write-Host '== an update'
    $case = New-Case 'good'
    Assert 'update accepted' ((Start-Update $case) -eq 0)
    Wait-Update $case
    foreach ($file in 'app/vfx.dll', 'app/added.dll', 'runtime/core.dll', 'XIV-VFXStudio.exe', 'vfx.exe', 'plugins/README.md', 'LICENSE') {
        Assert "$file is the new one" ((Read-Text (Join-Path $case.Install $file)) -eq 'new')
    }
    Assert 'old DLLs are gone' (-not [IO.File]::Exists((Join-Path $case.Install 'app/stale.dll')))
    foreach ($file in 'plugins/mine.txt', 'data/autosave/a.vfxproj') { Assert "$file is untouched" ((Read-Text (Join-Path $case.Install $file)) -eq 'user') }
    Assert 'no failure note' (-not [IO.File]::Exists((Join-Path $case.Cache 'cache/update-failed.txt')))
    Assert 'no work folders left' (@(Get-ChildItem -LiteralPath $case.Install -Force -Filter 'update.*').Count -eq 0)

    Write-Host '== a failure after app/ and runtime/ were replaced'
    $case = New-Case 'late'
    [IO.Directory]::Delete((Join-Path $case.Install 'plugins'), $true)
    Write-Text (Join-Path $case.Install 'plugins') 'a file where the package has a folder'
    Assert 'update accepted' ((Start-Update $case) -eq 0)
    Wait-Update $case
    Test-OldVersion 'late failure' $case

    if ($onWindows) {
        Write-Host '== runtime/ is in use'
        $case = New-Case 'locked'
        $held = [IO.File]::Open((Join-Path $case.Install 'runtime/core.dll'), 'Open', 'Read', 'Read')
        try {
            Assert 'update accepted' ((Start-Update $case) -eq 0)
            Wait-Update $case
        }
        finally { $held.Dispose() }
        Test-OldVersion 'runtime in use' $case
    }

    Write-Host '== a damaged download'
    $case = New-Case 'damaged'
    Write-Text $case.Sha "$('0' * 64)  XIV-VFXStudio-v99.0.0-win-x64.zip"
    Assert 'update refused' ((Start-Update $case) -ne 0)
    Assert 'the install is untouched' ((Read-Text (Join-Path $case.Install 'app/vfx.dll')) -eq 'old')
}
finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    if ([IO.Directory]::Exists($work)) { try { [IO.Directory]::Delete($work, $true) } catch { Write-Host "left behind: $work" } }
}
if ($script:failed -gt 0) { throw "$($script:failed) update check(s) failed" }
Write-Host 'UPDATE PASSED'
exit 0 # not the exit code of the refused update above
