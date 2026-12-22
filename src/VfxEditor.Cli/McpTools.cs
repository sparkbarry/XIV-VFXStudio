#nullable enable
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli;

/// <summary>
/// MCP tools for the standalone editor. Every tool returns the editor's {ok, data | error} JSON envelope.
/// Edits go through the upstream command system, so undo/redo cover AI and human edits alike.
/// Nothing touches the game: game files are read from the install, and writes only happen in vfx_save.
/// </summary>
[McpServerToolType]
public sealed class McpTools( EditorSession session ) {
    private static string Out( JsonObject result ) => result.ToJsonString( new JsonSerializerOptions {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    } );

    // ----- environment and resources -----

    [McpServerTool( Name = "vfx_status", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Editor environment: game install, version, supported formats, open documents / 读取环境：游戏目录、版本、支持格式、已打开文档" )]
    public string Status() => Out( session.Status() );

    [McpServerTool( Name = "vfx_find_paths", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Search known game file paths by space-separated substrings and/or extension, e.g. query='mon_sp fire' extension='avfx' / 按关键字和扩展名搜索已知游戏路径" )]
    public string FindPaths(
        [Description( "Space-separated substrings, all must match / 空格分隔的关键字，需全部匹配" )] string query = "",
        [Description( "Extension filter without dot, e.g. avfx, tmb, pap / 扩展名过滤" )] string extension = "",
        [Description( "Max results 1..500 / 最多结果数" )] int limit = 50 ) => Out( session.FindPaths( query, extension, limit ) );

    [McpServerTool( Name = "vfx_exists", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Check whether a path exists locally or in the game data / 检查路径是否存在于本地或游戏数据" )]
    public string Exists( [Description( "Game path or local file path" )] string path ) => Out( session.Exists( path ) );

    // ----- documents -----

    [McpServerTool( Name = "vfx_open", Destructive = false, OpenWorld = false )]
    [Description( "Open a game path (read from the install) or a local file; returns a documentId and its load-time round-trip status / 打开游戏路径或本地文件，返回文档 ID 与读写校验状态" )]
    public string Open( [Description( "e.g. vfx/common/eff/cmc_d0m.avfx or D:\\mods\\x.avfx" )] string path ) => Out( session.Open( path ) );

    [McpServerTool( Name = "vfx_documents", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "List open documents with their undo/redo and unsaved state / 列出已打开文档" )]
    public string Documents() => Out( session.List() );

    [McpServerTool( Name = "vfx_close", Destructive = false, OpenWorld = false )]
    [Description( "Close a document and discard unsaved edits / 关闭文档并丢弃未保存修改" )]
    public string Close( string documentId ) => Out( session.Close( documentId ) );

    [McpServerTool( Name = "vfx_inspect", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Read the parsed object tree with bounded depth. path example: Main.Emitters[0] or Main.Particles[2].Life. Use the field names you see to go deeper / 有界读取解析后的对象树，可通过 path 逐层深入" )]
    public string Inspect(
        string documentId,
        [Description( "Dotted field path; empty = whole file" )] string path = "",
        [Description( "Depth 1..10" )] int depth = 4,
        [Description( "Max items per list 1..500" )] int items = 50 ) => Out( session.Inspect( documentId, path, depth, items ) );

    [McpServerTool( Name = "vfx_parameter", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Describe one writable parameter: type, current value, assigned flag, enum names. Path must end in .Value / 读取可写参数的类型、当前值和枚举名" )]
    public string Parameter( string documentId, [Description( "e.g. Main.Particles[0].Life.Value" )] string path ) => Out( session.Parameter( documentId, path ) );

    [McpServerTool( Name = "vfx_set", Destructive = false, OpenWorld = false )]
    [Description( "Set one parameter in memory as a single undo step (does not write to disk). Enums use names, vectors use arrays. Pass expected to refuse if the value changed since you read it / 修改一个参数（一次撤销记录，不写盘）" )]
    public string Set(
        string documentId,
        [Description( "Parameter path ending in .Value" )] string path,
        [Description( "New value: number, bool, string, enum name, or [x,y(,z,w)]" )] JsonElement value,
        [Description( "Optional: the value you last read; the edit is refused if it no longer matches" )] JsonElement? expected = null ) {
        var arguments = new JsonObject { ["path"] = path, ["value"] = JsonNode.Parse( value.GetRawText() ) };
        if( expected.HasValue && expected.Value.ValueKind != JsonValueKind.Undefined ) arguments["expected"] = JsonNode.Parse( expected.Value.GetRawText() );
        return Out( session.Set( documentId, arguments ) );
    }

    [McpServerTool( Name = "vfx_undo", Destructive = false, OpenWorld = false )]
    [Description( "Undo the last edit in a document / 撤销" )]
    public string Undo( string documentId ) => Out( session.Undo( documentId ) );

    [McpServerTool( Name = "vfx_redo", Destructive = false, OpenWorld = false )]
    [Description( "Redo the next edit in a document / 重做" )]
    public string Redo( string documentId ) => Out( session.Redo( documentId ) );

    [McpServerTool( Name = "vfx_save", Destructive = true, OpenWorld = false )]
    [Description( "Write the document to a local file. The output is parsed again first and nothing is written if it does not read back. Never touches game files; refuses to overwrite unless overwrite=true / 写入本地文件，写入前回读校验" )]
    public string Save( string documentId, [Description( "Local output file path" )] string outputPath, bool overwrite = false ) =>
        Out( session.Save( documentId, outputPath, overwrite ) );

    [McpServerTool( Name = "vfx_logs", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Read editor diagnostics after a sequence number / 增量读取诊断日志" )]
    public string Logs( long since = 0, int limit = 100 ) => Out( session.Logs( since, limit ) );

    // ----- preview -----

    private static CallToolResult Image( Func<EditorSession.RenderResult> render ) {
        try {
            var result = render();
            return new CallToolResult {
                Content = [
                    new TextContentBlock { Text = Out( VfxEditor.Automation.Wire.Success( result.Info ) ) },
                    ImageContentBlock.FromBytes( result.Png, "image/png" ),
                ],
            };
        }
        catch( Exception e ) when( e is ArgumentException or NotSupportedException or FileNotFoundException ) {
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = Out( VfxEditor.Automation.Wire.Error( "invalid_argument", e.Message ) ) }] };
        }
    }

    [McpServerTool( Name = "vfx_add_node", Destructive = false, OpenWorld = false )]
    [Description( "Add a node to an effect: a default one, a copy of an existing one (copyOf), or one from another open effect with everything it uses (fromDocumentId). Returns the new indexes; link it with vfx_set on an index field / 新增节点：默认、复制或从别的特效带入" )]
    public string AddNode( string documentId, [Description( "timeline, emitter, particle, effector, binder, texture or model" )] string kind, int copyOf = -1, string fromDocumentId = "" ) => Out( session.AddNode( documentId, kind, copyOf, fromDocumentId ) );

    [McpServerTool( Name = "vfx_remove_node", Destructive = false, OpenWorld = false )]
    [Description( "Remove a node. Later ones of its kind move up by one; links to it become empty / 删除节点" )]
    public string RemoveNode( string documentId, string kind, int index ) => Out( session.RemoveNode( documentId, kind, index ) );

    [McpServerTool( Name = "vfx_batch", Destructive = false, OpenWorld = false )]
    [Description( "Change many nodes at once, as one undo step: recolour, resize, speed up, delay, hide, copy or delete part of an effect or all of it / 批量修改节点" )]
    public string Batch( string documentId, [Description( "Such as [\"particle:0\", \"particle:3\"] or [\"particle:*\", \"emitter:*\"]" )] string[] nodes,
        [Description( "move, rotate, circle, scale, recolor, tint, speed, delay, offset, show, hide, delete, duplicate" )] string action,
        [Description( "move: metres x,y,z; rotate: degrees x,y,z; circle (keys for going round): plane 0 XY / 1 XZ / 2 YZ, radius in metres, degrees per second, start angle, metres gained each turn; scale: factor, or x,y,z; recolor: hue degrees, saturation, brightness, opacity factors; tint: r,g,b; speed: factor; delay: frames; offset: frames that looping keys go round by (each further node by that much more)" )] float[]? values = null ) => Out( session.Batch( documentId, nodes, action, values ) );

    [McpServerTool( Name = "vfx_add_item", Destructive = false, OpenWorld = false )]
    [Description( "Add an entry to a list inside a node: Main.Emitters[0].Particles (what it creates), Main.Emitters[0].Emitters, Main.Timelines[0].Items, Main.Schedulers[0].Items, Main.Particles[0].UvSets. Then fill it in with vfx_set / 在节点的列表里新增一项" )]
    public string AddItem( string documentId, string path ) => Out( session.AddItem( documentId, path ) );

    [McpServerTool( Name = "vfx_remove_item", Destructive = false, OpenWorld = false )]
    [Description( "Remove an entry from a list inside a node, by path such as Main.Emitters[0].Particles[1] / 删除节点列表里的一项" )]
    public string RemoveItem( string documentId, string path ) => Out( session.RemoveItem( documentId, path ) );

    [McpServerTool( Name = "vfx_assign", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Switch an optional part of an effect on or off, such as Main.Particles[0].Scale / 启用或关闭特效的可选部分" )]
    public string Assign( string documentId, string path, bool assigned ) => Out( session.Assign( documentId, path, assigned ) );

    [McpServerTool( Name = "vfx_curve", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Read or write animation curves. A node path (Main.Particles[0]) lists its curves; with keys, replaces one curve (Main.Particles[0].Scale.X). Times are frames, 30 per second / 读写曲线关键帧" )]
    public string Curve( string documentId, string path,
        [Description( "JSON array of {time, value, type?: Linear|Spline|Step, tangentIn?, tangentOut?}; value is [r,g,b] for colours and degrees for angles" )] string keys = "",
        [Description( "Before the first key: Const, Repeat, Add" )] string? before = null, [Description( "After the last key" )] string? after = null, string? random = null ) =>
        Out( session.Curve( documentId, path, string.IsNullOrWhiteSpace( keys ) ? null : JsonNode.Parse( keys ) as JsonArray ?? throw new ArgumentException( "keys must be a JSON array" ), before, after, random ) );

    [McpServerTool( Name = "vfx_animations", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "List the animations in a .pap / 列出动作文件里的动作" )]
    public string Animations( string path ) => Out( session.Animations( path ) );

    [McpServerTool( Name = "vfx_export_animation", Destructive = true, OpenWorld = false )]
    [Description( "Write an animation with its skeleton and the preview character's body as glTF, for Blender / 导出动作到 Blender" )]
    public string ExportAnimation( [Description( ".pap: game path or file" )] string path, [Description( ".glb or .gltf to write" )] string output, [Description( "Default: the first body clip" )] string clip = "", bool overwrite = false ) => Out( session.ExportAnimation( path, clip, output, overwrite ) );

    [McpServerTool( Name = "vfx_import_animation", Destructive = true, OpenWorld = false )]
    [Description( "Replace an animation with one from a glTF file (bones matched by name), or a BVH / VMD / FBX from another skeleton (Mixamo, Unity humanoid, MMD names; retargeted). Without output it stands in for the game's file: previews show it and vfx_export_mod includes it / 从 glTF 导入动作" )]
    public string ImportAnimation( [Description( ".pap whose clip is replaced" )] string path, [Description( "glTF, BVH, VMD or FBX file" )] string file, string clip = "", [Description( "Animation in the file; default: one named like the clip, or the first" )] string animation = "",
        [Description( "Write a .pap here instead" )] string output = "", [Description( "Also adapt it for the other races that have their own file" )] bool otherRaces = true, bool overwrite = false ) => Out( session.ImportAnimation( path, clip, file, animation, output, otherRaces, overwrite ) );

    [McpServerTool( Name = "vfx_export_skeleton", Destructive = true, OpenWorld = false )]
    [Description( "Write a .sklb skeleton as glTF / 导出骨架" )]
    public string ExportSkeleton( string path, string output, bool overwrite = false ) => Out( session.ExportSkeleton( path, output, overwrite ) );

    [McpServerTool( Name = "vfx_import_skeleton", Destructive = true, OpenWorld = false )]
    [Description( "Change a .sklb from a glTF file: bones move to where the file has them, new bones are added. Without output it stands in for the game's file and is exported with the mod / 导入骨架修改" )]
    public string ImportSkeleton( string path, string file, string output = "", bool overwrite = false ) => Out( session.ImportSkeleton( path, file, output, overwrite ) );

    [McpServerTool( Name = "vfx_export_spec", Destructive = true, OpenWorld = false )]
    [Description( "Take an effect apart into a description file with its meshes, textures, movement and colours, to change in Blender or by hand and build again with vfx_import_spec / 把特效拆成网格和运动，供 Blender 修改" )]
    public string ExportSpec( [Description( "Document id, game path or .avfx file" )] string effect, [Description( ".json to write; meshes and images go next to it" )] string output, [Description( "How many frames to record" )] int frames = 300, bool overwrite = false ) => Out( session.ExportSpec( effect, output, frames, overwrite ) );

    [McpServerTool( Name = "vfx_import_spec", Destructive = false, OpenWorld = false )]
    [Description( "Build an effect from a description file (JSON + glTF meshes, see blender/README.md): meshes with textures, colours, movement and timing. Opens the result and puts it in place of the path it replaces / 从特效描述文件生成特效" )]
    public string ImportSpec( string path ) => Out( session.ImportSpec( path ) );

    [McpServerTool( Name = "vfx_list_templates", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "List the ready-made effects to start from, with what each is for / 列出特效模板和用途" )]
    public string ListTemplates() => Out( session.ListTemplates() );

    [McpServerTool( Name = "vfx_make_template", Destructive = false, OpenWorld = false )]
    [Description( "Make an effect from a template in chosen colours, size and length, and open it to edit, render and export / 用模板生成特效" )]
    public string MakeTemplate( [Description( "Template id from vfx_list_templates" )] string template, [Description( "Main colour: #rrggbb, or r,g,b from 0 to 1" )] string main = "", [Description( "Second colour" )] string accent = "",
        [Description( "Times as large, 0.2 to 5" )] float size = 1, [Description( "Times as long, 0.25 to 4" )] float length = 1, string name = "", [Description( "Game path of the .avfx it stands in for" )] string replaces = "" ) {
        EffectTemplates.Options options;
        try { options = new( EffectTemplates.ParseColour( main ), EffectTemplates.ParseColour( accent ), size, length, name, replaces ); }
        catch( ArgumentException e ) { return Out( VfxEditor.Automation.Wire.Error( "invalid_argument", e.Message ) ); }
        return Out( session.MakeTemplate( template, options ) );
    }

    // ----- make, look, change, look again -----

    [McpServerTool( Name = "vfx_effect_guide", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "How to write an effect description for vfx_make_effect: every field, the meshes and textures that need no files, and an example. Read it once before writing one / 特效描述的写法：全部字段、不需要文件的网格和贴图、例子；写之前先读一次" )]
    public string EffectGuide( [Description( "Empty for all of it, or textures: every generator with its settings / 留空是全文，textures 是全部贴图生成器和参数" )] string topic = "" ) => Out( session.Guide( topic ) );

    [McpServerTool( Name = "vfx_template_spec", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "The description a ready-made effect is built from, in chosen colours, size and length: change it and give it to vfx_make_effect. Good to learn from / 取模板的特效描述，改完交给 vfx_make_effect" )]
    public string TemplateSpec( [Description( "Template id from vfx_list_templates" )] string template, [Description( "Main colour: #rrggbb" )] string main = "", [Description( "Second colour" )] string accent = "",
        [Description( "Times as large, 0.2 to 5" )] float size = 1, [Description( "Times as long, 0.25 to 4" )] float length = 1 ) {
        try { return Out( session.TemplateSpec( template, new( EffectTemplates.ParseColour( main ), EffectTemplates.ParseColour( accent ), size, length, null, null ) ) ); }
        catch( ArgumentException e ) { return Out( VfxEditor.Automation.Wire.Error( "invalid_argument", e.Message ) ); }
    }

    [McpServerTool( Name = "vfx_make_effect", Destructive = false, OpenWorld = false )]
    [Description( "Build an effect from a description (see vfx_effect_guide) and open it. All mistakes are listed at once and nothing is made until there are none. Building again under the same name replaces the earlier one / 按特效描述生成特效并打开；一次列出全部错误；同名再生成会替换之前的" )]
    public string MakeEffect(
        [Description( "The description, a JSON object with elements" )] JsonElement spec,
        [Description( "Name in a-z, 0-9 and _; empty takes the one in the description" )] string name = "",
        [Description( "Game path of the .avfx it stands in for" )] string replaces = "",
        [Description( "Folder of .glb and .png files it names, if any" )] string folder = "",
        [Description( "Only look for mistakes / 只检查" )] bool checkOnly = false ) {
        JsonNode? given;
        try { given = JsonNode.Parse( spec.ValueKind == JsonValueKind.String ? spec.GetString()! : spec.GetRawText() ); }
        catch( JsonException e ) { return Out( VfxEditor.Automation.Wire.Error( "invalid_argument", $"spec 不是有效的 JSON / is not valid JSON: {e.Message}" ) ); }
        return Out( given is JsonObject description ? session.MakeEffect( description, name, replaces, folder, checkOnly ) : VfxEditor.Automation.Wire.Error( "invalid_argument", "spec 应是 JSON 对象 / should be a JSON object" ) );
    }

    [McpServerTool( Name = "vfx_adjust", Destructive = false, OpenWorld = false )]
    [Description( "Change an open effect as a whole: colour, size, length, brightness, start, together one undo step. Every shade keeps its distance from the main colour, so check the parts with vfx_look and set those that land elsewhere with vfx_batch; white and what is left out stay. size also scales heights and speeds, length also slows or speeds up all movement / 整体改特效的颜色、大小、时长、亮度、开始时间，合为一步撤销；没写的不变" )]
    public string Adjust( string documentId,
        [Description( "New main colour: #rrggbb / 新的主色" )] string main = "", [Description( "New second colour / 新的第二色" )] string accent = "",
        [Description( "Times as large now, 0.2 to 5" )] float size = 1, [Description( "Times as long now: 0.5 plays it in half the time" )] float length = 1, [Description( "Times as bright now, 0.05 to 10" )] float brightness = 1,
        [Description( "Frames it starts later, 30 a second / 整体晚多少帧出现" )] int delay = 0 ) {
        try { return Out( session.Adjust( documentId, EffectTemplates.ParseColour( main ), EffectTemplates.ParseColour( accent ), size, length, brightness, delay ) ); }
        catch( ArgumentException e ) { return Out( VfxEditor.Automation.Wire.Error( "invalid_argument", e.Message ) ); }
    }

    [McpServerTool( Name = "vfx_look", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Look at an effect after a change: a picture row from its beginning to its end under one of how it was, the differences in length, size, colour, light and per particle, and what an export would complain about. Compare with what was asked for, and change again until it fits / 改完后看效果：前后对比图、长度大小颜色亮度的变化、每个粒子变了什么、导出检查；对照要求，不对就再改" )]
    public CallToolResult Look( string documentId,
        [Description( "begun: how it was when opened or made; last: at the last look; none" )] string compare = "begun",
        [Description( "Camera: side, front, back, top, caster, target" )] string view = "side",
        [Description( "Pictures a row, 2..10" )] int count = 6,
        [Description( "Distance from caster to target in metres" )] float targetDistance = 6,
        [Description( "List every particle with its colour, size, times and speed" )] bool parts = true ) =>
        Image( () => session.Look( documentId, compare, count, view, targetDistance, null, parts ) );

    // ----- materials -----

    [McpServerTool( Name = "vfx_material", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Read an open .mtrl: its shader, every constant the shader takes with its value and default, shader keys with the values they allow, and textures with missing ones marked. Constants without a confirmed meaning only have a number / 读取材质：着色器支持的全部常量（含默认值）、着色器键的可选值、贴图和缺少的贴图；用途没确认的常量只有编号" )]
    public string Material( string documentId,
        [Description( "Constants to list: changed, file (written in the material), common, all" )] string show = "file",
        [Description( "Only constants whose number, name or place has this text" )] string query = "" ) => Out( session.MaterialInfo( documentId, show, query ) );

    [McpServerTool( Name = "vfx_material_set", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Change settings of an open .mtrl as one undo step. Constants are added when the file does not have them; reset takes them out again, back to the shader's default. Ids are as vfx_material lists them / 修改材质设置，合为一步撤销；reset 恢复着色器默认值" )]
    public string MaterialSet( string documentId,
        [Description( "Constant id -> numbers, e.g. {\"0x29AC0223\": [0.5]}" )] Dictionary<string, float[]>? constants = null,
        [Description( "Shader key id -> value id" )] Dictionary<string, string>? keys = null,
        [Description( "Sampler name or id -> game path of a texture" )] Dictionary<string, string>? textures = null,
        [Description( "Constant or key ids to put back to the default, or \"all\"" )] string[]? reset = null,
        [Description( "Another shader package, e.g. characterlegacy.shpk; the settings stay" )] string shader = "" ) => Out( session.MaterialSet( documentId, shader, constants, keys, textures, reset ) );

    [McpServerTool( Name = "vfx_material_presets", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Material presets: cloth, leather, metal, glowing, see-through, glass, stockings, skin, hair, each taken from one of the game's own materials, and the user's own / 材质着色器预设：内置（取自游戏材质）和“我的”" )]
    public string MaterialPresets() => Out( session.MaterialPresets() );

    [McpServerTool( Name = "vfx_material_apply_preset", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Put a preset on an open .mtrl as one undo step: shader, keys, constants and sampling; texture paths and the colour table stay. Returns what changed, warnings, and textures the shader takes that the material has none for / 把预设写入材质（一步撤销），保留贴图和颜色表，并列出缺少的贴图" )]
    public string ApplyMaterialPreset( string documentId, [Description( "Id or name from vfx_material_presets" )] string preset,
        [Description( "Use the game's shared textures for missing ones where there are such / 用默认贴图补上" )] bool fill = false,
        [Description( "Only say what would change / 只预览，不写入" )] bool checkOnly = false ) => Out( session.ApplyMaterialPreset( documentId, preset, fill, checkOnly ) );

    [McpServerTool( Name = "vfx_material_save_preset", Destructive = false, OpenWorld = false )]
    [Description( "Keep how an open .mtrl is set up as one of the user's own presets / 把当前材质的设置存为“我的预设”" )]
    public string SaveMaterialPreset( string documentId, string name, [Description( "Write over a preset of the same name" )] bool replace = false ) => Out( session.SaveMaterialPreset( documentId, name, replace ) );

    // ----- my presets -----

    [McpServerTool( Name = "vfx_list_presets", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "List the user's own presets: effects and materials kept to use again, with their colours, length and category / 列出我的预设" )]
    public string ListPresets( [Description( "effect, material, or empty for all" )] string kind = "", string category = "", [Description( "Part of a name, category or description" )] string query = "" ) => Out( session.ListPresets( kind, category, query ) );

    [McpServerTool( Name = "vfx_save_preset", Destructive = false, OpenWorld = false )]
    [Description( "Keep an open effect, or only some of its nodes, as a preset with its models and every texture and sound that is not the game's own. Nodes come with what they use and what makes them appear / 把整个或部分特效存成我的预设" )]
    public string SavePreset( string documentId, string name, string category = "", string description = "", [Description( "Such as [\"particle:0\", \"emitter:*\"]; empty keeps the whole effect" )] string[]? nodes = null ) => Out( session.SavePreset( documentId, name, category, description, nodes ) );

    [McpServerTool( Name = "vfx_apply_preset", Destructive = false, OpenWorld = false )]
    [Description( "Make an effect from a preset in other colours, size and length, and open it; or add it to an open effect as one undo step / 套用我的预设，可换颜色、大小和时长" )]
    public string ApplyPreset( [Description( "Preset id or name" )] string preset, [Description( "New main colour: #rrggbb, or r,g,b from 0 to 1; empty keeps it" )] string main = "", [Description( "New second colour" )] string accent = "",
        [Description( "Times as large, 0.2 to 5" )] float size = 1, [Description( "Times as long, 0.25 to the preset's longest" )] float length = 1, [Description( "Name of the new effect" )] string name = "",
        [Description( "Game path of the .avfx it stands in for" )] string replaces = "", [Description( "Id of an open effect to add it to instead" )] string into = "" ) {
        EffectTemplates.Options options;
        try { options = new( EffectTemplates.ParseColour( main ), EffectTemplates.ParseColour( accent ), size, length, name, replaces ); }
        catch( ArgumentException e ) { return Out( VfxEditor.Automation.Wire.Error( "invalid_argument", e.Message ) ); }
        return Out( session.ApplyPreset( preset, options, into ) );
    }

    [McpServerTool( Name = "vfx_update_preset", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Rename a preset, put it in a category or describe it; leave out what stays / 给预设改名、分类、写说明" )]
    public string UpdatePreset( string preset, string? name = null, string? category = null, string? description = null ) => Out( session.UpdatePreset( preset, name, category, description ) );

    [McpServerTool( Name = "vfx_delete_preset", Destructive = true, OpenWorld = false )]
    [Description( "Delete a preset for good; effects made from it stay / 删除预设，不能撤销" )]
    public string DeletePreset( string preset ) => Out( session.DeletePreset( preset ) );

    [McpServerTool( Name = "vfx_export_presets", Destructive = true, OpenWorld = false )]
    [Description( "Write presets into one .vfxpreset file for others / 导出预设" )]
    public string ExportPresets( [Description( "Ids or names; empty for all" )] string[] presets, string output, bool overwrite = false ) => Out( session.ExportPresets( presets, output, overwrite ) );

    [McpServerTool( Name = "vfx_import_presets", Destructive = false, OpenWorld = false )]
    [Description( "Add the presets from a .vfxpreset file to the user's own / 导入预设" )]
    public string ImportPresets( string path ) => Out( session.ImportPresets( path ) );

    [McpServerTool( Name = "vfx_find_skills", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Find skills by name, job or path; gives the timelines they play / 按名称或职业查找技能" )]
    public string FindSkills( string query, int limit = 30 ) => Out( session.FindSkills( query, limit ) );

    [McpServerTool( Name = "vfx_replace_skill", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Make a skill look like another one: its animation, its effects and sounds, or both. Renders then show it (vfx_render_skill on the target's timeline) and vfx_export_mod includes it. Without a target, lists the replacements / 把一个技能的动作、特效换成另一个技能的" )]
    public string ReplaceSkill(
        [Description( "The skill that changes: name, id or chara/action/….tmb" )] string target = "",
        [Description( "The skill it will look like" )] string source = "",
        [Description( "all, motion or effects" )] string part = "all",
        [Description( "Undo the replacement of target, or every one without a target" )] bool remove = false ) =>
        Out( session.ReplaceSkill( target, source, part, remove ) );

    [McpServerTool( Name = "vfx_skill", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "What a whole skill plays: its animations and every effect with its start frame (30 per second). The path is an action timeline, chara/action/….tmb / 列出一个技能的动作和全部特效" )]
    public string Skill( string path ) => Out( session.Skill( path ) );

    [McpServerTool( Name = "vfx_render_skill", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Render a whole skill, animation and all its effects on the preview character, as a contact sheet (count 1 = one frame) / 渲染整段技能：角色动作加全部特效" )]
    public CallToolResult RenderSkill(
        [Description( "chara/action/….tmb" )] string path,
        int start = 0,
        [Description( "Last frame; 0 = the skill's end" )] int end = 0,
        [Description( "Number of frames 1..16" )] int count = 9,
        int cellWidth = 480, int cellHeight = 360,
        [Description( "Camera preset: side, front, back, top, caster, target" )] string view = "side",
        float? distance = null, float targetDistance = 6 ) =>
        Image( () => session.RenderSkill( path, start, end, count, new EditorSession.RenderRequest { Width = cellWidth, Height = cellHeight, View = view, Distance = distance, TargetDistance = targetDistance } ) );

    [McpServerTool( Name = "vfx_export_mod", Destructive = true, OpenWorld = false )]
    [Description( "Write edited documents as a Penumbra mod (.pmp): a new mod, or (intoOpenMod) a copy of the mod opened with vfx_mod with those files replaced. Files are checked first (read back, references, settings that crash the game) and nothing is written if a check fails; custom textures from the open mod are taken along. The open mod itself is never changed / 导出为 Penumbra 模组，导出前自动检查" )]
    public string ExportMod(
        [Description( "Path of the .pmp to write" )] string output,
        [Description( "Mod name (kept from the open mod when empty and intoOpenMod)" )] string name = "",
        string author = "", string version = "", string description = "",
        [Description( "Documents to include: \"id\", or \"id=game path\" to replace another path; add @group/option to make it a choice in Penumbra. Default: every edited one" )] string[]? documents = null,
        [Description( "Other files to include, as \"game path=local file\", also with @group/option" )] string[]? files = null,
        bool intoOpenMod = false,
        [Description( "Replace an existing output file" )] bool overwrite = false,
        [Description( "Only run the checks" )] bool checkOnly = false ) =>
        Out( session.ExportMod( output, new ModExport.Info( name, author, version, description ), documents, files, intoOpenMod, overwrite, checkOnly ) );

    [McpServerTool( Name = "vfx_outdated_mods", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Mods exported earlier that replace files a game update has changed since / 游戏更新后可能失效的已导出模组" )]
    public string OutdatedMods() => Out( session.OutdatedMods() );

    [McpServerTool( Name = "vfx_save_project", Destructive = true, OpenWorld = false )]
    [Description( "Save everything being worked on as a project file (.vfxproj): edited documents, skill replacements, imported animations and textures / 保存工程" )]
    public string SaveProject( string path, bool overwrite = false ) => Out( session.SaveProject( path, overwrite ) );

    [McpServerTool( Name = "vfx_open_project", Destructive = true, OpenWorld = false )]
    [Description( "Close what is open and carry on with a project file. Unsaved work in open documents is lost, so save first / 打开工程" )]
    public string OpenProject( string path ) => Out( session.OpenProject( path ) );

    [McpServerTool( Name = "vfx_push_to_game", Destructive = false, OpenWorld = false )]
    [Description( "Show the edits in the running game at once, as a temporary Penumbra mod (needs the bridge plugin); clear takes them back / 把改动推送到正在运行的游戏" )]
    public string PushToGame( [Description( "As for vfx_export_mod; default: everything edited" )] string[]? documents = null, bool clear = false,
        [Description( "Then play on the character: effect, timeline or emote (see vfx_play_in_game)" )] string? playKind = null,
        [Description( "What to play" )] string? playTarget = null,
        [Description( "Where an effect plays: self, target or ground (see vfx_play_in_game)" )] string? place = null,
        [Description( "Repeat an effect until stopped" )] bool loop = false,
        [Description( "Seconds between repeats; default: the effect's length" )] double? every = null ) => Out( session.PushToGame( documents, clear, playKind, playTarget, place, loop, every ) );

    [McpServerTool( Name = "vfx_play_in_game", Destructive = false, OpenWorld = false )]
    [Description( "Play in the running game (needs the VFX Studio plugin): kind effect = an .avfx on the character, on its target or on the ground, once or looping; timeline = a skill's .tmb, an animation's .pap or an action timeline key (with its effects and sounds); emote = an emote's name or command. Push edits first to see them / 在游戏里播放特效（自己、目标、地面，可循环）、技能、动作或表情" )]
    public string PlayInGame( [Description( "effect, timeline or emote" )] string kind, [Description( "Game path, timeline key or emote name" )] string target,
        [Description( "Effects only: self (follows the character, default), target (follows whoever is targeted in the game) or ground (stays where the character stands now)" )] string? place = null,
        [Description( "Effects only: repeat until vfx_stop_in_game" )] bool loop = false,
        [Description( "Effects only: seconds between repeats, 0.2 to 600; default: the effect's length when it is open here, else 3. 0 for an effect that goes on by itself" )] double? every = null ) => Out( session.PlayInGame( kind, target, place, loop, every ) );

    [McpServerTool( Name = "vfx_stop_in_game", Destructive = false, OpenWorld = false )]
    [Description( "Stop what was played in the game, looping effects too / 停止游戏里正在播放的内容" )]
    public string StopInGame() => Out( session.StopInGame() );

    [McpServerTool( Name = "vfx_game_status", ReadOnly = true, OpenWorld = false )]
    [Description( "Whether the game and its VFX Studio plugin are running, with Penumbra's version, how many files are shown and what plays / 游戏端插件状态" )]
    public string GameStatus() => Out( session.GameStatus() );

    [McpServerTool( Name = "vfx_find_timeline", ReadOnly = true, OpenWorld = false )]
    [Description( "Action timeline keys containing a text (from the running game), to play with vfx_play_in_game / 查找动作时间轴" )]
    public string FindTimeline( string text ) => Out( session.FindTimelines( text ) );

    [McpServerTool( Name = "vfx_game_files", ReadOnly = true, OpenWorld = false )]
    [Description( "Effects, timelines, animations and sounds the running game loaded most recently (needs the bridge plugin): use a skill, then look here for its files / 游戏刚加载的特效和动作文件" )]
    public string GameFiles() => Out( session.GameFiles() );

    [McpServerTool( Name = "vfx_mod", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Open a Penumbra mod to work on: its files then stand in for the game's in vfx_open and renders (textures included). Lists the files; call without a path to list the open mod again, 'none' to close. In a SlotFX mod only files marked editable can be changed; the rest is refused on export and save / 打开特效模组，其文件优先于游戏原版" )]
    public string Mod(
        [Description( "Mod .pmp or folder, or 'none'" )] string? path = null,
        [Description( "Extension filter, e.g. avfx" )] string? extension = "avfx",
        [Description( "Words that must appear in the path or option name" )] string? query = null ) => Out( session.Mod( path, extension, query ) );

    [McpServerTool( Name = "vfx_character_presets", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "List the appearance presets (FFXIV_CHARA_NN.dat) the preview character can use: the bundled default, recent picks and the install's saved presets / 列出可用的外观预设" )]
    public string CharacterPresets() => Out( session.CharacterPresets() );

    [McpServerTool( Name = "vfx_character", Destructive = false, Idempotent = true, OpenWorld = false )]
    [Description( "Configure the preview's reference character (used by the desktop preview and vfx_render_*); every argument is optional, call with none to read the current state / 设置预览参考角色：外观预设、种族、模组装备、槽位、装备特效绑定槽；不传参数则返回当前状态" )]
    public string Character(
        [Description( "Preset .dat path, 'default' for the bundled one, or 'none' / 外观预设路径，default 为内置默认" )] string? preset = null,
        [Description( "Race code like c0101 (a preset sets it already) / 种族代码" )] string? race = null,
        [Description( "Penumbra .pmp or mod folder: its models go into their slots / Penumbra 模组" )] string? mod = null,
        [Description( "Slot equipment effects bind to (Head, Body, MainHand, ...), or 'none' / 装备特效绑定槽" )] string? attachSlot = null,
        [Description( "slot=path entries (game path or local .mdl/.fbx/.glb); slot= clears it / 槽位=路径" )] string[]? parts = null,
        [Description( "Remove every mod/file part first / 先清空槽位" )] bool clearSlots = false,
        [Description( "Fill empty slots with the bare body / 空槽位使用基础身体" )] bool? baseBody = null,
        [Description( "Mods underneath everything, replacing the list: custom skeletons (IVCS), body replacements; [] for none / 基础模组（骨架、身体）" )] string[]? baseMods = null,
        [Description( "Whose bones: 'game', a local .sklb, or a skeleton mod (IVCS) / 用谁的骨架：game 为原版，也可以是本地 .sklb 或骨架模组" )] string? skeleton = null ) =>
        Out( session.Character( preset, race, mod, attachSlot, parts, clearSlots, baseBody, baseMods, skeleton ) );

    [McpServerTool( Name = "vfx_make_texture", Destructive = false, OpenWorld = false )]
    [Description( "Make an effect texture (flare, ring, fire, smoke, lightning, magic circle, noise…) with a generator and return it as PNG with the generator's settings. An unknown type lists all of them. Can save it, or add it to an open effect and put it on particles / 生成特效贴图（光晕、火焰、魔法阵、噪声等），可直接用到粒子上" )]
    public CallToolResult MakeTexture(
        [Description( "Generator, e.g. Flare, Fire, MagicCircle; 'list' for all / 生成器" )] string type,
        [Description( "Settings by name, e.g. {\"Radius\":0.8} / 参数" )] Dictionary<string, float>? settings = null,
        [Description( "8..2048" )] int size = 256,
        [Description( "Moment of animated generators, seconds / 时间" )] float time = 1.4f,
        [Description( "r,g,b factors / 染色" )] float[]? tint = null,
        [Description( "Dark parts become transparent / 黑色变透明" )] bool alpha = true,
        [Description( "Bend into a circle / 绕成圆形" )] bool polar = false,
        [Description( "Make it tile / 无缝平铺" )] bool tiling = false,
        [Description( "Turn into a normal map / 法线贴图" )] bool normal = false,
        [Description( "More than 1: a sheet of frames, that many a row / 序列帧每行帧数" )] int columns = 1,
        [Description( "Seconds between frames of a sheet" )] float step = 0.1f,
        [Description( "Optional .png to write" )] string output = "",
        [Description( "Optional effect to add the texture to" )] string documentId = "",
        [Description( "Particles of that effect that show it" )] int[]? particles = null ) =>
        Image( () => session.MakeTexture( new VfxEditor.Standalone.Preview.TextureRecipe {
            Type = type, Values = settings ?? [], Size = size, Time = time, Tint = tint is { Length: >= 3 } ? new( tint[0], tint[1], tint[2] ) : System.Numerics.Vector3.One,
            Alpha = alpha, Polar = polar, Tiling = tiling, Normal = normal, Columns = columns, Step = step,
        }, output, documentId, particles ) );

    [McpServerTool( Name = "vfx_render_frame", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Render one frame of an open .avfx in the approximate preview (caster at origin facing +Z, target ahead) and return a PNG plus particle counts. Use after vfx_set to see the effect of an edit / 离屏渲染一帧预览，返回 PNG 和粒子统计；改完参数后用它查看效果" )]
    public CallToolResult RenderFrame(
        string documentId,
        [Description( "AVFX frame (30 per second) / 帧号" )] int frame = 30,
        [Description( "Camera preset: side, front, back, top, caster, target / 镜头预设" )] string view = "side",
        [Description( "64..1920" )] int width = 640,
        [Description( "64..1080" )] int height = 480,
        [Description( "Optional camera yaw (radians) overriding the preset" )] float? yaw = null,
        [Description( "Optional camera pitch (radians)" )] float? pitch = null,
        [Description( "Optional camera distance (metres)" )] float? distance = null,
        [Description( "Distance from caster to target in metres / 目标距离" )] float targetDistance = 6,
        bool showGrid = true,
        [Description( "Draw the caster/target reference figures / 显示参考角色" )] bool showActors = true ) =>
        Image( () => session.RenderFrame( documentId, new EditorSession.RenderRequest {
            Frame = frame, View = view, Width = width, Height = height, Yaw = yaw, Pitch = pitch, Distance = distance,
            TargetDistance = targetDistance, ShowGrid = showGrid, ShowActors = showActors,
        } ) );

    [McpServerTool( Name = "vfx_render_sequence", ReadOnly = true, Idempotent = true, OpenWorld = false )]
    [Description( "Render several evenly spaced frames of an open .avfx into one contact sheet (row-major) to see the effect over time in a single image, plus per-frame counts / 把多个时间点渲染成一张联系表，一次看到整个特效随时间的变化" )]
    public CallToolResult RenderSequence(
        string documentId,
        [Description( "First frame" )] int start = 0,
        [Description( "Last frame" )] int end = 120,
        [Description( "Number of frames 1..16" )] int count = 8,
        [Description( "Cell width 64..640" )] int cellWidth = 320,
        [Description( "Cell height 64..480" )] int cellHeight = 240,
        [Description( "Camera preset: side, front, back, top, caster, target" )] string view = "side",
        float targetDistance = 6,
        bool showGrid = true,
        bool showActors = true ) =>
        Image( () => session.RenderSequence( documentId, start, end, count, cellWidth, cellHeight, new EditorSession.RenderRequest {
            View = view, TargetDistance = targetDistance, ShowGrid = showGrid, ShowActors = showActors,
        } ) );
}
