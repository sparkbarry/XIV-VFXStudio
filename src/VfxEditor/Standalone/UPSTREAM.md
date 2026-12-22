# Upstream VFXEditor code in this project

Everything under `src/VfxEditor/` except `Standalone/` is a copy of upstream
[Dalamud-VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) (MIT, `upstream/VFXEditor-LICENSE.txt`),
taken from the local AI edition 1.9.4.4 (`F:\0codex\ff14 mod\Dalamud-VFXEditor-main`).
The goal is to keep these files mergeable with future upstream releases.

## How the standalone build works

- `Standalone/Compat/` provides the Dalamud API surface upstream uses (ImRaii, Window/WindowSystem,
  FontAwesomeIcon, texture wraps, key enums, style colours) on top of Hexa.NET.ImGui.
  `ImGuiCompat.cs` fills the Dalamud-vs-Hexa ImGui binding gaps with C# 14 extension members.
- `Standalone/Host/` replaces the plugin composition root (`Plugin.cs`, `Plugin.Ui.cs`, `Dalamud.cs`):
  game data comes from Lumina, Penumbra is read from its config/mod folder, and everything that needs the
  running game (spawning, trackers, resource hooks) is an inert stand-in.
- Files excluded from compilation are listed in `VfxEditor.csproj` (resource hooks, trackers, spawn,
  in-game tools tabs, the plugin entry point).

## Line-level patches to upstream files

Each patch is one line, marked with a `standalone:` comment.

| File | Change | Why |
| --- | --- | --- |
| FileBrowser/FileBrowserDialog.Body.cs | `TableGetColumnName` → `TableGetColumnNameS` | Hexa returns `byte*` from the plain variant |
| Formats/AvfxFormat/Nodes/UiNodeGraphView.cs | `unsafe { }` around `drawList.AddText(font, …)` | Hexa overload takes `ImFont*` |
| Formats/AvfxFormat/Views/Sequencer/ImGuiSequencer.cs | same as above | same |
| Formats/TextureFormat/Ui/TextureView.cs | same as above | same |
| Formats/AvfxFormat/Curve/Lines/LineEditorGroup.cs | `partial`, one call to `StandaloneInput()` | box select and keys (`Standalone/Editor/CurveKeys.cs`) |
| Formats/AvfxFormat/Views/Sequencer/ImGuiSequencer.cs | `partial`, four calls | selecting several rows (`Standalone/Editor/TimelineKeys.cs`) |
| Formats/AvfxFormat/Timeline/… (AvfxTimelineItem, UiTimelineItemSequencer) | `Copy`, `CopyCommand` | Shift+D on the timeline |
| Formats/AvfxFormat/Assign/AvfxAssignCommand.cs | uses a texture layer's own node selects | new ones reset its texture later |
| FileBrowser/FileBrowserManager.cs | `try` around the dialog's callback | a file that could not be written closed the program |
| Formats/MdlFormat/MdlFile.cs | `MeshInstance` is made when first drawn and freed with the file | every model read kept about 6.5 MB of video memory |
| FileManager/FileManager.cs | no shortcuts while a text box is active | keys belong to the text |
| Formats/PapFormat (PapFile, PapAnimation, PapAnimationDropdown) | keeps Havok data in memory; movement, add and delete go to `Standalone/Editor/PapMotionPanel.cs`, which also picks the animation a file was opened for | upstream edits the game's Havok objects |
| Select/Tabs/Skeleton/SkeletonTabArmor | lists only gear that has the file (.phyb, .sklb, …) for some race | upstream lists every head and body piece, most with an empty path list |
| Formats/PbdFormat (PbdFile, PbdDeformer) | the tree names races, the selected entry says who it is for, bones show what they change (`Standalone/Editor/PbdNames.cs`) | upstream shows bare skeleton ids and bone names |
| Formats/SklbFormat/SklbFile.cs | writes through `HavokBones.HavokBytes`; no Mappings tab | same |
| Interop/Havok/HavokBones.cs | reads and writes through `Standalone/Core/SkeletonEdit.cs` | same |
| Utils/Gltf/GltfModel.cs | emitter vertices are numbered across meshes | numbers repeated with several meshes |
| Formats/PbdFormat/PbdFile.cs | `unsafe { }` around `SetDragDropPayload(…, null, 0)` | Hexa overload takes `void*` |
| Formats/TmbFormat/TmbFile.cs | same | same |
| Library/LibraryManager.cs | same | same |
| Utils/UiUtils.cs | same | same |
| Formats/AvfxFormat/Curve (AvfxCurveData, LineEditor, LineEditorGroup) | a few calls into `Standalone/Editor/CurveKeys.cs` and `Core/CurveShapes.cs` | tools, handles, zoom; draws what the game evaluates |
| Formats/AvfxFormat/Nodes (AvfxNodeSelect, AvfxNodeSelectList, AvfxNodeGroup) | an id per choice; keeps -2 | nodes with the same name could not be chosen; -2 became -1 when a binder was added |
| Formats/AvfxFormat/Views (Sequencer, Nodes) | the preview's controls and playhead, zoom, colours; which node is drawn | `Standalone/Editor/Playback.cs` |
| Formats/AvfxFormat/Views/Sequencer, Timeline (AvfxTimelineItem, UiTimelineItemSequencer) | clipboard, changes after drawing, never an empty button | Ctrl+C / V; crashes |
| FileManager/FileManager.cs | page copy / paste keys give way to lists and curves | same |
| Formats/AvfxFormat/Particle/AvfxParticle.cs | `Standalone/Core/EffectRepair.cs` before writing | the game crashes without some texture layers |
| Formats/AvfxFormat/Model (AvfxIndex), DirectX/Model/ModelPreview.cs | unsigned indexes; a broken face shows as nothing | models over 32767 vertices crashed the editor |
| Formats/AvfxFormat/Emitter/AvfxEmitterItem.cs | `value: 0` | a new item's delay was written as one byte |
| Localization/UiText.cs | caches the translation alone, shown through `Standalone.Gui.Upstream` | labels in one language |
| Utils/UiUtils.cs (`EnumComboBox`), Parsing/Enums/ParsedEnum.cs | `Standalone.Gui.Choice` | proper Chinese names for choices |
| FileManager/FileManager.Ui.cs, FileManagerDocument.cs, Interfaces/IFileManager.cs, Formats/AvfxFormat/AvfxDocument.cs | the docked interface has one line for the file, what it replaces, undo and the rest (`Standalone/Editor/DocumentLine.cs`); old pages and the classic interface keep the upstream rows | six rows of buttons over every editor |
| Ui/Export/PenumbraDialog.cs | `new(…)` → `new System.Numerics.Vector2(…)` | target-typed `new` is ambiguous between Hexa overloads |
| Formats/MtrlFormat/MtrlFile.cs | `partial`; another shader name reads its package again, also from the open mod; `Pages.MaterialPage` draws the page | every constant with its default, presets (`Standalone/Core/MaterialSettings.cs`, `MaterialPreset.cs`) |
| Formats/MtrlFormat/Data/Table/MtrlTableBase.cs, Data/Color/MtrlColorRowSplitView.cs | the row chosen, the row under the mouse, rows no texture uses folded away, the chosen row marked and scrolled into view | the preview marks the row and goes to it (`VfxEditor.App/MaterialView.cs`) |
| Formats/MtrlFormat/Stm/StmFile.cs | `GetDye` reads the dye colours (upstream returned null) | dyes in the preview (`Standalone/Preview/MaterialRows.cs`) |
| Formats/MdlFormat/Mesh/MdlMesh.cs | `MaterialName` | whether a model has the vertex data a shader reads (`Standalone/Core/MaterialModel.cs`) |
| DirectX/RenderInstance.cs, DirectX/Model/ModelInstance.cs | nothing is made or removed without a `DirectXManager` | files are read where nothing is drawn (`vfx model-check`) |
| FileManager/FileManagerBase.cs | `DrawLineIn` | the document line in another window that changes the same file (`Standalone/Editor/DocumentLine.cs`) |
| FileManager/Interfaces/IFileManager.cs | `ShownDocument`, `ShowDocument` | going back to the document that was shown |
| Formats/AvfxFormat/AvfxFile.Export.cs, AvfxFile.Import.cs | names of exported nodes are written and read as UTF-8 | names in other languages were lost |
| Formats/PhybFormat (PhybFile, Simulator/PhybSimulator, Simulator/Chain/PhybChain) | `Pages.PhysicsPage` draws the page; `DrawCollisions`, `DrawValues`, `DrawNodes` | one physics page with the list beside it |
| Formats/ShpkFormat/ShpkFile.Report.cs | `VertexInputs`, `Inputs` | the vertex data a shader reads (`Standalone/Core/ShaderFacts.cs`, `MaterialModel.cs`) |
| Formats/SklbFormat (SklbFile, Bones/SklbBones, Layers/SklbLayers) | `Pages.SkeletonPage` draws the page; `DrawHeader`, `Chosen`, `Layers` / `All` and the import and export dialogs are public | the skeleton page and the bone marked in the preview |
| Interop/Havok/HavokBones.cs | `MappingNames` | the skeleton page lists the mappings |
| Ui/Components/Dropdowns/Dropdown.cs, SplitViews/SplitView.cs, SplitViews/UiSplitView.cs | a choice calls `Standalone.Reveal.Click` | the preview marks what was clicked |
| VfxEditor.csproj | copies `dist/ffxiv_vfx.zip` to `Files/Blender` | the program installs the Blender add-on itself |

## Merging a new upstream release

1. Copy the new upstream `VFXEditor/` over `src/VfxEditor/` (keep `Standalone/`, `VfxEditor.csproj`, `lib/game/`).
2. Re-apply the patches above (search for `standalone:` in the old copy).
3. Build; new Dalamud API uses show up as compile errors and are fixed in `Standalone/Compat`.

### Kinedrivers (`.kdb`)

`KdbFile.UpdateSkeleton` reads the bone names without the game's Havok (`SimpleSklb.BoneNames`); `GetSklbPath` found no base skeleton (a stray quote) and failed
on local files with other names; `SkeletonSelector` survives a skeleton it cannot read.

### Extended physics (`EPHB`)

Upstream looked for the pack at the end of a file by padding to 16, though the game pads to 8, so every other `.phyb` lost its extended physics when written.
`PackReader` now goes by the footer, `Pack.Write` counts the padding, and `PhybExtended` writes unchanged data back as it was (542 of 542 hair and gear files
checked are read; those the schema cannot parse are kept as they are). Also in `PhybFile.cs` and `PhybSkeletonView.cs`.

### Integer column widths (`TableSetupColumn`)

Hexa generates `TableSetupColumn(label, flags, uint userId)` next to `(label, flags, float initWidth)`.
C# binds an integer literal such as `200` to the `uint` overload, so the column got width 0 (e.g. the
select dialog's item list was invisible). Every 3-argument call with an integer literal now uses a float
literal (`200f`), marked `// standalone: float width, not Hexa userId overload`:
FileBrowserDialog.Body.cs, FileManagerDocumentWindow.cs, LineEditorGroup.cs, PbdFile.cs, ShpkFile.cs,
SelectTab.cs, SelectListTab.cs, CommandTable.cs, ExportDialogCategory.cs, PenumbraImportDialog.cs.

Other float-vs-integer overload pairs in Hexa (found by scanning the binding) were checked against upstream
calls and need no change: `DragInt*` (upstream passes a float speed), `AddCircle`/`AddEllipse`
(integer literal means segments in both bindings), `PlotLines`/`PlotHistogram` (unused).

### Editor improvements from the feedback document

- `AvfxNodeDropdownView.Draw()` selects the first item when nothing is selected, so a tab opens on something.
- `AvfxParticle.Draw()` calls `SimpleAnimSync`: turning on "Use Simple Animation" also turns on the simple animation block, and the other way round.
- `LineEditorGroup` paste falls back to matching curves by axis, so X/Y/Z can be pasted into the random XR/YR/ZR curves.
- Number fields are dragged (`Standalone.Editor.Scrub`, marked `/* standalone: dragged */`): left and right with the mouse, up and down with the arrow keys.
  ParsedFloat/2/3/4, ParsedDouble2/3/4, UiParsedFloat2/3/4, AvfxCurveKey value, AvfxMain combined scale and UiUtils angle fields.
- `UiText.Text` asks `Standalone.UiPhrases.Find` first. That lookup starts with `Standalone.NaNames`, generated from the human translation in
  VFXEditorNA (https://github.com/NotaNaruse/VFXEditorNA, `Utils/UiNames.cs` and `Utils/UiTabNames.cs`). Enum choices use its typed and plain enum tables.

## AE-style timeline (standalone)

- `Formats/AvfxFormat/Views/Sequencer/ImGuiSequencer.cs`: `BarsOnly` mode — the canvas takes the full width and the selected item is not drawn beside it (the App's timeline window shows it in its own column).
- `Formats/AvfxFormat/Timeline/AvfxTimeline.cs`: `DrawSettings()` draws the binder select and the timeline's own items, for the App's settings tab.
- `Standalone/Editor/Playback.cs` (`Elsewhere`): a button that opens the timeline or curves in the bottom panel.

## Models without a device

- `Formats/MdlFormat/MdlFile.cs`: `MeshInstance` is made when it is first drawn and goes with the file, so that `vfx model-check` can read .mdl files on any machine and a file that is only read costs no graphics memory.

## Saving to a place the user chose

- Save dialogs and "write back" (`FileManager/FileManagerDocument.cs`, `Utils/UiUtils.cs`, `Ui/Export`, and the export buttons under `Formats/`) go through `Standalone/Core/SlotFxMod.cs`, which refuses to overwrite SlotFX's own files.
