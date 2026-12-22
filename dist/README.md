# 插件安装包 / Plugin packages

| 文件 / File | 装在哪 / Where | 怎么装 / How |
| --- | --- | --- |
| `ffxiv_vfx.zip` | Blender 4.2+（扩展格式 / extension） | 把 zip 直接拖进 Blender 窗口，或 编辑 > 偏好设置 > 获取扩展 > 右上角 ⌄ > 从磁盘安装；装好自动启用。在 3D 视图按 N 打开侧栏，选 “FFXIV” 页。Drag the zip into Blender, or Preferences > Get Extensions > ⌄ > Install from Disk; then N in the 3D view, tab “FFXIV”. |
| `VfxStudio.zip` | 游戏 (Dalamud) / the game | 解压到一个文件夹；游戏里 `/xlsettings` > 实验性 > 开发版插件位置，添加其中的 `VfxStudio.dll`；`/xlplugins` 里启用 VFX Studio。需要 Penumbra。Unzip, add `VfxStudio.dll` under `/xlsettings` > Experimental > Dev Plugin Locations, enable VFX Studio in `/xlplugins`. Needs Penumbra. |

Blender 插件也可以在编辑器里一键安装和更新：文件 > Blender 插件。The Blender add-on can also be installed and updated from the editor: File > Blender add-on.

装好后编辑器预览工具栏的“发送到 Blender”“发送到游戏”就能用；游戏里 `/vfxstudio` 查看状态。
重新打包 / Rebuild: `dotnet build bridge/VfxStudio -c Release` (`bin/Release/VfxStudio/latest.zip`), and zip `blender/ffxiv_vfx`.
