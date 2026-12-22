# Blender 插件 / Blender add-on

需要 Blender 4.2 或更高版本。最简单的装法：在编辑器里点右上角 导出 ▾ > **Blender 插件**（或 文件 > Blender 插件），会列出这台电脑上的每个 Blender 和插件会装进的文件夹，点“安装”即可；以后也在那里更新和移除。命令行是 `vfx blender`（只查看）、`vfx blender install`、`vfx blender remove`。安装时 Blender 要关着。
The easy way: in the editor, Export ▾ > **Blender add-on** at the top right (or File > Blender add-on). It lists every Blender on this computer and the folder the add-on would go into; click Install. Updating and removing are there too. On the command line: `vfx blender` (only looks), `vfx blender install`, `vfx blender remove`. Blender has to be closed meanwhile.

手动安装：`dist/ffxiv_vfx.zip` 是 Blender 扩展格式（带 `blender_manifest.toml`）：把它拖进 Blender 窗口，或在 编辑 > 偏好设置 > 获取扩展 > 右上角 ⌄ > 从磁盘安装，装好会自动启用。然后在 3D 视图按 N 打开侧栏，选 FFXIV 页。自己打包时把 `ffxiv_vfx` 文件夹里的文件放在 zip 根目录。
By hand: needs Blender 4.2 or later. Zip the files in the `ffxiv_vfx` folder, install it from disk, and find it in the 3D view's sidebar under FFXIV.

- **特效 Effects**: mark meshes with 作为特效导出, animate them (location, rotation, scale, colour, alpha, brightness), then export.
  The desktop editor follows the exported JSON once it has it open (File > 打开特效描述), so the preview updates with every export.
  导出并生成模组 writes a Penumbra mod directly.
- **官方特效 Game effects**: 读入官方特效 takes an effect apart: everything in it comes in with its movement, colours and timing.
  Change it and export again. Sparks, ribbons and camera-facing sprites have stand-ins (占位): move, resize, time and colour them, and they
  come out as the originals. 沿用材质 keeps the original's whole material (all texture layers, masks and distortion); clear it to use
  your own texture.
- **从表面发射 Emit from**: copies of an object appear at another mesh's vertices and leave along their normals.
- **动作 Animations**: 读入动作 brings a game animation in with the character; 写回动作 writes the edited one as a `.pap`.

The game's +Z (ahead of the character) is Blender's -Y. Blender particles and geometry node simulations have no counterpart: bake them
to meshes first.

## 和编辑器直接互传 / Live link with the editor

插件启用后自动和编辑器连上（同一台电脑，不用设置）。侧栏 FFXIV 页最上面显示连接状态。
Once enabled, the add-on links up with the editor on this computer by itself; the top of the FFXIV sidebar shows whether it is.

- 编辑器预览工具栏的 **发送到 Blender**（Ctrl+B）：在动作编辑器里发送当前动作（带角色），在骨架编辑器里发送骨骼，其他时候发送特效；选中了发射器或粒子时只发选中的部分。
  再发送一次会替换上次发来的内容。
  **Send to Blender** (Ctrl+B) on the editor's preview toolbar sends the animation (with the character), the skeleton, or the effect (only the
  selected emitters and particles when there are any). Sending again replaces what came before.
- Blender 侧栏的 **发送回编辑器**：动作和骨骼写回编辑器里原来的文件；特效在编辑器里打开成新标签，之后每次发送都更新它。
  IK、约束和驱动导出时会烘焙成每帧的关键帧，所以骨骼驱动、IK 控制器做的动作都能带回游戏。
  **Send to editor** puts an animation or skeleton back into the file it came from, and opens an effect in a tab that later sends update.
  IK, constraints and drivers are baked into a key on every frame, so motion made with rigs comes back as it plays.
- Blender 侧栏的 **发送新模型**：把选中的网格（连同骨架、权重、材质和贴图，修改器会应用）作为新做的装备发到编辑器，编辑器打开“替换模型”，选好要换的装备即可。再发一次就更新同一个模型。
  文件存在 .blend 旁边的 `ffxiv` 文件夹里；模型名称写成 `c0201e6016_top` 这样，编辑器会自己认出是哪件装备。骨骼要用游戏里的名字。
  **Send new model** sends the selected meshes (with their skeleton, weights, materials and pictures, modifiers applied) as gear you made; Replace model opens in the
  editor, where you pick the gear it is for. Sending again updates the same model. The file goes into the `ffxiv` folder beside the .blend; a name such as `c0201e6016_top`
  tells the editor which gear it is. Bones need the game's names.
- 编辑器的 **发送到游戏** 把改过的文件作为临时模组放进正在运行的游戏（需要游戏里的 VFX Studio 插件）。
  **Send to game** shows the changed files in the running game as a temporary mod (needs the VFX Studio plugin in the game).

双方只在本机监听，各自把端口和随机口令写在 `%LOCALAPPDATA%\FFXIV-VFX-Studio\bridge`，网页读不到这个文件，所以调用不了。
Both sides listen on this computer only and leave their port and a random password in `%LOCALAPPDATA%\FFXIV-VFX-Studio\bridge`, which a web page
cannot read. `tests/bridge.ps1 -Blender <blender.exe>` tests all three kinds both ways.

## 配合 Aetherblend / With Aetherblend

[Aetherblend](https://github.com/ShinoMythmaker/Aetherblend) (Blender 5.2+) 可以和这个插件一起用：
It works next to this add-on:

- 用它生成 IK 控制器来做动作；从它导出的 GLB 能在编辑器的动作页直接导入。Its IK rigs help to animate; the GLB it exports imports in the editor's Motion tab.
- 它的 Model Export 对应特效编辑器 模型 页的导入，Emitter Export 对应同一页 发射顶点 的导入。Its Model Export and Emitter Export go to the Models tab of the effect editor (model, and emitter vertices).
- 一次连续导出到 FBX 再导回时，身体误差不到 1 毫米，裙摆骨骼会偏约 3 厘米，建议用 GLB。Through FBX the body stays within 1 mm but skirt bones move about 3 cm: use GLB.

## Effect description, version 1

```json
{
  "format": "ffxiv-vfx-spec", "version": 1, "name": "my_effect",
  "replaces": "vfx/common/eff/….avfx",
  "elements": [{
    "name": "slash", "model": "slash.glb", "texture": "slash.png",
    "start": 0, "end": 30, "blend": "Add", "doubleSided": true, "scroll": [0.5, 0],
    "bind": { "to": "caster", "point": 0, "follow": true },
    "position": [{ "time": 0, "value": [0, 1, 0] }, { "time": 30, "value": [0, 1, 4] }],
    "rotation": [0, 90, 0], "scale": [1, 1, 1],
    "color": [1, 0.5, 0.2], "alpha": [{ "time": 0, "value": 1 }, { "time": 30, "value": 0 }], "brightness": 2
  }]
}
```

Only `model` is required. Times are frames at 30 per second; an element's keys count from its own start. Metres, Y up, +Z ahead. Every
channel takes one value or a list of keys. `rotation` is in degrees (applied Z, X, Y), or give `quaternion`. `texture` is a PNG / DDS /
ATEX next to the file or a game path. `blend` is any of the game's draw modes. `bind.point` is 0 (the feet), `"ground"` or a bind point id.
`mask` is a second texture that thins the first (its alpha counts); it reads the mesh's second UVs and `maskScroll` moves it. `uv` and `maskUv` key the same: `{ "scale": [1, 1], "scroll": [0, 0], "rotation": 0 }`, each one value or keys (turned in degrees and stretched about the texture's middle, then moved; it replaces `scroll`). With `"step": true` in it the scroll keys jump instead of gliding, for sheets of pictures. `border` and `maskBorder` are `Repeat`, `Clamp` or `Mirror`.
`layers` is the long way to write `mask`: up to three more textures, `{ "texture": "b.png", "color": "Multiply", "alpha": "Multiply", "border": "Repeat", "scroll": [0, 0] }`, put over the first in order. `color` is `Multiply`, `Add`, `Subtract`, `Max` or `Min`, `alpha` is `Multiply`, `Max`, `Min` or `None`; each reads the mesh's next UVs (`TEXCOORD_1` to `_3`) and has its own `uv` or `scroll`.
`fresnel` (`{ "edge": [1, 1, 1, 1], "middle": [0, 0, 0, 0], "power": 1 }`) multiplies the colour by `edge` where the surface turns away from the camera and by `middle` where it faces it; both take keys. The middle's alpha only darkens its colour, unless `"separateAlpha": true` writes it as an alpha, which a `Blend` element needs to turn see-through. `normal` (`{ "texture": "n.png", "power": 1 }`) is a normal map for it.
`distortion` (`{ "texture": "noise.png", "power": 0.2, "targets": [0, 1] }`) moves the UVs of the textures in `targets` (0 is `texture`, 1 to 3 the `layers`) by (value - 0.5) x `power`, red along U and green along V. `distortion` and `normal` have their own `border`, `uv` and `scroll` too.
A mesh has four sets of UVs, taken in the order `texture`, `layers`, `distortion`, `normal`. `"uvOf": 0` in any but the first reads the set of that earlier texture, with its movement, instead of a new one; `distortion` is switched on by set, so textures sharing one are moved together.
`palette` (`{ "texture": "ramp.png", "offset": 0 }`) looks every channel of the first texture up along the ramp's width, moved by `offset`: a step in the ramp's alpha and a moving offset dissolve the element. With `"bind": { "to": "caster", "point": 33, "travel": 9 }`
the element flies from the caster's point to the middle of the target in that many frames, whatever the distance. `priority` decides what is drawn over what (0 to 15, higher is later, 2 without it), `life` is how long each copy lasts when that is not the whole element.
`sound` (a game .scd, with `soundNumber`) plays when the element starts; replacing a skill's effect silences the skill unless its sound is taken over.
`count` and `interval` repeat the element; with `emitFrom` (a mesh) the copies appear at its vertices and leave at `speed` metres per frame (`speedScale` keys what is left of it, `emitScale` moves those places apart). `positionRandom` and `rotationRandom` are how far each copy may differ either way, per axis.
`carry` (`{ "position": [0, 1, 0], "rotation": [{ "time": 0, "value": [0, 0, 0] }, { "time": 60, "value": [0, 360, 0] }] }`, or `quaternion`) places and turns what the copies leave from, counted from the element's start; they follow it for life, so a turn makes them circle. `emitFrom` is then measured from that place.
`solid` (true) makes a `Blend` element hide what is behind it and keeps it from fading out next to the body or the ground.
`morph` turns the mesh into other shapes of itself: `"morph": { "shapes": ["b.glb", "c.glb"], "curve": [{ "time": 0, "value": 0 }, { "time": 15, "value": 2 }], "loop": false }`.
The curve's value is a place in the list (0 the `model`, 1 the first shape, 1.5 half way to the second). Every shape needs the same vertices and
faces in the same order; one or two shapes besides the model, as the game's own effects never have more.
`skin` covers the character's own body instead of a mesh: `"skin": { "edge": [5, 5, 6], "middle": [1, 1, 1], "power": 0.4, "texture": "coat.png", "tile": 2, "amount": [keys 0..1] }`.
A curve holds at most 90 keys (the longest in the game's own effects has 95; one with 224 was not drawn and the game stopped responding). Position, rotation, scale and UV curves are thinned to fit; colour, alpha, brightness, `fresnel`, `skin` and `morph` curves lose only keys that make no visible difference and are refused if still longer, as is stepped scroll. Keep one model below 12,966 vertices and 59,772 indices (19,924 triangles), the most any of the game's effects uses: more gives a warning.

`look` (`"vfx/….avfx#3"`) takes the material of a game effect's particle instead of `texture`; with `"proxy": true` the whole particle, so `model` is not needed. `vfx spec <effect.avfx> --out x.json` writes this format.

### Templates

The editor's effect templates (`src/VfxEditor/Files/Templates/*.json`) are descriptions like these with two additions. A `template` block gives
`order`, `title`, `help`, `use` (texts as `中文¦English`), `group` (`attack`, `support` or `mood`) and the default colours `main` and `accent`. And a `color` may be a name: `main`, `accent`
or `white`, each also with `-light` or `-dark`, which the chosen colours are put in for. A `.png` of the same name is the picture in the list. A
new `.json` in that folder is a new template. Those that come with the editor are drawn by `make.py` and `more.py` in `tools/effect-templates`, their pictures by `pictures.py`.
From the command line: `vfx template` lists them, `vfx template slash --main #40ff80 --size 1.5 --length 2 --out x.pmp` makes one; over MCP
`vfx_list_templates` and `vfx_make_template`.
