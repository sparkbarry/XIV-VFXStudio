# Are the plugin packages in dist/ (shipped with every release) the ones the source describes?
#   dist/VfxStudio.zip   the Dalamud plugin: `dotnet build bridge/VfxStudio -c Release`, or the "Game plugin" workflow's artifact
#   dist/ffxiv_vfx.zip   the Blender extension: remade here with -PackBlender
param([switch]$PackBlender)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$blender = Join-Path $root 'blender/ffxiv_vfx'
$blenderZip = Join-Path $root 'dist/ffxiv_vfx.zip'
$gameZip = Join-Path $root 'dist/VfxStudio.zip'

function Read-Entry([string]$zipPath, [string]$name) {
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entry = $zip.GetEntry($name)
        if (-not $entry) { return $null }
        $reader = New-Object IO.StreamReader($entry.Open())
        try { return $reader.ReadToEnd().Replace("`r`n", "`n") } finally { $reader.Dispose() }
    }
    finally { $zip.Dispose() }
}

$sources = @(Get-ChildItem -LiteralPath $blender -File | Where-Object { $_.Extension -in '.py', '.toml' })
if ($PackBlender) {
    if (Test-Path $blenderZip) { Remove-Item $blenderZip }
    $zip = [IO.Compression.ZipFile]::Open($blenderZip, 'Create')
    try { foreach ($file in $sources) { [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, $file.Name) | Out-Null } }
    finally { $zip.Dispose() }
}

$problems = @()
foreach ($file in $sources) {
    if ((Read-Entry $blenderZip $file.Name) -cne [IO.File]::ReadAllText($file.FullName).Replace("`r`n", "`n")) {
        $problems += "dist/ffxiv_vfx.zip: $($file.Name) is not the one in blender/ffxiv_vfx (run tools/check-plugins.ps1 -PackBlender)"
    }
}
[xml]$project = Get-Content (Join-Path $root 'bridge/VfxStudio/VfxStudio.csproj')
$wanted = @($project.Project.PropertyGroup.Version | Where-Object { $_ })[0]
$packed = (Read-Entry $gameZip 'VfxStudio.json' | ConvertFrom-Json).AssemblyVersion
if ($packed -ne $wanted) { $problems += "dist/VfxStudio.zip is $packed, the source is $wanted (build bridge/VfxStudio and copy its latest.zip there)" }

if ($problems.Count -gt 0) { throw ($problems -join "`n") }
Write-Host "Plugin packages match their source (game plugin $packed)"
