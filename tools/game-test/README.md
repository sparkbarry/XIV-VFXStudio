# 游戏实测包

给测试者看的说明是 [测试说明.txt](测试说明.txt)，不需要了解这个项目。本页给维护者看。

一次生成一轮实测要用的全部东西，放进桌面上一个新的文件夹：测试模组、标尺特效、启动用的 `.cmd` 和能打勾的 `勾选表.html`。

生成过程不写 Penumbra 的模组目录、游戏目录和平时用的设置。只有你自己在编辑器里点“装进 Penumbra”时，测试模组才会进 Penumbra，测完在 Penumbra 里删掉即可。

## 准备（只做一次）

1. 解压测试包 `XIV-VFXStudio-v…-win-x64.zip`。里面的 `game-test` 就是这个文件夹（源码里是 `tools/game-test`）。没有测试包时，装 .NET 10 SDK，脚本会从源码编译。
2. 装好 Penumbra 和游戏端插件 VFX Studio 1.2.1.0：
   1. 国服用测试包里的 `plugins\VfxStudio.zip`。国际服登录 GitHub，在[插件的编译页面](https://github.com/sparkbarry/XIV-VFXStudio/actions/runs/51131513839)最下面的 Artifacts 里下载 `VfxStudio-global`（2027-03-22 过期）。从源码运行的，国服也在那里下载 `VfxStudio-cn`。
   2. 解压到一个固定的文件夹。装过旧版的，先在 `/xlplugins` 里停用，再覆盖旧文件。
   3. 游戏里输入 `/xlsettings`，在“实验性”的“开发版插件位置”里填 `VfxStudio.dll` 的完整路径，点加号，再保存。
   4. 输入 `/xlplugins`，在开发版插件里启用 VFX Studio。

## 第一轮

1. 进游戏，分开穿上衣、裤子和鞋（不要连体的），拿好武器，召唤一只宠物，站着不动。
2. 双击 `生成第一轮.cmd`。它会读角色现在的穿着，把测试做在这些东西上，不用另外准备装备。
3. 照着打开的勾选表做，截图放进“截图”文件夹。
4. 点“复制结果”，再双击“打包结果”，得到一个 zip。里面的记录已去掉角色名和本机路径。

## 第二轮

骑上常用的坐骑，再双击 `生成第二轮.cmd`。没骑的话会用专属陆行鸟。

0.6 的小方块和重新生成的衣服，要用包含 [PR 4](https://github.com/sparkbarry/XIV-VFXStudio/pull/4) 的 XIV-VFXStudio 才能生成。0.4.0 的测试包不含它，这两项会显示“没有生成”，其他项目照常。

## 不能自动找到时

在 PowerShell 里运行 `make.ps1` 并加参数：

| 参数 | 用途 |
|---|---|
| `-Studio <文件夹>` | 解压好的 XIV-VFXStudio 在哪 |
| `-Game <文件夹>` | 游戏装在哪 |
| `-Out <文件夹>` | 换个地方放测试文件夹 |
| `-Race c0201 -Body <物品名> -Legs … -Feet … -Weapon … -Minion …` | 没连上游戏，或不想用身上穿的 |
| `-Mount <名称>` | 第二轮换哪只坐骑 |
| `-Cube <文件.pmp>`、`-SlotFx <文件.pmp>` | 现成的小方块（不写就自动生成）和 SlotFX 成品 |

脚本的退出和报错信息都留在黑色窗口里，没生成成功时把那段文字发回来。

做不出来的项目会在勾选表里写明原因，不影响其他项目。
