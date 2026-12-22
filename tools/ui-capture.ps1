<#
.SYNOPSIS
  Takes a picture of every workspace at set window sizes, with a settings folder of its own.
.DESCRIPTION
  Runs the desktop program's self-test (--capture) once per scene and size. Works without a game install and without a
  graphics card, so it also runs on GitHub's Windows machines (.github/workflows/ui-capture.yml).
  Scenes are in the table below: add a row for a new state of the interface. {fx} is an effect made from a template.
.EXAMPLE
  .\tools\ui-capture.ps1 -Exe src\VfxEditor.App\bin\x64\Release\net10.0-windows\XIV-VFXStudio.exe -Vfx src\VfxEditor.Cli\bin\Release\net10.0-windows\vfx.exe -Only effect
#>
param(
    [Parameter( Mandatory )] [string] $Exe,
    [Parameter( Mandatory )] [string] $Vfx,
    [string] $Out = "out/ui",
    [string[]] $Sizes = @( "1920x1080", "1366x768" ),
    [string] $Only = "",       # a part of the scene's name
    [string] $Game = "",       # a game folder; without it nothing from the game is shown
    [int] $TimeoutSeconds = 180
)
$ErrorActionPreference = "Stop"

# Name, workspace, what else is passed to the program, sizes (empty: all of them)
$scenes = @(
    @{ Name = "effect"; Workspace = 0; Args = @( "{fx}" ) }
    @{ Name = "effect-empty"; Workspace = 0 }
    @{ Name = "pose"; Workspace = 1 }
    @{ Name = "material"; Workspace = 2 }
    @{ Name = "skill"; Workspace = 3 }
    @{ Name = "pack"; Workspace = 4 }
)

$Exe = ( Resolve-Path $Exe ).Path
$Vfx = ( Resolve-Path $Vfx ).Path
$Out = ( New-Item -ItemType Directory -Force $Out ).FullName
$work = Join-Path ( [IO.Path]::GetTempPath() ) "vfxstudio-capture-$PID"
New-Item -ItemType Directory -Force $work | Out-Null
$env:VFXSTUDIO_CACHE_DIR = Join-Path $work "cache"
$env:VFXSTUDIO_NO_UPDATE_NOTICE = "1"
if( -not $Game ) { $Game = Join-Path $work "no-game" }

$effect = Join-Path $work "flames.avfx"
$env:VFX_CONFIG_DIR = Join-Path $work "cli"
& $Vfx --game $Game template flames --out $effect --overwrite | Out-Host
if( -not ( Test-Path $effect ) ) { throw "The sample effect was not made" }

$failed = @()
foreach( $scene in $scenes | Where-Object { $_.Name -like "*$Only*" } ) {
    foreach( $size in $( if( $scene.Sizes ) { $scene.Sizes } else { $Sizes } ) ) {
        $name = "$( $scene.Name )-$size"
        $config = Join-Path $work $name
        New-Item -ItemType Directory -Force $config | Out-Null
        # Separate windows would not be in the picture
        '{ "Separate": false, "LanguageChosen": true, "ShowStartPage": false }' | Set-Content ( Join-Path $config "interface.json" ) -Encoding UTF8
        $picture = Join-Path $Out "$name.png"
        Remove-Item $picture -ErrorAction SilentlyContinue
        $frames = if( $scene.Frames ) { $scene.Frames } else { 60 }
        $arguments = @( "--config", $config, "--game", $Game, "--modern", "--size", $size, "--workspace", $scene.Workspace, "--capture", $picture, "--frames", $frames )
        if( $scene.Args ) { $arguments += $scene.Args | ForEach-Object { $_.Replace( "{fx}", $effect ) } }
        $quoted = $arguments | ForEach-Object { if( "$_" -match "[\s;]" ) { "`"$_`"" } else { "$_" } }
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $run = Start-Process $Exe -ArgumentList $quoted -PassThru
        if( -not $run.WaitForExit( $TimeoutSeconds * 1000 ) ) { $run.Kill(); $run.WaitForExit() }
        if( Test-Path $picture ) { Write-Host ( "OK    {0}  {1:0.0} s" -f $name, $clock.Elapsed.TotalSeconds ) }
        else {
            Write-Host "FAIL  $name"
            $failed += $name
            foreach( $log in ( Join-Path $config "XIV-VFXStudio.log" ), ( Join-Path ( Split-Path $Exe ) "crash.log" ) ) { if( Test-Path $log ) { Get-Content $log -Tail 40 | Out-Host } }
        }
        Copy-Item ( Join-Path $config "XIV-VFXStudio.log" ) ( Join-Path $Out "$name.log" ) -ErrorAction SilentlyContinue
    }
}
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
if( $failed.Count -gt 0 ) { throw "No picture of: $( $failed -join ', ' )" }
