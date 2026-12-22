<p align="center">
  <img src="src/VfxEditor.App/Assets/app_icon.png" width="84" height="84" alt="XIV-VFXStudio" />
</p>

<h1 align="center">XIV-VFXStudio</h1>

<p align="center">
  独立桌面版 FFXIV 特效、动作、材质与模组创作工具 · Standalone Desktop Suite for FFXIV VFX, Rigging, Materials &amp; Mods
</p>

<p align="center">
  <a href="#简体中文">简体中文</a> ·
  <a href="#english">English</a> ·
  <a href="https://github.com/sparkbarry/XIV-VFXStudio/issues">问题反馈 / Issues</a> ·
  <a href="LICENSE">MIT License</a>
</p>

---

## 简体中文

基于上游 [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) (MIT) 的**独立桌面版**创作工具，**无需启动游戏**，重点重构了桌面端 UI 布局、交互效率与实时 3D 预览。

### 对比原版 VFXEditor 的主要改进

**UI 改进**
- **单窗口停靠 + 5 大工作区**：取代原版多窗口重叠，提供 `特效 VFX` / `动作与骨骼` / `装备与材质` / `技能与模组` / `打包`（支持切回经典悬浮布局）。
- **启动页与语言引导**：首次启动可选中/英/双语，集中管理全格式最近文件、8 种常用文件一键新建与工作区入口（可关闭）。
- **深度汉化与统一入口**：补齐 7.0 PBR 材质翻译，按住 `F4` 查看英文原名；顶栏常驻读游戏 (`Ctrl+G`)、本地打开、格式中心与导出 (`Ctrl+E`)。
- **中央 3D 实时预览**：内置 D3D11 视口，直接预览特效、整套技能、角色动作、物理摆动、7.0 PBR 材质球/模型与贴图；可分成最多四格同时从不同方向看，缩放、平移、旋转分别同步，每格可锁定。

**操作方式改进**
- **新建与单独导出**：各常用格式支持一键新建（`.avfx`/`.pap`/`.tmb`/`.phyb`/`.eid` 为空白文件，其余格式以游戏自带文件为模板）并直接导出原格式，不必受限于工程暂存。
- **新手教程**：在真正的界面里一步步带着做：用模板做第一个特效、换掉一个技能的特效、打包放进游戏、用 Blender 改特效模型。会标出点哪里，每课都有做好的例子（启动页，或“帮助 > 新手教程”）。
- **特效模板**：内置 15 个常用效果（刀光、法阵、命中、光柱、落雷、冰刺、护盾、龙卷风、激光、火焰、花瓣、羽翼等），选好颜色、大小、时长即可生成，再继续细改（启动页“从特效模板开始”，或“文件 > 从模板新建特效”）。
- **可视化特效编辑**：新增全宽多轨图层时间轴（裁剪/缓动/独奏）、节点图 (`Tab`)、大纲批量改色/变速/缩放、高性能缓存渲染；切节点类型自动保留共有数据。
- **属性页**：特效的每种节点都有一页式属性面板，默认只列常用项，可搜索、可看全部或已修改的项；旧版页签保留。
- **模型替换与换本地文件**：装备、武器、宠物、坐骑等互换外观，或换成自己的 `.mdl`、贴图（PNG / DDS 自动转换）和材质；也能直接放入 Blender 导出的 glTF / FBX 新模型（还没在游戏里验证）。Blender 插件在工具里一键安装和更新，装好后能从 Blender 直接发过来。
- **选项组打包**：把多个 `.pmp` 合成一个带选项的模组，点选项就能预览换上前后的样子，也能编辑 SlotFX 工程。
- **离线动作与物理**：进动作模式自动展开时间轴（帧上限 `10–30000` 可调），支持关节点 IK、刚体物理 + 3D 风力烘焙与偏移/幅度/姿势层；物理摆动可以只烘焙选中的骨骼链。
- **物理与骨架面板**：`.phyb` 的骨链、碰撞体在一个列表里，`.sklb` 是一棵骨骼树；选中后列表、属性、预览一起高亮，骨骼可以用吸管在画面里点选，左右成对一起改，没改动的部分按原字节保存。
- **骨骼面板**：手指、手臂、腿、头发衣物都有固定按钮，点一下选中，可框选、可存自己的分组；数值、镜像、自动关键帧就在预览下方。
- **换骨架**：在骨骼面板上方直接换种族、骨架模组（如 IVCS）或自己的 `.sklb`，姿势和关键帧都留着；动作文件是给别的种族的，会提示并能一键改过去。宠物、坐骑、怪物、时尚配饰和自己带骨骼的武器也能选，按名字或编号搜索，骨骼显示成可折叠的树。
- **技能工作区**：左边按职业找技能，点时间轴上的一条，右边就能换成自己的特效、动作或声音，也能跳去细改再一键回来。
- **AI 生成与修改特效**（MCP）：支持 MCP 的 AI 客户端可以用模板、预设或特效描述从零做特效，也能整体改颜色、大小、时长、亮度；每次改完给出前后对比图和数值，AI 会对照要求再改。预览是近似画面，颜色只按夜晚校准，成品仍要进游戏确认。
- **非破坏式模组与工程**：直接预览 `.pmp`（自动关联同模组 `.mtrl`/贴图、双击看 `.tex`）；支持 `.vfxproj` 每分钟自动备份，以及 Blender / Dalamud 热推送 / AI MCP 联动。

### 功能支持情况

> `✅` 已支持　`🟡` 部分支持 / 近似实现　`❌` 暂未支持

| 功能 | 原版 | 本项目 | 备注 |
| --- | :---: | :---: | --- |
| 全 17 种格式读写与撤销 | ✅ | ✅ | 修复原版 `.phyb` 写回丢失 EPHB；支持新建（空白或游戏模板）与单格式导出 |
| 离线搜索游戏文件 | ❌ | ✅ | 通过 Lumina 直接读表格与图标 |
| 3D 实时预览（特效/技能/动作/物理/材质） | 🟡 | ✅ | 独立引擎近似还原（非客户端逐像素一致） |
| 多轨时间轴 / 节点图 / 大纲批处理 / 程序化贴图 | ❌ | ✅ | 含 68 种贴图生成器与 GIF 转序列帧 |
| 离线编辑 `.pap`/`.sklb` + IK / 物理风力 / 动作层 | 🟡 | ✅ | `.sklb` 的 Mappings 只能查看，增删骨骼时编号自动跟着改 |
| Penumbra `.pmp` 浏览/写入/备份 & `.ttmp2` 导出 | ✅ | ✅ | 支持写入已有选项组、自动备份与导出校验 |
| 推送到游戏 & 角色播放 | ✅ | 🟡 | 需 Dalamud `VfxStudio` + Penumbra；暂仅自身角色生成 |
| 游戏已加载资源查看 | ✅ | 🟡 | 仅当前角色资源与最近加载列表 |
| 游戏画面特效路径追踪 / Lua 变量 / 外部绘图桥接 | ✅/❌ | ❌ | 不直接挂钩游戏渲染与 Lua；无 PS/SP 联动 |
| Blender 扩展 / CLI / AI MCP | ❌ | ✅ | 模型往返暂不支持增删顶点数 |

### UI 改进进度（含尚未重建界面）

> `✅` 已新建/重构　`🟡` 原版布局增强（汉化 + 3D 联动）　`⬜` 尚未重建（仍为原版布局）

| 界面模块 | 状态 | 说明 |
| --- | :---: | --- |
| 启动页 / 最近文件 / 语言引导 / 主框架 5 工作区 / 游戏文件浏览器 | ✅ | 已完成全新桌面布局 |
| 3D 预览视口 / 角色 / 灯光 / 预设 / `.tex` 查看器 | ✅ | 支持实时预览与贴图双击直览 |
| AVFX 图层时间轴 / 节点图 / 大纲 / 曲线图 / 程序化素材库 | ✅ | 高帧率缓存绘制 |
| 动作摆拍 / 动作时间轴 / IK 与物理风力 / 3D `.phyb` 拖拽 | ✅ | 自动展开时间轴与 3D 交互 |
| 技能排布 / 技能替换 / Penumbra 模组浏览器 / 导出中心 | ✅ | 非破坏浏览、备份还原与校验 |
| `.mtrl` 材质编辑 / `.shpk` `.shcd` 着色器查看 | 🟡 | 已加 7.0 汉化、预览球与热刷新；着色器可查看汇编、导出与替换（支持 `.hlsl` 编译），改动仅在游戏内生效；材质属性页列出着色器支持的全部常量和默认值，可一键恢复，设置可存为自己的预设 |
| `.avfx` 属性页（发射器/粒子/绑定器等） | ✅ | 一页式属性面板，旧版页签可切回 |
| `.phyb` 物理列表与属性栏 / `.sklb` 骨骼树与属性栏 | ✅ | 选中三处高亮、吸管点选骨骼；旧版页签保留 |
| **`.mdl` 网格详屏** | ⬜ | 3D 视图可用，右侧参数表单未重建 |
| **`.scd` 音频波形详屏 / `.uld` UI 可视化画布** | ⬜ | 支持基础播放导入与数据编辑，无波形/画布界面 |
| **低频格式详屏（`.skp`/`.eid`/`.atch`/`.kdb`/`.pbd`）与旧版设置/节点库弹窗** | ⬜ | 维持原版表单布局（已补汉化与独立导出） |

### 快速开始

1. 解压发布包，双击根目录 `XIV-VFXStudio.exe`。完整包自带 .NET 运行时；`no-runtime` 精简包需要系统已装 [.NET 10 桌面运行时 (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)，缺少时会提示。同目录的 `vfx.exe` 可直接运行 CLI / MCP，并在更新时与桌面端同步升级。
2. 首次启动选择语言即可使用（自动识别游戏目录，或直接拖入 `.vfxproj` / `.pmp` / `.avfx`）；配套插件见 [`dist/README.md`](dist/README.md)。

### 从 0.3.5 或更早版本升级

项目地址已更换，0.3.5 及更早版本仍在旧地址检查更新，可能收不到新版提示。请到[发布页](https://github.com/sparkbarry/XIV-VFXStudio/releases)手动下载一次：解压到新文件夹，再把旧文件夹里的 `data` 复制过去。个人设置会保留，以后可以正常自动更新。

### 社区交流与问题反馈

- **项目地址**：<https://github.com/sparkbarry/XIV-VFXStudio>
- **讨论 QQ 群**：`1136618652`
- **提交反馈**：使用问题、Bug 或功能建议均可通过 **QQ 群（1136618652）** 或 **[GitHub Issues](https://github.com/sparkbarry/XIV-VFXStudio/issues)** 提交反馈。

---

## English

A **standalone desktop** authoring suite built on [VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) (MIT) that runs **without launching FFXIV**, focusing on redesigned desktop UI, faster workflows, and live 3D preview.

### Key Improvements over Upstream VFXEditor

**UI Improvements**
- **Docked Shell & 5 Workspaces**: Replaces overlapping floating windows with `VFX Studio`, `Pose & Rig`, `Gear & Material`, `Skill & Mod`, and `Pack` (Classic layout still toggleable).
- **Start Page & Language Setup**: First-run selector (`简体中文` / `English` / `Bilingual`), multi-format recent history, 8 new-file shortcuts, and workspace launcher (toggleable).
- **Bilingual UI & Unified Top Bar**: Full localization (including 7.0 PBR terms) with `F4` English peek; quick top-bar access to Game Browser (`Ctrl+G`), Open Local, Format Hub, and Export (`Ctrl+E`).
- **Central Live 3D Viewport**: Built-in D3D11 preview for VFX, full skills, character poses, physics sway, 7.0 PBR lookdev, and `.tex`/`.atex` viewing.

**Workflow Improvements**
- **New Files & Standalone Export**: Create new files (blank for `.avfx`/`.pap`/`.tmb`/`.phyb`/`.eid`, copied from a game file for the other formats) and export raw formats directly.
- **Lessons**: Learn step by step in the real windows: a first effect from a template, another effect for a skill, packing it for the game, and changing an effect's model in Blender. Each marks where to click and has a finished example (start page, or Help > Lessons).
- **Effect Templates**: Fifteen ready-made effects (slash, magic circle, hit, pillar, lightning, ice, shield, whirlwind, beam, flames, petals, wings and more); choose colours, size and length, then refine (start page, or File > New effect from a template).
- **My Presets** (left side of the VFX workspace, `vfx preset`, MCP): Keep an effect or some of its parts with the textures, models and sounds that are not the game's own; use it again in other colours, sizes and lengths, as a new effect or inside an open one; sort, rename and share as `.vfxpreset`. Drag one into the outline or the preview, or click it to choose colours and size first; the outline's and the preview's right-click menus keep what is selected.
- **Visual VFX Authoring**: Multi-track layer timeline, node graph (`Tab`), batch outliner (recolor/scale/speed/delay), cached high-FPS playback, and shared-data preservation on type switch.
- **Property Pages**: One-page properties for every kind of effect node, showing common fields first, with search and all / changed filters; the old tabs are still there.
- **Model Swap & Local Files**: Swap the look of gear, weapons, minions, mounts and more, or use your own `.mdl`, textures (PNG / DDS converted for you) and materials, or new glTF / FBX models from Blender (not yet verified in the game). The Blender add-on installs and updates from within the editor and sends models straight to it.
- **Option Packs**: Combine several `.pmp` files into one mod with options, and edit SlotFX projects.
- **Offline Animation & Physics**: Auto-opening Pose Timeline (`10–30000` frame cap), joint IK & pinning, rigid-body physics + 3D wind baking, and animation layers.
- **AI-Made Effects** (MCP): An AI client that speaks MCP can make effects from templates, presets or a description, and change colour, size, length and brightness of a whole effect; after each change it gets before/after pictures and numbers to check against what was asked. The preview is approximate, with colours matched at night only, so look at the result in the game.
- **Mod-Aware & Connected**: Non-destructive `.pmp` browsing (auto-resolving modded `.mtrl`/textures on `.mdl`), `.vfxproj` 1-min autosave, plus Blender, Dalamud live push, CLI, and AI MCP.

### Feature Support

> `✅` Supported · `🟡` Partial / Approximate · `❌` Not Supported

| Capability | Upstream | Studio | Notes |
| --- | :---: | :---: | --- |
| Read/Write & Undo for all 17 formats | ✅ | ✅ | Fixes upstream `.phyb` EPHB loss; adds new files (blank or from a game template) & raw export |
| Offline game file search | ❌ | ✅ | Direct Lumina Excel & icon browsing |
| Live 3D preview (VFX/Skill/Rig/Physics/PBR) | 🟡 | ✅ | Approximate D3D11 simulation (not 1:1 with game engine) |
| Layer timeline / Node graph / Batch outliner / Textures | ❌ | ✅ | Includes 68 procedural texture generators & GIF-to-flipbook |
| Offline `.pap`/`.sklb` + IK / Physics wind / Layers | 🟡 | ✅ | No upstream `.sklb` Mappings tab |
| Penumbra `.pmp` inspect/write/backup & `.ttmp2` | ✅ | ✅ | Option-group writes, auto-backup & pre-export checks |
| In-game push & spawn | ✅ | 🟡 | Via Dalamud `VfxStudio` + Penumbra; player spawn only |
| Loaded game resource view | ✅ | 🟡 | Active character assets & recent loaded list only |
| In-game path tracker / Lua debug / PS-SP link | ✅/❌ | ❌ | No live game hooks or external image-editor bridge |
| Blender add-on / CLI / AI MCP | ❌ | ✅ | `.mdl` round-trip preserves existing vertex count |

### UI Rebuild Progress (Including Not-Yet-Rebuilt Screens)

> `✅` Rebuilt / New · `🟡` Upstream Enhanced (Localization + Live 3D) · `⬜` Not Yet Rebuilt (Upstream Layout)

| UI / Editor Area | Status | Notes |
| --- | :---: | --- |
| Start Page / Recent Files / Language Setup / 5 Docked Workspaces / Game Browser | ✅ | Redesigned desktop shell |
| Live 3D Viewport / Character / Lights / Presets / `.tex` Viewer | ✅ | Real-time preview & double-click texture view |
| AVFX Layer Timeline / Node Graph / Outliner / Curve Graph / Material Library | ✅ | Cached high-FPS rendering |
| Pose Studio / Pose Timeline / IK & Physics Wind / 3D `.phyb` Dragging | ✅ | Auto-opening timeline & 3D gizmos |
| Skill Arrange / Skill Replace / Penumbra Mod Browser / Export Center | ✅ | Non-destructive `.pmp` tools & validation |
| `.mtrl` Material Editor / `.shpk` `.shcd` Shader Inspector | 🟡 | Adds 7.0 localization, preview sphere & live reload; shaders can be viewed as assembly, exported and replaced (`.hlsl` compiled for you), changes show in-game only; the material page lists every constant its shader takes with its default, and keeps setups as presets of your own |
| `.avfx` Property Pages (Emitter / Particle / Binder, etc.) | ✅ | One-page properties; the old tabs can be switched back on |
| **`.sklb` Bone Panel / `.phyb` Value Tables / `.mdl` Mesh Inspector** | ⬜ | 3D viewport works; right-side parameter forms not rebuilt |
| **`.scd` Audio Waveform View / `.uld` Visual UI Canvas** | ⬜ | Basic playback/import & data tree only; no waveform/canvas UI |
| **Low-Frequency Formats (`.skp`/`.eid`/`.atch`/`.kdb`/`.pbd`) & Legacy Settings/Library Popups** | ⬜ | Upstream forms kept (localized + raw export) |

### Quick Start

1. Extract the release zip and double-click `XIV-VFXStudio.exe`. The full package bundles the .NET runtime; the `no-runtime` package needs the [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) and tells you if it is missing. `vfx.exe` in the same folder provides CLI / MCP and updates together with the GUI.
2. Choose your language on first launch (auto-detects FFXIV, or drag-and-drop `.vfxproj` / `.pmp` / `.avfx`); optional plugins in [`dist/README.md`](dist/README.md).

### Upgrading from 0.3.5 or Earlier

The project has moved. Version 0.3.5 and earlier still check the old address and may not see new versions. Download once from the [releases page](https://github.com/sparkbarry/XIV-VFXStudio/releases): extract to a new folder, then copy `data` over from the old one. Your settings are kept, and later updates are automatic again.

### Community & Feedback

- **Repository**: <https://github.com/sparkbarry/XIV-VFXStudio>
- **Discussion QQ Group**: `1136618652`
- **Feedback**: Report bugs or submit feature suggestions via **QQ Group (`1136618652`)** or **[GitHub Issues](https://github.com/sparkbarry/XIV-VFXStudio/issues)**.

---

## 许可与致谢 / License & Credits

**[MIT License](LICENSE)** · Derived from **[VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor)** (MIT) & **[EffectTextureMaker](https://mebiusbox.github.io/contents/EffectTextureMaker/)** (MIT).
