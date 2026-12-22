// End-to-end check of `vfx mcp`: drives the real server over stdio with the official MCP client,
// against a real game file, and asserts each step. Usage: VfxEditor.McpSmoke <path to vfx.exe>
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

var exe = args.Length > 0 ? args[0] : throw new ArgumentException( "pass the path to vfx.exe" );
const string GamePath = "bgcommon/hou/common/vfx_hou_out1/eff/o_fire0001_o.avfx";
const string Param = "Main.ClipBoxSizeX.Value";
var output = Path.Combine( Path.GetTempPath(), "vfx-mcp-smoke", "o_fire0001_o.avfx" );
if( File.Exists( output ) ) File.Delete( output );

// The game bridge is checked against a stand-in on a pipe of its own: a game that is running is left alone
var pipe = $"ffxiv-vfx-bridge-test-{Environment.ProcessId}";
Environment.SetEnvironmentVariable( "FFXIV_VFX_PIPE", pipe );

var failures = 0;
void Check( bool condition, string what ) {
    Console.WriteLine( $"{( condition ? "PASS" : "FAIL" )}  {what}" );
    if( !condition ) failures++;
}

await using var client = await McpClient.CreateAsync( new StdioClientTransport( new StdioClientTransportOptions {
    Name = "vfx", Command = exe, Arguments = ["mcp", .. args.Skip( 1 ).DefaultIfEmpty( "--headless" )],
} ) );

async Task<JsonNode> Call( string tool, Dictionary<string, object?> arguments ) {
    var result = await client.CallToolAsync( tool, arguments );
    var text = result.Content.OfType<TextContentBlock>().First().Text;
    return JsonNode.Parse( text )!;
}

var tools = await client.ListToolsAsync();
Check( tools.Count >= 13, $"tools/list returned {tools.Count} tools: {string.Join( ", ", tools.Select( t => t.Name ) )}" );

var status = await Call( "vfx_status", [] );
Check( status["ok"]!.GetValue<bool>() && status["data"]!["gamePath"] != null, $"vfx_status sees the game install ({status["data"]?["gameVersion"]})" );

var found = await Call( "vfx_find_paths", new() { ["query"] = "o_fire", ["extension"] = "avfx", ["limit"] = 5 } );
Check( found["data"]!["paths"]!.AsArray().Count > 0, $"vfx_find_paths found {found["data"]!["paths"]!.AsArray().Count} paths" );

var opened = await Call( "vfx_open", new() { ["path"] = GamePath } );
var id = opened["data"]?["id"]?.GetValue<string>();
Check( id != null && opened["data"]!["verified"]!.GetValue<string>() == "VERIFIED", $"vfx_open {GamePath} -> {id}, verified={opened["data"]?["verified"]}" );

var inspect = await Call( "vfx_inspect", new() { ["documentId"] = id, ["path"] = "Main", ["depth"] = 1 } );
Check( inspect["data"]?["snapshot"]?["$type"]?.GetValue<string>() == "AvfxMain", "vfx_inspect Main returns the AVFX root" );

var before = await Call( "vfx_parameter", new() { ["documentId"] = id, ["path"] = Param } );
var oldValue = before["data"]!["value"]!.GetValue<double>();
Check( before["ok"]!.GetValue<bool>(), $"vfx_parameter {Param} = {oldValue} ({before["data"]!["type"]})" );

var set = await Call( "vfx_set", new() { ["documentId"] = id, ["path"] = Param, ["value"] = 12.5, ["expected"] = oldValue } );
Check( set["ok"]!.GetValue<bool>() && set["data"]!["changed"]!.GetValue<bool>(), "vfx_set changed the value" );

var stale = await Call( "vfx_set", new() { ["documentId"] = id, ["path"] = Param, ["value"] = 1.0, ["expected"] = oldValue } );
Check( stale["ok"]!.GetValue<bool>() == false, $"vfx_set with a stale expected value is refused ({stale["error"]?["code"]})" );

var after = await Call( "vfx_parameter", new() { ["documentId"] = id, ["path"] = Param } );
Check( after["data"]!["value"]!.GetValue<double>() == 12.5, "value reads back as 12.5" );

await Call( "vfx_undo", new() { ["documentId"] = id } );
var undone = await Call( "vfx_parameter", new() { ["documentId"] = id, ["path"] = Param } );
Check( undone["data"]!["value"]!.GetValue<double>() == oldValue, $"vfx_undo restores {oldValue}" );

await Call( "vfx_redo", new() { ["documentId"] = id } );
var redone = await Call( "vfx_parameter", new() { ["documentId"] = id, ["path"] = Param } );
Check( redone["data"]!["value"]!.GetValue<double>() == 12.5, "vfx_redo re-applies 12.5" );

var saved = await Call( "vfx_save", new() { ["documentId"] = id, ["outputPath"] = output } );
Check( saved["ok"]!.GetValue<bool>() && File.Exists( output ) && saved["data"]!["identicalToSource"]!.GetValue<bool>() == false,
    $"vfx_save wrote {saved["data"]?["bytes"]} bytes, readBack={saved["data"]?["readBack"]}" );

var reopened = await Call( "vfx_open", new() { ["path"] = output } );
var id2 = reopened["data"]?["id"]?.GetValue<string>();
var persisted = await Call( "vfx_parameter", new() { ["documentId"] = id2, ["path"] = Param } );
Check( persisted["data"]?["value"]?.GetValue<double>() == 12.5, "the saved file opens again with the edited value" );

var refused = await Call( "vfx_save", new() { ["documentId"] = id, ["outputPath"] = output } );
Check( refused["ok"]!.GetValue<bool>() == false, "vfx_save refuses to overwrite without overwrite=true" );

// ----- mod export -----
var pmp = Path.Combine( Path.GetTempPath(), "vfx-mcp-smoke", "export.pmp" );
if( File.Exists( pmp ) ) File.Delete( pmp );
await Call( "vfx_close", new() { ["documentId"] = id2 } );
var exported = await Call( "vfx_export_mod", new() { ["output"] = pmp, ["name"] = "Smoke" } );
Check( exported["ok"]!.GetValue<bool>() && File.Exists( pmp ), $"vfx_export_mod packs the edited document ({exported["data"]?["files"]?.ToJsonString() ?? exported.ToJsonString()})" );
if( File.Exists( pmp ) ) {
    using var zip = System.IO.Compression.ZipFile.OpenRead( pmp );
    using var reader = new StreamReader( zip.GetEntry( "default_mod.json" )!.Open() );
    var file = JsonNode.Parse( reader.ReadToEnd() )!["Files"]![GamePath]!.GetValue<string>();
    using var packed = new MemoryStream();
    zip.Entries.First( e => e.FullName.Replace( '/', Path.DirectorySeparatorChar ) == file ).Open().CopyTo( packed );
    Check( packed.ToArray().AsSpan().SequenceEqual( File.ReadAllBytes( output ) ), "the packed file equals the saved edit" );
}
var grouped = Path.Combine( Path.GetTempPath(), "vfx-mcp-smoke", "options.pmp" );
var options = await Call( "vfx_export_mod", new() { ["output"] = grouped, ["name"] = "Options", ["overwrite"] = true, ["documents"] = new[] { $"{id}=vfx/common/eff/levitate0f.avfx@Look/One" }, ["files"] = new[] { $"vfx/common/eff/levitate0f.avfx={output}@Look/Two" } } );
if( options["ok"]!.GetValue<bool>() ) {
    using var zip = System.IO.Compression.ZipFile.OpenRead( grouped );
    var entry = zip.Entries.FirstOrDefault( e => e.FullName.StartsWith( "group_001_" ) );
    var group = entry == null ? null : JsonNode.Parse( new StreamReader( entry.Open() ).ReadToEnd() );
    Check( group?["Type"]?.ToString() == "Single" && group["Options"]!.AsArray().Count == 2, "vfx_export_mod makes two versions of a file a choice" );
}
else Check( false, $"vfx_export_mod with options: {options.ToJsonString()}" );
foreach( var path in new[] { "chara/human/c0101/animation/a0001/bt_common/emote/angry.pap", "chara/human/c0101/skeleton/base/b0001/skl_c0101b0001.sklb" } ) {
    var read = await Call( "vfx_open", new() { ["path"] = path } );
    Check( read["ok"]!.GetValue<bool>(), $"vfx_open reads {Path.GetExtension( path )}" );
    if( read["data"]?["id"] is { } docId ) await Call( "vfx_close", new() { ["documentId"] = docId.ToString() } );
}
var description = Path.Combine( Path.GetTempPath(), "vfx-mcp-smoke", "apart", "apart.json" );
var apart = await Call( "vfx_export_spec", new() { ["effect"] = "vfx/common/eff/comp_popf.avfx", ["output"] = description, ["overwrite"] = true } );
Check( apart["data"]?["elements"]?.GetValue<int>() > 0, $"vfx_export_spec takes an effect apart ({apart["data"]?["elements"]} elements)" );
Check( ( await Call( "vfx_outdated_mods", new() ) )["ok"]!.GetValue<bool>(), "vfx_outdated_mods answers" );
var again = await Call( "vfx_export_mod", new() { ["output"] = pmp, ["name"] = "Smoke" } );
Check( again["ok"]!.GetValue<bool>() == false, "vfx_export_mod refuses to overwrite without overwrite=true" );

// ----- structure: nodes, items, links, curves -----
var fire = ( await Call( "vfx_open", new() { ["path"] = GamePath } ) )["data"]!["id"]!.GetValue<string>();
var donor = ( await Call( "vfx_open", new() { ["path"] = "vfx/channeling/eff/chn_alpha0h.avfx" } ) )["data"]!["id"]!.GetValue<string>();
var edits = 0;
async Task<JsonNode> Edit( string tool, Dictionary<string, object?> arguments ) {
    arguments["documentId"] = fire;
    var result = await Call( tool, arguments );
    Check( result["ok"]!.GetValue<bool>(), $"{tool} {arguments.GetValueOrDefault( "path" ) ?? arguments.GetValueOrDefault( "kind" )}{( result["ok"]!.GetValue<bool>() ? "" : ": " + result["error"] )}" );
    edits++;
    return result["data"] ?? new JsonObject();
}
var brought = await Edit( "vfx_add_node", new() { ["kind"] = "particle", ["copyOf"] = 0, ["fromDocumentId"] = donor } );
var particle = brought["index"]!.GetValue<int>();
Check( brought["added"]!["texture"] != null, $"a particle from another effect brings its textures ({brought["added"]?.ToJsonString()})" );
foreach( var kind in new[] { "timeline", "emitter", "particle", "effector", "binder", "texture", "model" } ) await Edit( "vfx_add_node", new() { ["kind"] = kind } );
await Edit( "vfx_add_node", new() { ["kind"] = "particle", ["copyOf"] = 0 } );
var slot = ( await Edit( "vfx_add_item", new() { ["path"] = "Main.Emitters[0].Particles" } ) )["path"]!.GetValue<string>();
await Edit( "vfx_set", new() { ["path"] = $"{slot}.TargetIdx.Value", ["value"] = particle } );
await Edit( "vfx_set", new() { ["path"] = $"{slot}.Enabled.Value", ["value"] = true } );
await Edit( "vfx_add_item", new() { ["path"] = "Main.Timelines[0].Items" } );
await Edit( "vfx_add_item", new() { ["path"] = "Main.Schedulers[0].Items" } );
await Edit( "vfx_set", new() { ["path"] = $"Main.Particles[{particle}].Type.Value", ["value"] = "Disc" } );
var curve = await Edit( "vfx_curve", new() { ["path"] = $"Main.Particles[{particle}].Scale.X", ["keys"] = """[{"time":30,"value":0},{"time":0,"value":2.5,"type":"Spline"}]""", ["after"] = "Repeat" } );
Check( curve["keys"]!.AsArray().Count == 2 && curve["keys"]![0]!["value"]!.GetValue<double>() == 2.5 && curve["after"]!.GetValue<string>() == "Repeat", "curve keys are sorted and read back" );
await Edit( "vfx_curve", new() { ["path"] = $"Main.Particles[{particle}].Color.RGB", ["keys"] = """[{"time":0,"value":[1,0.5,0]},{"time":20,"value":[0,0,1]}]""" } );
// Removing an earlier particle moves the link along with its target.
await Edit( "vfx_remove_node", new() { ["kind"] = "particle", ["index"] = 0 } );
var link = await Call( "vfx_parameter", new() { ["documentId"] = fire, ["path"] = $"{slot}.TargetIdx.Value" } );
Check( link["data"]!["value"]!.GetValue<int>() == particle - 1, "links follow when earlier nodes are removed" );
var structured = Path.Combine( Path.GetTempPath(), "vfx-mcp-smoke", "structure.avfx" );
var structureSaved = await Call( "vfx_save", new() { ["documentId"] = fire, ["outputPath"] = structured, ["overwrite"] = true } );
Check( structureSaved["data"]?["readBack"]?.GetValue<string>() == "VERIFIED", $"the edited structure saves and reads back ({structureSaved["data"]?["readBack"] ?? structureSaved["error"]})" );
for( var i = 0; i < edits + 4; i++ ) await Call( "vfx_undo", new() { ["documentId"] = fire } );
var restored = await Call( "vfx_save", new() { ["documentId"] = fire, ["outputPath"] = structured, ["overwrite"] = true } );
Check( restored["data"]?["identicalToSource"]?.GetValue<bool>() == true, "undoing everything restores the file byte for byte" );
await Call( "vfx_close", new() { ["documentId"] = fire } );

// ----- many nodes at once -----
foreach( var source in new[] { GamePath, "vfx/channeling/eff/chn_alpha0h.avfx", "vfx/monster/c0101/eff/c0101sp181c1w.avfx" } ) {
    var many = ( await Call( "vfx_open", new() { ["path"] = source } ) )["data"]!["id"]!.GetValue<string>();
    var steps = 0;
    foreach( var (action, values) in new (string, float[])[] { ("move", [0.5f, 1, 0]), ("rotate", [0, 45, 0]), ("scale", [2]), ("scale", [1, 2, 3]), ("recolor", [120, 0.5f, 2, 0.5f]), ("tint", [1, 0, 0]), ("speed", [2]), ("delay", [5]), ("hide", []), ("show", []), ("duplicate", []), ("delete", []) } ) {
        var done = await Call( "vfx_batch", new() { ["documentId"] = many, ["nodes"] = new[] { "particle:*", "emitter:0" }, ["action"] = action, ["values"] = values } );
        if( done["data"]?["changed"]?.GetValue<bool>() == true ) steps++;
        var kept = await Call( "vfx_save", new() { ["documentId"] = many, ["outputPath"] = structured, ["overwrite"] = true } );
        if( !done["ok"]!.GetValue<bool>() || kept["data"]?["readBack"]?.GetValue<string>() != "VERIFIED" ) Check( false, $"vfx_batch {action} on {source}: {done["error"] ?? kept["error"] ?? kept["data"]}" );
    }
    for( var i = 0; i < steps; i++ ) await Call( "vfx_undo", new() { ["documentId"] = many } );
    var back = await Call( "vfx_save", new() { ["documentId"] = many, ["outputPath"] = structured, ["overwrite"] = true } );
    Check( back["data"]?["identicalToSource"]?.GetValue<bool>() == true, $"{steps} batch changes to {Path.GetFileName( source )} undo to the original bytes" );
    await Call( "vfx_close", new() { ["documentId"] = many } );
}

// ----- projects -----
var projectFile = Path.Combine( Path.GetTempPath(), "vfx-mcp-smoke", "work.vfxproj" );
var working = ( await Call( "vfx_open", new() { ["path"] = "vfx/channeling/eff/chn_alpha0h.avfx" } ) )["data"]!["id"]!.GetValue<string>();
await Call( "vfx_batch", new() { ["documentId"] = working, ["nodes"] = new[] { "particle:*" }, ["action"] = "tint", ["values"] = new[] { 0f, 1f, 0f } } );
await Call( "vfx_replace_skill", new() { ["target"] = "7481", ["source"] = "3617" } );
await Call( "vfx_save", new() { ["documentId"] = working, ["outputPath"] = structured, ["overwrite"] = true } );
var kept0 = await Call( "vfx_save_project", new() { ["path"] = projectFile, ["overwrite"] = true } );
await Call( "vfx_replace_skill", new() { ["remove"] = true } );
var resumed = await Call( "vfx_open_project", new() { ["path"] = projectFile } );
Check( kept0["ok"]!.GetValue<bool>() && resumed["ok"]!.GetValue<bool>() && resumed["data"]!["problems"]!.AsArray().Count == 0, $"a project saves and opens ({kept0["error"] ?? resumed["error"] ?? resumed["data"]?["problems"]})" );
var again2 = resumed["data"]?["documents"]?.AsArray().FirstOrDefault( d => d!["source"]!.ToString().EndsWith( "chn_alpha0h.avfx" ) )?["id"]?.ToString();
var resaved = Path.ChangeExtension( structured, ".again.avfx" );
await Call( "vfx_save", new() { ["documentId"] = again2, ["outputPath"] = resaved, ["overwrite"] = true } );
Check( File.ReadAllBytes( structured ).AsSpan().SequenceEqual( File.ReadAllBytes( resaved ) ), "the edited file comes back exactly" );
Check( ( await Call( "vfx_replace_skill", new() ) )["data"]!["replacements"]!.AsArray().Count == 1, "skill replacements come back" );
await Call( "vfx_save_project", new() { ["path"] = projectFile, ["overwrite"] = true } );
var twice = await Call( "vfx_open_project", new() { ["path"] = projectFile } );
Check( twice["data"]?["documents"]?.AsArray().Count == resumed["data"]?["documents"]?.AsArray().Count && twice["data"]?["replacedSkills"]?.GetValue<int>() == 1, "saving and opening again changes nothing" );
var fromProject = await Call( "vfx_export_mod", new() { ["output"] = pmp, ["name"] = "Project", ["checkOnly"] = true } );
Check( fromProject["data"]!["files"]!.AsArray().Any( f => f!.ToString().EndsWith( "chn_alpha0h.avfx" ) ) && fromProject["data"]!["files"]!.AsArray().Any( f => f!.ToString().EndsWith( "ws_s05.tmb" ) ), "an export from the project has all of it" );
await Call( "vfx_replace_skill", new() { ["remove"] = true } );

// ----- game bridge: the plugin's own server, with a stand-in for the game behind it -----
JsonObject? received = null;
using( new VfxStudio.BridgeServer( request => {
    received = request;
    return Task.FromResult( new JsonObject { ["ok"] = true, ["loaded"] = new JsonArray() } );
}, pipe ) ) {
    var pushed = await Call( "vfx_push_to_game", [] );
    var sentFile = received?["files"]?[GamePath]?.ToString();
    Check( pushed["ok"]!.GetValue<bool>() && sentFile != null && File.ReadAllBytes( sentFile ).AsSpan().SequenceEqual( File.ReadAllBytes( output ) ), $"vfx_push_to_game hands the edited file over ({pushed["error"]})" );
    Check( ( await Call( "vfx_game_files", [] ) )["ok"]!.GetValue<bool>() && received?["command"]?.ToString() == "recent", "vfx_game_files asks the game" );
    Check( ( await Call( "vfx_push_to_game", new() { ["clear"] = true } ) )["ok"]!.GetValue<bool>() && received?["command"]?.ToString() == "clear", "pushing can be taken back" );
    var pushPlay = await Call( "vfx_push_to_game", new() { ["playKind"] = "effect", ["playTarget"] = GamePath } );
    Check( pushPlay["ok"]!.GetValue<bool>() && received?["play"]?["kind"]?.ToString() == "effect" && received?["play"]?["target"]?.ToString() == GamePath, "pushing can play the effect right after" );
    var played = await Call( "vfx_play_in_game", new() { ["kind"] = "timeline", ["target"] = "chara/action/magic/mgc_stone1.tmb" } );
    Check( played["ok"]!.GetValue<bool>() && received?["command"]?.ToString() == "play" && received?["kind"]?.ToString() == "timeline" && received?["target"]?.ToString() == "chara/action/magic/mgc_stone1.tmb", "vfx_play_in_game asks the game to play a timeline" );
    Check( ( await Call( "vfx_play_in_game", new() { ["kind"] = "dance", ["target"] = "x" } ) )["ok"]!.GetValue<bool>() == false, "an unknown kind is refused before the game is asked" );
    var staged = await Call( "vfx_play_in_game", new() { ["kind"] = "effect", ["target"] = GamePath, ["place"] = "ground", ["loop"] = true } );
    Check( staged["ok"]!.GetValue<bool>() && received?["place"]?.ToString() == "ground" && received?["loop"]?.GetValue<bool>() == true && received?["every"] != null, "an effect can be put on the ground and loop, for as long as it lasts" );
    Check( ( await Call( "vfx_play_in_game", new() { ["kind"] = "emote", ["target"] = "clap", ["place"] = "target" } ) )["ok"]!.GetValue<bool>() == false, "only effects have a place" );
    Check( ( await Call( "vfx_stop_in_game", [] ) )["ok"]!.GetValue<bool>() && received?["command"]?.ToString() == "stop", "vfx_stop_in_game" );
    Check( ( await Call( "vfx_game_status", [] ) )["ok"]!.GetValue<bool>() && received?["command"]?.ToString() == "status", "vfx_game_status" );
    Check( ( await Call( "vfx_find_timeline", new() { ["text"] = "stone" } ) )["ok"]!.GetValue<bool>() && received?["text"]?.ToString() == "stone", "vfx_find_timeline" );
}
Check( ( await Call( "vfx_game_files", [] ) )["ok"]!.GetValue<bool>() == false, "without the plugin the bridge says so" );

// ----- skill replacement -----
const string Gekko = "chara/action/ws/bt_2kt_emp/ws_s05.tmb", HardSlash = "chara/action/ws/bt_2sw_emp/ws_s01.tmb";
var untouched = await Call( "vfx_skill", new() { ["path"] = Gekko } );
var wanted = await Call( "vfx_skill", new() { ["path"] = HardSlash } );
static string Clip( JsonNode skill ) => skill["data"]!["animations"]![0]!["clip"]!.GetValue<string>();
static string Effects( JsonNode skill ) => string.Join( ",", skill["data"]!["effects"]!.AsArray().Select( e => e!["path"] ) );
foreach( var part in new[] { "all", "motion", "effects" } ) {
    await Call( "vfx_replace_skill", new() { ["target"] = Gekko, ["source"] = HardSlash, ["part"] = part } );
    var now = await Call( "vfx_skill", new() { ["path"] = Gekko } );
    Check( Clip( now ) == Clip( part == "effects" ? untouched : wanted ) && Effects( now ) == Effects( part == "motion" ? untouched : wanted ), $"vfx_replace_skill {part}" );
}
await Call( "vfx_replace_skill", new() { ["remove"] = true } );
Check( Effects( await Call( "vfx_skill", new() { ["path"] = Gekko } ) ) == Effects( untouched ), "removing the replacement restores the skill" );

// ----- offscreen preview -----
const string Tether = "vfx/channeling/eff/chn_alpha0h.avfx";
var tether = await Call( "vfx_open", new() { ["path"] = Tether } );
var tid = tether["data"]!["id"]!.GetValue<string>();

async Task<(JsonNode Info, byte[] Png)> Render( string tool, Dictionary<string, object?> arguments ) {
    var result = await client.CallToolAsync( tool, arguments );
    var info = JsonNode.Parse( result.Content.OfType<TextContentBlock>().First().Text )!;
    var image = result.Content.OfType<ImageContentBlock>().FirstOrDefault();
    return (info, image?.DecodedData.ToArray() ?? []);
}

static bool IsPng( byte[] b ) => b.Length > 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G';

var frame = await Render( "vfx_render_frame", new() { ["documentId"] = tid, ["frame"] = 120, ["width"] = 320, ["height"] = 240 } );
Check( IsPng( frame.Png ) && frame.Info["data"]?["drawn"]?.GetValue<int>() > 0,
    $"vfx_render_frame returns a PNG ({frame.Png.Length} bytes) with {frame.Info["data"]?["drawn"]} particles drawn" );

var noActors = await Render( "vfx_render_frame", new() { ["documentId"] = tid, ["frame"] = 120, ["width"] = 320, ["height"] = 240, ["showActors"] = false, ["showGrid"] = false } );
Check( IsPng( noActors.Png ) && !noActors.Png.AsSpan().SequenceEqual( frame.Png ), "render options change the image (grid/actors off)" );

var sheet = await Render( "vfx_render_sequence", new() { ["documentId"] = tid, ["start"] = 0, ["end"] = 120, ["count"] = 6, ["cellWidth"] = 160, ["cellHeight"] = 120 } );
Check( IsPng( sheet.Png ) && sheet.Info["data"]?["frames"]?.AsArray().Count == 6, $"vfx_render_sequence returns a contact sheet ({sheet.Info["data"]?["layout"]})" );

// The AI loop: edit a parameter, render again, see a different image.
var beforeEdit = await Render( "vfx_render_frame", new() { ["documentId"] = tid, ["frame"] = 120, ["width"] = 320, ["height"] = 240 } );
var edit = await Call( "vfx_set", new() { ["documentId"] = tid, ["path"] = "Main.Particles[0].DrawModeType.Value", ["value"] = "Subtract" } );
var afterEdit = await Render( "vfx_render_frame", new() { ["documentId"] = tid, ["frame"] = 120, ["width"] = 320, ["height"] = 240 } );
Check( edit["ok"]!.GetValue<bool>() && !afterEdit.Png.AsSpan().SequenceEqual( beforeEdit.Png ), "editing a parameter (draw mode -> Subtract) changes the rendered frame" );
await Call( "vfx_undo", new() { ["documentId"] = tid } );
var undoneRender = await Render( "vfx_render_frame", new() { ["documentId"] = tid, ["frame"] = 120, ["width"] = 320, ["height"] = 240 } );
Check( undoneRender.Png.AsSpan().SequenceEqual( beforeEdit.Png ), "undo restores the original rendered frame exactly" );

// A made texture, put on a particle, changes what is seen.
var made = await Render( "vfx_make_texture", new() { ["type"] = "MagicCircle", ["size"] = 128, ["documentId"] = tid, ["particles"] = new[] { 0 } } );
var painted = await Render( "vfx_render_frame", new() { ["documentId"] = tid, ["frame"] = 120, ["width"] = 320, ["height"] = 240 } );
Check( IsPng( made.Png ) && made.Info["data"]?["texture"]?["path"] != null && !painted.Png.AsSpan().SequenceEqual( beforeEdit.Png ), $"vfx_make_texture puts {made.Info["data"]?["texture"]?["path"]} on a particle" );
// A sheet of frames put on a particle keys its UV set to step through the cells.
var flipbook = await Render( "vfx_make_texture", new() { ["type"] = "MagicCircle", ["size"] = 128, ["columns"] = 4, ["documentId"] = tid, ["particles"] = new[] { 0 } } );
var uvSet = await Call( "vfx_inspect", new() { ["documentId"] = tid, ["path"] = "Main.Particles[0].UvSets[0].Scroll.X", ["depth"] = 3 } );
var scrollKeys = uvSet["data"]?["snapshot"]?["KeyList"]?["Keys"]?["count"]?.GetValue<int>() ?? 0;
Check( flipbook.Info["data"]?["keyed"]?.GetValue<int>() == 16 && scrollKeys >= 16, $"a 4x4 sheet of frames keys the particle's UV scroll ({scrollKeys} keys)" );
var unknownTexture = await client.CallToolAsync( "vfx_make_texture", new Dictionary<string, object?> { ["type"] = "list" } );
Check( unknownTexture.IsError == true && unknownTexture.Content.OfType<TextContentBlock>().First().Text.Contains( "Fire" ), "an unknown generator lists them all" );

// Reference character: list presets, switch, switch back (restores the user's setting).
var presets = await Call( "vfx_character_presets", new() );
Check( presets["ok"]!.GetValue<bool>() && presets["data"]!["presets"]!.AsArray().Count > 0, $"vfx_character_presets lists {presets["data"]?["presets"]?.AsArray().Count} presets" );
var character = await Call( "vfx_character", new() );
var originalPreset = character["data"]?["preset"]?.GetValue<string>() ?? "";
var noPreset = await Call( "vfx_character", new() { ["preset"] = "none" } );
var withDefault = await Call( "vfx_character", new() { ["preset"] = "default" } );
Check( noPreset["ok"]!.GetValue<bool>() && withDefault["data"]?["presetDescription"] != null && withDefault["data"]!["triangles"]!.GetValue<int>() > 0,
    $"vfx_character switches presets ({withDefault["data"]?["presetDescription"]})" );
await Call( "vfx_character", new() { ["preset"] = originalPreset == "" ? "none" : originalPreset } );

var bad = await client.CallToolAsync( "vfx_render_frame", new Dictionary<string, object?> { ["documentId"] = tid, ["width"] = 10 } );
Check( bad.IsError == true, "invalid render size is reported as a tool error" );

var templates = await Call( "vfx_list_templates", new() );
var fromTemplate = await Call( "vfx_make_template", new() { ["template"] = "magic_circle", ["main"] = "#ff2040", ["size"] = 0.5, ["length"] = 2 } );
Check( templates["data"]!["templates"]!.AsArray().Count >= 6 && fromTemplate["data"]?["elements"]?.GetValue<int>() > 0, $"vfx_make_template makes an effect ({fromTemplate["data"]?["effect"] ?? fromTemplate["error"]?.ToJsonString()})" );
Check( ( await Call( "vfx_make_template", new() { ["template"] = "slash", ["main"] = "red" } ) )["ok"]!.GetValue<bool>() == false, "vfx_make_template refuses a colour it cannot read" );

// Make from a description, change as a whole, look at both
Check( client.ServerInstructions?.Contains( "vfx_look" ) == true && ( await Call( "vfx_effect_guide", new() ) )["data"]!["guide"]!.ToString().Contains( "shape:ring" ), "clients are told how to work, and how effects are described" );
var described = await Call( "vfx_template_spec", new() { ["template"] = "slash", ["main"] = "#ff8040" } );
var fromSpec = await Call( "vfx_make_effect", new() { ["spec"] = described["data"]!["spec"]!, ["name"] = "smoke_slash" } );
Check( fromSpec["data"]?["elements"]?.GetValue<int>() > 0, $"vfx_make_effect makes one from a description ({fromSpec["error"]?.ToJsonString() ?? "ok"})" );
var mistaken = await Call( "vfx_make_effect", new() { ["spec"] = new JsonObject { ["elements"] = new JsonArray( new JsonObject { ["modle"] = "shape:plane", ["end"] = -3 } ) } } );
Check( mistaken["data"]?["errors"]?.AsArray().Count >= 3, "and lists every mistake at once" );
var specId = fromSpec["data"]!["document"]!["id"]!.ToString();
Check( ( await Call( "vfx_adjust", new() { ["documentId"] = specId, ["main"] = "#80d8ff", ["length"] = 0.5 } ) )["data"]?["changed"]?.GetValue<bool>() == true, "vfx_adjust changes a whole effect" );
var looked = await client.CallToolAsync( "vfx_look", new Dictionary<string, object?> { ["documentId"] = specId } );
var seen = JsonNode.Parse( looked.Content.OfType<TextContentBlock>().First().Text )!;
Check( looked.Content.OfType<ImageContentBlock>().Any() && seen.ToJsonString().Contains( "startsLaterByFrames" ), "vfx_look shows it before and after" );
await Call( "vfx_close", new() { ["documentId"] = specId } );

// These are the user's own presets, so the one made here goes again
var presetName = $"mcp-smoke-{Guid.NewGuid():N}";
var keptPreset = await Call( "vfx_save_preset", new() { ["documentId"] = fromTemplate["data"]!["document"]!["id"]!.ToString(), ["name"] = presetName, ["category"] = "test" } );
Check( keptPreset["ok"]!.GetValue<bool>() && ( await Call( "vfx_list_presets", new() { ["query"] = presetName } ) )["data"]!["presets"]!.AsArray().Count == 1, $"vfx_save_preset keeps an effect ({keptPreset["error"]?.ToJsonString() ?? $"{keptPreset["data"]!["preset"]!["files"]!.AsArray().Count} files"})" );
var fromPreset = await Call( "vfx_apply_preset", new() { ["preset"] = presetName, ["main"] = "#20ff40", ["size"] = 2 } );
Check( fromPreset["data"]?["document"]?["verified"]?.ToString() == "VERIFIED", $"vfx_apply_preset makes an effect from it ({fromPreset["data"]?["effect"] ?? fromPreset["error"]?.ToJsonString()})" );
Check( ( await Call( "vfx_delete_preset", new() { ["preset"] = presetName } ) )["ok"]!.GetValue<bool>() && !( await Call( "vfx_apply_preset", new() { ["preset"] = presetName } ) )["ok"]!.GetValue<bool>(), "vfx_delete_preset removes it" );

Console.WriteLine( failures == 0 ? "ALL PASSED" : $"{failures} FAILED" );
return failures == 0 ? 0 : 1;
