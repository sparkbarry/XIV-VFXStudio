# Downloads Dalamud's published files, which bridge/VfxStudio is compiled against (they are not shipped), into a folder of their own.
#   $env:DALAMUD_HOME = .\tools\get-dalamud.ps1 -Build cn
# cn is the Chinese client's build, global the original one. The release uses cn: its version is never ahead of the other,
# and a plugin compiled against the older of the two loads in both.
param([ValidateSet('cn', 'global')][string]$Build = 'cn', [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) "dalamud-$Build"))
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (Test-Path $OutDir) { throw "$OutDir already exists; choose another -OutDir" }
$url = 'https://goatcorp.github.io/dalamud-distrib/latest.zip'
if ($Build -eq 'cn') { $url = (Invoke-RestMethod 'https://aonyx.ffxiv.wang/Dalamud/Release/VersionInfo?track=release').downloadUrl }
$file = "$OutDir$([IO.Path]::GetExtension($url))"
Invoke-WebRequest $url -OutFile $file -UseBasicParsing
# The Chinese build names its file after its SHA-256
if ($url -match '\.([0-9a-f]{64})\.' -and (Get-FileHash $file -Algorithm SHA256).Hash -ne $Matches[1]) { throw "Dalamud download is damaged: $url" }
& 7z x $file "-o$OutDir" -y | Out-Null
if ($LASTEXITCODE -ne 0) { throw "Could not unpack $file" }
$dll = Get-ChildItem $OutDir -Recurse -Filter Dalamud.dll | Select-Object -First 1
if (-not $dll) { throw "No Dalamud.dll in $url" }
Write-Host "Dalamud ($Build) $($dll.VersionInfo.FileVersion)"
"$($dll.DirectoryName)\"
