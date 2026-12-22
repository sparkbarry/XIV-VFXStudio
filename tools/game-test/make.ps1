# 一次生成一轮实测要用的全部东西：测试模组、标尺特效、启动用的 .cmd 和勾选表。用法见同目录的 README.md。
# 设置、缓存和生成的文件都在测试文件夹里；不写 Penumbra 的模组目录，也不碰平时用的设置。
param(
    [ValidateSet(1, 2)][int]$Round = 1,
    [string]$Out = "",        # 测试文件夹，要新建的；不写就放在桌面
    [string]$Game = "",       # 游戏安装目录；不写就自动查找
    [string]$Studio = "",     # 解压好的 XIV-VFXStudio 文件夹；不写就在附近找，再没有就从源码编译
    [string]$Race = "",       # 没连上游戏时要写，例如 c0201
    # 不想用身上穿的，就写物品名
    [string]$Body = "", [string]$Legs = "", [string]$Feet = "", [string]$Head = "", [string]$Hands = "", [string]$Weapon = "", [string]$Minion = "", [string]$Mount = "",
    [string]$Cube = "",       # 第二轮：现成的 0.6 小方块 .pmp；不写就自动生成
    [string]$SlotFx = ""      # 第二轮：SlotFX Studio 导出的 .pmp
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

. (Join-Path $PSScriptRoot 'common.ps1')
$programs = Find-Studio $Studio
$Out = New-OutPath $Out "VFX实测-第${Round}轮"

$arguments = @('game-test', 'make', $Out, '--round', "$Round", '--app', $programs.App)
$given = [ordered]@{ game = $Game; race = $Race; body = $Body; legs = $Legs; feet = $Feet; head = $Head; hands = $Hands; weapon = $Weapon; minion = $Minion; mount = $Mount; cube = $Cube; slotfx = $SlotFx }
foreach ($name in $given.Keys) { if ($given[$name]) { $arguments += "--$name", $given[$name] } }

$before = $env:VFX_CONFIG_DIR, $env:VFXSTUDIO_CACHE_DIR, $env:VFXSTUDIO_NO_UPDATE_NOTICE
try {
    $env:VFX_CONFIG_DIR = Join-Path $Out '程序数据\设置'
    $env:VFXSTUDIO_CACHE_DIR = Join-Path $Out '程序数据\缓存'
    $env:VFXSTUDIO_NO_UPDATE_NOTICE = '1'
    & $programs.Cli @arguments
    $code = $LASTEXITCODE
}
finally { $env:VFX_CONFIG_DIR, $env:VFXSTUDIO_CACHE_DIR, $env:VFXSTUDIO_NO_UPDATE_NOTICE = $before }

# 3: made, but some tests are missing; the sheet says which and why
if ($code -notin 0, 3) { throw '没有生成。原因见上面' }
Invoke-Item $Out
Invoke-Item (Join-Path $Out '勾选表.html')
