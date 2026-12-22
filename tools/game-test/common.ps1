# make.ps1 和 check.ps1 共用：找到要测的 XIV-VFXStudio，决定测试文件夹放哪。

# The two programs: in an unpacked release they lie together, in the sources each has its own folder
function Find-Release([string]$folder) {
    if ($folder -and (Test-Path (Join-Path $folder 'vfx.exe')) -and (Test-Path (Join-Path $folder 'XIV-VFXStudio.exe'))) {
        return @{ Cli = (Join-Path $folder 'vfx.exe'); App = (Join-Path $folder 'XIV-VFXStudio.exe') }
    }
}
# The unpacked release named, or the one these scripts lie in, or else what the sources around them build
function Find-Studio([string]$Studio) {
    $programs = $null
    if ($Studio) {
        $programs = Find-Release (Resolve-Path $Studio).Path
        if (-not $programs) { throw "这个文件夹里没有 vfx.exe 和 XIV-VFXStudio.exe：$Studio" }
    }
    $near = $PSScriptRoot
    while (-not $programs -and $near) {
        $programs = Find-Release $near
        $near = Split-Path $near -Parent
    }
    if (-not $programs) {
        $root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
        if (-not (Test-Path (Join-Path $root 'VfxEditor.Standalone.sln'))) { throw '附近没有找到 XIV-VFXStudio。请加上 -Studio <解压好的文件夹>' }
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw '从源码生成要先装 .NET 10 SDK；或者加上 -Studio <解压好的 XIV-VFXStudio 文件夹>' }
        Write-Host '正在编译…'
        foreach ($project in 'VfxEditor.App', 'VfxEditor.Cli') {
            dotnet build (Join-Path $root "src/$project") -c Release -p:Platform=x64 -v:q -clp:NoSummary | Out-Host # not into what the function returns
            if ($LASTEXITCODE -ne 0) { throw "$project 编译失败" }
        }
        $programs = @{
            Cli = Join-Path $root 'src/VfxEditor.Cli/bin/x64/Release/net10.0-windows/vfx.exe'
            App = Join-Path $root 'src/VfxEditor.App/bin/x64/Release/net10.0-windows/XIV-VFXStudio.exe'
        }
        foreach ($file in $programs.Values) { if (-not (Test-Path $file)) { throw "编译后没有找到 $file" } }
    }
    return $programs
}

# A folder that is new or empty, on the desktop when none is named
function New-OutPath([string]$Out, [string]$name) {
    if (-not $Out) { $Out = Join-Path ([Environment]::GetFolderPath('Desktop')) "$name-$(Get-Date -Format 'MMdd-HHmm')" }
    $Out = [IO.Path]::GetFullPath([IO.Path]::Combine((Get-Location).ProviderPath, $Out))
    if ((Test-Path $Out) -and (Get-ChildItem $Out -Force | Select-Object -First 1)) { throw "这个文件夹里已经有东西，请换一个新的：$Out" }
    return $Out
}
