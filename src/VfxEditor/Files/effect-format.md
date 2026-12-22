# Effect description, version 1 / 特效描述

An effect is a list of `elements`. Each is one mesh with a texture, drawn additively or blended, that lives from frame `start` to frame `end`,
moves, turns, scales and changes colour in between. With `count` or `interval` it is many copies: sparks, petals, smoke.

```json
{
  "format": "ffxiv-vfx-spec", "version": 1, "name": "healing_ring", "main": "#58ff9a", "accent": "#fff2a8",
  "elements": [
    { "name": "圆环 ring", "model": "shape:ground", "texture": "parts/wave.png", "start": 0, "end": 50, "blend": "Add",
      "position": [0, 0.05, 0], "color": "main", "brightness": 1.5,
      "scale": [{ "time": 0, "value": [0.3, 1, 0.3] }, { "time": 15, "value": [1.6, 1, 1.6] }],
      "alpha": [{ "time": 0, "value": 0 }, { "time": 8, "value": 1 }, { "time": 35, "value": 1 }, { "time": 50, "value": 0 }] },
    { "name": "光点 sparks", "model": "parts/quad.glb", "texture": "parts/star.png", "start": 5, "end": 40, "life": 25, "facing": "CameraBillboard",
      "interval": 2, "count": 2, "emitFrom": "shape:rise?radius=1.3", "speed": 0.05, "scale": [0.08, 0.08, 0.08], "color": "accent",
      "alpha": [{ "time": 0, "value": 0 }, { "time": 5, "value": 1 }, { "time": 25, "value": 0 }] }
  ]
}
```

## Rules of thumb / 经验

- Frames, 30 a second. An element's keys count from its own `start`; a copy's from its own birth. Metres, Y up, +Z is ahead of the character, whose feet are at the origin and who is about 1.7 tall. A target usually stands 3 to 6 metres ahead.
- With `interval`, `end` is when no more copies appear; the last ones live on for `life` frames. To be over at frame 60 with a `life` of 25, `end` is 35.
- Much `brightness` washes a colour out towards white: 1 to 2 keeps it.
- Let everything end: bring `alpha` to 0 at the end of each element. Skills last 1 to 3 seconds; no effect of the game lasts over 20.
- `Add` glows and black in its texture is nothing; use `Blend` for what hides things: smoke, petals, rock.
- Several layered elements look better than one: a bright white core, a coloured glow, something that moves outward, a few sparks.
- Flat things lie at `y` 0.03 to 0.1, or the ground hides them. Pictures that should always face the viewer need `"facing": "CameraBillboard"`.
- 90 keys a curve at most, 1000 copies at once at most, far fewer is better.
- Colours of the preview are matched to the game at night only.

## Written short / 简写

- Colours: `[r, g, b]` (1 is full, more glows), `"#rrggbb"`, or `"main"`, `"accent"` and `"white"`, each also with `-light` or `-dark`; what main and accent are is written once at the top. A later change of colour then keeps the shades in step.
- `"scale": 2` is `[2, 2, 2]`.
- Meshes without files: `shape:<name>?<option>=<number>&…`, listed below. Textures without files: `make:<Generator>?<Setting>=<number>&size=256`, for example `make:Ring?Radius=0.8`; also `time`, `tiling=1`, `polar=1`, `normal=1`. The generators are listed below; `vfx_effect_guide` with `textures` gives their settings.
- `parts/<file>` are the meshes and textures of the editor's own templates.

{shapes}

### Parts / 模板自带的素材

Meshes, metres before `scale`:

- `quad.glb` 2 x 2 square facing +Z, for anything that faces the camera; `petal.glb` a bent petal; `crystals.glb` a cluster of ice; `spikes.glb` flat spikes out of the middle
- `ball.glb` radius 1; `tube.glb` upright, radius 1, 1 high; `funnel.glb` a tornado; `wall.glb` a wall of light in a circle; `beam.glb`, `beam_tube.glb` 1 long along +Z
- `slash.glb`, `slash_edge.glb` a sword's sweep ahead of the character and its bright edge: move it with a `uv` scroll; `tail.glb` a trail behind something that flies; `orbit_tail.glb` one that circles; `wing_left.glb`, `wing_right.glb`
- for `emitFrom`: `from_ball.glb` every way, `from_feet.glb` up from the feet, `from_ground.glb` up from a wide patch, `from_around.glb` in a circle, `from_above.glb` falling, `from_beam.glb` along +Z, `from_cut.glb` off a slash

Textures, white, coloured by `color`:

- `glow.png` soft dot; `star.png` four-pointed glint; `smoke.png`; `flame.png` one tongue; `petal.png`; `feather.png`; `frost.png` ice branches; `ice.png` for crystals; `spike.png`; `arcs.png` sparks of lightning; `bolt_a.png`, `bolt_b.png` upright lightning; `column.png` upright light
- `wave.png` a thin ring; `circle_inner.png`, `circle_outer.png` the two halves of a magic circle; `swirl.png`
- made for the meshes: `slash.png`, `soft.png` (slashes), `tail.png` (tails), `beam.png` (beams), `rise.png` (walls, tubes), `strands.png`, `wind.png`, `hex.png` (tile, let them scroll), `cracks.png` (a `mask`)

{textures}

## All fields / 全部字段

A complete element:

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
