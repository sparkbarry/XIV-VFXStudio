# Regression check: builds everything, round-trips the bundled game path lists through the parsers,
# and runs the MCP end-to-end smoke test. Needs the game install (auto-detected from XIVLauncher/XIVLauncherCN).
# Everything runs by default. -Only runs the named parts, so that they can run side by side after one build (-NoBuild):
# common_vfx common_tmb common_shpk common_uld circle pose solo ring template ai preset fields pack swap local shader model material mcp
# -Exe tests a vfx.exe that is there already, such as a release's, without building; mcp needs the sources and is left out then.
param([string[]]$Only = @(), [switch]$NoBuild, [string]$Exe = '')
$ErrorActionPreference = 'Stop'
$Only = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
$parts = 'common_vfx', 'common_tmb', 'common_shpk', 'common_uld', 'circle', 'pose', 'solo', 'ring', 'template', 'ai', 'preset', 'fields', 'pack', 'swap', 'local', 'shader', 'model', 'material', 'mcp'
foreach ($name in $Only) { if ($parts -notcontains $name) { throw "no such part: $name" } }
function Test-Part([string]$name) { $Only.Count -eq 0 -or $Only -contains $name }
$root = Split-Path $PSScriptRoot -Parent
[Console]::OutputEncoding = [Text.Encoding]::UTF8 # vfx.exe writes that
if ($Exe) {
    $vfx = (Resolve-Path $Exe).Path
    # In a release the program and its files are one folder down from the launcher
    $bin = @((Split-Path $vfx -Parent), (Join-Path (Split-Path $vfx -Parent) 'app')) | Where-Object { Test-Path (Join-Path $_ 'Files') } | Select-Object -First 1
    if (-not $bin) { throw "no Files folder beside $vfx" }
    if ($Only -contains 'mcp') { throw 'mcp needs the sources: run it without -Exe' }
}
elseif (-not $NoBuild) {
    dotnet build "$root\VfxEditor.Standalone.sln" -p:Platform=x64 -v:q -clp:NoSummary
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
}
if (-not $Exe) {
    $bin = "$root\src\VfxEditor.Cli\bin\x64\Debug\net10.0-windows"
    $vfx = "$bin\vfx.exe"
}
# Files the editor is known not to write back the same (saving them is refused); anything else that fails stops the run
$known = 'ui/uld/CardTripleTriad.uld', 'ui/uld/convertimage.uld', 'ui/uld/convertimage_gcarmy_face.uld', 'ui/uld/iconVerminion.uld', 'ui/uld/ratingviewer.uld', 'ui/uld/xbmitemdetail.uld'
foreach ($list in 'common_vfx', 'common_tmb', 'common_shpk', 'common_uld') {
    if (-not (Test-Part $list)) { continue }
    Write-Host "== round-trip $list"
    $out = & $vfx roundtrip --list "$bin\Files\$list"
    $code = $LASTEXITCODE
    $out | Select-Object -Last 6
    if (-not ($out | Select-String '^total: [1-9]')) { throw "roundtrip $list did not finish" }
    $failed = @($out | Where-Object { $_ -match '^(\S+)\s+(\S+/\S+)' -and $Matches[1] -ne 'missing' } | ForEach-Object { ($_ -split '\s+')[1] })
    $new = @($failed | Where-Object { $known -notcontains $_ })
    if ($new.Count -gt 0) { throw "roundtrip ${list}: $($new -join ', ')" }
    if ($code -ne 0 -and $failed.Count -eq 0) { throw "roundtrip $list failed" }
}
if (Test-Part 'circle') {
    Write-Host '== circle movement'
    & $vfx circle-check | Select-Object -Last 2
    if ($LASTEXITCODE -ne 0) { throw 'circle-check failed' }
}
if (Test-Part 'shader') {
    Write-Host '== sample mod with its own shaders'
    $made = Join-Path ([IO.Path]::GetTempPath()) "vfx-shader-$([Guid]::NewGuid().ToString('N')).pmp"
    try {
        $out = & $vfx shader-demo $made --check
        $code = $LASTEXITCODE
        $out | Select-Object -Last 1
        if ($code -ne 0 -or ($out | Select-String '^ERROR')) { throw 'shader-demo failed' }
    }
    finally { if (Test-Path $made) { Remove-Item $made } }
}
if (Test-Part 'pose') {
    Write-Host '== pose tools and blank files'
    $out = & $vfx pose 'chara/human/c0101/animation/a0001/bt_common/emote/joy.pap' --check
    $out | Select-Object -Last 1
    if ($out | Select-String '^FAIL') { $out | Select-String '^FAIL|^  \.'; throw 'pose tools or blank files failed' }
    if (-not ($out | Select-String '^PASS  BlankFiles')) { throw 'the pose tools check did not finish' }
    Write-Host '== pose written into a .pap'
    foreach ($pap in 'chara/human/c0101/animation/a0001/bt_common/emote/joy.pap', 'chara/human/c0101/animation/a0001/bt_common/resident/idle.pap') {
        & $vfx pose-check $pap | Select-Object -Last 1
        if ($LASTEXITCODE -ne 0) { throw "pose-check $pap failed" }
    }
}
if (Test-Part 'solo') {
    Write-Host '== solo in the preview'
    & $vfx solo-check vfx/action/mgc_stone1/eff/mgc_ston1t0h.avfx | Select-Object -Last 1
    if ($LASTEXITCODE -ne 0) { throw 'solo-check failed' }
}
if (Test-Part 'ring') {
    Write-Host '== rings and fans'
    & $vfx ring-check
    if ($LASTEXITCODE -ne 0) { throw 'ring-check failed' }
}
if (Test-Part 'template') {
    Write-Host '== effect templates'
    & $vfx template-check
    if ($LASTEXITCODE -ne 0) { throw 'template-check failed' }
}
if (Test-Part 'ai') {
    Write-Host '== what AI clients make and change'
    & $vfx ai-check
    if ($LASTEXITCODE -ne 0) { throw 'ai-check failed' }
    & $vfx ai-eval check
    if ($LASTEXITCODE -ne 0) { throw 'ai-eval check failed' }
}
if (Test-Part 'preset') {
    Write-Host '== my presets'
    & $vfx preset-check
    if ($LASTEXITCODE -ne 0) { throw 'preset-check failed' }
}
if (Test-Part 'fields') {
    Write-Host '== particle properties'
    & $vfx fields-check --list "$bin\Files\common_vfx" | Select-Object -Last 5
    if ($LASTEXITCODE -ne 0) { throw 'fields-check failed' }
}
if (Test-Part 'pack') {
    Write-Host '== mod packing'
    & $vfx pack-check
    if ($LASTEXITCODE -ne 0) { throw 'pack-check failed' }
    & $vfx slotfx-check
    if ($LASTEXITCODE -ne 0) { throw 'slotfx-check failed' }
}
if (Test-Part 'swap') {
    Write-Host '== replaced models'
    & $vfx swap-check tables,head,body,ring,weapon,minion,mount,ornament,monster 4 | Select-Object -Last 3
    if ($LASTEXITCODE -ne 0) { throw 'swap-check failed' }
}
if (Test-Part 'local') {
    Write-Host '== files of one''s own'
    & $vfx local-check body,head,ring,weapon,minion,mount 2 | Select-Object -Last 3
    if ($LASTEXITCODE -ne 0) { throw 'local-check failed' }
}
if (Test-Part 'material') {
    Write-Host '== material settings and presets'
    & $vfx material check | Select-String '^FAIL|problems$'
    if ($LASTEXITCODE -ne 0) { throw 'material check failed' }
    # The game's own packages: every constant is listed, and a material opens with them
    $out = & $vfx material 'chara/equipment/e0100/material/v0001/mt_c0101e0100_top_a.mtrl' --show all
    if ($LASTEXITCODE -ne 0 -or -not ($out | Select-String '^constants: ([1-9]\d*) of \1$')) { $out | Select-Object -First 5; throw 'a material of the game does not list its constants' }
    $out | Select-Object -First 2
}
if (Test-Part 'model') {
    Write-Host '== new models from glTF'
    & $vfx model-check --game-models
    if ($LASTEXITCODE -ne 0) { throw 'model-check failed' }
    & $vfx gear-import-check
    if ($LASTEXITCODE -ne 0) { throw 'gear-import-check failed' }
}
if ((Test-Part 'mcp') -and -not $Exe) {
    Write-Host '== MCP smoke test'
    dotnet run --project "$root\tests\VfxEditor.McpSmoke" --no-build -- $vfx
    if ($LASTEXITCODE -ne 0) { throw 'MCP smoke test failed' }
}
if ($Only.Count -eq 0) { Write-Host 'REGRESSION PASSED' } else { Write-Host "PASSED: $($Only -join ', ')" }
exit 0 # a known failure leaves its code behind
