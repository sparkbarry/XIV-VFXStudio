# Putting the Blender add-on in, updating it and taking it out, with a real Blender, and sending a new model from it.
# powershell -File tests/blender-addon.ps1 -Blender <blender.exe> -Vfx <vfx.exe>     (4.2 or later; needs no game)
# Blender gets a settings folder of its own for this, so yours is left alone.
param( [Parameter( Mandatory )][string]$Blender, [Parameter( Mandatory )][string]$Vfx )
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot
$work = Join-Path ([IO.Path]::GetTempPath()) "vfx addon test $PID"   # with spaces, as in "Program Files"
$env:BLENDER_USER_RESOURCES = Join-Path $work "blender"
$env:VFX_CONFIG_DIR = Join-Path $work "config"
$env:VFXSTUDIO_CACHE_DIR = Join-Path $work "cache"
New-Item -ItemType Directory -Force $env:BLENDER_USER_RESOURCES, $env:VFX_CONFIG_DIR | Out-Null
$repo = Join-Path $env:BLENDER_USER_RESOURCES "extensions/user_default"
$folder = Join-Path $repo "ffxiv_vfx"
$version = [regex]::Match( [IO.File]::ReadAllText( "$root/blender/ffxiv_vfx/blender_manifest.toml" ), '(?m)^version\s*=\s*"([^"]+)"' ).Groups[1].Value
$script:failed = 0

function Check( [string]$name, [bool]$ok, [string]$said ) {
    if( $ok ) { Write-Host "ok   $name" } else { $script:failed++; Write-Host "FAIL $name"; Write-Host $said }
}
function Native( [scriptblock]$run ) {
    # What a program writes to its error stream is not an error of this script
    $ErrorActionPreference = "Continue"
    ( & $run 2>&1 | ForEach-Object { "$_" } ) -join "`n"
}
function Addon( [string]$action ) { Native { if( $action ) { & $Vfx blender $action --blender $Blender } else { & $Vfx blender --blender $Blender } } }
function Python( [string]$code ) {
    $file = Join-Path $work "ask.py"
    [IO.File]::WriteAllText( $file, $code )
    Native { & $Blender -b --python-exit-code 5 --python $file }
}
$ask = "import bpy; p = bpy.context.preferences; print('SPLASH', p.view.show_splash, 'ADDON', 'bl_ext.user_default.ffxiv_vfx' in p.addons, 'OTHER', 'node_wrangler' in p.addons)"

try {
    $said = Addon ""
    Check "looks without changing anything" ( $LASTEXITCODE -eq 0 -and $said -match 'not installed' -and $said -match 'not there yet' -and -not ( Test-Path $folder ) ) $said

    # Settings of the user's that must stay as they are
    New-Item -ItemType Directory -Force ( Join-Path $repo "someone_else" ) | Out-Null
    Set-Content ( Join-Path $repo "someone_else/keep.txt" ) "mine"
    Python "import bpy, addon_utils; bpy.context.preferences.view.show_splash = False; addon_utils.enable('node_wrangler', default_set=True); bpy.ops.wm.save_userpref()" | Out-Null

    $said = Addon "install"
    Check "installs" ( $LASTEXITCODE -eq 0 -and $said -match "installed $([regex]::Escape( $version )) into" -and ( Test-Path "$folder/__init__.py" ) ) $said
    $different = Get-ChildItem "$root/blender/ffxiv_vfx" -File | Where-Object { $_.Extension -in ".py", ".toml" } |
        Where-Object { [IO.File]::ReadAllText( $_.FullName ).Replace( "`r`n", "`n" ) -cne [IO.File]::ReadAllText( "$folder/$($_.Name)" ).Replace( "`r`n", "`n" ) }
    Check "it is the one in blender/ffxiv_vfx" ( -not $different ) "$different differs: pack dist/ffxiv_vfx.zip again (tools/check-plugins.ps1 -PackBlender)"
    $said = Python $ask
    Check "enabled, other settings kept" ( $said -match 'SPLASH False ADDON True OTHER True' ) $said

    # An older version there: only the number differs
    $manifest = Join-Path $folder "blender_manifest.toml"
    [IO.File]::WriteAllText( $manifest, [IO.File]::ReadAllText( $manifest ).Replace( "version = `"$version`"", 'version = "1.0.0"' ) )
    [IO.File]::WriteAllText( ( Join-Path $folder "left_over.py" ), "" )
    $said = Addon ""
    Check "says that there is an update" ( $said -match "1\.0\.0, $([regex]::Escape( $version )) available" ) $said
    $said = Addon "install"
    Check "updates" ( $LASTEXITCODE -eq 0 -and $said -match "installed $([regex]::Escape( $version ))" -and -not ( Test-Path "$folder/left_over.py" ) ) $said
    $said = Python $ask
    Check "still enabled, other settings kept" ( $said -match 'SPLASH False ADDON True OTHER True' ) $said

    $open = Start-Process $Blender -ArgumentList '-b', '--factory-startup', '--python-expr', '"import time; time.sleep(60)"' -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 3
    $said = Addon "remove"
    Check "refuses while Blender is open" ( $LASTEXITCODE -ne 0 -and $said -match 'is open' -and ( Test-Path "$folder/__init__.py" ) ) $said
    Stop-Process -Id $open.Id -Force
    $open.WaitForExit()

    $said = Addon "remove"
    Check "removes" ( $LASTEXITCODE -eq 0 -and $said -match 'removed from' -and -not ( Test-Path $folder ) ) $said
    $said = Python $ask
    Check "disabled, other settings kept" ( $said -match 'SPLASH False ADDON False OTHER True' -and ( Test-Path "$repo/someone_else/keep.txt" ) ) $said

    New-Item -ItemType Directory -Force $folder | Out-Null
    Set-Content ( Join-Path $folder "notes.txt" ) "mine"
    $said = Addon "install"
    Check "leaves a folder with something else alone" ( $LASTEXITCODE -ne 0 -and ( Get-ChildItem $folder ).Name -eq "notes.txt" ) $said

    $out = Join-Path $work "models"
    New-Item -ItemType Directory -Force $out | Out-Null
    $said = Native { & $Blender -b --factory-startup --python-exit-code 5 -P "$root/blender/test_new_model.py" -- $out }
    Check "sends a new model" ( $LASTEXITCODE -eq 0 -and $said -match 'NEW MODEL OK' ) $said
    $said = Native { & $Vfx --game "$work/no-game" model build "$out/c0201e6016_top.glb" "$out/c0201e6016_top.mdl" }
    Check "and it becomes a .mdl" ( $LASTEXITCODE -eq 0 -and $said -match '1 meshes, .* 2 bones' ) $said
}
finally { Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue }
if( $script:failed ) { Write-Host "$script:failed FAILED"; exit 1 } else { Write-Host "BLENDER ADD-ON PASSED" }
