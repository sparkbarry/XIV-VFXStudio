# 不用进游戏的自动检查：回归测试、真实文件读写、材质统计、预览速度。只读游戏文件，可以关着游戏跑。用法见同目录的 README.md。
# 设置、缓存和结果都在一个新的文件夹里；一项没通过，后面的照样跑。
param(
    [string]$Out = "",        # 结果放哪，要新建的；不写就放在桌面
    [string]$Game = "",       # 游戏安装目录；不写就自动查找
    [string]$Studio = "",     # 解压好的 XIV-VFXStudio 文件夹；不写就在附近找，再没有就从源码编译
    [string[]]$Only = @(),    # 只跑这几项，写英文代号，例如 -Only model,skeletons
    [switch]$Quick            # 跳过要很久的几项
)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
. (Join-Path $PSScriptRoot 'common.ps1')

$regression = @((Join-Path $PSScriptRoot 'regression.ps1'), (Join-Path $PSScriptRoot '..\..\tests\regression.ps1')) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $regression) { throw '没有找到 regression.ps1。请用完整的测试包，或者从源码运行' }
$cli = (Find-Studio $Studio).Cli
$Out = New-OutPath $Out 'VFX自动检查'
$records = Join-Path $Out '记录'
$lists = Join-Path $Out '程序数据\清单'

$given = 'VFX_CONFIG_DIR', 'VFXSTUDIO_CACHE_DIR', 'VFXSTUDIO_NO_UPDATE_NOTICE', 'VFXEDITOR_GAME_PATH'
$before = @{}
foreach ($name in $given) { $before[$name] = [Environment]::GetEnvironmentVariable($name) }
$awake = $null

# Runs a program with its output going to a file; stops it, and what it started, when it takes too long
function Invoke-Logged([string]$program, [string[]]$arguments, [string]$log, [int]$minutes) {
    $line = ($arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $process = Start-Process -FilePath $program -ArgumentList $line -NoNewWindow -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
    $null = $process.Handle # without this the exit code is lost
    $done = $process.WaitForExit($minutes * 60000)
    if ($done) { $process.WaitForExit() } else { taskkill /T /F /PID $process.Id 2>&1 | Out-Null }
    $errors = if (Test-Path "$log.err") { [IO.File]::ReadAllText("$log.err") } else { '' }
    if ($errors.Trim()) { [IO.File]::AppendAllText($log, "`r`n----- 错误输出 -----`r`n$errors") }
    Remove-Item "$log.err" -ErrorAction SilentlyContinue
    if (-not $done) { [IO.File]::AppendAllText($log, "`r`n超过 $minutes 分钟，已停止`r`n"); return -1 }
    return $process.ExitCode
}

try {
    $env:VFX_CONFIG_DIR = Join-Path $Out '程序数据\设置'
    $env:VFXSTUDIO_CACHE_DIR = Join-Path $Out '程序数据\缓存'
    $env:VFXSTUDIO_NO_UPDATE_NOTICE = '1'
    if ($Game) { $env:VFXEDITOR_GAME_PATH = $Game }

    $about = & $cli doctor --json | Out-String | ConvertFrom-Json
    if (-not $about.gamePath) { throw '没有找到游戏。请加上 -Game <游戏安装目录>' }
    foreach ($folder in $records, $lists) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
    Write-Host "XIV-VFXStudio $($about.version)，游戏 $($about.gameVersion)"

    # ----- the game's own files, read and written back: what is not in the game counts as missing, not as wrong -----
    $races = '0101', '0201', '0301', '0401', '0501', '0601', '0701', '0801', '0901', '1001', '1101', '1201', '1301', '1401', '1501', '1601', '1701', '1801' | ForEach-Object { "c$_" }
    $bones = @(
        foreach ($race in $races) {
            "chara/human/$race/skeleton/base/b0001/{0}_${race}b0001.{1}"
            foreach ($part in ('face', 'f'), ('hair', 'h'), ('met', 'm'), ('top', 't')) { foreach ($i in 1..12) { $code = '{0}{1:0000}' -f $part[1], $i; "chara/human/$race/skeleton/$($part[0])/$code/{0}_$race$code.{1}" } }
        }
        foreach ($i in 1..150) { $code = 'm{0:0000}' -f $i; "chara/monster/$code/skeleton/base/b0001/{0}_${code}b0001.{1}" }
        foreach ($i in 1..40) { $code = 'd{0:0000}' -f $i; "chara/demihuman/$code/skeleton/base/b0001/{0}_${code}b0001.{1}" }
        foreach ($i in (1..20 | ForEach-Object { $_ * 100 + 1 })) { $code = 'w{0:0000}' -f $i; "chara/weapon/$code/skeleton/base/b0001/{0}_${code}b0001.{1}" }
    )
    $gear = @(foreach ($i in (1..60 | ForEach-Object { $_ * 10 })) { foreach ($slot in 'met', 'top', 'glv', 'dwn', 'sho') { foreach ($race in 'c0101', 'c0201') { , @(('e{0:0000}' -f $i), $slot, $race) } } })
    $files = Join-Path (Split-Path $cli -Parent) 'Files'
    if (-not (Test-Path $files)) { $files = Join-Path (Split-Path $cli -Parent) 'app\Files' }
    $each = 0
    $real = [ordered]@{
        skeletons = $bones | ForEach-Object { $_ -f 'skl', 'sklb' }
        physics   = $bones | ForEach-Object { $_ -f 'phy', 'phyb' }
        materials = $gear | ForEach-Object { "chara/equipment/$($_[0])/material/v0001/mt_$($_[2])$($_[0])_$($_[1])_a.mtrl" }
        models    = $gear | ForEach-Object { "chara/equipment/$($_[0])/model/$($_[2])$($_[0])_$($_[1]).mdl" }
        movements = Get-Content (Join-Path $files 'common_pap') | Where-Object { $script:each++ % 25 -eq 0 }
    }
    foreach ($name in $real.Keys) { [IO.File]::WriteAllLines((Join-Path $lists "$name.txt"), [string[]]$real[$name]) }
    $roundtrip = { param($name) , @('roundtrip', '--list', (Join-Path $lists "$name.txt")) }

    # ----- what runs, the most telling first; the last ones take longest -----
    $shell = (Get-Process -Id $PID).Path
    $checks = New-Object Collections.Generic.List[object]
    function Add-Check([string]$id, [string]$title, [string[]]$arguments, [int]$minutes = 15, [switch]$Long) { $checks.Add([pscustomobject]@{ Id = $id; Title = $title; Program = $cli; Arguments = $arguments; Minutes = $minutes; Long = [bool]$Long }) }
    function Add-Part([string]$id, [string]$title, [int]$minutes = 15, [switch]$Long) { $checks.Add([pscustomobject]@{ Id = $id; Title = $title; Program = $shell; Arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Resolve-Path $regression).Path, '-Exe', $cli, '-Only', $id); Minutes = $minutes; Long = [bool]$Long }) }
    Add-Check 'skeletons' '真实骨架读写' (& $roundtrip 'skeletons')
    Add-Check 'physics' '真实物理文件读写' (& $roundtrip 'physics')
    Add-Check 'materials' '真实材质读写' (& $roundtrip 'materials')
    Add-Check 'models' '真实模型读写' (& $roundtrip 'models')
    Add-Check 'movements' '真实动作文件读写' (& $roundtrip 'movements')
    Add-Part 'model' '新装备模型'
    Add-Part 'material' '材质设置和预设'
    Add-Part 'pose' '姿势工具和写回动作'
    Add-Check 'import' '导入动作' @('game-test', 'import', (Join-Path $lists '导入的动作.pmp'))
    Add-Part 'ai' 'AI 生成和修改特效'
    Add-Part 'template' '特效模板'
    Add-Part 'preset' '我的预设'
    Add-Part 'pack' '打包和 SlotFX 保护'
    Add-Part 'swap' '模型替换'
    Add-Part 'local' '换本地文件'
    Add-Part 'shader' '自制着色器'
    Add-Part 'ring' '环和扇形'
    Add-Part 'circle' '环绕运动'
    Add-Part 'solo' '单独显示'
    Add-Check 'rows' '颜色行标记' @('material-row-check')
    Add-Check 'preview' '预览画面' @('preview-check')
    Add-Check 'speed' '预览速度（只记录）' @('preview-bench', 'vfx/action/mgc_stone1/eff/mgc_ston1t0h.avfx', 'bgcommon/hou/common/vfx_hou_out1/eff/o_fire0001_o.avfx')
    Add-Part 'common_tmb' '全部时间轴读写' 30 -Long
    Add-Part 'common_shpk' '全部着色器包读写' 30 -Long
    Add-Part 'common_uld' '全部界面文件读写' 30 -Long
    Add-Part 'common_vfx' '全部特效读写' 60 -Long
    Add-Part 'fields' '全部特效的属性' 60 -Long
    Add-Check 'survey' '统计特效用到的数值' @('survey', '--list', (Join-Path $files 'common_vfx'), '--out', (Join-Path $records '特效统计.json')) 60 -Long
    Add-Check 'collect' '统计材质' @('material', 'collect', '--out', (Join-Path $records 'vfx-materials.json.gz')) 120 -Long

    $Only = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
    foreach ($id in $Only) { if ($checks.Id -notcontains $id) { throw "没有这一项：$id。可以写：$($checks.Id -join ', ')" } }
    $run = @($checks | Where-Object { ($Only.Count -eq 0 -or $Only -contains $_.Id) -and -not ($Quick -and $_.Long) })

    # The account's name and folders are nobody's business
    $private = @(@{ From = $Out; To = '（结果文件夹）' }, @{ From = (Split-Path $cli -Parent); To = '（工具）' }, @{ From = $about.gamePath; To = '（游戏）' }, @{ From = [IO.Path]::GetTempPath().TrimEnd('\', '/'); To = '（临时文件夹）' }, @{ From = $env:USERPROFILE; To = '（用户文件夹）' }, @{ From = (Split-Path (Split-Path (Resolve-Path $regression).Path -Parent) -Parent); To = '（脚本）' }) | Where-Object { $_.From } | Sort-Object { -$_.From.Length }
    function Hide-Private([string]$text) {
        foreach ($p in $private) { foreach ($way in $p.From, $p.From.Replace('\', '/'), $p.From.Replace('\', '\\')) { $text = [regex]::Replace($text, [regex]::Escape($way), $p.To, 'IgnoreCase') } }
        if ($env:USERNAME) { $text = [regex]::Replace($text, '(?<=[\\/])' + [regex]::Escape($env:USERNAME) + '(?=[\\/])', '（用户）', 'IgnoreCase') }
        return $text
    }

    # The computer stays awake as long as this lasts
    try {
        $awake = Add-Type -Name Power -Namespace VfxCheck -PassThru -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint state);'
        $null = $awake::SetThreadExecutionState([uint32]2147483649)
    } catch { $awake = $null }

    Write-Host "共 $($run.Count) 项。可以去做别的事；关掉窗口就停止，已经跑完的结果留在：$Out`n"
    $results = New-Object Collections.Generic.List[string]
    $results.Add("XIV-VFXStudio $($about.version)，游戏 $($about.gameVersion)，$(Get-Date -Format 'yyyy-MM-dd HH:mm')")
    try { $results.Add("显卡：$((Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name }) -join '、')；处理器：$((Get-CimInstance Win32_Processor | Select-Object -First 1).Name)") } catch { }
    $results.Add('没跑：MCP 端到端测试（要源码，用 tests\regression.ps1 -Only mcp）')
    $results.Add('')
    $bad = 0
    for ($i = 0; $i -lt $run.Count; $i++) {
        $check = $run[$i]
        Write-Host -NoNewline "[$($i + 1)/$($run.Count)] $($check.Title)… "
        $log = Join-Path $records "$($check.Id).txt"
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $code = Invoke-Logged $check.Program $check.Arguments $log $check.Minutes
        $text = Hide-Private ([IO.File]::ReadAllText($log))
        [IO.File]::WriteAllText($log, $text, (New-Object Text.UTF8Encoding $true))
        # Nothing found is not a pass
        if ($code -eq 0 -and $check.Arguments[0] -eq 'roundtrip' -and $text -notmatch '(?m)^(identical|verified): [1-9]') { $code = -2 }
        $took = "$([int]$clock.Elapsed.TotalSeconds) 秒"
        if ($code -eq 0) { $state = '通过' } else { $state = '没通过'; $bad++ }
        Write-Host "$state（$took）" -ForegroundColor $(if ($code -eq 0) { 'Green' } else { 'Yellow' })
        $results.Add("$state  $($check.Title)（$($check.Id)），$took$(if ($code -eq -2) { '，一个文件也没找到' } elseif ($code -ne 0) { "，代码 $code" })")
        # How many came back the same to the byte is worth seeing without opening the log
        $tail = @($text -split '\r?\n' | Where-Object { $_.Trim() })
        $shown = if ($code -ne 0) { $tail | Select-Object -Last 8 } elseif ($check.Arguments[0] -eq 'roundtrip') { $tail | Where-Object { $_ -match '^(identical|verified|missing|total): ' } } else { @() }
        foreach ($line in $shown) { $results.Add("        $line") }
        [IO.File]::WriteAllLines((Join-Path $Out '检查结果.txt'), $results, (New-Object Text.UTF8Encoding $true))
    }

    $zip = Join-Path $Out "自动检查结果-$(Get-Date -Format 'MMdd-HHmm').zip"
    Compress-Archive -Path (Join-Path $Out '检查结果.txt'), $records -DestinationPath $zip
    Write-Host "`n$(if ($bad) { "$bad 项没通过，原因见记录文件夹。" } else { '全部通过。' })把这个文件发回来：`n$zip"
    if ([Environment]::UserInteractive) { Invoke-Item $Out }
}
finally {
    foreach ($name in $given) { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
    if ($awake) { $null = $awake::SetThreadExecutionState([uint32]2147483648) }
}
exit $(if ($bad) { 3 } else { 0 })
