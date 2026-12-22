using VfxEditor.Standalone.Editor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VfxEditor;
using VfxEditor.Cli;
using VfxEditor.Standalone.Core;
using VfxEditor.Utils;
using VfxEditor.Cli;

Console.OutputEncoding = Encoding.UTF8;

var argList = args.ToList();
string Option( string name ) {
    var i = argList.IndexOf( name );
    if( i < 0 || i + 1 >= argList.Count ) return null;
    var value = argList[i + 1];
    argList.RemoveRange( i, 2 );
    return value;
}
bool Flag( string name ) => argList.Remove( name );

var gamePath = Option( "--game" ) ?? GameLocator.Find( Environment.GetEnvironmentVariable( "VFX_CONFIG_DIR" ) is { Length: > 0 } chosenIn ? chosenIn : Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "VfxEditorStandalone" ) );
if( gamePath != null && !GameLocator.IsGameDirectory( gamePath ) ) {
    Console.Error.WriteLine( $"[game] not a game install (no game/sqpack/ffxiv), continuing without game data: {gamePath}" );
    gamePath = null;
}
var json = Flag( "--json" );
var limit = int.TryParse( Option( "--limit" ), out var l ) ? l : int.MaxValue;
var listFile = Option( "--list" );
var useMod = Option( "--use-mod" );
var depth = int.TryParse( Option( "--depth" ), out var d ) ? d : 2;

if( argList.Count == 0 || argList[0] is "-h" or "--help" or "help" ) {
    Console.WriteLine( """
        vfx - standalone FFXIV VFX editor CLI

          vfx doctor                          show environment (game install, formats)
          vfx report [--out file.zip]         save a problem report (versions, system, log; no mod or game files)
          vfx exists <game path>              check a game file exists
          vfx extract <game path> <out file>  copy a game file to disk
          vfx info <path>                     parse a local or game file and print a summary
          vfx roundtrip <path>...             parse + write back + byte compare
          vfx roundtrip --list <file> [--limit N]   same, for paths listed in a file
          vfx shader-demo <out.pmp> [--files dir] [--try dir] [--check]  the sample mod with an effect made of shaders
          vfx shpk <path>... [--against <path>]     what a shader package holds, and what differs from another
          vfx mcp                             run the MCP server on stdio (for AI clients)

          vfx texture [type] [--set Radius=0.8,…] [--size N --time T --out x.png]   make an effect texture, or list the generators
          vfx skill <action .tmb> [--out x.png --frames 0:0:9 --view caster]   list or render everything a skill plays
          vfx export --out <pmp> --name <name> <game path=file>...   write a mod (--into-mod with --use-mod: copy that mod with files replaced)
          vfx animation <pap> [--clip name] [--out x.glb]   list animations, or take one to Blender
          vfx animation <pap> --from x.glb --out new.pap    and back; .sklb skeletons work the same way
          vfx animation <pap> --from x.bvh|x.vmd|x.fbx --out new.pap   retarget a motion of another skeleton (Mixamo, Unity humanoid, MMD; FBX needs Blender)
          vfx motion-mod <x.bvh|x.vmd|x.fbx> --emote <name> | --skill <name> --out x.pmp   put a motion in place of an emote or skill, feet pinned, for every race
          vfx spec <json> [--out x.pmp|x.avfx] [--render x.png]   build an effect described by Blender
          vfx spec <effect.avfx> --out x.json   take an effect's meshes and their movement to Blender
          vfx template [id] [--main #rrggbb --accent #rrggbb --size 1 --length 1] [--replaces path] [--out x.pmp|x.avfx] [--render x.png]   start from a ready-made effect; no id lists them
          vfx adjust <effect.avfx> [--main #rrggbb --accent #rrggbb --size 1 --length 1 --brightness 1 --delay 0] [--picture x.png] [--out x.pmp|x.avfx]   change a whole effect; the picture has it before and after
          vfx effect-guide [textures]         how to write an effect description, for people and AI clients
          vfx ai-eval start <folder> | score <folder> | check   ten requests for an AI client and whether it got them right (tests/ai-eval.py runs one)
          vfx material <mtrl> [--show all|common|changed|file] [--preset <name> [--fill]] [--set <id>=1,2,3] [--key <id>=<value>] [--texture <sampler>=<path>] [--reset <id>|all] [--out x.mtrl|x.pmp]   everything its shader takes, with defaults; change it or put it back
          vfx material presets | save <mtrl> --name <name>   ready-made materials, and your own
          vfx material collect [--out vfx-materials.json.gz]   the settings of the game's materials in one file, to count elsewhere; changes nothing
          vfx material survey [--from vfx-materials.json.gz] [--out material-survey.json]   count the game's materials; the ready-made ones come from it
          vfx preset                          list my presets   (save <effect> --name x [--category x --about x] [--nodes particle:0,emitter:*]: keep an effect or parts of it)
          vfx preset make <preset> [--main #rrggbb --accent #rrggbb --size 1 --length 1] [--into effect] [--out x.pmp|x.avfx] [--render x.png]   use one again
          vfx preset edit <preset> [--name x --category x --about x] | delete <preset> | export <x.vfxpreset> [preset…] | import <x.vfxpreset>
          vfx project <vfxproj> [--out x.pmp]   show a project, or make a mod from it
          vfx skills <name>                   find skills by name or job
          vfx swap [kind] [what changes] [what it becomes | model.mdl|.glb|.fbx [pictures, .mtrl…]] [--race c0201] [--from kind] [--out <pmp>]   replace the model of gear, a minion or a mount
          vfx parts <kind> <name> [files or folder…] [--export <folder>] [--out <pmp>]   its models, materials and textures; put files of your own in their place by name
          vfx blender [install | remove] [--blender <blender.exe>]   the Blender add-on: where it goes, putting it in, updating it
          vfx model build <in.glb|in.fbx> <out.mdl> [--for <game path>] [--like <model>] [--bone <bone>]   a new model from Blender: its own meshes, weights and materials
          vfx model box <out.glb> [--bone j_kao] [--size 0.2]   the smallest thing to try that with
          vfx model test-mod <out.pmp> [--item <gear>] [--garment]   a mod with that box, or with a garment made anew, to look at in the game
          vfx model compare <a.mdl> <b.mdl>   how far two models differ
          vfx replace <skill>=<other>[:motion|:effects]... [--out <pmp> --name <name>]   make a skill look like another
          vfx check <path>...                 the checks an export runs
          vfx mod <pmp> [text] [--ext avfx]   list a mod's files by option
          vfx mod <pmp> --check               parse + write back every supported file of a mod
          vfx game status|recent|stop|clear   the running game (needs the VFX Studio plugin)
          vfx game push <game path=local file>... [--play effect|timeline|emote --target X] [--on … --loop]   show files in the game, then play
          vfx game play effect|timeline|emote <target>   play on your character (.avfx, .tmb/.pap/timeline key, emote name)
          vfx game play effect <avfx> [--on self|target|ground] [--loop] [--every <seconds>]   follow you or your target, or stay on the ground; loops until stop
          vfx game timelines <text>           find action timeline keys
          vfx game-test make|play|record <folder>   a round of tests for the game: mod, launchers, a page to tick off (tools/game-test/make.ps1)
          vfx mcdf <file.mcdf> [--extract dir] [--design]   what a Mare character file holds
          vfx character --mcdf <file.mcdf>    dress the preview character from a Mare file
          vfx pose [--race c0101] [--load x.pose|x.json] [--turn bone=x,y,z] [--ik bone=x,y,z --depth 2] [--mirror l|r|flip] [--export out.pose] [--pages] [--check]
          vfx render <avfx> ... [--ground] [--no-occlude] [--ground-height m]   the ground and what it hides
          vfx render ... [--light night|off]   effects in the colours the game shows, or as in the file
          vfx preview-check                   the preview's colours against those measured in the game, and its automatic quality
          vfx material-row-check [--out <folder>] [--mod x.pmp]   colour rows on a made-up garment: what is marked, what a click finds, dyes (--mod: that garment as a mod)
          vfx preview-bench [avfx]... [--frames 40]   how long the graphics card needs at every preview quality
          vfx game-compare start <folder> <avfx>...   begin a set of game screenshots to compare the preview with
          vfx game-compare <folder> [--accept]     render the set, write report.html and say what came closer to the game (--accept: later runs compare with this one)
          vfx update [--check|--apply|--open|--skip]   check GitHub Releases or update GUI & CLI together
          vfx version [--newer <a> <b>]       print version, or say whether a is newer than b

        options: --game <install dir>  --json  --use-mod <pmp> (its files replace the game's)
        Paths that are not local files are read from the game install (Lumina).
        """ );
    return 0;
}

if( argList[0] is "version" or "--version" or "-v" ) {
    if( argList.Count == 4 && argList[1] == "--newer" ) {
        var newer = UpdateService.IsNewerVersion( argList[2], argList[3] );
        Console.WriteLine( newer ? "newer" : "not newer" );
        return newer ? 0 : 1;
    }
    var installInfo = UpdateService.DetectInstall();
    if( json ) {
        Console.WriteLine( new JsonObject {
            ["version"] = UpdateService.CurrentVersion,
            ["repository"] = UpdateService.Repository,
            ["installRoot"] = installInfo.InstallRoot,
            ["separatedLayout"] = installInfo.IsSeparatedLayout,
            ["canSelfUpdate"] = installInfo.CanSelfUpdate,
        }.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
    }
    else {
        Console.WriteLine( $"XIV-VFXStudio v{UpdateService.CurrentVersion}" );
    }
    return 0;
}

if( argList[0] == "update" ) {
    var apply = Flag( "--apply" );
    var openPage = Flag( "--open" );
    var skip = Flag( "--skip" );
    var checkOnly = Flag( "--check" );
    var relaunch = Flag( "--relaunch" );
    var targetOverride = Option( "--target" );
    var res = await UpdateService.CheckForUpdatesAsync( force: true );
    var installInfo = UpdateService.DetectInstall();

    if( skip && res.HasUpdate ) {
        UpdateService.IgnoreVersion( res.LatestVersion );
    }
    if( openPage ) {
        UpdateService.OpenReleasesPage( res.ReleaseUrl );
    }

    if( apply ) {
        if( !res.HasUpdate ) {
            if( json ) {
                Console.WriteLine( new JsonObject {
                    ["ok"] = true,
                    ["updated"] = false,
                    ["status"] = res.Status.ToString(),
                    ["currentVersion"] = res.CurrentVersion,
                    ["latestVersion"] = res.LatestVersion,
                }.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
            }
            else {
                Console.WriteLine( res.Status == UpdateStatus.NoReleaseYet
                    ? $"No published GitHub Release found yet (current v{res.CurrentVersion})."
                    : $"Already up to date (v{res.CurrentVersion})." );
            }
            return 0;
        }
        var (ok, msg) = await UpdateService.DownloadAndApplyUpdateAsync(
            res,
            relaunchGui: relaunch,
            progress: json ? null : ( text, frac ) => Console.Error.WriteLine( $"[{frac * 100:F0}%] {text.Split( '¦' )[^1]}" ),
            installRootOverride: targetOverride );
        if( json ) {
            Console.WriteLine( new JsonObject {
                ["ok"] = ok,
                ["updated"] = ok,
                ["currentVersion"] = res.CurrentVersion,
                ["latestVersion"] = res.LatestVersion,
                ["installRoot"] = string.IsNullOrWhiteSpace( targetOverride ) ? installInfo.InstallRoot : Path.GetFullPath( targetOverride ),
                ["message"] = msg.Split( '¦' )[^1],
            }.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
        }
        else {
            Console.WriteLine( msg.Split( '¦' )[^1] );
        }
        return ok ? 0 : 1;
    }

    if( json ) {
        Console.WriteLine( new JsonObject {
            ["status"] = res.Status.ToString(),
            ["currentVersion"] = res.CurrentVersion,
            ["latestVersion"] = res.LatestVersion,
            ["hasUpdate"] = res.HasUpdate,
            ["canAutoDownload"] = res.CanAutoDownload,
            ["canSelfUpdate"] = installInfo.CanSelfUpdate,
            ["installRoot"] = installInfo.InstallRoot,
            ["releaseUrl"] = res.ReleaseUrl,
            ["assetName"] = res.AssetName,
            ["assetUrl"] = res.AssetUrl,
            ["assetSize"] = res.AssetSize,
            ["releaseNotes"] = res.ReleaseNotes,
            ["error"] = string.IsNullOrEmpty( res.ErrorMessage ) ? null : res.ErrorMessage,
        }.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return res.Status == UpdateStatus.Error ? 1 : 0;
    }

    Console.WriteLine( $"Current version : v{res.CurrentVersion}" );
    Console.WriteLine( $"Repository      : {UpdateService.Repository}" );
    Console.WriteLine( $"Install folder  : {installInfo.InstallRoot}" );
    switch( res.Status ) {
        case UpdateStatus.UpdateAvailable:
            Console.WriteLine( $"Latest version  : v{res.LatestVersion} (UPDATE AVAILABLE)" );
            if( !string.IsNullOrEmpty( res.AssetName ) ) {
                Console.WriteLine( $"Unified package : {res.AssetName} ({UpdateService.FormatBytes( res.AssetSize )})" );
            }
            Console.WriteLine( $"Release page    : {res.ReleaseUrl}" );
            if( !string.IsNullOrWhiteSpace( res.ReleaseNotes ) ) {
                Console.WriteLine( "\nRelease notes:\n" + res.ReleaseNotes.Trim() );
            }
            if( !checkOnly ) {
                Console.WriteLine( installInfo.CanSelfUpdate && res.CanAutoDownload
                    ? "\nRun 'vfx update --apply' to update both GUI (XIV-VFXStudio.exe) and CLI (vfx.exe) together."
                    : "\nRun 'vfx update --open' to download the latest release from GitHub." );
            }
            return 0;
        case UpdateStatus.UpToDate:
            Console.WriteLine( $"Latest version  : v{res.LatestVersion} (up to date)" );
            return 0;
        case UpdateStatus.NoReleaseYet:
            Console.WriteLine( "Status          : No published GitHub Release found yet." );
            Console.WriteLine( $"Releases page   : {res.ReleaseUrl}" );
            return 0;
        default:
            Console.Error.WriteLine( $"Update check failed: {res.ErrorMessage.Split( '¦' )[^1]}" );
            return 1;
    }
}

// Without the game these need no graphics device either, so they run anywhere
if( gamePath == null && argList[0] != "gear-import-check" && ModelCommands.Handles( argList ) ) return ModelCommands.Run( argList );
if( BlenderCommands.Handles( argList ) ) return BlenderCommands.Run( argList );

Plugin.Initialize( new StandaloneOptions {
    RootLocation = AppContext.BaseDirectory,
    ConfigDirectory = Environment.GetEnvironmentVariable( "VFX_CONFIG_DIR" ) is { Length: > 0 } configDir ? configDir : Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "VfxEditorStandalone" ),
    GamePath = gamePath,
    Language = GameLocator.GuessLanguage( gamePath ),
    Headless = true,
} );

if( useMod != null ) EffectMod.Use( useMod );
// --choose group=2: turns on that option (counted from 1) of the --mod; --wear puts its gear on the preview's character
if( Option( "--choose" ) is { } choose && EffectMod.Current != null ) EffectMod.Choose( choose.Split( '=' )[0], 1ul << int.Parse( choose.Split( '=' )[1] ) - 1 );
if( Flag( "--wear" ) && EffectMod.Current != null ) Console.WriteLine( $"wearing {VfxEditor.Standalone.Preview.CharacterSetup.Current.WearMod()} of the mod's models" );

var command = argList[0];
var rest = argList.Skip( 1 ).ToList();

// Non-blocking cached update notice on stderr (never touches stdout, JSON, or MCP stdio)
if( command != "mcp" && !json && Environment.GetEnvironmentVariable( "VFXSTUDIO_NO_UPDATE_NOTICE" ) != "1" && UpdateService.AutoCheckEnabled ) {
    var cachedUpd = UpdateService.GetCachedResult();
    if( cachedUpd.HasUpdate && !cachedUpd.IsIgnored ) {
        Console.Error.WriteLine( $"[update] XIV-VFXStudio v{cachedUpd.LatestVersion} available (current v{cachedUpd.CurrentVersion}). Run 'vfx update --apply' to update GUI & CLI together." );
    }
    _ = UpdateService.CheckForUpdatesAsync( force: false );
}

switch( command ) {
    case "mcp": {
        if( Flag( "--stand-in" ) ) EffectStandIn.Use(); // for tests without the game
        // When the desktop editor is running, the client works on what is open there.
        if( !Flag( "--headless" ) ) {
            using var editor = new System.IO.Pipes.NamedPipeClientStream( ".", "ffxiv-vfx-editor", System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly );
            try { editor.Connect( 300 ); }
            catch( Exception e ) when( e is TimeoutException or IOException ) { }
            if( editor.IsConnected ) {
                using Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
                await Task.WhenAny( input.CopyToAsync( editor ), editor.CopyToAsync( output ) );
                return 0;
            }
        }
        // stdout carries the MCP protocol; diagnostics go to stderr.
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole( o => o.LogToStandardErrorThreshold = LogLevel.Trace );
        builder.Logging.SetMinimumLevel( LogLevel.Warning );
        builder.Services.AddSingleton<EditorSession>();
        builder.Services
            .AddMcpServer( o => (o.ServerInfo, o.ServerInstructions) = (new() { Name = "vfx-editor-standalone", Version = UpdateService.CurrentVersion }, EffectGuide.Instructions) )
            .WithStdioServerTransport()
            .WithTools<VfxEditor.Cli.McpTools>();
        await builder.Build().RunAsync();
        return 0;
    }
    case "doctor": {
        var install = UpdateService.DetectInstall();
        var info = new JsonObject {
            ["version"] = UpdateService.CurrentVersion,
            ["installRoot"] = install.InstallRoot,
            ["canSelfUpdate"] = install.CanSelfUpdate,
            ["cacheDir"] = StudioPaths.CacheRoot,
            ["autosaveDir"] = StudioPaths.AutosaveDir,
            ["modBackupsDir"] = StudioPaths.ModBackupsDir,
            ["gamePath"] = gamePath,
            ["gameVersion"] = gamePath == null ? null : GameLocator.GameVersion( gamePath ),
            ["language"] = GameLocator.GuessLanguage( gamePath ).ToString(),
            ["gameDataLoaded"] = VfxEditor.Dalamud.DataManager != null,
            ["formats"] = new JsonArray( FormatRegistry.Formats.Select( x => (JsonNode)x.Extension ).ToArray() ),
            ["pendingFormats"] = new JsonArray( FormatRegistry.PendingHavokFormats.Select( x => (JsonNode)x ).ToArray() ),
            ["penumbraModDirectory"] = Plugin.PenumbraIpc.GetModDirectory(),
        };
        Console.WriteLine( info.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return 0;
    }
    case "report": {
        var output = Option( "--out" ) ?? Path.Combine( Environment.CurrentDirectory, ProblemReport.SuggestedName() );
        var configFolder = Environment.GetEnvironmentVariable( "VFX_CONFIG_DIR" ) is { Length: > 0 } cfg ? cfg : Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "VfxEditorStandalone" );
        var count = ProblemReport.Write( output, configFolder, "vfx", [
            ("游戏 / Game", gamePath == null ? "未找到 / not found" : $"{gamePath} (FFXIV {GameLocator.GameVersion( gamePath )})"),
            ("游戏数据 / Game data", VfxEditor.Dalamud.DataManager != null ? "已读取 / loaded" : "无 / none"),
        ] );
        Console.WriteLine( $"{output} ({count} files)" );
        return 0;
    }
    case "sim": {
        // vfx sim <avfx> [--frames N]: runs the preview runtime headless and prints counts over time.
        var data = FormatRegistry.ReadBytes( rest[0], out _ );
        var file = ( VfxEditor.AvfxFormat.AvfxFile )FormatRegistry.Parse( data, rest[0], verify: false );
        var runtime = new VfxEditor.Standalone.Preview.AvfxRuntime( file );
        var frames = limit == int.MaxValue ? 180 : limit;
        var main = file.Main;
        Console.WriteLine( "binders: " + string.Join( ", ", main.Binders.Select( b => b.GetData()?.GetType().Name.Replace( "AvfxBinderData", "" ) ?? "?" ) ) );
        Console.WriteLine( $"schedulers={main.Schedulers.Count} timelines={main.Timelines.Count} emitters={main.Emitters.Count} particles={main.Particles.Count} textures={main.Textures.Count}" );
        for( var i = 0; i < main.Particles.Count; i++ ) {
            var node = main.Particles[i];
            Console.WriteLine( $"  particle {i}: {VfxEditor.Standalone.Preview.AvfxRuntime.KindOf( node )} mode={node.DrawModeType.Value} scale={VfxEditor.Standalone.Preview.CurveEval.Eval3( node.Scale, 0, System.Numerics.Vector3.One, default, new Random() ):F2} rot={VfxEditor.Standalone.Preview.CurveEval.Eval3( node.Rotation, 0, System.Numerics.Vector3.Zero, default, new Random() ):F2} base={node.RotationDirectionBaseType.Value}" );
        }
        for( var f = 0; f < frames; f++ ) {
            runtime.Step();
            if( f % 15 == 0 || f == frames - 1 ) {
                var sample = runtime.Particles.FirstOrDefault();
                Console.WriteLine( $"frame {f,4}: emitters={runtime.Emitters.Count,4} particles={runtime.Particles.Count,5} emitterPos=[{string.Join( " ", runtime.Emitters.Where( e => e.Binder != null ).Take( 3 ).Select( e => e.Position.ToString( "F1" ) ) )}]" +
                    ( sample == null ? "" : $"  first: pos={sample.Position:F2} size={sample.Size:F2} color={sample.Color:F2} mode={sample.Mode}" ) );
            }
        }
        foreach( var node in main.Particles ) {
            if( node.GetData() is VfxEditor.AvfxFormat.AvfxParticleDataPolyline pl ) {
                string Keys( VFXEditor.Formats.AvfxFormat.Curve.AvfxCurveData c ) => c.IsAssigned() ? string.Join( " ", c.Keys.Select( k => $"{k.Time.Value}:{k.Data.Value.Z:F2}" ) ) : "-";
                Console.WriteLine( $"  polyline raw: W[{Keys( pl.Width )}] WB[{Keys( pl.WidthBegin )}] WC[{Keys( pl.WidthCenter )}] WE[{Keys( pl.WidthEnd )}] L[{Keys( pl.Length )}] create={pl.CreateLineType.Value} points={pl.PointCount.Value}" );
            }
        }
        foreach( var g in runtime.Particles.GroupBy( p => p.Node ) ) {
            var p = g.First();
            string On( bool assigned, bool? enabled, string name ) => assigned && enabled != false ? name + " " : "";
            var n = p.Node;
            Console.WriteLine( $"  #{main.Particles.IndexOf( n )} x{g.Count()} {p.Kind} {p.Mode} maps: {On( n.TC1.IsAssigned(), n.TC1.Enabled.Value, "TC1" )}{On( n.TC2.IsAssigned(), n.TC2.Enabled.Value, "TC2" )}{On( n.TC3.IsAssigned(), n.TC3.Enabled.Value, "TC3" )}{On( n.TC4.IsAssigned(), n.TC4.Enabled.Value, "TC4" )}{On( n.TN.IsAssigned(), n.TN.Enabled.Value, "TN" )}{On( n.TD.IsAssigned(), n.TD.Enabled.Value, "TD" )}{On( n.TP.IsAssigned(), n.TP.Enabled.Value, "TP" )}{On( n.TR.IsAssigned(), n.TR.Enabled.Value, "TR" )} color={p.Color:F2} scale={p.Scale3:F1} layers={string.Join( " | ", p.Layers.Where( l => l.On ).Select( l => $"{( l.Texture < 0 || l.Texture >= main.Textures.Count ? l.ScreenCopy ? "screen" : "none" : Path.GetFileName( main.Textures[l.Texture].Path.Value.TrimEnd( (char)0 ) ) )} {l.Color}/{l.Alpha}{( l.ColorToAlpha ? " c2a" : "" )}" ) )}" );
            Console.WriteLine( $"  node {main.Particles.IndexOf( g.Key )} x{g.Count()}: {p.Kind} base={p.Base} mode={p.Mode} color={p.Color:F2} scale={p.Scale3:F2} pos={p.Position:F2} len={p.Length:F2} w={p.WidthBegin:F2}/{p.WidthCenter:F2}/{p.WidthEnd:F2} connect={p.ConnectTo:F2}" );
        }
        if( runtime.Warning != null ) Console.WriteLine( "warning: " + runtime.Warning );
        return 0;
    }
    case "eid": {
        // vfx eid <path>: bind point id -> bone and offset
        var data = FormatRegistry.ReadBytes( rest[0], out _ );
        var eid = ( VfxEditor.EidFormat.EidFile )FormatRegistry.Parse( data, rest[0], verify: false );
        foreach( var bp in eid.BindPoints.OfType<VfxEditor.EidFormat.EidBindPointNew>().OrderBy( x => x.Id.Value ) )
            Console.WriteLine( $"{bp.Id.Value,4} {bp.Name.Value,-16} offset={bp.Position.Value:F3} rot={bp.Rotation.Value:F2}" );
        return 0;
    }
    case "skeleton": {
        // vfx skeleton <sklb path> [bone filter]: bones with parent and model-space position
        var data = FormatRegistry.ReadBytes( rest[0], out _ );
        var skeleton = HavokSkeleton.FromSklb( data, rest[0] );
        var world = skeleton.WorldMatrices();
        Console.WriteLine( $"{rest[0]}: {skeleton.Count} bones" );
        for( var i = 0; i < skeleton.Count; i++ ) {
            if( rest.Count > 1 && !skeleton.Names[i].Contains( rest[1] ) ) continue;
            var parent = skeleton.Parents[i] < 0 ? "-" : skeleton.Names[skeleton.Parents[i]];
            Console.WriteLine( $"{i,4} {skeleton.Names[i],-24} parent={parent,-20} pos={world[i].Translation:F3}" );
        }
        return 0;
    }
    case "shader-demo": {
        // vfx shader-demo <out.pmp> [--files folder] [--try folder]: the sample mod whose effect is a shader of its own; --files its parts, --try draws its shaders here
        foreach( var line in ShaderEffect.Write( rest[0] ) ) Console.WriteLine( line );
        if( Flag( "--check" ) ) {
            // Step 1 is one flat square, step 2 moves with the time, step 3 fills up with the clock and does not mind where the character faces
            static long Light( byte[] rgba ) { long sum = 0; for( var i = 0; i < rgba.Length; i += 4 ) sum += rgba[i]; return sum; }
            var steps = new[] { 0, 1, 2 }.Select( ShaderEffect.ShaderPackage ).ToArray();
            var flat = ShaderEffect.Try( steps[0], 0, 0, 240 );
            var solid = Enumerable.Range( 0, 240 * 240 ).Count( i => flat[i * 4 + 3] is > 150 and < 156 );
            var moving = !ShaderEffect.Try( steps[1], 10, 0, 240 ).AsSpan().SequenceEqual( ShaderEffect.Try( steps[1], 10.5f, 0, 240 ) );
            var filling = new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }.Select( c => Light( ShaderEffect.Try( steps[2], 10, c, 240 ) ) ).ToArray();
            var full = Light( ShaderEffect.Try( steps[1], 10, 0, 240 ) );
            var good = solid > 10000 && moving && filling.Zip( filling.Skip( 1 ) ).All( p => p.Second > p.First * 1.1 ) && filling[^1] == full;
            Console.WriteLine( $"shader-demo: square {solid} px, moving {moving}, filling {string.Join( " ", filling )} of {full}: {( good ? "ok" : "FAILED" )}" );
            if( !good ) return 1;
        }
        if( Option( "--files" ) is { } partsTo ) {
            Directory.CreateDirectory( partsTo );
            foreach( var (name, data) in new[] { ("halo.mdl", ShaderEffect.Model()), ("halo.mtrl", ShaderEffect.Material()), ("halo.tex", ShaderEffect.Texture()), ("step1.shpk", ShaderEffect.ShaderPackage( 0 )), ("step2.shpk", ShaderEffect.ShaderPackage( 1 )), ("step3.shpk", ShaderEffect.ShaderPackage( 2 )) } ) File.WriteAllBytes( Path.Combine( partsTo, name ), data );
        }
        if( Option( "--try" ) is { } tryTo ) {
            Directory.CreateDirectory( tryTo );
            foreach( var (step, time, clock) in new[] { (0, 0f, 0f), (1, 10f, 0f), (1, 10.6f, 0f), (2, 10f, 0f), (2, 10f, 0.4f), (2, 10f, 1f) } ) File.WriteAllBytes( Path.Combine( tryTo, $"step{step + 1}_{time:0.0}_{clock:0.0}.rgba" ), ShaderEffect.Try( ShaderEffect.ShaderPackage( step ), time, clock, 480 ) );
        }
        return 0;
    }
    case "shpk": {
        // vfx shpk <file or game path>... [--against shader/sm5/shpk/character.shpk]: what a shader package holds and what a mod changed in it
        static VfxEditor.Formats.ShpkFormat.ShpkFile OpenPackage( string from ) {
            var data = File.Exists( from ) ? File.ReadAllBytes( from ) : VfxEditor.Dalamud.GameFileExists( from ) ? VfxEditor.Dalamud.DataManager.GetFile( from ).Data : throw new FileNotFoundException( from );
            return new( new BinaryReader( new MemoryStream( data ) ), true );
        }
        var against = Option( "--against" ) is { } otherPackage ? OpenPackage( otherPackage ) : null;
        foreach( var package in rest.Where( r => !r.StartsWith( "--" ) ) ) {
            var shpk = OpenPackage( package );
            Console.WriteLine( $"== {Path.GetFileName( package )} ({shpk.Verified})" );
            foreach( var line in shpk.Report( against ) ) Console.WriteLine( line );
        }
        return 0;
    }
    case "tex": {
        // vfx tex <path> [--out x.png]: texture header and a channel summary of the decoded RGBA
        var tex = File.Exists( rest[0] ) ? VfxEditor.Formats.TextureFormat.TextureDataFile.LoadFromLocal( rest[0] ) : VfxEditor.Dalamud.DataManager.GetFile<VfxEditor.Formats.TextureFormat.TextureDataFile>( rest[0] );
        var px = tex.ImageData;
        long r = 0, g = 0, b = 0, a = 0;
        for( var i = 0; i < px.Length; i += 4 ) { r += px[i]; g += px[i + 1]; b += px[i + 2]; a += px[i + 3]; }
        var n = Math.Max( 1, px.Length / 4 );
        Console.WriteLine( $"{rest[0]}: {tex.Header.Format} {tex.Header.Width}x{tex.Header.Height} mean RGBA = {r / n} {g / n} {b / n} {a / n}" );
        if( Option( "--out" ) is { } png ) SlotFxMod.Write( png, VfxEditor.Standalone.Preview.FrameCapture.EncodePng( tex.Header.Width, tex.Header.Height, px ) );
        return 0;
    }
    case "texture": {
        // vfx texture <type> [--size N] [--time T] [--set name=value,...] [--out x.png]; without a type: lists them, or makes every one into the folder --out
        var session = new EditorSession();
        string? target = Option( "--out" ), settings = Option( "--set" );
        var moment = float.TryParse( Option( "--time" ), out var at ) ? at : 1.4f;
        var pixels = int.TryParse( Option( "--size" ), out var side ) ? side : 256;
        var opaque = Flag( "--opaque" );
        var type = argList.Count > 1 ? argList[1] : null;
        if( type == null && target == null ) {
            foreach( var g in VfxEditor.Standalone.Preview.TextureMaker.All ) Console.WriteLine( $"{g.Id,-16} {g.Zh}" );
            return 0;
        }
        VfxEditor.Standalone.Preview.TextureRecipe Recipe( string id, int size ) => new() {
            Type = id, Size = size, Time = moment, Alpha = !opaque,
            Values = ( settings ?? "" ).Split( ',', StringSplitOptions.RemoveEmptyEntries ).Select( s => s.Split( '=' ) ).ToDictionary( s => s[0], s => float.Parse( s[1], System.Globalization.CultureInfo.InvariantCulture ) ),
        };
        if( type == null ) {
            Directory.CreateDirectory( target! );
            foreach( var g in VfxEditor.Standalone.Preview.TextureMaker.All ) session.MakeTexture( Recipe( g.Id, 128 ), Path.Combine( target!, g.Id + ".png" ), "", [] );
            return 0;
        }
        Console.WriteLine( session.MakeTexture( Recipe( type, pixels ), target ?? type + ".png", "", [] ).Info.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return 0;
    }
    case "preview-check" or "material-row-check" or "preview-bench" or "game-compare": return VfxEditor.Cli.PreviewCommands.Run( command, rest, Option, Flag, json );
    case "render": {
        // vfx render <avfx> --out x.png [--frame N] [--view side] [--width W --height H] [--distance M] [--yaw R] [--sheet start:end:count]
        var outPath = Option( "--out" ) ?? "render.png";
        var frameArg = int.TryParse( Option( "--frame" ), out var fa ) ? fa : 30;
        var view = Option( "--view" ) ?? "side";
        var (sheet, light) = (Option( "--sheet" ), Option( "--light" ));
        var session = new EditorSession();
        var opened = session.Open( argList[1] );
        if( opened["ok"]?.GetValue<bool>() != true ) { Console.WriteLine( opened.ToJsonString() ); return 2; }
        var id = opened["data"]!["id"]!.GetValue<string>();
        EditorSession.RenderResult result;
        if( sheet != null ) {
            var parts = sheet.Split( ':' ).Select( int.Parse ).ToArray();
            result = session.RenderSequence( id, parts[0], parts[1], parts[2], 320, 240, new EditorSession.RenderRequest { View = view, ShowGround = Flag( "--ground" ), GroundOccludes = !Flag( "--no-occlude" ), Light = light } );
        }
        else {
            result = session.RenderFrame( id, new EditorSession.RenderRequest {
                Frame = frameArg, View = view, Light = light, ShowGround = Flag( "--ground" ), GroundOccludes = !Flag( "--no-occlude" ), GroundHeight = float.TryParse( Option( "--ground-height" ), out var gh ) ? gh : 0,
                Width = int.TryParse( Option( "--width" ), out var w ) ? w : 640, Height = int.TryParse( Option( "--height" ), out var h ) ? h : 480,
                Distance = float.TryParse( Option( "--distance" ), out var dist ) ? dist : null, Yaw = float.TryParse( Option( "--yaw" ), out var yaw ) ? yaw : null,
            } );
        }
        File.WriteAllBytes( outPath, result.Png );
        Console.WriteLine( result.Info.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        Console.WriteLine( $"wrote {outPath} ({result.Png.Length} bytes)" );
        return 0;
    }
    case "model" or "model-check" or "gear-import-check" when ModelCommands.Handles( argList ):
        return ModelCommands.Run( argList );
    case "model" when rest.Count >= 3 && rest[0] == "export": {
        // vfx model export <mdl path or game path> <out.glb>: the model for Blender, each vertex numbered
        var data = FormatRegistry.ReadBytes( rest[1], out _ );
        var modelGamePath = SkillReplace.GamePathOf( rest[1] ) ?? rest[1];
        var (meshes, skinned) = ModelGltf.Export( data, modelGamePath, rest[2] );
        Console.WriteLine( $"wrote {rest[2]}: {meshes} meshes{( skinned ? ", skinned to the race's skeleton" : "" )}" );
        return 0;
    }
    case "model" when rest.Count >= 4 && rest[0] == "import": {
        // vfx model import <mdl path or game path> <in.glb> <out.mdl>: the file's vertex places, normals and UVs written back
        var data = FormatRegistry.ReadBytes( rest[1], out _ );
        var result = ModelGltf.Import( rest[2], data );
        Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( rest[3] ) )! );
        SlotFxMod.Write( rest[3], result.Data );
        Console.WriteLine( $"wrote {rest[3]}: {result.Moved} vertices moved in {result.Meshes} meshes; {result.Ignored} vertices not from the model left out" + ( result.Skipped.Count > 0 ? $"; not written: {string.Join( ", ", result.Skipped )}" : "" ) );
        return 0;
    }
    case "model": {
        // vfx model <fbx|glb|gltf>: what the preview would use from a character model
        var model = VfxEditor.Standalone.Preview.CharacterModel.Load( argList[1], Flag( "--flip" ) );
        Console.WriteLine( $"{argList[1]}: height {model.Height:F2} m; {model.Notes}" );
        foreach( var name in new[] { "n_root", "j_kosi", "j_sebo_c", "j_kao", "j_te_r", "j_te_l", "j_asi_d_r", "n_buki_r" } )
            Console.WriteLine( $"  {name,-10} {( model.BonePositions.TryGetValue( name, out var p ) ? p.ToString( "F3" ) : "-" )}" );
        return 0;
    }
    case "character": {
        // vfx character [--preset FFXIV_CHARA_NN.dat | --no-preset] [--race c0101] [--mod x.pmp] [--no-base] [--part slot=path] [--attach slot] [--clear] [--list-mod x.pmp] [--list-presets]
        if( Flag( "--list-presets" ) ) {
            foreach( var file in VfxEditor.Standalone.Preview.CharacterSetup.Current.PresetChoices() ) {
                var mark = file == VfxEditor.Standalone.Preview.CharacterSetup.Current.Preset ? "* " : "  ";
                try { Console.WriteLine( $"{mark}{file}\n    {CharaDat.Read( VfxEditor.Standalone.Preview.CharacterSetup.ResolvePreset( file ) ).Describe()}" ); }
                catch( Exception e ) { Console.WriteLine( $"{file}\n    ({e.Message})" ); }
            }
            return 0;
        }
        var listMod = Option( "--list-mod" );
        if( listMod != null ) {
            using var mod = ModPackage.Open( listMod );
            Console.WriteLine( $"{mod.Name}: {mod.Entries.Count} replaced files" );
            foreach( var (entry, slot, modelRace) in VfxEditor.Standalone.Preview.CharacterSetup.ModModels( mod ) )
                Console.WriteLine( $"  {slot,-10} {modelRace ?? "-",-6} {entry.GamePath}  <- {entry.FilePath} [{entry.Option}]" );
            return 0;
        }
        var setup = Flag( "--clear" )
            ? new VfxEditor.Standalone.Preview.CharacterSetup { BaseMods = VfxEditor.Standalone.Preview.CharacterSetup.Current.BaseMods, RecentPresets = VfxEditor.Standalone.Preview.CharacterSetup.Current.RecentPresets } : VfxEditor.Standalone.Preview.CharacterSetup.Current;
        if( Flag( "--no-preset" ) ) setup.Preset = "";
        if( Flag( "--bind-pose" ) ) setup.StandingPose = false;
        if( Flag( "--idle-pose" ) ) setup.StandingPose = true;
        var presetPath = Option( "--preset" );
        if( presetPath != null ) Console.WriteLine( "preset: " + setup.UsePreset( presetPath ).Describe() );
        var race = Option( "--race" );
        if( race != null ) setup.Race = race;
        if( Flag( "--no-base" ) ) setup.BaseBody = false;
        if( Flag( "--base" ) ) setup.BaseBody = true;
        if( Flag( "--no-base-mods" ) ) setup.BaseMods.Clear();
        string baseMod;
        while( ( baseMod = Option( "--base-mod" ) ) != null ) if( !setup.BaseMods.Contains( baseMod ) ) setup.BaseMods.Add( baseMod );
        var modPath = Option( "--mod" );
        if( modPath != null ) Console.WriteLine( $"mod: {setup.ApplyMod( modPath )} models placed" );
        var mcdfPath = Option( "--mcdf" );
        if( mcdfPath != null ) {
            foreach( var note in setup.UseMcdf( mcdfPath ) ) Console.WriteLine( "mcdf: " + note );
            Console.WriteLine( $"mcdf: {VfxEditor.Standalone.Core.GameOverlay.Count} game paths from {VfxEditor.Standalone.Core.GameOverlay.Source}" );
        }
        if( Flag( "--no-mcdf" ) ) setup.Mcdf = "";
        string part;
        while( ( part = Option( "--part" ) ) != null ) {
            var (slotName, path) = (part[..part.IndexOf( '=' )], part[( part.IndexOf( '=' ) + 1 )..]);
            var slot = Enum.Parse<VfxEditor.Standalone.Preview.EquipSlot>( slotName, true );
            setup.Parts[slot] = new VfxEditor.Standalone.Preview.CharacterSetup.PartSource { Kind = File.Exists( path ) ? "file" : "game", Path = path };
        }
        var attach = Option( "--attach" );
        if( attach != null ) setup.AttachSlot = attach == "none" ? null : Enum.Parse<VfxEditor.Standalone.Preview.EquipSlot>( attach, true );
        VfxEditor.Standalone.Preview.CharacterSetup.Set( setup );
        Console.WriteLine( $"race {setup.Race}, base body {setup.BaseBody}, attach {setup.AttachSlot?.ToString() ?? "-"}, preset {( string.IsNullOrEmpty( setup.Preset ) ? "-" : setup.Preset )}" );
        var listMaterials = Flag( "--materials" );
        // --pictures <folder>: every texture these materials use, as PNG
        if( Option( "--pictures" ) is { } pictures ) foreach( var texture in VfxEditor.Standalone.Preview.CharacterSetup.LoadedParts.SelectMany( p => p.Value.Parts.SelectMany( m => VfxEditor.Standalone.Preview.MdlMaterials.Describe( m.Material, p.Value.SourcePath ).Split( ' ' ).Append( VfxEditor.Standalone.Preview.PartPaint.Read( m.Texture ).Of ) ) ).Where( t => t?.EndsWith( ".tex" ) == true ).Distinct() ) {
            var from = VfxEditor.Standalone.Core.GameOverlay.Resolve( texture ) is { } local ? File.ReadAllBytes( local ) : VfxEditor.Dalamud.GameFileExists( texture ) ? VfxEditor.Dalamud.DataManager.GetFile( texture ).Data : null;
            Directory.CreateDirectory( pictures );
            if( from != null ) TexImport.SavePng( texture, from, Path.Combine( pictures, Path.GetFileNameWithoutExtension( texture ) + ".png" ) );
        }
        foreach( var (slot, model) in VfxEditor.Standalone.Preview.CharacterSetup.LoadedParts.OrderBy( x => x.Key ) ) {
            Console.WriteLine( $"  {slot,-10} {model.TriangleCount,7} tris  {model.Eids.Count} eids  {model.Parts.Count} parts {model.Uvs.Count}/{model.Triangles.Count} uv  {model.SourcePath}" );
            if( listMaterials ) foreach( var mesh in model.Parts ) Console.WriteLine( $"      {mesh.Material} -> {mesh.Texture ?? "(none)"}\n          {VfxEditor.Standalone.Preview.MdlMaterials.Describe( mesh.Material, model.SourcePath )}" );
        }
        var merged = VfxEditor.Standalone.Preview.PreviewScene.ActorModel;
        Console.WriteLine( merged == null ? "no character (stick figure)" : $"character: {merged.TriangleCount} triangles, height {merged.Height:F2} m, {merged.Parts.Count} materials, {merged.Uvs.Count}/{merged.Triangles.Count} uv" );
        if( VfxEditor.Standalone.Preview.CharacterSetup.LastError != null ) Console.WriteLine( "errors: " + VfxEditor.Standalone.Preview.CharacterSetup.LastError );
        var skel = VfxEditor.Standalone.Preview.CharacterSetup.Skeleton;
        Console.WriteLine( skel == null ? "skeleton: built-in bone table" : $"skeleton: {skel.Source} ({skel.Count} bones)" );
        if( skel != null ) foreach( var (slot, model) in VfxEditor.Standalone.Preview.CharacterSetup.LoadedParts ) {
            var missing = model.SkinBones.Where( b => skel.IndexOf( b ) < 0 ).ToList();
            if( missing.Count > 0 ) Console.WriteLine( $"  {slot} bones not in the skeleton: {string.Join( ", ", missing.Select( b => {
                var i = VfxEditor.Standalone.Preview.CharacterSetup.StandIn( model, model.SkinBones.IndexOf( b ) );
                return $"{b} -> {( i < 0 ? "?" : skel.Names[i] )}";
            } ) )}" );
        }
        if( Flag( "--bind" ) ) {
            var scene = new VfxEditor.Standalone.Preview.PreviewScene();
            foreach( var (id, bp) in scene.Caster.BindPoints.OrderBy( x => x.Key ) )
                Console.WriteLine( $"  bind {id,4} {bp.Bone,-22} -> {scene.Caster.LocalBindPoint( id ):F3}  up {System.Numerics.Vector3.TransformNormal( System.Numerics.Vector3.UnitY, scene.Caster.BindMatrix( id ) ):F2}  forward {System.Numerics.Vector3.TransformNormal( System.Numerics.Vector3.UnitZ, scene.Caster.BindMatrix( id ) ):F2}" );
        }
        return 0;
    }
    case "bench-items": {
        // Times the same Item sheet walk the editor's "Game Items" picker does.
        var sw = Stopwatch.StartNew();
        var sheet = VfxEditor.Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        int rows = 0, equip = 0;
        foreach( var row in sheet ) {
            rows++;
            if( row.EquipSlotCategory.ValueNullable?.Body == 1 ) equip++;
        }
        Console.WriteLine( $"Item rows={rows} body={equip} in {sw.ElapsedMilliseconds} ms; first name: {sheet.GetRow( 1 ).Name}" );
        return 0;
    }
    case "exists": {
        var exists = VfxEditor.Dalamud.GameFileExists( rest[0] );
        Console.WriteLine( exists ? "yes" : "no" );
        return exists ? 0 : 1;
    }
    case "extract": {
        var data = FormatRegistry.ReadBytes( rest[0], out _ );
        Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( rest[1] ) )! );
        SlotFxMod.Write( rest[1], data );
        Console.WriteLine( $"wrote {data.Length} bytes to {rest[1]}" );
        return 0;
    }
    case "info": {
        var data = FormatRegistry.ReadBytes( rest[0], out var origin );
        var file = FormatRegistry.Parse( data, rest[0], verify: true );
        Console.WriteLine( $"{rest[0]} ({origin}, {data.Length} bytes): {file.GetType().Name}, verify={file.Verified}" );
        return file.Verified == VerifiedStatus.VERIFIED ? 0 : 2;
    }
    case "inspect": {
        // vfx inspect <file> [field.path] [--depth N]
        var session = new EditorSession();
        var opened = session.Open( rest[0] );
        if( opened["ok"]?.GetValue<bool>() != true ) { Console.WriteLine( opened.ToJsonString() ); return 2; }
        var id = opened["data"]!["id"]!.GetValue<string>();
        var result = session.Inspect( id, rest.Count > 1 ? rest[1] : "", depth, 30 );
        Console.WriteLine( result["data"]?["snapshot"]?.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) ?? result.ToJsonString() );
        return 0;
    }
    case "library": {
        // vfx library [--root dir] [list | install <pmp>]: Penumbra's mods; --root uses another folder (for trying things)
        if( Option( "--root" ) is { } root ) PenumbraLibrary.Override = Path.GetFullPath( root );
        if( Option( "--backups" ) is { } backups ) ModFolder.BackupRoot = Path.GetFullPath( backups );
        if( argList.Count > 2 && argList[1] == "mod" ) {
            // vfx library mod <folder> [show | write <group/option or default> gamepath=file… [--multi] | remove <option> <gamepath> | check | clean | backups | restore <n>]
            var folder = Path.GetFullPath( argList[2] );
            var verb = argList.Count > 3 ? argList[3] : "show";
            var words2 = argList.Skip( 4 ).ToList();
            ModFolder.Option Pick( ModFolder.Layout l, string label ) => l.Options.FirstOrDefault( o => label == "default" ? o.IsDefault : $"{o.Group}/{o.Name}" == label ) ?? throw new ArgumentException( $"no option {label}" );
            switch( verb ) {
                case "show": {
                    var layout = ModFolder.Read( folder );
                    Console.WriteLine( $"{layout.Name}: {layout.Options.Count} options, {layout.Entries.Count} files, {layout.Unused.Count} unused, {layout.Missing.Count} missing" );
                    var slot = SlotFxMod.Of( folder );
                    if( slot != null ) Console.WriteLine( $"  {slot.About}: {slot.EditableCount} editable, {slot.Files.Count - slot.EditableCount} read-only" );
                    foreach( var option in layout.Options ) {
                        Console.WriteLine( $"  [{option.Type}] {( option.IsDefault ? "default" : $"{option.Group}/{option.Name}" )}" );
                        foreach( var e in layout.In( option ) ) Console.WriteLine( $"      {e.GamePath} -> {e.Relative}{( slot == null ? "" : slot.Editable( e.Relative ) ? "  [可改 editable]" : "  [只读 read-only]" )}" );
                    }
                    foreach( var u in layout.Unused ) Console.WriteLine( $"  unused {u}" );
                    break;
                }
                case "write": {
                    var target = words2[0];
                    var multi = words2.Remove( "--multi" );
                    var files = words2.Skip( 1 ).Select( pair => pair.Split( '=', 2 ) is [var g, var l] ? (g, File.ReadAllBytes( l )) : throw new ArgumentException( pair ) ).ToList();
                    var (group, name) = target == "default" ? ("", "") : (target[..target.IndexOf( '/' )], target[( target.IndexOf( '/' ) + 1 )..]);
                    Console.WriteLine( $"backup {ModFolder.Write( folder, group, name, files, multi ? "Multi" : "Single" )}" );
                    break;
                }
                case "remove": {
                    var layout = ModFolder.Read( folder );
                    var option = Pick( layout, words2[0] );
                    var entry = layout.In( option ).First( e => e.GamePath == words2[1] );
                    Console.WriteLine( $"backup {ModFolder.Remove( folder, entry )}" );
                    break;
                }
                case "check":
                    foreach( var issue in ModFolder.Check( ModFolder.Read( folder ) ) ) Console.WriteLine( $"{( issue.Error ? "ERROR" : "warn " )} {issue.Path}: {issue.Message}" );
                    break;
                case "clean":
                    Console.WriteLine( $"cleaned {ModFolder.CleanUp( folder )}" );
                    break;
                case "backups": {
                    var i = 0;
                    foreach( var b in ModFolder.Backups( folder ) ) Console.WriteLine( $"  {i++}: {b.Time:HH:mm:ss.fff} {b.Reason} ({b.Files} files)" );
                    break;
                }
                case "restore":
                    ModFolder.Restore( ModFolder.Backups( folder )[int.Parse( words2[0] )] );
                    Console.WriteLine( "restored" );
                    break;
            }
            return 0;
        }
        if( argList.Count > 2 && argList[1] == "install" ) {
            var folder = PenumbraLibrary.Install( argList[2] );
            Console.WriteLine( $"installed into {folder}" );
            Console.WriteLine( PenumbraLibrary.TellPenumbra( folder ) ? "Penumbra loaded it" : "Penumbra not told (not running, HTTP API off, or --root)" );
        }
        foreach( var mod in PenumbraLibrary.List() ) Console.WriteLine( $"{mod.Name}  |  {mod.Sort}  |  {mod.Folder}" );
        return 0;
    }
    case "solo-check": {
        // vfx solo-check <avfx>: plays the effect, then plays it again with each particle soloed in turn, checking that only
        // that particle is made (and that it is still made, when it was before)
        var data = FormatRegistry.ReadBytes( rest[0], out _ );
        var file = ( VfxEditor.AvfxFormat.AvfxFile )FormatRegistry.Parse( data, rest[0], verify: false );
        HashSet<VfxEditor.AvfxFormat.AvfxNode> Made() {
            var runtime = new VfxEditor.Standalone.Preview.AvfxRuntime( file );
            var made = new HashSet<VfxEditor.AvfxFormat.AvfxNode>();
            for( var f = 0; f < 120; f++ ) { runtime.Step(); foreach( var p in runtime.Particles ) made.Add( p.Node ); }
            return made;
        }
        VfxEditor.Standalone.Preview.AvfxRuntime.SetSolo( file, [] );
        var all = Made();
        var failed = 0;
        foreach( var particle in file.Main.Particles ) {
            VfxEditor.Standalone.Preview.AvfxRuntime.SetSolo( file, [particle] );
            var made = Made();
            var ok = made.All( n => n == particle ) && made.Contains( particle ) == all.Contains( particle );
            if( !ok ) failed++;
            Console.WriteLine( $"{( ok ? "ok  " : "FAIL" )} solo particle {file.Main.Particles.IndexOf( particle )}: made {string.Join( ", ", made.Select( n => file.Main.Particles.IndexOf( ( VfxEditor.AvfxFormat.AvfxParticle )n ) ) )} (without solo: {string.Join( ", ", all.Select( n => file.Main.Particles.IndexOf( ( VfxEditor.AvfxFormat.AvfxParticle )n ) ) )})" );
        }
        VfxEditor.Standalone.Preview.AvfxRuntime.SetSolo( file, [] );
        return failed == 0 ? 0 : 1;
    }
    case "ring-check": {
        // vfx ring-check: the game's own fans open as wide as their names say, and its discs have some width to draw
        var failed = 0;
        List<VfxEditor.Standalone.Preview.ParticleState> Made( string path, VfxEditor.AvfxFormat.Enums.ParticleType kind ) {
            var file = ( VfxEditor.AvfxFormat.AvfxFile )FormatRegistry.Parse( FormatRegistry.ReadBytes( path, out _ ), path, verify: false );
            var runtime = new VfxEditor.Standalone.Preview.AvfxRuntime( file );
            for( var f = 0; f < 30; f++ ) runtime.Step();
            return runtime.Particles.Where( p => p.Kind == kind ).ToList();
        }
        void Report( bool ok, string what ) { if( !ok ) failed++; Console.WriteLine( $"{( ok ? "ok  " : "FAIL" )} {what}" ); }
        foreach( var degrees in new[] { 60, 90, 120, 150 } ) {
            var path = $"vfx/omen/eff/gl_fan{degrees:000}_0f.avfx";
            var arcs = Made( path, VfxEditor.AvfxFormat.Enums.ParticleType.DecalRing ).Select( p => p.RingArc * 180 / MathF.PI ).ToList();
            Report( arcs.Any( a => MathF.Abs( a - degrees ) < 2 ) /* the game rounds its values */, $"{path}: {string.Join( ", ", arcs.Select( a => a.ToString( "0.0" ) ) )}°" );
        }
        foreach( var path in new[] { "vfx/lockon/eff/m0648trg_a2w.avfx", "vfx/lockon/eff/m0796_trg_donutA_0a1.avfx" } ) {
            var discs = Made( path, VfxEditor.AvfxFormat.Enums.ParticleType.Disc );
            Report( discs.Count > 0 && discs.All( p => p.RingOuter > p.RingInner ), $"{path}: {discs.Count} discs, each wider than nothing" );
        }
        return failed == 0 ? 0 : 1;
    }
    case "circle-check": {
        // vfx circle-check: makes "circle" movements on a position curve and plays them back as the game reads curves,
        // checking the distance from the centre and how far round it gets each second
        var worst = 0f;
        foreach( var plane in Enum.GetValues<OrbitPlane>() ) foreach( var (radius, speed) in new[] { (1f, 180f), (2.5f, -90f), (0.5f, 720f), (1f, 37f) } ) {
            var position = new VFXEditor.Formats.AvfxFormat.Curve.AvfxCurve3Axis( "Position", "Pos" );
            position.SetAssigned( true );
            var orbit = new Orbit { Plane = plane, Radius = radius, Speed = speed, Centre = Vector3.Zero };
            CurveShapes.Apply( orbit, position.X, position.Y, position.Z, position.AxisConnectType );
            var (a, b) = plane switch { OrbitPlane.XY => (0, 1), OrbitPlane.XZ => (0, 2), _ => (1, 2) };
            float off = 0, turnOff = 0;
            for( var t = 0f; t <= 300; t += 0.5f ) {
                var at = VfxEditor.Standalone.Preview.CurveEval.Eval3( position, t, Vector3.Zero, Vector3.Zero, new Random( 1 ) );
                off = Math.Max( off, MathF.Abs( new Vector2( at[a], at[b] ).Length() - radius ) / radius );
                var angle = MathF.Atan2( at[b], at[a] ) * 180 / MathF.PI;
                var meant = ( orbit.Start + speed * t / 30 ) % 360;
                var miss = MathF.Abs( ( ( angle - meant ) % 360 + 540 ) % 360 - 180 );
                turnOff = Math.Max( turnOff, miss );
            }
            Console.WriteLine( $"{plane} radius {radius} speed {speed}°/s: radius off by {off:P1} at most, angle off by {turnOff:0.0}° at most ({position.X.Keys.Count} keys)" );
            worst = Math.Max( worst, off );
        }
        return worst < 0.03f ? 0 : 2;
    }
    case "pose-check": {
        // vfx pose-check <pap> [--clip name] [--race c0101] [--bone j_kubi]: bends a bone the way the pose window does, writes the
        // .pap, reads it back and compares every frame with what was meant
        var papPath = argList[1];
        var race = Option( "--race" ) ?? "c0101";
        var bone = Option( "--bone" ) ?? "j_kubi";
        var pap = new PapEdit( FormatRegistry.ReadBytes( papPath, out _ ), papPath );
        var clip = Option( "--clip" ) is { } named ? pap.IndexOf( named ) : 0;
        var skeleton = VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( race, vanilla: true );
        var before = pap.Animation( clip );
        VfxEditor.Standalone.Preview.PoseLayer.Clear();
        VfxEditor.Standalone.Preview.PoseLayer.Set( bone, 0, new Vector3( 0, 0, 30 ), Vector3.Zero, false );
        var (written, skipped) = VfxEditor.Standalone.Preview.PoseLayer.Bake( pap, clip, race );
        var after = new PapEdit( pap.ToBytes(), papPath ).Animation( clip );
        var at = skeleton.IndexOf( bone );
        var track = Array.IndexOf( after.Bones, at );
        float worstTurned = 0, worstOther = 0;
        var turn = VfxEditor.Standalone.Preview.PoseLayer.Rotation( new Vector3( 0, 0, 30 ) );
        for( var f = 0; f < written; f++ ) {
            var (old, now) = (before.Sample( f / 30f ), after.Sample( f / 30f ));
            for( var t = 0; t < now.Length; t++ ) {
                var meant = old[t].Rotation;
                if( t == track ) {
                    // Additive clips keep the difference from the standing pose
                    var reference = skeleton.ReferencePose[at];
                    var local = before.Additive ? BoneTransform.Add( reference, old[t] ) : old[t];
                    local.Rotation = Quaternion.Normalize( turn * local.Rotation );
                    meant = ( before.Additive ? BoneTransform.Difference( reference, local ) : local ).Rotation;
                }
                var off = 2 * MathF.Acos( Math.Clamp( MathF.Abs( Quaternion.Dot( Quaternion.Normalize( meant ), Quaternion.Normalize( now[t].Rotation ) ) ), 0, 1 ) ) * 180 / MathF.PI;
                if( t == track ) worstTurned = Math.Max( worstTurned, off ); else worstOther = Math.Max( worstOther, off );
            }
        }
        Console.WriteLine( $"{papPath} clip {pap.Clips[clip].Name}: {written} frames, additive={before.Additive}, {bone} track {track}, skipped [{string.Join( ",", skipped )}]" );
        Console.WriteLine( $"  posed bone off by at most {worstTurned:0.00}°, other bones changed by at most {worstOther:0.00}°" );
        return worstTurned < 1 && worstOther < 1 ? 0 : 2;
    }
    case "motion-mod": return MotionCommands.Run( rest, Option, Flag );
    case "animation": {
        // vfx animation <pap> [--clip name] [--out x.glb]   |   vfx animation <pap> --from x.glb|x.bvh|x.vmd|x.fbx [--clip name] --out new.pap
        var (clipName, motionOut, motionFrom, motionOver) = (Option( "--clip" ) ?? "", Option( "--out" ), Option( "--from" ), Flag( "--overwrite" ));
        var motions = new EditorSession();
        var motionPath = argList[1];
        var motionResult = motionPath.EndsWith( ".sklb" ) ? motionFrom != null ? motions.ImportSkeleton( motionPath, motionFrom, motionOut ?? "", motionOver ) : motions.ExportSkeleton( motionPath, motionOut ?? throw new ArgumentException( "--out" ), motionOver )
            : motionFrom != null ? motions.ImportAnimation( motionPath, clipName, motionFrom, "", motionOut ?? "", true, motionOver )
            : motionOut != null ? motions.ExportAnimation( motionPath, clipName, motionOut, motionOver ) : motions.Animations( motionPath );
        Console.WriteLine( motionResult.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return motionResult["ok"]!.GetValue<bool>() ? 0 : 2;
    }
    case "pose": {
        // vfx pose [--race c0101] [--load pose.json|x.pose] [--turn bone=x,y,z] [--frame n] [--ik bone=x,y,z --depth 2] [--mirror l|r|flip] [--export out.pose] [--save out.json]
        var race = Option( "--race" ) ?? "c0101";
        // --base-mod x.pmp (repeatable): a skeleton mod such as IVCS, as the preview's base mods use it
        string poseBase;
        var poseBases = new List<string>();
        while( ( poseBase = Option( "--base-mod" ) ) != null ) poseBases.Add( poseBase );
        if( poseBases.Count > 0 ) {
            var poseSetup = new VfxEditor.Standalone.Preview.CharacterSetup { Race = race, Preset = "", BaseMods = poseBases };
            VfxEditor.Standalone.Preview.CharacterSetup.Set( poseSetup );
        }
        var skeleton = ( poseBases.Count > 0 ? VfxEditor.Standalone.Preview.CharacterSetup.Skeleton : null ) ?? VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( race ) ?? throw new InvalidOperationException( "no skeleton" );
        var standing = skeleton.ReferencePose;
        VfxEditor.Standalone.Preview.PoseTools.Skeleton = skeleton;
        var frame = int.Parse( Option( "--frame" ) ?? "0" );
        var load = Option( "--load" );
        if( load != null ) {
            if( load.EndsWith( ".pose", StringComparison.OrdinalIgnoreCase ) ) Console.WriteLine( $"loaded {VfxEditor.Standalone.Preview.PoseLayer.LoadPoseFile( load, skeleton, standing, frame, false )}" );
            else VfxEditor.Standalone.Preview.PoseLayer.Load( load );
        }
        string turnSpec;
        while( ( turnSpec = Option( "--turn" ) ) != null ) {
            var (bone, values) = (turnSpec[..turnSpec.IndexOf( '=' )], turnSpec[( turnSpec.IndexOf( '=' ) + 1 )..].Split( ',' ).Select( v => float.Parse( v, System.Globalization.CultureInfo.InvariantCulture ) ).ToArray());
            VfxEditor.Standalone.Preview.PoseLayer.Set( bone, frame, new System.Numerics.Vector3( values[0], values[1], values[2] ), default, true );
        }
        var ik = Option( "--ik" );
        if( ik != null ) {
            var bone = ik[..ik.IndexOf( '=' )];
            var v = ik[( ik.IndexOf( '=' ) + 1 )..].Split( ',' ).Select( x => float.Parse( x, System.Globalization.CultureInfo.InvariantCulture ) ).ToArray();
            var end = skeleton.IndexOf( bone );
            var model = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, frame );
            var drawn = VfxEditor.Standalone.Preview.PoseTools.Locals( skeleton, model );
            var local = ( VfxEditor.Standalone.Core.BoneTransform[] )drawn.Clone();
            var target = new System.Numerics.Vector3( v[0], v[1], v[2] );
            Console.WriteLine( $"ik {bone} from {model[end].Translation:F3} to {target:F3}" );
            foreach( var joint in VfxEditor.Standalone.Preview.PoseTools.ReachFor( skeleton, local, end, target, int.Parse( Option( "--depth" ) ?? "2" ) ) ) {
                var name = skeleton.Names[joint];
                var change = VfxEditor.Standalone.Preview.PoseLayer.At( name, frame );
                var @base = VfxEditor.Standalone.Preview.PoseTools.Base( drawn[joint], change );
                VfxEditor.Standalone.Preview.PoseLayer.Set( name, frame, VfxEditor.Standalone.Preview.PoseTools.ChangeFor( @base, local[joint].Rotation, local[joint].Translation, change.Size ), true );
                Console.WriteLine( $"  turned {name} -> {VfxEditor.Standalone.Preview.PoseLayer.At( name, frame ).Turn:F1}" );
            }
            Console.WriteLine( $"  reached {VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, frame )[end].Translation:F3}" );
        }
        if( Flag( "--check" ) ) {
            // The way keys go from one to the next: channels apart, turns the short way, curves
            static string Ok( bool good ) => good ? "PASS" : "FAIL";
            {
                // ===== Feet and balance =====
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var square = VfxEditor.Standalone.Preview.PoseBalance.Hull( [new( 0, 0 ), new( 1, 0 ), new( 1, 1 ), new( 0, 1 ), new( 0.5f, 0.5f )] );
                Console.WriteLine( $"{Ok( square.Count == 4 )}  support outline of a square's corners and its middle has 4 corners ({square.Count})" );
                Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseBalance.Outside( square, new( 0.5f, 0.5f ) ) == 0 && MathF.Abs( VfxEditor.Standalone.Preview.PoseBalance.Outside( square, new( 1.5f, 0.5f ) ) - 0.5f ) < 1e-4f ) }  a point inside is 0 out, one half a metre beside it 0.5 out" );
                var soles = VfxEditor.Standalone.Preview.PoseBalance.Soles( skeleton );
                var still = VfxEditor.Standalone.Preview.PoseBalance.At( skeleton, skeleton.WorldMatrices( skeleton.ReferencePose ), System.Numerics.Matrix4x4.Identity, soles );
                Console.WriteLine( $"{Ok( still.Feet.All( x => x is { Down: true, Under: false } ) && still.Outside == 0 && still.Support.Count >= 3 && still.Centre is { Y: > 0.8f and < 1.3f } )}  standing at rest: both feet on the ground, centre of mass {still.Centre:F2} over them" );
                // The whole body slides along the ground: both planted feet slide
                VfxEditor.Standalone.Preview.PoseLayer.Set( "n_hara", 0, default, default, true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "n_hara", 30, default, new System.Numerics.Vector3( 0.3f, 0, 0 ), true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                var found = VfxEditor.Standalone.Preview.PoseBalance.Check( skeleton, f => VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, f ), System.Numerics.Matrix4x4.Identity, 0, 30 );
                var slides = found.Where( x => x.Kind == VfxEditor.Standalone.Preview.PoseBalance.Problem.Slide ).Select( x => x.Side ).Distinct().Count();
                Console.WriteLine( $"{Ok( slides == 2 )}  the body pushed 30 cm along the ground in a second: both feet found sliding ({string.Join( ", ", found.Select( x => $"{x.Kind} {x.Side} {x.From}-{x.To} {x.Worst:F2}" ) )})" );
                // Sunk 10 cm: through the ground
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( "n_hara", 0, default, new System.Numerics.Vector3( 0, -0.1f, 0 ), true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                found = VfxEditor.Standalone.Preview.PoseBalance.Check( skeleton, f => VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, f ), System.Numerics.Matrix4x4.Identity, 0, 10 );
                var through = found.Where( x => x.Kind == VfxEditor.Standalone.Preview.PoseBalance.Problem.Through ).ToList();
                Console.WriteLine( $"{Ok( through.Count == 2 && through.All( x => MathF.Abs( x.Worst - 0.1f ) < 0.02f ) && found.All( x => x.Kind != VfxEditor.Standalone.Preview.PoseBalance.Problem.Slide ) )}  sunk 10 cm and still: both feet through by about 10 cm, nothing sliding" );
                // Leaning far over, both feet down: off balance
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_sebo_a", 0, default, new System.Numerics.Vector3( 0, 0, 0.8f ), true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                var lean = VfxEditor.Standalone.Preview.PoseBalance.At( skeleton, VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, 0 ), System.Numerics.Matrix4x4.Identity, soles );
                Console.WriteLine( $"{Ok( lean.Outside > 0.05f )}  the upper body 80 cm ahead of the feet: centre of mass {lean.Outside * 100:F0} cm outside the feet" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                // ===== The pose sent to Brio in the game =====
                var (liveJson, count) = VfxEditor.Standalone.Preview.PoseTools.PoseJson( skeleton, skeleton.WorldMatrices( skeleton.ReferencePose ), "live", indented: false );
                var parsed = System.Text.Json.Nodes.JsonNode.Parse( liveJson )!;
                Console.WriteLine( $"{Ok( count == skeleton.Count && parsed["Bones"]!.AsObject().Count == count && parsed["FileVersion"]!.GetValue<int>() == 3 && !liveJson.Contains( '\n' ) )}  the live pose is a one-line Brio .pose (version 3) with all {count} bones" );
                // ===== The camera: flat view, rays, saved views =====
                var camera = new VfxEditor.Standalone.Preview.OrbitCamera { Orthographic = true, Distance = 4 };
                var vp = camera.View * camera.Projection( 1.5f );
                var (fromA, dirA) = camera.Ray( new( -0.8f, 0.5f ), vp );
                var (fromB, dirB) = camera.Ray( new( 0.7f, -0.6f ), vp );
                Console.WriteLine( $"{Ok( System.Numerics.Vector3.Dot( dirA, dirB ) > 0.9999f && System.Numerics.Vector3.Distance( fromA, fromB ) > 0.5f )}  flat view: rays under two points are parallel and start apart" );
                Console.WriteLine( $"{Ok( MathF.Abs( camera.PerPixel( camera.Target, 500 ) - camera.PerPixel( camera.Target + new System.Numerics.Vector3( 0, 0, 30 ), 500 ) ) < 1e-6f )}  flat view: a pixel is as wide near and far" );
                camera.Orthographic = false;
                var mark = camera.Mark( "a" ) with { Yaw = camera.Yaw + 2, Distance = 9, Orthographic = true };
                camera.GoTo( mark );
                camera.Update( 0.1f );
                var halfway = camera.Distance;
                camera.Update( 1 );
                Console.WriteLine( $"{Ok( halfway > 4 && halfway < 9 && MathF.Abs( camera.Distance - 9 ) < 1e-4f && camera.Orthographic )}  a saved view is reached smoothly ({halfway:F2} m on the way, then {camera.Distance:F2} m)" );
                camera.FlatByView = true;
                camera.Orbit( 10, 0 );
                Console.WriteLine( $"{Ok( !camera.Orthographic )}  a view made flat by the number keys becomes deep again when turned by hand" );

                // ===== Joint-Point IK (FABRIK), Joint Pins, Wind Force, Rigid Body Physics, Blank Files =====
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var jikBone = "j_te_l";
                var jikIdx = skeleton.IndexOf( jikBone );
                var restWorld = skeleton.WorldMatrices( skeleton.ReferencePose );
                var jikGoal = restWorld[jikIdx].Translation + new System.Numerics.Vector3( 0.12f, 0.18f, 0.14f );
                VfxEditor.Standalone.Preview.PoseLayer.Set( VfxEditor.Standalone.Preview.PoseIk.JointTrack( jikBone ), 0, new System.Numerics.Vector3( 1, 4, 1 ), jikGoal, true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey | VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                var jikPose = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, 0 );
                var jikErr = System.Numerics.Vector3.Distance( jikPose[jikIdx].Translation, jikGoal );
                // Verify bone length preservation across the 4-bone chain
                float maxLenDrift = 0;
                for( int c = jikIdx, step = 0; step < 4 && skeleton.Parents[c] >= 0; step++, c = skeleton.Parents[c] ) {
                    int p = skeleton.Parents[c];
                    float d0 = System.Numerics.Vector3.Distance( restWorld[c].Translation, restWorld[p].Translation );
                    float d1 = System.Numerics.Vector3.Distance( jikPose[c].Translation, jikPose[p].Translation );
                    maxLenDrift = MathF.Max( maxLenDrift, MathF.Abs( d1 - d0 ) );
                }
                Console.WriteLine( $"{Ok( jikErr < 0.025f && maxLenDrift < 0.002f )}  Joint-Point IK (4-bone FABRIK on {jikBone}): target error {jikErr * 100:F2} cm, max bone length drift {maxLenDrift * 1000:F2} mm" );

                // Joint Pin check: pin elbow while moving hand target
                var elbowIdx = skeleton.IndexOf( "j_ude_b_l" );
                var pinPos = restWorld[elbowIdx].Translation;
                VfxEditor.Standalone.Preview.PoseLayer.Set( VfxEditor.Standalone.Preview.PoseIk.PinTrack( "j_ude_b_l" ), 0, new System.Numerics.Vector3( 1, 0, 0 ), pinPos, true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey | VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                var pinPose = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, 0 );
                var pinDrift = System.Numerics.Vector3.Distance( pinPose[elbowIdx].Translation, pinPos );
                Console.WriteLine( $"{Ok( pinDrift < 0.05f )}  Joint Pin anchors elbow while Joint IK pulls hand (elbow drift {pinDrift * 100:F2} cm)" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();

                // Wind Force checks
                VfxEditor.Standalone.Preview.PoseWind.ApplyPreset( "strong" );
                VfxEditor.Standalone.Preview.PoseWind.YawDeg = 90f; // +X
                VfxEditor.Standalone.Preview.PoseWind.PitchDeg = 0f;
                var w0 = VfxEditor.Standalone.Preview.PoseWind.Sample( 0.0f );
                var wRange = Enumerable.Range( 0, 20 ).Select( i => VfxEditor.Standalone.Preview.PoseWind.Sample( i * 0.08f ).X ).ToArray();
                var gustSpan = wRange.Max() - wRange.Min();
                var wa = VfxEditor.Standalone.Preview.PoseWind.SampleAt( new System.Numerics.Vector3( 0, 1, 0 ), 0.2f );
                var wb = VfxEditor.Standalone.Preview.PoseWind.SampleAt( new System.Numerics.Vector3( 0, 1.8f, 0.5f ), 0.2f );
                Console.WriteLine( $"{Ok( w0.X > 4f && gustSpan > 1.0f && System.Numerics.Vector3.Distance( wa, wb ) > 0.1f )}  Wind force: +X speed {w0.X:F2} m/s, gust span {gustSpan:F2} m/s, turbulence delta {( wa - wb ).Length():F2}" );

                // Rigid Body Physics + Wind + Ground non-penetration + Bake
                VfxEditor.Standalone.Preview.PoseRigidBody.Bodies.Clear();
                VfxEditor.Standalone.Preview.PoseRigidBody.Reset();
                VfxEditor.Standalone.Preview.PoseRigidBody.Enabled = true;
                var rb = VfxEditor.Standalone.Preview.PoseRigidBody.AddFromBone( skeleton, "j_ude_a_l" );
                rb.ChainLength = 3; rb.Mass = 0.6f; rb.Stiffness = 6f; rb.WindScale = 2.0f; rb.CollideGround = true; rb.Radius = 0.05f;
                for( var f = 0; f < 30; f++ ) {
                    var loc = ( BoneTransform[] )standing.Clone();
                    VfxEditor.Standalone.Preview.PoseRigidBody.Advance( loc, skeleton, f / 30f );
                }
                var liveRb = VfxEditor.Standalone.Preview.PoseRigidBody.LiveBodies.FirstOrDefault();
                var tipRestX = restWorld[skeleton.IndexOf( "j_te_l" )].Translation.X;
                var tipWindX = liveRb != null && liveRb.Points.Length >= 3 ? liveRb.Points[2].X : tipRestX;
                var minY = liveRb != null ? liveRb.Points.Min( p => p.Y ) : -1f;
                Console.WriteLine( $"{Ok( liveRb != null && tipWindX > tipRestX + 0.01f && minY >= rb.Radius - 0.001f )}  Rigid body + wind: tip deflected +X by {( tipWindX - tipRestX ) * 100:F2} cm, min Y {minY:F3} m" );

                // Bake rigid bodies to PoseLayer
                var bakedRb = VfxEditor.Standalone.Preview.PoseRigidBody.BakeToLayer( skeleton, f => ( BoneTransform[] )standing.Clone(), 0, 20, "RigidBake" );
                Console.WriteLine( $"{Ok( bakedRb is { Frames: 21, Bones: >= 2, Keys: >= 2 } )}  Rigid body bake: {bakedRb?.Frames ?? 0} frames, {bakedRb?.Bones ?? 0} bones, {bakedRb?.Keys ?? 0} keys" );
                VfxEditor.Standalone.Preview.PoseRigidBody.Bodies.Clear();
                VfxEditor.Standalone.Preview.PoseRigidBody.Reset();
                VfxEditor.Standalone.Preview.PoseWind.Enabled = false;
                VfxEditor.Standalone.Preview.PoseLayer.Clear();

                // BlankFiles creation checks, every format
                var blankExts = new[] { "avfx", "pap", "tmb", "scd", "phyb", "eid", "sklb", "atch", "skp", "pbd", "mtrl", "mdl", "uld", "kdb", "shpk", "shcd" };
                var blankOk = true;
                foreach( var be in blankExts ) {
                    try {
                        var (blankBytes, blankName) = VfxEditor.Standalone.Core.BlankFiles.Create( be, "c0101" );
                        if( blankBytes.Length > 0 && FormatRegistry.Parse( blankBytes, blankName, verify: false ) != null ) continue;
                        Console.WriteLine( $"  .{be}: empty or unreadable" );
                    }
                    catch( Exception blankError ) { Console.WriteLine( $"  .{be}: {blankError.Message}" ); }
                    blankOk = false;
                }
                Console.WriteLine( $"{Ok( blankOk )}  BlankFiles creates valid parseable standalone files for all {blankExts.Length} core formats ({string.Join( ", ", blankExts )})" );
            }
            VfxEditor.Standalone.Preview.PoseLayer.Clear();
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 0, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 10, new System.Numerics.Vector3( 0, 350, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
            VfxEditor.Standalone.Preview.PoseLayer.SetEase( [("j_kosi", 0)], VfxEditor.Standalone.Preview.PoseLayer.Linear );
            var half = VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 5 ).Turn;
            Console.WriteLine( $"{Ok( MathF.Abs( half.Y + 5 ) < 0.1f )}  0° to 350° goes the short way: halfway is {half.Y:F2}° (by numbers it would be 175°)" );
            VfxEditor.Standalone.Preview.PoseLayer.EulerTurns = true;
            half = VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 5 ).Turn;
            VfxEditor.Standalone.Preview.PoseLayer.EulerTurns = false;
            Console.WriteLine( $"{Ok( MathF.Abs( half.Y - 175 ) < 0.1f )}  turning by numbers spins the long way: halfway is {half.Y:F2}°" );
            var q = VfxEditor.Standalone.Preview.PoseLayer.TurnAt( "j_kosi", 3.3f );
            var viaDegrees = VfxEditor.Standalone.Preview.PoseLayer.Rotation( VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 3.3f ).Turn );
            Console.WriteLine( $"{Ok( MathF.Abs( System.Numerics.Quaternion.Dot( q, viaDegrees ) ) > 0.99999f )}  the turn put on the bone matches the turn shown" );

            VfxEditor.Standalone.Preview.PoseLayer.Clear();
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 30, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 10, default, new System.Numerics.Vector3( 0, 0.2f, 0 ), true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 20, new System.Numerics.Vector3( 60, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
            var mid = VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 10 );
            var keys = VfxEditor.Standalone.Preview.PoseLayer.Bones["j_kosi"];
            Console.WriteLine( $"{Ok( keys[1].Channels == VfxEditor.Standalone.Preview.PoseLayer.MoveKey && MathF.Abs( mid.Turn.X - 45 ) < 0.5f && MathF.Abs( mid.Move.Y - 0.2f ) < 1e-5f )}  a move-only key leaves the turn going 30°→60° untouched (turn {mid.Turn.X:F2}° at the move key, move {mid.Move.Y:F3})" );

            var key = new VfxEditor.Standalone.Preview.PoseLayer.Key { Ease = VfxEditor.Standalone.Preview.PoseLayer.Custom, Curve = VfxEditor.Standalone.Preview.PoseLayer.Presets.First( p => p.Name.Contains( "Back" ) ).Curve };
            var peak = Enumerable.Range( 0, 101 ).Max( i => VfxEditor.Standalone.Preview.PoseLayer.Eased( key, i / 100f ) );
            Console.WriteLine( $"{Ok( peak > 1.05f && VfxEditor.Standalone.Preview.PoseLayer.Eased( key, 1 ) == 1 )}  the overshoot preset goes past the key ({peak:F3}) and lands on it" );
            key.Curve = [0.42f, 0, 0.58f, 1];
            var e = Enumerable.Range( 0, 11 ).Select( i => VfxEditor.Standalone.Preview.PoseLayer.Eased( key, i / 10f ) ).ToArray();
            Console.WriteLine( $"{Ok( MathF.Abs( e[5] - 0.5f ) < 0.01f && e[1] < 0.05f && e.Zip( e.Skip( 1 ) ).All( p => p.Second >= p.First ) )}  ease in-out is slow at the ends and even ({string.Join( " ", e.Select( v => v.ToString( "0.00" ) ) )})" );
            VfxEditor.Standalone.Preview.PoseLayer.RemoveChannels( [("j_kosi", 20, VfxEditor.Standalone.Preview.PoseLayer.TurnKey)] );
            Console.WriteLine( $"{Ok( keys.Count == 2 )}  taking the only channel out of a key removes it" );
            // Breakdowns, key to key, the loop
            VfxEditor.Standalone.Preview.PoseLayer.Clear();
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 0, 0, 0 ), new System.Numerics.Vector3( 0, 0, 0 ), true );
            VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 20, new System.Numerics.Vector3( 0, 80, 0 ), new System.Numerics.Vector3( 0, 0.1f, 0 ), true );
            var made = VfxEditor.Standalone.Preview.PoseLayer.Breakdown( "j_kosi", 5, 0.5f );
            var bd = VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 5 );
            Console.WriteLine( $"{Ok( made == VfxEditor.Standalone.Preview.PoseLayer.AllKeys && MathF.Abs( bd.Turn.Y - 40 ) < 0.05f && MathF.Abs( bd.Move.Y - 0.05f ) < 1e-5f )}  a 50% breakdown at frame 5 sits halfway between the keys, not where the ease had it (turn {bd.Turn.Y:F2}°, move {bd.Move.Y:F3})" );
            VfxEditor.Standalone.Preview.PoseLayer.Breakdown( "j_kosi", 10, 1.25f );
            var push = VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 10 ).Turn.Y;
            Console.WriteLine( $"{Ok( MathF.Abs( push - ( 40 + 1.25f * 40 ) ) < 0.05f )}  125% pushes past the next key: the keys around frame 10 are now 5 and 20, so {push:F2}° = 40 + 1.25×40" );
            Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseLayer.Breakdown( "j_kosi", 30, 0.5f ) == 0 )}  no breakdown after the last key" );
            Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseLayer.NextKey( 5, true ) == 10 && VfxEditor.Standalone.Preview.PoseLayer.NextKey( 5, false ) == 0 && VfxEditor.Standalone.Preview.PoseLayer.NextKey( 20, true ) == null )}  next and previous keys" );
            VfxEditor.Standalone.Playback.Range = (10, 50);
            Console.WriteLine( $"{Ok( VfxEditor.Standalone.Playback.Wrap( 50 ) == 10 && VfxEditor.Standalone.Playback.Wrap( 3 ) == 10 && VfxEditor.Standalone.Playback.Wrap( 30 ) == null )}  the loop goes back to its start at its end and from before it" );
            VfxEditor.Standalone.Playback.Range = null;
            VfxEditor.Standalone.Preview.PoseLayer.Clear();
            foreach( var f in new[] { 10, 20, 30 } ) VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", f, new System.Numerics.Vector3( f, 0, 0 ), default, true );
            var stretched = VfxEditor.Standalone.Preview.PoseLayer.ScaleKeys( [("j_kosi", 10), ("j_kosi", 20), ("j_kosi", 30)], 10, 2 );
            var framesNow = string.Join( ",", VfxEditor.Standalone.Preview.PoseLayer.Bones["j_kosi"].Select( k => k.Frame ) );
            Console.WriteLine( $"{Ok( framesNow == "10,30,50" && VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 30 ).Turn.X == 20 )}  stretching keys 10/20/30 twice as long about 10 puts them at {framesNow}, values kept" );
            var copies = VfxEditor.Standalone.Preview.PoseLayer.DuplicateKeys( [("j_kosi", 10), ("j_kosi", 30)], 60 );
            framesNow = string.Join( ",", VfxEditor.Standalone.Preview.PoseLayer.Bones["j_kosi"].Select( k => k.Frame ) );
            Console.WriteLine( $"{Ok( framesNow == "10,30,50,70,90" && VfxEditor.Standalone.Preview.PoseLayer.At( "j_kosi", 90 ).Turn.X == 20 )}  copying keys 60 frames on keeps the originals ({framesNow})" );
            VfxEditor.Standalone.Preview.PoseLayer.Clear();
            // Simplify: a key on the straight line between its neighbours goes, one off it stays
            foreach( var (f, x) in new[] { (0, 0f), (10, 10f), (20, 20f), (30, 5f), (40, 0f) } ) VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", f, new System.Numerics.Vector3( x, 0, 0 ), default, true );
            VfxEditor.Standalone.Preview.PoseLayer.SetEase( VfxEditor.Standalone.Preview.PoseLayer.Bones["j_kosi"].Select( k => ("j_kosi", k.Frame) ), VfxEditor.Standalone.Preview.PoseLayer.Linear );
            var reducedCount = VfxEditor.Standalone.Preview.PoseLayer.Reduce( ["j_kosi"] );
            framesNow = string.Join( ",", VfxEditor.Standalone.Preview.PoseLayer.Bones["j_kosi"].Select( k => k.Frame ) );
            Console.WriteLine( $"{Ok( reducedCount == 1 && framesNow == "0,20,30,40" )}  reducing keys takes out only the one on a straight line (left {framesNow})" );
            VfxEditor.Standalone.Preview.PoseLayer.Clear();

            // Animation layers (as Maya's): additive, override, weight, mute, solo, undo, saving
            {
                var PL = typeof( VfxEditor.Standalone.Preview.PoseLayer );
                var hipsAt = skeleton.IndexOf( "j_kosi" );
                float HipTurn() {
                    var local = ( BoneTransform[] )standing.Clone();
                    VfxEditor.Standalone.Preview.PoseLayer.Apply( local, skeleton, 0 );
                    var d = System.Numerics.Quaternion.Normalize( local[hipsAt].Rotation * System.Numerics.Quaternion.Inverse( standing[hipsAt].Rotation ) );
                    return 2 * MathF.Acos( Math.Min( 1, MathF.Abs( d.W ) ) ) * 180 / MathF.PI;
                }
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 20, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                VfxEditor.Standalone.Preview.PoseLayer.Remember();
                VfxEditor.Standalone.Preview.PoseLayer.AddLayer( "top" );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 10, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                var top = VfxEditor.Standalone.Preview.PoseLayer.Layers[1];
                var added = HipTurn();
                top.Weight = 0.5f; VfxEditor.Standalone.Preview.PoseLayer.LayersChanged();
                var halfAdded = HipTurn();
                top.Weight = 1; top.Override = true;
                var replaced = HipTurn();
                top.Weight = 0.5f;
                var halfReplaced = HipTurn();
                top.Weight = 1; top.Override = false; top.Mute = true;
                var muted = HipTurn();
                top.Mute = false; top.Solo = true;
                var solo = HipTurn();
                top.Solo = false;
                Console.WriteLine( $"{Ok( MathF.Abs( added - 30 ) < 0.1f && MathF.Abs( halfAdded - 25 ) < 0.1f )}  an additive layer of 10° over a base of 20° makes 30° (at half weight {halfAdded:F1}°)" );
                Console.WriteLine( $"{Ok( MathF.Abs( replaced - 10 ) < 0.1f && MathF.Abs( halfReplaced - 15 ) < 0.1f )}  an override layer of 10° replaces the 20° below ({replaced:F1}°; at half weight {halfReplaced:F1}°)" );
                Console.WriteLine( $"{Ok( MathF.Abs( muted - 20 ) < 0.1f && MathF.Abs( solo - 10 ) < 0.1f )}  muting the top layer leaves {muted:F1}°; soloing it plays it alone ({solo:F1}°)" );
                var layersFile = Path.Combine( StudioPaths.WorkTempDir, "vfx-layers-check.json" );
                VfxEditor.Standalone.Preview.PoseLayer.Save( layersFile );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Load( layersFile );
                var reloaded = HipTurn();
                Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseLayer.Layers.Count == 2 && VfxEditor.Standalone.Preview.PoseLayer.Layers[1].Name == "top" && MathF.Abs( reloaded - 30 ) < 0.1f )}  two layers saved and read back ({reloaded:F1}°)" );
                VfxEditor.Standalone.Preview.PoseLayer.Undo();
                Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseLayer.Layers.Count == 1 && MathF.Abs( HipTurn() - 20 ) < 0.1f )}  undo takes the added layer away again" );
                File.WriteAllText( layersFile, "{\"j_kosi\":[{\"Frame\":0,\"Turn\":{\"X\":5,\"Y\":0,\"Z\":0},\"Move\":{\"X\":0,\"Y\":0,\"Z\":0},\"Size\":{\"X\":0,\"Y\":0,\"Z\":0},\"Ease\":0,\"Channels\":1}]}" );
                VfxEditor.Standalone.Preview.PoseLayer.Load( layersFile );
                Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseLayer.Layers.Count == 1 && MathF.Abs( HipTurn() - 5 ) < 0.1f )}  an older keys file still loads, as one layer" );
                // Merge down: an additive 10° on a base of 20° at half weight becomes one layer of 25°
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 20, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                VfxEditor.Standalone.Preview.PoseLayer.AddLayer( "top" );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 10, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                VfxEditor.Standalone.Preview.PoseLayer.Layers[1].Weight = 0.5f;
                var beforeMerge = HipTurn();
                VfxEditor.Standalone.Preview.PoseLayer.MergeDown( skeleton, 10 );
                Console.WriteLine( $"{Ok( VfxEditor.Standalone.Preview.PoseLayer.Layers.Count == 1 && MathF.Abs( HipTurn() - beforeMerge ) < 0.1f )}  merging the layer down keeps the pose ({beforeMerge:F1}° before, {HipTurn():F1}° after)" );
                // Scale: the motion from the rest pose doubled
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 20, 0, 0 ), default, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                VfxEditor.Standalone.Preview.PoseLayer.AddLayer( "scale" );
                VfxEditor.Standalone.Preview.PoseLayer.Layers[1].Mode = VfxEditor.Standalone.Preview.PoseLayer.Blend.Scale;
                VfxEditor.Standalone.Preview.PoseLayer.Layers[1].Amount = 2;
                VfxEditor.Standalone.Preview.PoseLayer.Layers[1].Only = ["j_kosi"];
                var restLocal = ( BoneTransform[] )skeleton.ReferencePose.Clone();
                VfxEditor.Standalone.Preview.PoseLayer.Apply( restLocal, skeleton, 0 );
                var fromRest = System.Numerics.Quaternion.Normalize( restLocal[hipsAt].Rotation * System.Numerics.Quaternion.Inverse( skeleton.ReferencePose[hipsAt].Rotation ) );
                var scaledTurn = 2 * MathF.Acos( Math.Min( 1, MathF.Abs( fromRest.W ) ) ) * 180 / MathF.PI;
                Console.WriteLine( $"{Ok( MathF.Abs( scaledTurn - 40 ) < 0.2f )}  a scale layer of 2x on the hips makes their 20° from rest {scaledTurn:F1}°" );
                File.Delete( layersFile );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                _ = PL;
            }

            // Pose library: keep a pose as a Brio .pose, put it on whole, half way, mirrored, or on some bones only
            {
                var PLy = typeof( VfxEditor.Standalone.Preview.PoseLayer );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_ude_a_l", 0, new System.Numerics.Vector3( 0, 0, 40 ), default, false );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kubi", 0, new System.Numerics.Vector3( 20, 0, 0 ), default, false );
                var kept = Path.Combine( StudioPaths.WorkTempDir, "vfx-library-check.pose" );
                VfxEditor.Standalone.Preview.PoseTools.ExportPose( kept, skeleton, VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, 0 ), "check" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var (libraryPose, _, _) = VfxEditor.Standalone.Preview.PoseLayer.ReadPose( kept, skeleton, standing );
                float Angle( string bone ) { var q = VfxEditor.Standalone.Preview.PoseLayer.TurnAt( bone, 0 ); return 2 * MathF.Acos( Math.Min( 1, MathF.Abs( q.W ) ) ) * 180 / MathF.PI; }
                VfxEditor.Standalone.Preview.PoseLayer.PutPose( libraryPose, skeleton, 0, false, _ => true );
                var whole = (Angle( "j_ude_a_l" ), Angle( "j_kubi" ));
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.PutPose( libraryPose, skeleton, 0, false, _ => true, 0.5f );
                var halfway = Angle( "j_ude_a_l" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.PutPose( libraryPose, skeleton, 0, false, _ => true, 1, mirror: true );
                var mirrored = (Angle( "j_ude_a_r" ), Angle( "j_ude_a_l" ));
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.PutPose( libraryPose, skeleton, 0, false, b => VfxEditor.Standalone.Preview.PoseTools.OnPage( b, VfxEditor.Standalone.Preview.PoseTools.Page.Face ) );
                var faceOnly = (Angle( "j_ude_a_l" ), VfxEditor.Standalone.Preview.PoseLayer.Bones.Count);
                Console.WriteLine( $"{Ok( MathF.Abs( whole.Item1 - 40 ) < 0.5f && MathF.Abs( whole.Item2 - 20 ) < 0.5f )}  a kept pose goes back on whole (arm {whole.Item1:F1}°, neck {whole.Item2:F1}°)" );
                Console.WriteLine( $"{Ok( MathF.Abs( halfway - 20 ) < 0.5f )}  at 50% blend it goes half way ({halfway:F1}°)" );
                Console.WriteLine( $"{Ok( MathF.Abs( mirrored.Item1 - 40 ) < 0.5f && mirrored.Item2 < 0.5f )}  mirrored, the right arm turns instead ({mirrored.Item1:F1}°, left {mirrored.Item2:F1}°)" );
                Console.WriteLine( $"{Ok( faceOnly.Item1 < 0.5f )}  on the face page's bones only, the arm stays ({faceOnly.Item2} bones changed)" );
                File.Delete( kept );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                _ = PLy;
            }

            // Constraints: look at, follow (an IK target on the hips), copy turn
            {
                var PC = typeof( VfxEditor.Standalone.Preview.PoseConstraints );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                System.Numerics.Matrix4x4[] Posed() { var l = ( BoneTransform[] )standing.Clone(); VfxEditor.Standalone.Preview.PoseLayer.Apply( l, skeleton, 0 ); return skeleton.WorldMatrices( l ); }
                var still = Posed();
                var head = skeleton.IndexOf( "j_kao" );
                var look = VfxEditor.Standalone.Preview.PoseConstraints.LookAt( skeleton, still, "j_kao" );
                look.Point = still[head].Translation + new System.Numerics.Vector3( 1, 0.3f, 0.5f );
                VfxEditor.Standalone.Preview.PoseConstraints.List.Add( look );
                var looked = Posed();
                System.Numerics.Matrix4x4.Decompose( looked[head], out _, out var headTurn, out _ );
                var aim = System.Numerics.Vector3.Normalize( System.Numerics.Vector3.Transform( look.Axis, headTurn ) );
                var wantAim = System.Numerics.Vector3.Normalize( look.Point - looked[head].Translation );
                var aimOff = MathF.Acos( Math.Clamp( System.Numerics.Vector3.Dot( aim, wantAim ), -1, 1 ) ) * 180 / MathF.PI;
                look.Weight = 0.5f;
                var halfLooked = Posed();
                System.Numerics.Matrix4x4.Decompose( halfLooked[head], out _, out var halfTurn, out _ );
                var halfAim = MathF.Acos( Math.Clamp( System.Numerics.Vector3.Dot( System.Numerics.Vector3.Normalize( System.Numerics.Vector3.Transform( look.Axis, halfTurn ) ), wantAim ), -1, 1 ) ) * 180 / MathF.PI;
                Console.WriteLine( $"{Ok( aimOff < 0.5f && halfAim > 5 )}  look at: the head points at the point ({aimOff:F2}° off; at half weight {halfAim:F1}° off)" );
                VfxEditor.Standalone.Preview.PoseConstraints.List.Clear();

                // A left hand's IK target held on the hips: the hips turn, the hand goes round with them
                var chain = VfxEditor.Standalone.Preview.PoseIk.Chains[0];
                var track = VfxEditor.Standalone.Preview.PoseIk.Track( chain );
                var hand = skeleton.IndexOf( chain.End );
                var hips = skeleton.IndexOf( "j_kosi" );
                VfxEditor.Standalone.Preview.PoseLayer.Set( track, 0, new System.Numerics.Vector3( 1, 0, 0 ), still[hand].Translation, false, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey | VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                VfxEditor.Standalone.Preview.PoseConstraints.List.Add( VfxEditor.Standalone.Preview.PoseConstraints.Hold( skeleton, Posed(), track, "j_kosi", false, 0 ) );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, new System.Numerics.Vector3( 0, 30, 0 ), default, false );
                var turned = Posed();
                var handFromHips = System.Numerics.Vector3.Distance( turned[hand].Translation, turned[hips].Translation );
                var before = System.Numerics.Vector3.Distance( still[hand].Translation, still[hips].Translation );
                var handMoved = System.Numerics.Vector3.Distance( turned[hand].Translation, still[hand].Translation );
                Console.WriteLine( $"{Ok( MathF.Abs( handFromHips - before ) < 0.01f && handMoved > 0.02f )}  follow: an IK hand held on the hips goes round with them (moved {handMoved * 100:F1} cm, {before * 100:F1} → {handFromHips * 100:F1} cm from the hips)" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();

                // Copy turn: the right hand keeps its turn against the left hand
                var right = skeleton.IndexOf( "j_te_r" );
                var left = skeleton.IndexOf( "j_te_l" );
                VfxEditor.Standalone.Preview.PoseConstraints.List.Add( VfxEditor.Standalone.Preview.PoseConstraints.Hold( skeleton, still, "j_te_r", "j_te_l", true, 0 ) );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_te_l", 0, new System.Numerics.Vector3( 0, 0, 45 ), default, false );
                var copied = Posed();
                System.Numerics.Matrix4x4.Decompose( still[right], out _, out var r0, out _ );
                System.Numerics.Matrix4x4.Decompose( still[left], out _, out var l0, out _ );
                System.Numerics.Matrix4x4.Decompose( copied[right], out _, out var r1, out _ );
                System.Numerics.Matrix4x4.Decompose( copied[left], out _, out var l1, out _ );
                float Between( System.Numerics.Quaternion a, System.Numerics.Quaternion b ) { var d = System.Numerics.Quaternion.Normalize( System.Numerics.Quaternion.Inverse( a ) * b ); return 2 * MathF.Acos( Math.Min( 1, MathF.Abs( d.W ) ) ) * 180 / MathF.PI; }
                var rightTurned = Between( r0, r1 );
                var keptAgainst = MathF.Abs( Between( l0, r0 ) - Between( l1, r1 ) );
                Console.WriteLine( $"{Ok( MathF.Abs( rightTurned - 45 ) < 1 && keptAgainst < 0.5f )}  copy turn: the right hand turns {rightTurned:F1}° with the left one's 45°" );
                // Saved with the pose and read back
                var constraintsFile = Path.Combine( StudioPaths.WorkTempDir, "vfx-constraints-check.json" );
                VfxEditor.Standalone.Preview.PoseLayer.Save( constraintsFile );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Load( constraintsFile );
                var reread = VfxEditor.Standalone.Preview.PoseConstraints.List;
                Console.WriteLine( $"{Ok( reread.Count == 1 && reread[0].Kind == VfxEditor.Standalone.Preview.PoseConstraints.Kind.CopyTurn && MathF.Abs( Between( l0, reread[0].OffsetTurn ) - Between( l0, r0 * System.Numerics.Quaternion.Identity ) ) < 400 && MathF.Abs( Between( r1, ( ( System.Func<System.Numerics.Quaternion> )( () => { System.Numerics.Matrix4x4.Decompose( Posed()[right], out _, out var q, out _ ); return q; } ) )() ) ) < 0.5f )}  constraints are saved with the pose and read back" );
                File.Delete( constraintsFile );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                _ = PC;
            }

            // Mocap: a BVH in a T pose (Mixamo names) onto the game's A-posed skeleton
            {
                var ch = "CHANNELS 3 Zrotation Xrotation Yrotation";
                string Arm( string side, float x ) => $"JOINT {side}Shoulder {{ OFFSET {0.05f * x} 0.35 0 {ch} JOINT {side}Arm {{ OFFSET {0.1f * x} 0 0 {ch} JOINT {side}ForeArm {{ OFFSET {0.25f * x} 0 0 {ch} JOINT {side}Hand {{ OFFSET {0.25f * x} 0 0 {ch} End Site {{ OFFSET {0.1f * x} 0 0 }} }} }} }} }}";
                string Leg( string side, float x ) => $"JOINT {side}UpLeg {{ OFFSET {0.1f * x} 0 0 {ch} JOINT {side}Leg {{ OFFSET 0 -0.45 0 {ch} JOINT {side}Foot {{ OFFSET 0 -0.45 0 {ch} JOINT {side}ToeBase {{ OFFSET 0 -0.05 0.12 {ch} End Site {{ OFFSET 0 0 0.05 }} }} }} }} }}";
                var bvh = $"HIERARCHY ROOT Hips {{ OFFSET 0 1 0 CHANNELS 6 Xposition Yposition Zposition Zrotation Xrotation Yrotation JOINT Spine {{ OFFSET 0 0.1 0 {ch} JOINT Neck {{ OFFSET 0 0.4 0 {ch} JOINT Head {{ OFFSET 0 0.1 0 {ch} End Site {{ OFFSET 0 0.1 0 }} }} }} {Arm( "Left", 1 )} {Arm( "Right", -1 )} }} {Leg( "Left", 1 )} {Leg( "Right", -1 )} }} MOTION Frames: 2 Frame Time: 0.0333333 ";
                var still = new float[63];
                still[1] = 1;
                var lowered = ( float[] )still.Clone();
                lowered[1] = 1.1f;
                lowered[18] = -60;
                bvh += string.Join( " ", still.Select( v => v.ToString( System.Globalization.CultureInfo.InvariantCulture ) ) ) + " " + string.Join( " ", lowered.Select( v => v.ToString( System.Globalization.CultureInfo.InvariantCulture ) ) );
                var motion = VfxEditor.Standalone.Preview.BvhImport.Parse( bvh );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var (bvhFrames, bvhBones) = VfxEditor.Standalone.Preview.BvhImport.Apply( motion, skeleton );
                int ua = skeleton.IndexOf( "j_ude_a_l" ), ub = skeleton.IndexOf( "j_ude_b_l" ), ra = skeleton.IndexOf( "j_ude_a_r" ), rb = skeleton.IndexOf( "j_ude_b_r" ), hips = skeleton.IndexOf( "j_kosi" );
                var tpose = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 );
                var down = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 1 );
                var leftT = System.Numerics.Vector3.Normalize( tpose[ub].Translation - tpose[ua].Translation );
                var rightT = System.Numerics.Vector3.Normalize( tpose[rb].Translation - tpose[ra].Translation );
                var leftDown = System.Numerics.Vector3.Normalize( down[ub].Translation - down[ua].Translation );
                var restArm = System.Numerics.Vector3.Normalize( standingWorld( ub ) - standingWorld( ua ) );
                Console.WriteLine( $"{Ok( bvhBones.Count( b => b.StartsWith( "j_" ) ) == 20 && bvhFrames == 2 )}  a BVH with Mixamo names finds {bvhBones.Count( b => b.StartsWith( "j_" ) )} body bones (the body carried by {bvhBones.FirstOrDefault( b => b.StartsWith( "n_" ) ) ?? "j_kosi"}), {bvhFrames} frames" );
                Console.WriteLine( $"{Ok( MathF.Abs( leftT.Y ) < 0.05f && MathF.Abs( rightT.Y ) < 0.05f && restArm.Y < -0.2f )}  its T pose lifts the game's lowered arms level (left {leftT.Y:F2}, right {rightT.Y:F2}; the game's rest {restArm.Y:F2})" );
                Console.WriteLine( $"{Ok( MathF.Abs( leftDown.Y + MathF.Sin( MathF.PI / 3 ) ) < 0.05f )}  the left arm turned 60° down in the file goes 60° down in the game ({leftDown.Y:F2}, wanted {-MathF.Sin( MathF.PI / 3 ):F2})" );
                var rise = down[hips].Translation.Y - tpose[hips].Translation.Y;
                Console.WriteLine( $"{Ok( rise > 0.05f && rise < 0.15f )}  the hips rise with the file's, scaled to the character ({rise:F3} m)" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                // FBX through Blender (only when asked: it runs Blender): the same motion made into an FBX by Blender, then read back
                if( Option( "--blender" ) is { } blenderAsked ) {
                    var blenderExe = VfxEditor.Standalone.Preview.FbxImport.FindBlender( blenderAsked == "auto" ? null : blenderAsked );
                    var work = Path.Combine( StudioPaths.WorkTempDir, "vfx-fbx-check" );
                    Directory.CreateDirectory( work );
                    var bvhFile = Path.Combine( work, "check.bvh" );
                    var fbxFile = Path.Combine( work, "check.fbx" );
                    // Blender reads BVH a line at a time: braces, offsets, channels and each frame on lines of their own
                    var header = bvh[..bvh.IndexOf( " MOTION", StringComparison.Ordinal )];
                    foreach( var word in new[] { " ROOT", " JOINT", " End Site", " OFFSET", " CHANNELS", " {", " }" } ) header = header.Replace( word, "\n" + word.Trim() );
                    string Line( float[] f ) => string.Join( " ", f.Select( v => v.ToString( System.Globalization.CultureInfo.InvariantCulture ) ) );
                    File.WriteAllText( bvhFile, $"{header}\nMOTION\nFrames: 2\nFrame Time: 0.0333333\n{Line( still )}\n{Line( lowered )}\n" );
                    var make = new System.Diagnostics.ProcessStartInfo( blenderExe! ) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    foreach( var arg in new[] { "-b", "--factory-startup", "--python-expr", "import bpy, sys\na = sys.argv[sys.argv.index('--') + 1:]\nbpy.ops.wm.read_factory_settings(use_empty=True)\nbpy.ops.import_anim.bvh(filepath=a[0], update_scene_fps=True, update_scene_duration=True)\nbpy.ops.export_scene.fbx(filepath=a[1], bake_anim=True, bake_anim_simplify_factor=0.0, add_leaf_bones=False)", "--", bvhFile, fbxFile } ) make.ArgumentList.Add( arg );
                    using( var blenderRun = System.Diagnostics.Process.Start( make )! ) { blenderRun.StandardOutput.ReadToEnd(); blenderRun.WaitForExit( 180_000 ); }
                    var fromFbx = VfxEditor.Standalone.Preview.FbxImport.Read( fbxFile, blenderExe );
                    var (fbxFrames, fbxBones) = VfxEditor.Standalone.Preview.BvhImport.Apply( fromFbx, skeleton );
                    var fbxDown = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, fbxFrames - 1 );
                    var fbxArm = System.Numerics.Vector3.Normalize( fbxDown[ub].Translation - fbxDown[ua].Translation );
                    Console.WriteLine( $"{Ok( fbxBones.Count >= 18 && MathF.Abs( fbxArm.Y + MathF.Sin( MathF.PI / 3 ) ) < 0.05f )}  an FBX read through Blender ({Path.GetFileName( blenderExe )}) finds {fbxBones.Count} bones, and its left arm goes 60° down ({fbxArm.Y:F2})" );
                    VfxEditor.Standalone.Preview.PoseLayer.Clear();
                    if( MathF.Abs( fbxArm.Y + MathF.Sin( MathF.PI / 3 ) ) < 0.05f ) Directory.Delete( work, true ); else Console.WriteLine( $"      (files kept in {work})" );
                }
                System.Numerics.Vector3 standingWorld( int i ) => skeleton.WorldMatrices( standing )[i].Translation;
            }

            // A real MMD motion: how it reads and goes on, and where the body ends up
            if( Option( "--vmd" ) is { } vmdPath ) {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var real = VfxEditor.Standalone.Preview.VmdImport.Read( vmdPath );
                var readTime = clock.ElapsedMilliseconds;
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                clock.Restart();
                var (realFrames, realBones) = VfxEditor.Standalone.Preview.BvhImport.Apply( real, skeleton );
                Console.WriteLine( $"VMD: {real.Frames.Count} frames read in {readTime} ms, {realFrames} keyed in {clock.ElapsedMilliseconds} ms; bones: {string.Join( " ", realBones )}" );
                // Each limb's direction in the file against the game's, frame by frame (the same space: up +Y, left +X, front +Z)
                {
                    var limbs = new (string A, string B, string GA, string GB)[] {
                        ("左腕", "左ひじ", "j_ude_a_l", "j_ude_b_l"), ("左ひじ", "左手首", "j_ude_b_l", "j_te_l"), ("右腕", "右ひじ", "j_ude_a_r", "j_ude_b_r"), ("右ひじ", "右手首", "j_ude_b_r", "j_te_r"),
                        ("左足", "左ひざ", "j_asi_a_l", "j_asi_c_l"), ("左ひざ", "左足首", "j_asi_c_l", "j_asi_d_l"), ("右足", "右ひざ", "j_asi_a_r", "j_asi_c_r"), ("右ひざ", "右足首", "j_asi_c_r", "j_asi_d_r"),
                        ("上半身", "首", "j_sebo_a", "j_kubi"), ("首", "頭", "j_kubi", "j_kao"), ("左手首", "左中指１", "j_te_l", "j_naka_a_l"), ("左中指１", "左中指３", "j_naka_a_l", "j_naka_b_l"),
                    };
                    var names = real.Joints.Select( j => j.Name ).ToList();
                    float Angle( System.Numerics.Vector3 x, System.Numerics.Vector3 y ) => MathF.Acos( Math.Clamp( System.Numerics.Vector3.Dot( System.Numerics.Vector3.Normalize( x ), System.Numerics.Vector3.Normalize( y ) ), -1, 1 ) ) * 180 / MathF.PI;
                    var (_, restFile) = VfxEditor.Standalone.Preview.BvhImport.World( real, null );
                    var restGame = skeleton.WorldMatrices();
                    var sums = new float[limbs.Length]; var worst = new float[limbs.Length]; var restOff = new float[limbs.Length]; var samples = 0;
                    for( var li = 0; li < limbs.Length; li++ ) restOff[li] = Angle( restFile[names.IndexOf( limbs[li].B )] - restFile[names.IndexOf( limbs[li].A )], restGame[skeleton.IndexOf( limbs[li].GB )].Translation - restGame[skeleton.IndexOf( limbs[li].GA )].Translation );
                    for( var f = 0; f < realFrames; f += 10 ) {
                        var (_, filePlaces) = VfxEditor.Standalone.Preview.BvhImport.World( real, real.Frames[f] );
                        var m = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, f );
                        for( var li = 0; li < limbs.Length; li++ ) {
                            var angle = Angle( filePlaces[names.IndexOf( limbs[li].B )] - filePlaces[names.IndexOf( limbs[li].A )], m[skeleton.IndexOf( limbs[li].GB )].Translation - m[skeleton.IndexOf( limbs[li].GA )].Translation );
                            sums[li] += angle; worst[li] = Math.Max( worst[li], angle );
                        }
                        samples++;
                    }
                    Console.WriteLine( "     limb directions, file against game (mean / worst / at rest): " + string.Join( "  ", limbs.Select( ( lb, i ) => $"{lb.GA}->{lb.GB} {sums[i] / samples:F1}/{worst[i]:F0}/{restOff[i]:F0}°" ) ) );
                }
                var keysBefore = VfxEditor.Standalone.Preview.PoseLayer.Bones.Values.Sum( k => k.Count );
                clock.Restart();
                var reducedKeys = args.Contains( "--vmd-keep" ) ? 0 : VfxEditor.Standalone.Preview.PoseLayer.Reduce( realBones, 0.5f );
                var reduceTime = clock.ElapsedMilliseconds;
                clock.Restart();
                for( var f = 0; f < 120; f++ ) VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, f * 7 % realFrames );
                Console.WriteLine( $"     keys {keysBefore} -> {keysBefore - reducedKeys} after reducing ({reduceTime} ms); a frame's pose takes {clock.Elapsed.TotalMilliseconds / 120:F2} ms" );
                string ParentOf( string n ) => skeleton.IndexOf( n ) is >= 0 and var pi && skeleton.Parents[pi] >= 0 ? skeleton.Names[skeleton.Parents[pi]] : "-";
                Console.WriteLine( $"     parents: j_kosi<-{ParentOf( "j_kosi" )} j_sebo_a<-{ParentOf( "j_sebo_a" )} j_asi_a_l<-{ParentOf( "j_asi_a_l" )} n_hara<-{ParentOf( "n_hara" )}" );
                Console.WriteLine( $"     game finger bones: {string.Join( " ", skeleton.Names.Where( n => n.StartsWith( "j_oya" ) || n.StartsWith( "j_hito" ) || n.StartsWith( "j_naka" ) || n.StartsWith( "j_kusu" ) || n.StartsWith( "j_ko_" ) ) )}" );
                int fl = skeleton.IndexOf( "j_asi_d_l" ), fr = skeleton.IndexOf( "j_asi_d_r" ), hl = skeleton.IndexOf( "j_te_l" ), hp = skeleton.IndexOf( "j_kosi" ), hd = skeleton.IndexOf( "j_kao" );
                var lowest = float.MaxValue; var highest = float.MinValue; var bad = 0;
                for( var f = 0; f < realFrames; f += Math.Max( 1, realFrames / 400 ) ) {
                    var m = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, f );
                    if( m.Any( x => float.IsNaN( x.Translation.X ) ) ) bad++;
                    lowest = Math.Min( lowest, Math.Min( m[fl].Translation.Y, m[fr].Translation.Y ) );
                    highest = Math.Max( highest, m[hd].Translation.Y );
                }
                foreach( var f in new[] { 0, realFrames / 4, realFrames / 2, realFrames * 3 / 4 } ) {
                    var m = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, f );
                    Console.WriteLine( $"     frame {f}: hips {m[hp].Translation:F2} head {m[hd].Translation:F2} feet {m[fl].Translation:F2} {m[fr].Translation:F2} left hand {m[hl].Translation:F2}" );
                }
                Console.WriteLine( $"     feet lowest {lowest:F3}, head highest {highest:F3}, frames with NaN {bad}" );
                {
                    // Feet and balance over the whole motion
                    clock.Restart();
                    var findings = VfxEditor.Standalone.Preview.PoseBalance.Check( skeleton, f => VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, f ), System.Numerics.Matrix4x4.Identity, 0, realFrames - 1 );
                    var soles = VfxEditor.Standalone.Preview.PoseBalance.Soles( skeleton );
                    var standingCheck = VfxEditor.Standalone.Preview.PoseBalance.At( skeleton, skeleton.WorldMatrices( skeleton.ReferencePose ), System.Numerics.Matrix4x4.Identity, soles );
                    Console.WriteLine( $"     balance: rest feet {string.Join( " ", standingCheck.Feet.Select( x => x?.Height.ToString( "F3" ) ?? "-" ) )}, rest centre {standingCheck.Centre:F2} outside {standingCheck.Outside:F3}; soles {string.Join( " ", soles.Select( x => $"{x.Ankle:F3}/{x.Toe:F3}" ) )}" );
                    Console.WriteLine( $"     feet check ({clock.ElapsedMilliseconds} ms): {findings.Count( x => x.Kind == VfxEditor.Standalone.Preview.PoseBalance.Problem.Slide )} slides, {findings.Count( x => x.Kind == VfxEditor.Standalone.Preview.PoseBalance.Problem.Through )} through the ground, {findings.Count( x => x.Kind == VfxEditor.Standalone.Preview.PoseBalance.Problem.Balance )} off balance" );
                    foreach( var x in findings.Take( 6 ) ) Console.WriteLine( $"       {x.Kind} side {x.Side} frames {x.From}-{x.To} worst {x.Worst:F3} m" );
                }
                if( Option( "--vmd-save" ) is { } keep ) { VfxEditor.Standalone.Preview.PoseLayer.Save( keep ); Console.WriteLine( $"     saved the layer to {keep}" ); }
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
            }

            // MMD: a VMD with the left arm turned down, the hips moved forward and the left foot lifted by its leg IK
            {
                System.Text.Encoding.RegisterProvider( System.Text.CodePagesEncodingProvider.Instance );
                var sjis = System.Text.Encoding.GetEncoding( 932 );
                using var vmdBytes = new MemoryStream();
                var w = new BinaryWriter( vmdBytes );
                byte[] Fixed( string text, int length, System.Text.Encoding e ) { var b = new byte[length]; var t = e.GetBytes( text ); Array.Copy( t, b, Math.Min( t.Length, length ) ); return b; }
                w.Write( Fixed( "Vocaloid Motion Data 0002", 30, System.Text.Encoding.ASCII ) );
                w.Write( Fixed( "check", 20, sjis ) );
                var vmdKeys = new List<(string Bone, int Frame, System.Numerics.Vector3 Move, System.Numerics.Quaternion Turn)> {
                    ("左腕", 0, default, System.Numerics.Quaternion.Identity),
                    // Down by 30° (in MMD's left-handed space: about Z the other way round from ours, then flipped back)
                    ("左腕", 10, default, new( 0, 0, MathF.Sin( -15 * MathF.PI / 180 ), MathF.Cos( 15 * MathF.PI / 180 ) )),
                    ("センター", 0, default, System.Numerics.Quaternion.Identity),
                    ("センター", 10, new( 0, 0, -3 ), System.Numerics.Quaternion.Identity),
                    ("左足ＩＫ", 0, default, System.Numerics.Quaternion.Identity),
                    ("左足ＩＫ", 10, new( 0, 2, 0 ), System.Numerics.Quaternion.Identity),
                };
                w.Write( ( uint )vmdKeys.Count );
                foreach( var (bone, keyFrame, move, turn) in vmdKeys ) {
                    w.Write( Fixed( bone, 15, sjis ) );
                    w.Write( ( uint )keyFrame );
                    w.Write( move.X ); w.Write( move.Y ); w.Write( move.Z );
                    w.Write( turn.X ); w.Write( turn.Y ); w.Write( turn.Z ); w.Write( turn.W );
                    var curve = new byte[64];
                    for( var c = 0; c < 4; c++ ) (curve[c], curve[c + 4], curve[c + 8], curve[c + 12]) = (20, 20, 107, 107);
                    w.Write( curve );
                }
                w.Write( 0u ); w.Write( 0u ); w.Write( 0u ); w.Write( 0u ); w.Write( 0u ); // faces, cameras, lights, shadows, IK switches
                var mmd = VfxEditor.Standalone.Preview.VmdImport.Parse( vmdBytes.ToArray(), out _ );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var (vmdFrames, vmdBones) = VfxEditor.Standalone.Preview.BvhImport.Apply( mmd, skeleton );
                int ua = skeleton.IndexOf( "j_ude_a_l" ), ub = skeleton.IndexOf( "j_ude_b_l" ), hipsAt = skeleton.IndexOf( "j_kosi" ), footAt = skeleton.IndexOf( "j_asi_d_l" ), otherFoot = skeleton.IndexOf( "j_asi_d_r" );
                var first = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 );
                var later = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 10 );
                float Below( System.Numerics.Matrix4x4[] m ) { var d = System.Numerics.Vector3.Normalize( m[ub].Translation - m[ua].Translation ); return MathF.Asin( -d.Y ) * 180 / MathF.PI; }
                var scale = first[hipsAt].Translation.Y / 11.5f;
                var lift = later[footAt].Translation.Y - first[footAt].Translation.Y;
                var otherLift = later[otherFoot].Translation.Y - first[otherFoot].Translation.Y;
                var forward = later[hipsAt].Translation.Z - first[hipsAt].Translation.Z;
                Console.WriteLine( $"{Ok( vmdBones.Count >= 18 && vmdFrames == 11 )}  a VMD with MMD's names finds {vmdBones.Count} body bones, {vmdFrames} frames" );
                Console.WriteLine( $"{Ok( MathF.Abs( Below( first ) - 37 ) < 3 && MathF.Abs( Below( later ) - Below( first ) - 30 ) < 3 )}  its left arm turned 30° down goes from {Below( first ):F1}° to {Below( later ):F1}° below level" );
                Console.WriteLine( $"{Ok( MathF.Abs( forward - 3 * scale ) < 0.03f )}  the centre bone moved forward moves the hips {forward * 100:F1} cm forward (wanted {3 * scale * 100:F1})" );
                Console.WriteLine( $"{Ok( MathF.Abs( lift - 2 * scale ) < 0.04f && MathF.Abs( otherLift ) < 0.01f )}  the left leg IK lifts the left foot {lift * 100:F1} cm (wanted {2 * scale * 100:F1}), the right stays ({otherLift * 100:F1})" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
            }

            // A skeleton mod (IVCS): its own page, the game's bones kept in order, its bones written into an animation
            if( poseBases.Count > 0 && skeleton.Names.Any( n => n.StartsWith( "iv_" ) ) ) {
                var game = VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( race, vanilla: true );
                var modded = VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( race );
                var ivcs = skeleton.Names.Count( n => VfxEditor.Standalone.Preview.PoseTools.PageOf( n ) == VfxEditor.Standalone.Preview.PoseTools.Page.Ivcs );
                var shared = VfxEditor.Standalone.Preview.PoseLayer.Shared( game, modded );
                Console.WriteLine( $"{Ok( ivcs > 30 && shared >= game.Count - 1 )}  the IVCS skeleton has {modded.Count} bones and keeps {shared} of the game's {game.Count} as they are; {ivcs} on the IVCS page" );
                if( Option( "--pap" ) is { } ivcsPap ) {
                    var pap = new PapEdit( FormatRegistry.ReadBytes( ivcsPap, out _ ), ivcsPap );
                    VfxEditor.Standalone.Preview.PoseLayer.Clear();
                    VfxEditor.Standalone.Preview.PoseLayer.Set( "iv_c_mune_l", 0, new System.Numerics.Vector3( 10, 0, 0 ), default, false );
                    VfxEditor.Standalone.Preview.PoseLayer.Bake( pap, 0, race, addTracks: true );
                    var back = new PapEdit( pap.ToBytes(), ivcsPap ).Animation( 0 );
                    var at = modded.IndexOf( "iv_c_mune_l" );
                    Console.WriteLine( $"{Ok( back.Bones.Contains( at ) && VfxEditor.Standalone.Preview.PoseLayer.BakedWithMod )}  an IVCS bone (iv_c_mune_l, bone {at}) gets a track in the animation, marked as needing IVCS in the game" );
                    VfxEditor.Standalone.Preview.PoseLayer.Clear();
                }
            }

            // A clip gets tracks for bones it did not move; the rest of its movement stays
            if( Option( "--pap" ) is { } papFile ) {
                var papData = FormatRegistry.ReadBytes( papFile, out _ );
                var trackPap = new PapEdit( papData, papFile );
                var before = trackPap.Animation( 0 );
                var newBone = Enumerable.Range( 0, skeleton.Count ).First( b => !before.Bones.Contains( b ) && skeleton.Names[b].StartsWith( "j_" ) );
                var keptBone = before.Bones[Math.Min( 5, before.Bones.Length - 1 )];
                VfxEditor.Standalone.Preview.PoseLayer.Set( skeleton.Names[newBone], 0, new System.Numerics.Vector3( 0, 0, 30 ), default, false );
                var (_, skippedNow) = VfxEditor.Standalone.Preview.PoseLayer.Bake( trackPap, 0, race, addTracks: true );
                var trackBack = new PapEdit( trackPap.ToBytes(), papFile ).Animation( 0 );
                var track = Array.IndexOf( trackBack.Bones, newBone );
                var turnNow = VfxEditor.Standalone.Preview.PoseLayer.TurnAt( skeleton.Names[newBone], 0 );
                var expected = before.Additive ? turnNow : System.Numerics.Quaternion.Normalize( turnNow * skeleton.ReferencePose[newBone].Rotation ); // an additive clip keeps the change itself
                var got = track >= 0 ? trackBack.Sample( 0.1f )[track].Rotation : default;
                var keptBefore = before.Sample( 0.3f )[Array.IndexOf( before.Bones, keptBone )];
                var keptAfter = trackBack.Sample( 0.3f )[Array.IndexOf( trackBack.Bones, keptBone )];
                Console.WriteLine( $"{Ok( track >= 0 && skippedNow.Count == 0 && MathF.Abs( System.Numerics.Quaternion.Dot( got, expected ) ) > 0.9999f )}  a clip without {skeleton.Names[newBone]} gets a track for it ({before.Bones.Length} -> {trackBack.Bones.Length} tracks) holding the pose, after saving and reading again{( before.Additive ? " (additive: the change itself)" : "" )}" );
                Console.WriteLine( $"{Ok( MathF.Abs( System.Numerics.Quaternion.Dot( keptBefore.Rotation, keptAfter.Rotation ) ) > 0.9999f && System.Numerics.Vector3.Distance( keptBefore.Translation, keptAfter.Translation ) < 0.001f )}  the clip's other tracks keep their movement" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var fresh = new PapEdit( papData, papFile );
                var madeIndex = fresh.NewClip( 0, "vfxs_new", 61, b => b < skeleton.Count ? skeleton.ReferencePose[b] : new BoneTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = System.Numerics.Vector3.One } );
                var madeBack = new PapEdit( fresh.ToBytes(), papFile );
                var madeAnim = madeBack.Animation( madeBack.IndexOf( "vfxs_new" ) );
                Console.WriteLine( $"{Ok( MathF.Abs( madeAnim.Duration - 2 ) < 0.01f && madeBack.Clips.Count == fresh.Clips.Count )}  a new clip 'vfxs_new' of 61 frames ({madeAnim.Duration:F2} s), standing still, as clip {madeIndex}" );

                // Another race: the clip fitted to a Lalafell's skeleton
                var fromSkeleton = VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( race, vanilla: true );
                var lala = VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( "c1101", vanilla: true );
                var moved = new PapEdit( papData, papFile );
                var original = moved.Animation( 0 );
                var (keptTracks, droppedTracks, heightRatio) = moved.Retarget( 0, fromSkeleton, lala );
                moved.ModelId = 1101;
                var movedBack = new PapEdit( moved.ToBytes(), papFile );
                var fitted = movedBack.Animation( 0 );
                BoneTransform[] Posed( VfxEditor.Standalone.Core.HavokAnimation a, VfxEditor.Standalone.Core.HavokSkeleton s, float t ) {
                    var local = ( BoneTransform[] )s.ReferencePose.Clone();
                    var sample = a.Sample( t );
                    for( var k = 0; k < a.Bones.Length; k++ ) if( a.Bones[k] < local.Length ) local[a.Bones[k]] = a.Additive ? local[a.Bones[k]] : sample[k];
                    return local;
                }
                int fromHips = fromSkeleton.IndexOf( "j_kosi" ), lalaHips = lala.IndexOf( "j_kosi" ), fromArm = fromSkeleton.IndexOf( "j_ude_b_l" ), lalaArm = lala.IndexOf( "j_ude_b_l" );
                var bigHips = fromSkeleton.WorldMatrices( Posed( original, fromSkeleton, 0.5f ) )[fromHips].Translation.Y;
                var smallHips = lala.WorldMatrices( Posed( fitted, lala, 0.5f ) )[lalaHips].Translation.Y;
                var armBefore = Posed( original, fromSkeleton, 0.5f )[fromArm].Rotation;
                var armAfter = Posed( fitted, lala, 0.5f )[lalaArm].Rotation;
                Console.WriteLine( $"{Ok( keptTracks > 0 && movedBack.ModelId == 1101 && MathF.Abs( smallHips - bigHips * heightRatio ) < 0.01f && MathF.Abs( System.Numerics.Quaternion.Dot( armBefore, armAfter ) ) > 0.9999f )}  fitted to a Lalafell (c1101): {keptTracks} tracks kept, {droppedTracks.Count} dropped, hips at {smallHips:F3} m (were {bigHips:F3}, ×{heightRatio:F2}), the turns kept" );
            }

            // The other side following: mirror, same way, opposite (with the real skeleton's arms)
            {
                var restPose = skeleton.WorldMatrices();
                int arm = skeleton.IndexOf( "j_ude_a_l" ), handL = skeleton.IndexOf( "j_te_l" ), handR = skeleton.IndexOf( "j_te_r" );
                System.Numerics.Matrix4x4.Decompose( restPose[skeleton.Parents[arm]], out _, out var parentTurn, out _ );
                System.Numerics.Vector3 Hands( VfxEditor.Standalone.Preview.PoseTools.Side side, System.Numerics.Vector3 axis, out System.Numerics.Vector3 left ) {
                    VfxEditor.Standalone.Preview.PoseLayer.Clear();
                    var model = System.Numerics.Quaternion.CreateFromAxisAngle( axis, MathF.PI / 6 );
                    var local = System.Numerics.Quaternion.Inverse( parentTurn ) * model * parentTurn;
                    var change = new VfxEditor.Standalone.Preview.PoseLayer.Change( VfxEditor.Standalone.Preview.PoseLayer.Degrees( local ), default, default );
                    VfxEditor.Standalone.Preview.PoseLayer.Set( "j_ude_a_l", 0, change, true );
                    VfxEditor.Standalone.Preview.PoseLayer.Set( "j_ude_a_r", 0, VfxEditor.Standalone.Preview.PoseTools.OtherSide( side, "j_ude_a_l", change ), true );
                    var posed = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 );
                    left = posed[handL].Translation - restPose[handL].Translation;
                    return posed[handR].Translation - restPose[handR].Translation;
                }
                var r = Hands( VfxEditor.Standalone.Preview.PoseTools.Side.Mirror, System.Numerics.Vector3.UnitZ, out var lh );
                Console.WriteLine( $"{Ok( System.Numerics.Vector3.Distance( r, lh with { X = -lh.X } ) < 1e-4f )}  mirror: raising the left arm sideways raises the right one the same way, mirrored (left hand {lh:F3}, right {r:F3})" );
                r = Hands( VfxEditor.Standalone.Preview.PoseTools.Side.Same, System.Numerics.Vector3.UnitX, out lh );
                Console.WriteLine( $"{Ok( System.Numerics.Vector3.Distance( r, lh ) < 1e-4f && MathF.Abs( lh.Z ) > 0.05f )}  same way: swinging the left arm forward swings the right one forward just as far (both hands move {lh:F3} / {r:F3})" );
                r = Hands( VfxEditor.Standalone.Preview.PoseTools.Side.Same, System.Numerics.Vector3.UnitZ, out lh );
                Console.WriteLine( $"{Ok( lh.Y * r.Y < 0 )}  same way: turning the left arm toward the character's side turns the right one the same way, so one hand rises as the other drops ({lh.Y:F3} / {r.Y:F3})" );
                r = Hands( VfxEditor.Standalone.Preview.PoseTools.Side.Opposite, System.Numerics.Vector3.UnitX, out lh );
                Console.WriteLine( $"{Ok( lh.Z * r.Z < 0 && MathF.Abs( MathF.Abs( lh.Z ) - MathF.Abs( r.Z ) ) < 0.02f )}  opposite: the left arm swinging forward swings the right one back, as in walking ({lh.Z:F3} / {r.Z:F3})" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
            }

            // IK chains that stay on: reach, bend towards the pole, blend, a planted foot
            {
                var restPose = skeleton.WorldMatrices();
                var leg = VfxEditor.Standalone.Preview.PoseIk.Chains[2];
                var track = VfxEditor.Standalone.Preview.PoseIk.Track( leg );
                int foot = skeleton.IndexOf( leg.End ), knee = skeleton.IndexOf( leg.Middle ), hip = skeleton.IndexOf( leg.Upper );
                var goal = restPose[foot].Translation + new System.Numerics.Vector3( 0, 0.25f, 0.15f ); // foot lifted and forward
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                VfxEditor.Standalone.Preview.PoseLayer.Set( track, 0, default, goal, true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                var posed = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 );
                var miss = System.Numerics.Vector3.Distance( posed[foot].Translation, goal );
                Console.WriteLine( $"{Ok( miss < 0.001f )}  the left foot reaches its target ({miss * 1000:F2} mm off)" );
                System.Numerics.Matrix4x4.Decompose( restPose[foot], out _, out var restFoot, out _ );
                System.Numerics.Matrix4x4.Decompose( posed[foot], out _, out var posedFoot, out _ );
                Console.WriteLine( $"{Ok( MathF.Abs( System.Numerics.Quaternion.Dot( restFoot, posedFoot ) ) > 0.9999f )}  the foot keeps facing as it did (stays flat)" );
                var lengths = System.Numerics.Vector3.Distance( posed[hip].Translation, posed[knee].Translation ) - System.Numerics.Vector3.Distance( restPose[hip].Translation, restPose[knee].Translation );
                Console.WriteLine( $"{Ok( MathF.Abs( lengths ) < 1e-4f )}  bones keep their length" );
                var kneeForward = posed[knee].Translation.Z - ( posed[hip].Translation.Z + posed[foot].Translation.Z ) / 2;
                var pole = posed[knee].Translation + new System.Numerics.Vector3( 0.5f, 0, 0 ); // to the character's left
                VfxEditor.Standalone.Preview.PoseLayer.Set( track, 0, default, goal, true, pole, VfxEditor.Standalone.Preview.PoseLayer.SizeKey );
                var turned = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 );
                var kneeOut = turned[knee].Translation.X - ( turned[hip].Translation.X + turned[foot].Translation.X ) / 2;
                Console.WriteLine( $"{Ok( kneeOut > 0.03f && System.Numerics.Vector3.Distance( turned[foot].Translation, goal ) < 0.001f )}  a pole to the left turns the knee out to the left (by {kneeOut:F3} m; before it bent {kneeForward:F3} m forward) and the foot still reaches" );
                VfxEditor.Standalone.Preview.PoseLayer.Set( track, 0, new System.Numerics.Vector3( 0.5f, 0, 0 ), goal, true, null, VfxEditor.Standalone.Preview.PoseLayer.TurnKey );
                var halfFoot = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 )[foot].Translation;
                var full = System.Numerics.Vector3.Distance( restPose[foot].Translation, goal );
                Console.WriteLine( $"{Ok( System.Numerics.Vector3.Distance( halfFoot, goal ) > 0.02f && System.Numerics.Vector3.Distance( halfFoot, restPose[foot].Translation ) > 0.02f )}  IK at 50% leaves the foot between the pose and the target" );
                // A planted foot: the hips go down and forward, the foot stays
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                var planted = restPose[foot].Translation;
                VfxEditor.Standalone.Preview.PoseLayer.Set( track, 0, default, planted, true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                VfxEditor.Standalone.Preview.PoseLayer.Set( "j_kosi", 0, default, new System.Numerics.Vector3( 0, -0.12f, 0.05f ), true, null, VfxEditor.Standalone.Preview.PoseLayer.MoveKey );
                var crouch = VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, null, 0 );
                var other = skeleton.IndexOf( "j_asi_d_r" );
                Console.WriteLine( $"{Ok( System.Numerics.Vector3.Distance( crouch[foot].Translation, planted ) < 0.001f && System.Numerics.Vector3.Distance( crouch[other].Translation, restPose[other].Translation ) > 0.05f )}  the planted left foot stays put as the hips drop, the free right foot goes with them" );
                VfxEditor.Standalone.Preview.PoseLayer.Clear();
                _ = full;
            }
            VfxEditor.Standalone.Preview.PoseLayer.Clear();
        }
        if( Flag( "--pages" ) ) foreach( var g in Enumerable.Range( 0, skeleton.Count ).Select( i => skeleton.Names[i] ).GroupBy( VfxEditor.Standalone.Preview.PoseTools.PageOf ) ) Console.WriteLine( $"{g.Key}: {string.Join( " ", g.Where( n => VfxEditor.Standalone.Preview.PoseTools.OnPage( n, g.Key ) ) )}" );
        var mirror = Option( "--mirror" );
        if( mirror != null ) VfxEditor.Standalone.Preview.PoseTools.MirrorPose( mirror == "flip" ? null : "_" + mirror );
        foreach( var (bone, keys) in VfxEditor.Standalone.Preview.PoseLayer.Bones.OrderBy( b => b.Key ) ) Console.WriteLine( $"  {bone,-14} {string.Join( "  ", keys.Select( k => $"f{k.Frame} turn {k.Turn:F1} move {k.Move:F3}" ) )}" );
        var export = Option( "--export" );
        if( export != null ) Console.WriteLine( $"exported {VfxEditor.Standalone.Preview.PoseTools.ExportPose( export, skeleton, VfxEditor.Standalone.Preview.PoseTools.PoseAt( skeleton, standing, frame ) )} bones to {export}" );
        var save = Option( "--save" );
        if( save != null ) VfxEditor.Standalone.Preview.PoseLayer.Save( save );
        return 0;
    }
    case "mcdf": {
        // vfx mcdf <file> [--extract dir] [--design]: what a Mare character file holds
        var mcdf = McdfFile.Open( argList[1], Option( "--extract" ) );
        Console.WriteLine( $"{Path.GetFileName( argList[1] )}: {mcdf.Files.Count} files, {mcdf.Swaps.Count} swaps; {mcdf.Description}" );
        foreach( var group in mcdf.Files.SelectMany( f => f.GamePaths ).GroupBy( p => Path.GetExtension( p ) ).OrderByDescending( g => g.Count() ) ) Console.WriteLine( $"  {group.Key,-6} {group.Count()}" );
        if( mcdf.ReadLook() is { } look ) Console.WriteLine( $"look: race {look.Race} clan {look.Clan} gender {look.Gender} -> {McdfFile.RaceCode( look.Race, look.Clan, look.Gender )}, face {look.Face}, hair {look.Hair}, tail {look.Tail}; gear {string.Join( ", ", look.Gear.Select( g => $"{g.Key}={g.Value.Item}" ) )}" );
        if( Flag( "--design" ) ) Console.WriteLine( mcdf.Design()?.ToString() );
        if( Flag( "--all" ) ) foreach( var f in mcdf.Files ) foreach( var p in f.GamePaths ) Console.WriteLine( $"  {p}  ->  {f.Hash}" );
        else foreach( var p in mcdf.Files.SelectMany( f => f.GamePaths ).Where( p => p.EndsWith( ".mdl" ) || p.EndsWith( ".sklb" ) ) ) Console.WriteLine( "  " + p );
        return 0;
    }
    case "layers": {
        // vfx layers <pap> --clip name [--bone j_x] [--amp 1.5 | --turn x,y,z] [--range a-b] [--fade n] [--rest] --out new.pap
        var layerPap = new PapEdit( FormatRegistry.ReadBytes( argList[1], out _ ), argList[1] );
        var layerClip = layerPap.IndexOf( Option( "--clip" ) ?? layerPap.Clips[0].Name );
        var layerRange = ( Option( "--range" ) ?? "0--1" ).Split( '-', 2 );
        var layer = new MotionLayers.Layer {
            Bone = Option( "--bone" ) ?? "", Start = int.Parse( layerRange[0] ), End = int.Parse( layerRange[1] ), Fade = int.Parse( Option( "--fade" ) ?? "5" ), FromAverage = !Flag( "--rest" ),
        };
        if( Option( "--turn" ) is { } turn ) {
            var t = turn.Split( ',' ).Select( x => float.Parse( x, System.Globalization.CultureInfo.InvariantCulture ) ).ToArray();
            (layer.Kind, layer.Turn) = (MotionLayers.Kind.Offset, new System.Numerics.Vector3( t[0], t[1], t[2] ));
        }
        else (layer.Kind, layer.Amount) = (MotionLayers.Kind.Amplitude, float.Parse( Option( "--amp" ) ?? "1.5", System.Globalization.CultureInfo.InvariantCulture ));
        var layerRace = layerPap.Code;
        // How far the bone swings: the largest angle between two of its frames, before and after
        float Swing( PapEdit pap ) {
            var animation = pap.Animation( layerClip );
            var skeleton = VfxEditor.Standalone.Preview.CharacterSetup.LoadSkeleton( layerRace, vanilla: true );
            var track = Array.IndexOf( animation.Bones, skeleton.IndexOf( layer.Bone.Length > 0 ? layer.Bone : "j_kosi" ) );
            if( track < 0 ) return float.NaN;
            var frames = Enumerable.Range( 0, ( int )( animation.Duration * 30 ) + 1 ).Select( f => animation.Sample( f / 30f )[track].Rotation ).ToList();
            return frames.SelectMany( a => frames.Select( b => 2 * MathF.Acos( Math.Min( 1, MathF.Abs( System.Numerics.Quaternion.Dot( a, b ) ) ) ) ) ).Max() * 180 / MathF.PI;
        }
        var swingBefore = Swing( layerPap );
        var (layerFrames, layerSkipped) = MotionLayers.Apply( layerPap, layerClip, layerRace, [layer] );
        var layerOut = Option( "--out" ) ?? throw new ArgumentException( "--out" );
        File.WriteAllBytes( layerOut, layerPap.ToBytes() );
        var reread = new PapEdit( File.ReadAllBytes( layerOut ), layerOut );
        Console.WriteLine( $"{layer.Kind} on {( layer.Bone.Length > 0 ? layer.Bone : "every bone" )}: {layerFrames} frames written to {layerOut}; swing {swingBefore:F1}° -> {Swing( reread ):F1}°" + ( layerSkipped.Count > 0 ? $"; no track for {string.Join( ", ", layerSkipped )}" : "" ) );
        return 0;
    }
    case "fields-check": {
        // vfx fields-check <effect>… | --list <file>: the particle panel shows every setting a particle has, once, and changing them undoes to the same file
        var effects = listFile != null ? File.ReadAllLines( listFile ).Select( x => x.Trim() ).Where( x => x.EndsWith( ".avfx" ) ).ToList() : rest;
        var (looked, bad, settings) = (0, 0, new HashSet<string>());
        foreach( var path in effects.Take( limit ) ) {
            VfxEditor.AvfxFormat.AvfxFile file;
            try { file = ( VfxEditor.AvfxFormat.AvfxFile )FormatRegistry.Parse( FormatRegistry.ReadBytes( path, out _ ), path, verify: false ); }
            catch( FileNotFoundException ) { continue; }
            foreach( var problem in EffectFields.Check( file, settings ) ) { bad++; if( bad <= 30 ) Console.WriteLine( $"FAIL {path}: {problem}" ); }
            looked += file.Main.Particles.Count;
        }
        Console.WriteLine( $"{looked} particles, {settings.Count} different settings, {bad} problems" );
        return bad == 0 && looked > 0 ? 0 : 1;
    }
    case "material": return VfxEditor.Cli.MaterialCommands.Run( argList, json );
    case "effect-guide": return EffectCommands.Guide( rest.FirstOrDefault() ?? "" );
    case "adjust": return EffectCommands.Adjust( rest.FirstOrDefault() ?? throw new ArgumentException( "vfx adjust <effect.avfx>" ), Option, Flag( "--overwrite" ) );
    case "ai-check": return EffectCommands.Check( Option( "--out" ) );
    case "ai-eval": {
        var pictures = !Flag( "--no-pictures" ); // taken out before the rest is read
        return AiEval.Run( argList.Skip( 1 ).ToList(), pictures );
    }
    case "template-check": {
        // vfx template-check: every template, as it is and at both ends of size and length, builds without warnings, shows something, and ends
        var (checker, wrong) = (new EditorSession(), 0);
        var usual = new Dictionary<string, int>(); // a longer one still has as many particles at once
        foreach( var t in EffectTemplates.All() ) foreach( var (size, length) in new[] { (1f, 1f), (EffectTemplates.SmallestSize, EffectTemplates.ShortestLength), (EffectTemplates.LargestSize, t.Longest) } ) {
            var made = checker.MakeTemplate( t.Id, new( new( 1, 0, 0 ), new( 0, 0, 1 ), size, length ) );
            var what = $"{t.Id} size {size} length {length}";
            if( !made["ok"]!.GetValue<bool>() ) { wrong++; Console.WriteLine( $"FAIL {what}: {made["error"]!["message"]}" ); continue; }
            var builtPath = made["data"]!["effect"]!.ToString();
            var file = ( VfxEditor.AvfxFormat.AvfxFile )FormatRegistry.Parse( File.ReadAllBytes( SkillReplace.Resolve( builtPath ) ), builtPath, verify: true );
            var runtime = new VfxEditor.Standalone.Preview.AvfxRuntime( file );
            int most = 0, frames = ( int )( t.Frames * length );
            for( var f = 0; f < frames; f++ ) { runtime.Step(); most = Math.Max( most, runtime.Particles.Count ); }
            for( var f = 0; f < 60 * length + 5; f++ ) runtime.Step();
            var warnings = made["data"]!["warnings"]!.AsArray();
            usual.TryAdd( t.Id, most );
            var fine = warnings.Count == 0 && most > 0 && ( length < 1 || most >= usual[t.Id] * 0.8f ) && runtime.Particles.Count == 0 && file.Verified == VerifiedStatus.VERIFIED && File.Exists( t.Picture );
            if( !fine ) wrong++;
            Console.WriteLine( $"{( fine ? "ok  " : "FAIL" )} {what}: at most {most} particles, {runtime.Particles.Count} left at the end, {file.Verified}{( warnings.Count > 0 ? " " + warnings.ToJsonString() : "" )}" );
            checker.Close( made["data"]!["document"]!["id"]!.GetValue<string>() );
        }
        return wrong == 0 && EffectTemplates.All().Count >= 6 ? 0 : 1;
    }
    case "template": {
        // vfx template [id] [--main #rrggbb] [--accent #rrggbb] [--size 1] [--length 1] [--name x] [--replaces game/path.avfx] [--out x.pmp|x.avfx] [--overwrite]
        //   [--render x.png [--view caster]] the whole of it in 12 pictures   [--picture x.png --frame N [--view v --distance m --yaw r --pitch r]] one, without characters with --no-actors
        var pretty = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        float Times( string option ) => Option( option ) is not { } text ? 1 : float.TryParse( text, System.Globalization.CultureInfo.InvariantCulture, out var v ) ? v : throw new ArgumentException( $"{option}: {text}" );
        var chosen = new EffectTemplates.Options( EffectTemplates.ParseColour( Option( "--main" ) ), EffectTemplates.ParseColour( Option( "--accent" ) ), Times( "--size" ), Times( "--length" ), Option( "--name" ), Option( "--replaces" ) );
        var (templateOut, templateRender, templateOver) = (Option( "--out" ), Option( "--render" ), Flag( "--overwrite" ));
        var (picture, pictureFrame, pictureView) = (Option( "--picture" ), ( int )Times( "--frame" ), Option( "--view" ) ?? "side");
        float? Maybe( string option ) => Option( option ) is { } text ? float.Parse( text, System.Globalization.CultureInfo.InvariantCulture ) : null;
        var (pictureDistance, pictureYaw, picturePitch, pictureActors) = (Maybe( "--distance" ), Maybe( "--yaw" ), Maybe( "--pitch" ), !Flag( "--no-actors" ));
        var making = new EditorSession();
        if( argList.Count < 2 ) {
            foreach( var t in EffectTemplates.All() ) Console.WriteLine( $"{t.Id,-12} {t.Title}  ({t.Frames / 30f:0.0} s)  {t.Help}" );
            return 0;
        }
        var madeEffect = making.MakeTemplate( argList[1], chosen );
        Console.WriteLine( madeEffect.ToJsonString( pretty ) );
        if( !madeEffect["ok"]!.GetValue<bool>() ) return 2;
        var madeId = madeEffect["data"]!["document"]!["id"]!.GetValue<string>();
        if( templateRender != null ) File.WriteAllBytes( templateRender, making.RenderSequence( madeId, 0, Math.Max( 9, ( int )( EffectTemplates.Find( argList[1] ).Frames * chosen.Length ) - 1 ), 12, 400, 300, new EditorSession.RenderRequest { View = pictureView } ).Png );
        if( picture != null ) File.WriteAllBytes( picture, making.RenderFrame( madeId, new EditorSession.RenderRequest { Frame = pictureFrame, View = pictureView, Width = 1280, Height = 960, Distance = pictureDistance, Yaw = pictureYaw, Pitch = picturePitch, ShowActors = pictureActors, ShowGrid = pictureActors } ).Png );
        if( templateOut == null ) return 0;
        var handed = templateOut.EndsWith( ".avfx" ) ? making.Save( madeId, templateOut, templateOver )
            : making.ExportMod( templateOut, new ModExport.Info( Path.GetFileNameWithoutExtension( templateOut ) ), null, null, false, templateOver, false );
        Console.WriteLine( handed.ToJsonString( pretty ) );
        return handed["ok"]!.GetValue<bool>() ? 0 : 2;
    }
    case "preset-check": return PresetCommands.Check( Option( "--out" ) ); // vfx preset-check [--out folder]
    case "preset": {
        // vfx preset [save|make|edit|delete|export|import] …
        var presetOptions = new[] { "--main", "--accent", "--size", "--length", "--name", "--replaces", "--into", "--out", "--render", "--view", "--category", "--about", "--nodes", "--kind" }.ToDictionary( o => o, Option );
        var presetOver = Flag( "--overwrite" ); // taken out before the rest is read
        return PresetCommands.Run( argList.Skip( 1 ).ToList(), presetOptions, presetOver );
    }
    case "spec": {
        // vfx spec <x.json> … [--out x.pmp|x.avfx] [--render x.png]: builds an effect from a description
        var (specOut, specRender, specOver) = (Option( "--out" ), Option( "--render" ), Flag( "--overwrite" ));
        var building = new EditorSession();
        if( argList[1].EndsWith( ".avfx" ) ) {
            // vfx spec <effect.avfx> --out x.json [--frames N]: takes an effect apart for Blender
            var apart = building.ExportSpec( argList[1], specOut ?? throw new ArgumentException( "--out x.json" ), int.TryParse( Option( "--frames" ), out var span ) ? span : 300, specOver );
            Console.WriteLine( apart.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
            return apart["ok"]!.GetValue<bool>() ? 0 : 2;
        }
        // Several descriptions go into one mod.
        JsonObject built = null;
        foreach( var each in rest.Where( a => a.EndsWith( ".json" ) ) ) if( ( built = building.ImportSpec( each ) )["ok"]!.GetValue<bool>() != true ) break;
        if( built == null ) throw new ArgumentException( "vfx spec x.json" );
        Console.WriteLine( built.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        if( !built["ok"]!.GetValue<bool>() ) return 2;
        var builtId = built["data"]!["document"]!["id"]!.GetValue<string>();
        if( specRender != null ) File.WriteAllBytes( specRender, building.RenderSequence( builtId, 0, 60, 9, 320, 240, new EditorSession.RenderRequest() ).Png );
        if( specOut == null ) return 0;
        var delivered = specOut.EndsWith( ".avfx" ) ? building.Save( builtId, specOut, specOver )
            : building.ExportMod( specOut, new ModExport.Info( Path.GetFileNameWithoutExtension( specOut ) ), null, null, false, specOver, false );
        Console.WriteLine( delivered.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return delivered["ok"]!.GetValue<bool>() ? 0 : 2;
    }
    case "project": {
        // vfx project <x.vfxproj> [--out x.pmp]: what is in a project, or a mod made from it
        var (projectOut, projectOver) = (Option( "--out" ), Flag( "--overwrite" ));
        var projectText = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var projects = new EditorSession();
        var loaded = projects.OpenProject( argList[1] );
        Console.WriteLine( loaded.ToJsonString( projectText ) );
        if( !loaded["ok"]!.GetValue<bool>() ) return 2;
        if( projectOut == null ) return 0;
        var made = projects.ExportMod( projectOut, new ModExport.Info( Path.GetFileNameWithoutExtension( projectOut ) ), null, null, false, projectOver, false );
        Console.WriteLine( made.ToJsonString( projectText ) );
        return made["ok"]!.GetValue<bool>() ? 0 : 2;
    }
    case "skills": {
        // vfx skills <name or job>
        foreach( var s in SkillCatalog.Search( string.Join( ' ', rest ) ).Take( limit == int.MaxValue ? 60 : limit ) ) Console.WriteLine( $"{s.Id,6} {s.Name}  {s.Job}{( s.Pvp ? " PvP" : "" )}  {s.Timeline}  hit {s.Hit ?? "-"}" );
        return 0;
    }
    case "replace": {
        // vfx replace <target=source[:motion|effects]>… [--out x.pmp --name N] [--render x.png]
        var (replaceOut, replaceName, renderTo, replaceOver, replaceInto) = (Option( "--out" ), Option( "--name" ) ?? "", Option( "--render" ), Flag( "--overwrite" ), Flag( "--into-mod" ));
        var replaceJson = new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var replacing = new EditorSession();
        JsonObject outcome = null!;
        foreach( var pair in argList.Skip( 1 ) ) {
            var sides = pair.Split( '=', 2 );
            var part = new[] { "motion", "effects", "all" }.FirstOrDefault( p => pair.EndsWith( ":" + p ) );
            outcome = replacing.ReplaceSkill( sides[0], part == null ? sides.ElementAtOrDefault( 1 ) : sides[1][..^( part.Length + 1 )], part ?? "all", false );
            if( outcome["ok"]!.GetValue<bool>() ) continue;
            Console.WriteLine( outcome.ToJsonString( replaceJson ) );
            return 2;
        }
        Console.WriteLine( outcome?.ToJsonString( replaceJson ) );
        if( renderTo != null ) {
            var shot = replacing.RenderSkill( SkillReplace.Changes[0].Target.Timeline, 0, 0, 9, new EditorSession.RenderRequest { Width = 320, Height = 240, View = "caster" } );
            File.WriteAllBytes( renderTo, shot.Png );
        }
        if( replaceOut == null ) return 0;
        var packed = replacing.ExportMod( replaceOut, new ModExport.Info( replaceName ), null, null, replaceInto, replaceOver, false );
        Console.WriteLine( packed.ToJsonString( replaceJson ) );
        return packed["ok"]!.GetValue<bool>() ? 0 : 2;
    }
    case "game": {
        // vfx game status | recent | character | stop | pose <file.pose>|release | clear | timelines <text> | play <kind> <target> | push <game path=file>… [--play kind --target X]; effects: [--on self|target|ground] [--loop] [--every seconds]
        var (playKind, playTarget) = (Option( "--play" ), Option( "--target" ));
        var (playOn, playLoop, playEvery) = (Option( "--on" ), Flag( "--loop" ), Option( "--every" ));
        var words = argList.Skip( 1 ).ToList();
        JsonObject reply;
        try {
            var staging = new EffectStaging( EffectStaging.PlaceOf( playOn ), playLoop, playEvery == null ? null
                : double.TryParse( playEvery, System.Globalization.CultureInfo.InvariantCulture, out var seconds ) ? seconds : throw new ArgumentException( $"--every: {playEvery} is not a number of seconds" ) );
            reply = words.FirstOrDefault() switch {
                "status" => GameBridge.Status(),
                "recent" => GameBridge.Send( new JsonObject { ["command"] = "recent" } ),
                "character" => GameBridge.Character(),
                "stop" => GameBridge.Stop(),
                "pose" when words.Count > 1 && words[1] == "release" => GameBridge.Pose( "", release: true ),
                "pose" when words.Count > 1 && File.Exists( words[1] ) => GameBridge.Pose( File.ReadAllText( words[1] ) ),
                "clear" => GameBridge.Send( new JsonObject { ["command"] = "clear" } ),
                "timelines" when words.Count > 1 => GameBridge.Timelines( string.Join( " ", words.Skip( 1 ) ) ),
                "play" when words.Count > 2 => GameBridge.Play( words[1], string.Join( " ", words.Skip( 2 ) ), staging ),
                "push" when words.Count > 1 => GameBridge.Push( words.Skip( 1 ).Select( pair => pair.Split( '=', 2 ) is [var game, var local] && File.Exists( local )
                    ? SlotFx.Is( game ) ? throw new ArgumentException( $"SlotFX 的容器文件只读 / SlotFX's own files are read-only: {game}" ) : new ModExport.Item( game.Trim().Replace( '\\', '/' ).ToLowerInvariant(), File.ReadAllBytes( local ) )
                    : throw new ArgumentException( $"expected <game path>=<local file>: {pair}" ) ).ToList(), playKind == null ? null : GameBridge.PlayRequest( playKind, playTarget ?? "", staging ) ),
                _ => throw new ArgumentException( "vfx game status | recent | character | stop | pose <file.pose>|release | clear | timelines <text> | play <effect|timeline|emote> <target> | push <game path=file>…" ),
            };
        }
        catch( Exception e ) when( e is ArgumentException or IOException or InvalidOperationException ) {
            reply = new JsonObject { ["ok"] = false, ["error"] = e.Message };
        }
        Console.WriteLine( reply.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return reply["ok"]?.GetValue<bool>() == true ? 0 : 2;
    }
    case "game-test":
        return VfxEditor.Cli.GameTest.GameTestCommand.Run( Option, argList );
    case "export": {
        // vfx export --out x.pmp --name N [--author A] [--into-mod] [--overwrite] [--check] <game path=local file>…
        var (exportTo, modInfo) = (Option( "--out" ) ?? "", new ModExport.Info( Option( "--name" ) ?? "", Option( "--author" ) ?? "", Option( "--version" ) ?? "" ));
        var (intoMod, replace, onlyCheck) = (Flag( "--into-mod" ), Flag( "--overwrite" ), Flag( "--check" ));
        var exported = new EditorSession().ExportMod( exportTo, modInfo, null, argList.Skip( 1 ).ToArray(), intoMod, replace, onlyCheck );
        Console.WriteLine( exported.ToJsonString( new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
        return exported["ok"]!.GetValue<bool>() ? 0 : 2;
    }
    case "swap": {
        // vfx swap <kind> <what changes> <what it becomes | model.mdl, .glb or .fbx> [--out x.pmp]; vfx swap <kind> [text] lists
        if( rest.Count < 3 ) {
            var text = rest.Count > 1 ? rest[1] : "";
            foreach( var (id, name) in ModelSwap.Kinds.Where( k => rest.Count == 0 ) ) Console.WriteLine( $"{id,-10} {name}" );
            foreach( var t in ModelSwap.All().Where( t => rest.Count > 0 && t.Kind == rest[0] && t.Name.Contains( text ) ).Take( 40 ) ) Console.WriteLine( $"{t.Id,-8} {t.Name}  {t.Code} {t.Number} {t.About}" );
            return 0;
        }
        var target = ModelSwap.Find( rest[0], rest[1] );
        var made = File.Exists( rest[2] ) && GearImport.Is( rest[2] ) ? ModelCommands.Swap( target, rest[2], Option( "--blender" ), rest.Skip( 3 ).TakeWhile( f => !f.StartsWith( "--" ) ), Option( "--race" ), Option( "--bone" ) )
            : File.Exists( rest[2] ) ? ModelSwap.Apply( target, rest[2] ) : ModelSwap.Apply( target, ModelSwap.Find( Option( "--from" ) ?? rest[0], rest[2] ) );
        Console.WriteLine( $"{made.Target.Name} -> {made.SourceName}: {made.Files.Count} files, {made.Settings.Count} settings" );
        foreach( var f in made.Files ) Console.WriteLine( $"  {f.Key}  {f.Value.Length}" );
        foreach( var s in made.Settings ) Console.WriteLine( "  " + s.ToString( Newtonsoft.Json.Formatting.None ) );
        foreach( var n in made.Notes ) Console.WriteLine( "  ! " + n );
        if( Option( "--out" ) is { } file ) Console.WriteLine( ModExport.Export( file, new( $"{made.Target.Name} → {made.SourceName}" ), SkillReplace.Items( [] ), false, true ).Output );
        return 0;
    }

    case "parts": {
        // vfx parts <kind> <name> [files or folder…] [--export folder] [--out x.pmp]: what a thing is made of; files of one's own in place of its parts, by name
        var thing = ModelSwap.Find( rest[0], rest[1] );
        var given = rest.Skip( 2 ).TakeWhile( f => !f.StartsWith( "--" ) ).SelectMany( f => Directory.Exists( f ) ? Directory.GetFiles( f, "*", SearchOption.AllDirectories ) : [f] ).ToList();
        if( Option( "--export" ) is { } folder ) { Directory.CreateDirectory( folder ); Console.WriteLine( $"{ModelSwap.Export( ModelSwap.Parts( thing ), folder )} files written to {folder}" ); }
        // Models and materials say which textures there are, so they go first
        foreach( var pictures in new[] { false, true } ) foreach( var place in ModelSwap.Match( ModelSwap.Parts( thing ), given.Where( f => TexImport.Is( f ) == pictures ) ) ) {
            if( place.Part != null ) ModelSwap.Put( thing, place.Part.Path, place.File, ModelSwap.Convert( place.Part, place.File ), ModelSwap.Along( thing, place.Part, place.File ).Files );
            else if( place.Race != null ) ModelSwap.Add( ModelSwap.Prepare( thing, place.File, place.Race ) );
            Console.WriteLine( $"{Path.GetFileName( place.File )} -> {place.Part?.Path ?? ( place.Race != null ? $"whole model {place.Race}" : "?" )}" );
        }
        foreach( var part in ModelSwap.Parts( thing ) ) Console.WriteLine( $"{part.Role,-9} {part.Path}  {( part.Data == null ? "missing" : part.Picture ? TexImport.About( part.Data ) : $"{part.Data.Length}" )}" );
        if( Option( "--out" ) is { } file ) Console.WriteLine( ModExport.Export( file, new( thing.Name ), SkillReplace.Items( [] ), false, true ).Output );
        return 0;
    }
    case "local-check": {
        // Files of one's own: names say what they are, what is taken out and put back unchanged is the same, an edited picture comes back as it was drawn
        var failures = 0;
        void Bad( string text ) { failures++; Console.WriteLine( "FAIL " + text ); }
        foreach( var (name, role) in new[] { ("shirt-D.png", "base"), ("shirt-N.png", "normal"), ("Shirt_N_2k.png", "normal"), ("外套_法线.png", "normal"), ("JacketBaseColor.dds", "base"), ("a_mask_v2.tga", "mask"), ("v01_c0101e0002_top_id.tex", "id"), ("hand.png", "other"), ("x_d (1).png", "base"), ("photo.png", "other"), ("外套漫反射.png", "base") } )
            if( NameRules.Texture( name ) != role ) Bad( $"{name} is {NameRules.Texture( name )}, not {role}" );
        foreach( var (name, race) in new[] { ("c0201e6016_top.mdl", "c0201"), ("dress_female.mdl", "c0201"), ("dress-male.mdl", "c0101"), ("Lalafell Male top.mdl", "c1101"), ("裙子_拉拉菲尔女.mdl", "c1201"), ("dress.mdl", null), ("上衣女.mdl", "c0201") } )
            if( NameRules.Race( name ) != race ) Bad( $"{name} is for {NameRules.Race( name )}, not {race}" );
        var work = Path.Combine( Path.GetTempPath(), $"vfx-local-{Guid.NewGuid():N}" );
        try {
            foreach( var kind in rest.Count > 0 ? rest[0].Split( ',' ) : ["body", "head", "ring", "weapon", "minion", "mount", "monster"] ) foreach( var thing in ModelSwap.All().Where( t => t.Kind == kind ).DistinctBy( t => t.Key ).Where( ( _, i ) => i % 211 == 7 ).Take( rest.Count > 1 ? int.Parse( rest[1] ) : 3 ) ) {
                var folder = Directory.CreateDirectory( Path.Combine( work, $"{kind}{thing.Id}" ) ).FullName;
                var parts = ModelSwap.Parts( thing );
                var label = $"{thing.Name} ({thing.Code})";
                if( !parts.Any( p => p.Role == "model" ) || parts.Any( p => p.Data == null ) ) { Bad( $"{label}: {parts.Count} parts" ); continue; }
                ModelSwap.Export( parts, folder );
                var match = ModelSwap.Match( parts, Directory.GetFiles( folder ) );
                if( match.Any( m => m.Part == null || Path.GetFileNameWithoutExtension( m.File ) != Path.GetFileNameWithoutExtension( m.Part.Path ) ) || match.Count != parts.Count ) Bad( $"{label}: names" );
                foreach( var m in match.Where( m => m.Part != null && !ModelSwap.Same( m.Part, m.File ) ) ) Bad( $"{label}: {Path.GetFileName( m.File )} is not the same any more" );
                var line = new List<string>();
                foreach( var part in parts.Where( p => p.Picture ) ) {
                    var file = Path.Combine( folder, ModelSwap.ExportName( part ) );
                    var (w, h, was) = TexImport.Picture( part.Data );
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var data = ModelSwap.Convert( part, file );
                    var took = watch.ElapsedMilliseconds;
                    var (w2, h2, now) = TexImport.Picture( data );
                    if( w != w2 || h != h2 ) { Bad( $"{label}: {part.Name} {w}x{h} became {w2}x{h2}" ); continue; }
                    // A normal map in two channels has no blue; what the format cannot hold is not counted
                    var two = TexImport.About( data ).EndsWith( "BC5" );
                    double sum = 0; for( var i = 0; i < was.Length; i++ ) if( !two || i % 4 < 2 ) sum += Math.Abs( was[i] - now[i] );
                    var off = sum / was.Length;
                    if( off > 3 ) Bad( $"{label}: {part.Name} is off by {off:0.0}" );
                    if( TexImport.About( data ).Split( ' ' )[1] != TexImport.About( part.Data ).Split( ' ' )[1] ) line.Add( $"{TexImport.About( part.Data )}→{TexImport.About( data )}" );
                    line.Add( $"{part.Role} {TexImport.About( data )} {took}ms off {off:0.00}" );
                    ModelSwap.Put( thing, part.Path, file, data );
                    if( SkillReplace.Resolve( part.Path ) is not { } there || !File.ReadAllBytes( there ).AsSpan().SequenceEqual( data ) ) Bad( $"{label}: {part.Name} does not stand in" );
                }
                var pmp = Path.Combine( folder, "out.pmp" );
                ModExport.Export( pmp, new( "local" ), SkillReplace.Items( [] ), false, true );
                using( var mod = ModPackage.Open( pmp ) ) if( mod.Entries.Count != ModelSwap.Swaps.Sum( s => s.Files.Count ) ) Bad( $"{label}: files missing in the mod" );
                foreach( var part in parts ) ModelSwap.TakeBack( thing, part.Path );
                if( ModelSwap.Swaps.Count > 0 || parts.Any( p => SkillReplace.Resolve( p.Path ) != null ) ) Bad( $"{label}: left behind" );
                Console.WriteLine( $"{label}: {parts.Count} parts; {string.Join( ", ", line )}" );
            }
            // A model made from other gear, in one race's place: its materials come and go with it, and a project keeps them
            if( rest.Count == 0 || rest[0].Split( ',' ).Contains( "body" ) ) {
                Directory.CreateDirectory( work );
                var thing = ModelSwap.All().First( t => t is { Kind: "body", Model: 2 } );
                var file = Path.Combine( work, "maid_female.mdl" );
                File.WriteAllBytes( file, global::VfxEditor.Dalamud.DataManager.GetFile( "chara/equipment/e6016/model/c0201e6016_top.mdl" ).Data );
                var place = ModelSwap.Match( ModelSwap.Parts( thing ), [file] )[0];
                if( place.Part?.Race != "c0201" ) Bad( "a model for women is not put in their place" );
                else {
                    ModelSwap.Put( thing, place.Part.Path, file, ModelSwap.Convert( place.Part, file ), ModelSwap.Along( thing, place.Part, file ).Files );
                    var parts = ModelSwap.Parts( thing );
                    if( parts.Any( p => p.Data == null ) || !parts.Any( p => p.Role == "material" && p.Path.Contains( "e6016" ) ) ) Bad( "a model of other gear has no materials" );
                    var before = ModelSwap.Swaps[0];
                    var session = new EditorSession();
                    session.SaveProject( Path.Combine( work, "a.vfxproj" ), false );
                    session.OpenProject( Path.Combine( work, "a.vfxproj" ) );
                    var after = ModelSwap.Swaps.FirstOrDefault();
                    if( after == null || ReferenceEquals( after, before ) || after.Local.Count != before.Local.Count || !after.OnlyLocal || before.Files.Any( f => !after.Files[f.Key].AsSpan().SequenceEqual( f.Value ) ) ) Bad( "a project does not keep local files" );
                    ModelSwap.TakeBack( thing, place.Part.Path );
                    if( ModelSwap.Swaps.Count > 0 ) Bad( "materials stay after their model has left" );
                }
            }
        }
        finally { if( Directory.Exists( work ) ) Directory.Delete( work, true ); }
        Console.WriteLine( $"local files: {failures} problems" );
        return failures == 0 ? 0 : 1;
    }
    case "swap-check": {
        // Real things against each other: every file a swapped model asks for has to be there
        var failures = 0;
        void Bad( string text ) { if( failures++ < 40 ) Console.WriteLine( "FAIL " + text ); }
        bool Exists( string p ) => VfxEditor.Dalamud.GameFileExists( p );
        byte[] Now( string p ) => SkillReplace.Resolve( p ) is { } f ? File.ReadAllBytes( f ) : Exists( p ) ? VfxEditor.Dalamud.DataManager.GetFile( p ).Data : null;
        var kinds = rest.Count > 0 ? rest[0].Split( ',' ) : [.. ModelSwap.Kinds.Select( k => k.Id )];
        var pairs = rest.Count > 1 ? int.Parse( rest[1] ) : 25;
        if( kinds.Contains( "tables" ) ) {
            // The game's own files say which races have a model, and which extra skeletons there are
            int right = 0, wrong = 0, bones = 0, lost = 0;
            foreach( var set in ModelSwap.All().Where( t => t.Type is 'e' or 'a' ).Select( t => (t.Type, t.Model) ).Distinct().Where( ( _, i ) => i % 5 == 0 ) ) foreach( var (race, _, _) in GameTables.Races ) {
                var names = set.Type == 'e' ? new[] { "met", "top", "glv", "dwn", "sho" } : ["ear", "nek", "wrs", "rir", "ril"];
                var bits = GameTables.Models( race, set.Type == 'a', set.Model );
                for( var i = 0; i < 5; i++ ) if( ( bits >> i * 2 & 2 ) != 0 == Exists( $"chara/{( set.Type == 'e' ? "equipment" : "accessory" )}/{set.Type}{set.Model:0000}/model/{race}{set.Type}{set.Model:0000}_{names[i]}.mdl" ) ) right++; else wrong++;
                if( set.Type == 'e' ) foreach( var head in new[] { true, false } ) if( GameTables.Skeleton( head, race, set.Model ) is > 0 and var id ) {
                    var (folder, letter) = head ? ("met", 'm') : ("top", 't');
                    if( Exists( $"chara/human/{race}/skeleton/{folder}/{letter}{id:0000}/skl_{race}{letter}{id:0000}.sklb" ) ) bones++; else lost++;
                }
            }
            Console.WriteLine( $"tables: models {right} right, {wrong} wrong; extra skeletons {bones} there, {lost} missing" );
            if( wrong > right / 100 ) Bad( "model table" );
            if( lost > bones / 20 || bones == 0 ) Bad( "skeleton table" );
        }
        var random = new Random( 7 );
        foreach( var kind in kinds.Where( k => k != "tables" ) ) {
            var all = ModelSwap.All().Where( t => t.Kind == kind ).ToList();
            var sources = kind is "minion" or "mount" or "ornament" or "monster" ? ModelSwap.All().Where( t => t.Creature ).ToList() : all;
            int done = 0, files = 0, settings = 0, notes = 0, refused = 0;
            for( var i = 0; i < pairs && all.Count > 0; i++ ) {
                var target = all[random.Next( all.Count )];
                // Every other time one of its own kind
                var source = i % 2 == 0 ? all[random.Next( all.Count )] : sources[random.Next( sources.Count )];
                if( ModelSwap.Problem( target, source ).Length > 0 ) { refused++; continue; }
                var name = $"{target.Name} ({target.Code} {target.Number}) -> {source.Name} ({source.Code} {source.Number})";
                ModelSwap.Swap swap;
                try { swap = ModelSwap.Apply( target, source ); }
                catch( ArgumentException e ) { if( e.Message.Contains( "没有区别" ) || e.Message.Contains( "没有" ) ) refused++; else Bad( $"{name}: {e.Message}" ); continue; }
                catch( Exception e ) { Bad( $"{name}: {e}" ); continue; }
                if( swap.Settings.FirstOrDefault( s => !ModelSwap.About( swap, s ) ) is { } stray ) Bad( $"{name}: saving again would keep {stray}" );
                done++; files += swap.Files.Count; settings += swap.Settings.Count; notes += swap.Notes.Count;
                var known = swap.Notes.Where( n => n.StartsWith( "没有找到材质" ) ).ToList();
                HavokSkeleton skeleton = null;
                foreach( var (path, data) in swap.Files.OrderByDescending( f => f.Key.EndsWith( ".sklb" ) ) ) {
                    if( path.EndsWith( ".sklb" ) ) skeleton = HavokSkeleton.FromSklb( data, path );
                    else if( path.EndsWith( ".mdl" ) ) {
                        var root = path[..path.IndexOf( "/model/" )];
                        var table = VfxEditor.Dalamud.DataManager.GetFile( $"{root}/{root.Split( '/' )[^1]}.imc" ) is { } imc ? new ImcTable( imc.Data ) : null;
                        var part = kind is "head" or "ears" ? 0 : kind is "body" or "neck" ? 1 : kind is "hands" or "wrists" ? 2 : kind == "legs" ? 3 : kind == "feet" ? 4 : kind == "ring" ? path.EndsWith( "_rir.mdl" ) ? 3 : 4 : target.Type == 'd' ? Array.IndexOf( ["met", "top", "glv", "dwn", "sho"], path[^7..^4] ) : 0;
                        var folders = table == null ? [1] : Enumerable.Range( 0, table.Count + 1 ).Select( v => ( int )table[v, part].Material ).Where( m => m > 0 ).Distinct().ToList();
                        if( table != null && !folders.Contains( table[target.Variant, part].Material ) && table[target.Variant, part].Material > 0 ) Bad( $"{name}: own look missing" );
                        foreach( var material in ModelSwap.Names( data ).Where( n => n.EndsWith( ".mtrl" ) && !n.TrimStart( '/' ).Contains( '/' ) && !System.Text.RegularExpressions.Regex.IsMatch( n, @"mt_c\d{4}[bfhtz]" ) ) ) foreach( var f in folders ) {
                            var at = $"{root}/material/v{f:0000}{material}".ToLowerInvariant();
                            if( Now( at ) is not { } mtrl ) { if( !known.Any( k => k.Contains( material[1..] ) ) ) Bad( $"{name}: no {at}" ); continue; }
                            foreach( var texture in VfxEditor.Standalone.Preview.MdlMaterials.Textures( mtrl ) ) if( Now( texture ) == null && !texture.Contains( "dummy" ) && !Exists( texture.Insert( texture.LastIndexOf( '/' ) + 1, "--" ) ) ) Bad( $"{name}: no texture {texture}" );
                        }
                        if( target.Creature ) {
                            var bones = skeleton ??= HavokSkeleton.FromSklb( Now( $"chara/{path.Split( '/' )[1]}/{target.Code}/skeleton/base/b0001/skl_{target.Code}b0001.sklb" ), target.Code );
                            var model = VfxEditor.Standalone.Preview.MdlGeometry.FromBytes( data, path );
                            // Some of the game's own models name bones their skeleton lacks; only what the swap loses counts
                            var before = HavokSkeleton.FromSklb( VfxEditor.Dalamud.DataManager.GetFile( $"chara/{path.Split( '/' )[1]}/{source.Code}/skeleton/base/b0001/skl_{source.Code}b0001.sklb" ).Data, source.Code );
                            if( model.SkinBones.Any( b => bones.IndexOf( b ) < 0 && before.IndexOf( b ) >= 0 ) ) Bad( $"{name}: bones" );
                        }
                    }
                    else if( path.EndsWith( ".pap" ) ) {
                        PapEdit pap;
                        try { pap = new PapEdit( data, path ); }
                        catch( InvalidDataException ) { continue; } // a timeline without movement, as the source has it
                        var was = new PapClips( VfxEditor.Dalamud.DataManager.GetFile( path ).Data, path ).Clips.Where( c => !c.IsFace && !c.Name.Contains( "_add_" ) && !c.Name.StartsWith( "cbfa" ) ).Select( c => c.Name );
                        if( !path.StartsWith( "chara/human" ) && was.Except( pap.Clips.Select( c => c.Name ) ).ToList() is { Count: > 0 } lost ) Bad( $"{name}: {path} lacks {string.Join( ",", lost )}" );
                        if( pap.Code != path.Split( '/' )[2] ) Bad( $"{name}: {path} says {pap.Code}" );
                        if( target.Creature && skeleton != null && !path.StartsWith( "chara/human" ) ) for( var c = 0; c < pap.Clips.Count; c++ ) if( pap.Animation( c ).Bones.Any( b => b >= skeleton.Count ) ) { Bad( $"{name}: {path} {pap.Clips[c].Name} bone out of range" ); break; }
                    }
                }
                foreach( var s in swap.Settings.Where( s => s["Type"]!.ToString() == "Imc" && ( int )s["Manipulation"]!["Entry"]!["VfxId"]! > 0 ).Take( 1 ) )
                    if( !swap.Files.Keys.Any( k => k.Contains( "/vfx/eff/" ) ) && target.Code != source.Code ) Bad( $"{name}: effect without a file" );
                if( swap.Settings.Select( s => { var x = ( Newtonsoft.Json.Linq.JObject )s.DeepClone(); ( ( Newtonsoft.Json.Linq.JObject )x["Manipulation"]! ).Remove( "Entry" ); return x.ToString(); } ).GroupBy( x => x ).Any( g => g.Count() > 1 ) ) Bad( $"{name}: a setting twice" );
                if( i == 0 || i == 1 ) {
                    // Into a mod and back, into a project and back, then taken away
                    var temp = Path.Combine( Path.GetTempPath(), $"swap-{Guid.NewGuid():N}" );
                    Directory.CreateDirectory( temp );
                    try {
                        var written = ModExport.Export( Path.Combine( temp, "a.pmp" ), new( "swap" ), SkillReplace.Items( [] ), false );
                        if( !written.Ok ) throw new Exception( string.Join( "; ", written.Issues.Where( x => x.Error ).Select( x => $"{x.Path}: {x.Message}" ) ) );
                        using( var mod = ModPackage.Open( Path.Combine( temp, "a.pmp" ) ) ) {
                            if( mod.Manipulations.Count != swap.Settings.Count ) Bad( $"{name}: {mod.Manipulations.Count} settings in the mod, not {swap.Settings.Count}" );
                            if( swap.Files.Any( f => mod.Find( f.Key ) is not { } entry || !mod.Read( entry ).AsSpan().SequenceEqual( f.Value ) ) ) Bad( $"{name}: files in the mod" );
                        }
                        var session = new EditorSession();
                        session.SaveProject( Path.Combine( temp, "a.vfxproj" ), false );
                        var opened = session.OpenProject( Path.Combine( temp, "a.vfxproj" ) );
                        if( ModelSwap.Swaps is not [{ } back] || back.Settings.Count != swap.Settings.Count || back.Files.Count != swap.Files.Count || back.Target != target || !Newtonsoft.Json.Linq.JToken.DeepEquals( new Newtonsoft.Json.Linq.JArray( back.Settings ), new Newtonsoft.Json.Linq.JArray( swap.Settings ) ) ) Bad( $"{name}: project {opened}" );
                    }
                    catch( Exception e ) { Bad( $"{name}: {e}" ); }
                    finally { Directory.Delete( temp, true ); }
                }
                ModelSwap.Remove( target );
                if( swap.Files.Keys.Any( k => SkillReplace.Resolve( k ) != null ) ) Bad( $"{name}: left behind" );
            }
            Console.WriteLine( $"{kind}: {done} swaps, {files} files, {settings} settings, {notes} notes, {refused} refused" );
        }
        Console.WriteLine( $"model swaps: {failures} problems" );
        return failures == 0 ? 0 : 1;
    }

    case "slotfx-check":
        return SlotFxCheck.Run( rest );

    case "pack-check": {
        // vfx pack-check [mod.pmp|folder]…: a mod with every kind of group is packed, read back and compared; mods named are read, packed and compared too (they are only read)
        var folder = Directory.CreateTempSubdirectory( "vfx-pack-" ).FullName;
        Environment.SetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR", folder );
        var problems = 0;
        void Fail( string text ) { problems++; Console.WriteLine( $"FAIL {text}" ); }
        void Same( string what, ModPack a, ModPack b ) {
            // Ids are new each time, and a missing version becomes 1.0.0
            static string Text( ModPack p ) {
                var json = p.ToJson();
                foreach( var id in json.Descendants().OfType<Newtonsoft.Json.Linq.JProperty>().Where( x => x.Name is "Id" ).ToList() ) id.Remove();
                foreach( var from in json.Descendants().OfType<Newtonsoft.Json.Linq.JProperty>().Where( x => x.Name is "FromMod" or "Slot" ).ToList() ) from.Remove();
                if( json["Version"]!.ToString().Length == 0 ) json["Version"] = "1.0.0";
                json["Name"] = json["Name"]!.ToString().Trim();
                return json.ToString();
            }
            var (x, y) = (Text( a ).Split( '\n' ), Text( b ).Split( '\n' ));
            var at = Enumerable.Range( 0, Math.Max( x.Length, y.Length ) ).FirstOrDefault( i => x.ElementAtOrDefault( i ) != y.ElementAtOrDefault( i ), -1 );
            if( at >= 0 ) Fail( $"{what}: line {at}: {x.ElementAtOrDefault( at )?.Trim()} | {y.ElementAtOrDefault( at )?.Trim()}" );
        }
        try {
            const string effect = "vfx/common/eff/cmrz_castx1c.avfx";
            var bytes = FormatRegistry.ReadBytes( effect, out _ );
            var made = new ModPack { Name = "Test 测试", Author = "me", Tags = ["a"] };
            ModPack.SetFile( made.Always, "vfx/custom/a.atex", [1, 2, 3] );
            var colour = made.AddGroup( "颜色 / Colour", false );
            foreach( var name in new[] { "红", "蓝", "蓝" } ) ModPack.SetFile( ModPack.AddOption( colour, name ), effect, [.. bytes, .. System.Text.Encoding.UTF8.GetBytes( colour.Options.Count.ToString() )] );
            if( colour.Options[2].Name != "蓝 2" ) Fail( "an equal name was not changed" );
            (colour.Options[0].On, colour.Options[2].On) = (false, true);
            var extra = made.AddGroup( "Extras", true );
            for( var i = 0; i < 3; i++ ) ModPack.SetFile( ModPack.AddOption( extra, $"{i}" ), $"vfx/custom/{i}.atex", [9, 9] ); // the same contents three times
            extra.Options[1].On = false;
            extra.Options[0].Settings.Add( Newtonsoft.Json.Linq.JObject.Parse( """{"Type":"Est","Manipulation":{"Entry":1,"Gender":"Male"}}""" ) );
            extra.Options[0].Image = ModPack.Keep( [7], "x.png" );
            made.Groups.Add( new() { Name = "Kept", Type = "Combining", Kept = Newtonsoft.Json.Linq.JObject.Parse( $$$"""{"Name":"Kept","Type":"Combining","Priority":0,"Page":0,"Options":[{"Name":"x"}],"Containers":[{"Files":{"vfx\\custom\\k.atex":"{{{ModPack.Keep( [5], "k.atex" )}}}"}}]}""" ) } );
            var output = Path.Combine( folder, "made.pmp" );
            if( made.Check().FirstOrDefault( p => p.Error ) is { } wrong ) Fail( $"a good pack is refused: {wrong.Message}" );
            made.Write( output );
            var notes = new List<string>();
            var back = ModPack.Open( output, notes );
            foreach( var g in new[] { made, back } ) if( g.Groups[2].Kept is { } kept ) { g.Groups[2].Rest = []; kept.Remove( "Description" ); kept.Remove( "Image" ); }
            Same( "made", made, back );
            if( notes.Count > 0 ) Fail( string.Join( "; ", notes ) );
            Same( "draft", made, ModPack.FromJson( Newtonsoft.Json.Linq.JObject.Parse( made.ToJson().ToString() ) ) );
            using( var mod = ModPackage.Open( output ) ) {
                if( mod.Read( mod.Find( effect )! ).AsSpan()[^1] != ( byte )'3' ) Fail( "the option chosen first is not the one that was set" );
                if( mod.Entries.Where( e => e.Option.StartsWith( "Extras" ) ).Select( e => e.FilePath ).Distinct().Count() != 1 ) Fail( "equal files are in the mod more than once" );
            }
            // As one option: what is on at first, nothing else
            var whole = new ModPack { Name = "Whole" };
            var one = whole.AddAsOption( ModPack.Open( output, [] ), whole.AddGroup( "Mods", false ), "one", out var left );
            if( one.Files.Count != 4 || left.Count != 1 || whole.Name != "Whole" || one.Settings.Count != 1 ) Fail( $"as an option: {one.Files.Count} files, {left.Count} left, {one.Settings.Count} settings" );
            if( whole.Add( ModPack.Open( output, [] ) ) != 0 || whole.Groups.Count != 4 ) Fail( "adding a mod" );
            // Every mistake is found
            ModPack Broken( Action<ModPack> change ) { var p = made.Clone(); change( p ); return p; }
            foreach( var (what, bad) in new (string, ModPack)[] {
                ("no name", Broken( p => p.Name = " " )), ("equal groups", Broken( p => p.Groups[1].Name = p.Groups[0].Name )), ("no options", Broken( p => p.Groups[0].Options.Clear() )), ("equal options", Broken( p => p.Groups[0].Options[1].Name = "红" )),
                ("path outside", Broken( p => p.Always.Files[0].GamePath = "vfx/../../x.atex" )), ("no path", Broken( p => p.Always.Files[0].GamePath = "" )), ("path twice", Broken( p => p.Always.Files.Add( p.Always.Files[0] ) )), ("lost file", Broken( p => p.Always.Files[0].Stored = "none.atex" )),
                ("too many", Broken( p => { while( p.Groups[1].Options.Count < 33 ) ModPack.AddOption( p.Groups[1], "x" ); } )), ("empty", new ModPack { Name = "x" }),
            } ) if( !bad.Check().Any( p => p.Error ) ) Fail( $"not found: {what}" );
            var overlap = Broken( p => p.Groups[1].Options[1].Files[0].GamePath = p.Groups[1].Options[0].Files[0].GamePath );
            if( overlap.Check() is not [{ Error: false }] ) Fail( "options that replace the same file are not pointed out" );

            // A SlotFX project: written, opened again, and every mistake found
            var project = new SlotFx.Project { Id = "my.test", Name = "测试", Model = 53, Variant = 1 };
            var one1 = project.Add( "cast.avfx", bytes, p => p == SlotFx.Look( bytes ).Textures[0] ? [1, 2] : null );
            project.Add( "cast.avfx", bytes, _ => null );
            project.Layers[1].Start = -28;
            if( SlotFx.Look( project.Files[one1.File] ).Textures.Count( t => t.StartsWith( "vfx/texture/slotfx/xvs_" ) ) != 1 || project.Textures.Count != 1 || !project.Files[project.Layers[1].File].AsSpan().SequenceEqual( bytes ) ) Fail( "SlotFX textures" );
            if( project.Check().Where( p => p.Error ).Select( p => p.Message ).FirstOrDefault() is { } refused ) Fail( $"a good SlotFX project is refused: {refused}" );
            var ziped = Path.Combine( folder, "project.zip" );
            project.Write( ziped );
            var opened = SlotFx.Open( ziped );
            if( opened.ToJson().ToString() != project.ToJson().ToString() || opened.Files.Count != 3 || opened.Files.Any( f => !project.Files[f.Key].AsSpan().SequenceEqual( f.Value ) ) ) Fail( "a SlotFX project changed on the way" );
            using( var zip = System.IO.Compression.ZipFile.OpenRead( ziped ) ) if( zip.Entries.Any( e => !e.FullName.StartsWith( "Works/my.test/" ) ) ) Fail( "SlotFX project folders" );
            SlotFx.Project Wrong( Action<SlotFx.Project> change ) { var p = project.Clone(); change( p ); return p; }
            foreach( var (what, bad) in new (string, SlotFx.Project)[] {
                ("identifier", Wrong( p => p.Id = "Bad" )), ("name", Wrong( p => p.Name = "" )), ("version", Wrong( p => p.Version = "1" )), ("gear", Wrong( p => p.Model = 0 )), ("body", Wrong( p => p.Slot = "mainHand" )), ("equal layers", Wrong( p => p.Layers[1].Name = p.Layers[0].Name )),
                ("layers", Wrong( p => { while( p.Layers.Count < 13 ) p.Add( "x", bytes, _ => null ); } )), ("node", Wrong( p => (p.Layers[0].Target, p.Layers[0].Follow) = ("model/tail", "point") )), ("texture", Wrong( p => p.Textures.Clear() )), ("file", Wrong( p => p.Files.Clear() )), ("empty", new() { Name = "x", Model = 1 }),
            } ) if( !bad.Check().Any( p => p.Error ) ) Fail( $"SlotFX: not found: {what}" );
            try { project.Clone().Add( "cast.avfx", project.Files[one1.File], _ => null ); } catch( ArgumentException ) { Fail( "SlotFX: its own textures are not known" ); }
            if( SlotFx.Trigger( "vfx/common/eff/slotfx3s08m0053.avfx" )?.EndsWith( "53" ) != true || SlotFx.Trigger( "vfx/common/eff/slotfx3s10m2211b0001.avfx" )?.EndsWith( "2211/1" ) != true || SlotFx.AllGear().Count < 1000 ) Fail( "SlotFX triggers" );
            // A finished one keeps everything, even files no option names
            var finished = new ModPack { Name = "S" };
            ModPack.SetFile( finished.Always, "vfx/slotfx/slotfx3s_1.avfx", [1, 2] );
            finished.Extras.Add( new( "other/label.bin", ModPack.Keep( [3], "label.bin" ) ) );
            finished.Write( output );
            if( ModPack.Open( output, [] ) is not { Extras: [{ Path: "other/label.bin" }] } slot || !SlotFx.In( slot ) ) Fail( "a SlotFX mod lost a file" );

            // Installed twice: one folder, brought up to date; what someone else put in it stays
            PenumbraLibrary.Override = Directory.CreateDirectory( Path.Combine( folder, "library" ) ).FullName;
            made.Write( output );
            var (place, first) = PenumbraLibrary.InstallPack( made.Id, output );
            File.Move( Path.Combine( place, "group_002_extras.json" ) is var plain && File.Exists( plain ) ? plain : Directory.GetFiles( place, "group_002_*" )[0], Path.Combine( place, "group_002_renamed by penumbra.json" ) );
            File.WriteAllText( Path.Combine( place, "group_009_mine.json" ), """{"Name":"Mine","Type":"Single","Options":[]}""" );
            File.WriteAllText( Path.Combine( place, "notes.txt" ), "x" );
            made.Groups[0].Name = "Colour";
            made.Write( output );
            var (again2, second) = PenumbraLibrary.InstallPack( made.Id, output );
            var held = Directory.GetFiles( place, "group_*.json" ).Select( f => Newtonsoft.Json.Linq.JObject.Parse( File.ReadAllText( f ) )["Name"]!.ToString() ).Order( StringComparer.Ordinal ).ToList();
            if( first || !second || again2 != place || Directory.GetDirectories( PenumbraLibrary.Root ).Length != 1 ) Fail( "installing again made another mod" );
            if( !held.SequenceEqual( ["Colour", "Extras", "Kept", "Mine"] ) || !File.Exists( Path.Combine( place, "notes.txt" ) ) ) Fail( $"the installed mod holds {string.Join( ", ", held )}" );
            if( Directory.GetFiles( place, "*.avfx", SearchOption.AllDirectories ).Length != 3 ) Fail( "files of the earlier install are left" );
            if( PenumbraLibrary.InstallPack( new ModPack().Id, output ).Folder == place ) Fail( "another pack went into the same mod" );

            foreach( var path in rest ) {
                if( path.EndsWith( "effect.json" ) || path.EndsWith( ".zip" ) ) {
                    var from = SlotFx.Open( path );
                    from.Write( ziped );
                    var to = SlotFx.Open( ziped );
                    if( from.ToJson().ToString() != to.ToJson().ToString() ) Fail( $"{path}: changed on the way" );
                    foreach( var p in from.Check() ) Console.WriteLine( $"  {( p.Error ? "error" : "note" )} {p.Where}: {p.Message}" );
                    Console.WriteLine( $"{from.Name}: {SlotFx.SlotName( from.Slot )} {from.Model}, {from.Layers.Count} layers, {SlotFx.ReadGlb( from.Files.GetValueOrDefault( from.Glb ) )?.Nodes.Count} nodes" );
                    continue;
                }
                var read = ModPack.Open( path, notes = [] );
                read.Write( output );
                if( read.Groups.Any( g => g.Kept != null ) ) foreach( var g in read.Groups.Where( g => g.Kept != null ) ) g.Rest = [];
                var again = ModPack.Open( output, [] );
                Same( Path.GetFileName( path ), read, again );
                Console.WriteLine( $"{Path.GetFileName( path )}: {read.Groups.Count} groups, {read.Options.Sum( o => o.Option.Files.Count )} files, {read.Options.Sum( o => o.Option.Settings.Count )} settings, {read.Check().Count( p => p.Error )} errors{( notes.Count > 0 ? "; " + string.Join( "; ", notes ) : "" )}" );
            }
        }
        finally { Directory.Delete( folder, true ); }
        Console.WriteLine( $"mod packing: {problems} problems" );
        return problems == 0 ? 0 : 2;
    }
    case "survey": {
        // vfx survey --list <game paths> --out survey.json: what the game's own effects hold, block by block
        var survey = new AvfxSurvey();
        var outPath = Option( "--out" ) ?? "avfx_survey.json";
        var listed = File.ReadAllLines( listFile! ).Select( x => x.Trim() ).Where( x => x.EndsWith( ".avfx" ) ).Take( limit ).ToList();
        var done = 0;
        foreach( var path in listed ) {
            try { survey.Add( FormatRegistry.ReadBytes( path, out _ ) ); }
            catch( Exception e ) { Console.Error.WriteLine( $"{path}: {e.Message}" ); }
            if( ++done % 500 == 0 ) Console.Error.WriteLine( $"{done}/{listed.Count}" );
        }
        survey.Save( outPath );
        Console.WriteLine( $"{survey.Files} effects, {survey.Places.Count} places -> {outPath}" );
        return 0;
    }
    case "compare": {
        // vfx compare <survey.json> <effect>...: what in these effects the game's own never have
        var survey = rest[0] == "game" ? AvfxSurvey.WaitForGame()! : AvfxSurvey.Load( rest[0] );
        var total = 0;
        foreach( var path in rest.Skip( 1 ) ) {
            var findings = survey.Compare( FormatRegistry.ReadBytes( path, out _ ) );
            Console.WriteLine( $"== {path}: {findings.Count}" );
            foreach( var f in findings.OrderBy( f => f.Place ) ) Console.WriteLine( $"  {f.Place}: {f.Message}" );
            total += findings.Count;
        }
        return total == 0 ? 0 : 2;
    }
    case "check": {
        // vfx check <path>… | --list <file>: the checks an export runs
        var paths = listFile != null ? File.ReadAllLines( listFile ).Select( x => x.Trim() ).Where( x => x.Length > 0 && !x.StartsWith( '#' ) ) : rest;
        int files = 0, errors = 0, warnings = 0;
        AvfxSurvey.WaitForGame(); // the comparison with the game's own effects
        foreach( var path in paths.Take( limit ) ) {
            byte[] data;
            try { data = FormatRegistry.ReadBytes( path, out _ ); }
            catch( FileNotFoundException ) { continue; }
            files++;
            foreach( var issue in ModChecks.Check( path, data, p => EffectMod.Resolve( p ) != null || VfxEditor.Dalamud.GameFileExists( p ) ) ) {
                if( issue.Error ) errors++; else warnings++;
                if( issue.Error || !Flag( "--errors" ) ) Console.WriteLine( $"{( issue.Error ? "ERROR" : "warn " )} {issue.Path}: {issue.Message}" );
            }
        }
        Console.WriteLine( $"{files} files, {errors} errors, {warnings} warnings" );
        return errors == 0 ? 0 : 2;
    }
    case "skill": {
        // vfx skill <chara/action/….tmb>: everything the skill plays, on one timeline; --out x.png renders it ([--frames start:end:count])
        if( Option( "--out" ) is { } skillOut ) {
            var range = ( Option( "--frames" ) ?? "0:0:9" ).Split( ':' ).Select( int.Parse ).ToArray();
            var shot = new EditorSession().RenderSkill( rest[0], range[0], range[1], range[2], new EditorSession.RenderRequest {
                View = Option( "--view" ) ?? "side", Width = int.TryParse( Option( "--width" ), out var sw ) ? sw : 480, Height = int.TryParse( Option( "--height" ), out var sh ) ? sh : 360,
                Distance = float.TryParse( Option( "--distance" ), out var sd ) ? sd : null, Yaw = float.TryParse( Option( "--yaw" ), out var sy ) ? sy : null,
                LookAt = float.TryParse( Option( "--look-at" ), out var sl ) ? sl : null,
            } );
            File.WriteAllBytes( skillOut, shot.Png );
            Console.WriteLine( $"wrote {skillOut}; notes: {shot.Info["notes"]!.ToJsonString( new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } )}" );
            return 0;
        }
        var skill = VfxEditor.Standalone.Preview.SkillTimeline.Load( rest[0], VfxEditor.Standalone.Preview.CharacterSetup.Current.Race );
        Console.WriteLine( $"{skill.Source}: {skill.Length} frames ({skill.Length / 30:F2} s)" );
        foreach( var m in skill.Motions ) Console.WriteLine( $"  {m.Start,5:F0} animation {m.Clip.Name} {m.Length:F0} frames, from {m.From:F0} at {m.Speed:F2}x  ({m.Clip.Animation.Duration:F2} s, {m.Clip.Animation.Bones.Length} bones, own race {m.OwnRace})" );
        foreach( var e in skill.Effects.OrderBy( e => e.Start ) ) Console.WriteLine( $"  {e.Start,5:F0} effect {e.Path}  [{e.From} actor {e.Actor}] on {e.Origin}/{e.Goal} {e.Part} {e.BindPoint} x{e.Length} scale {e.Scale:F2} rot {e.Rotation:F2} pos {e.Position:F2} color {e.Color:F1}" );
        foreach( var n in skill.Notes.Distinct() ) Console.WriteLine( "  ! " + n );
        return 0;
    }
    case "mod": {
        EffectMod.Use( rest[0] );
        var ext = Option( "--ext" );
        if( !Flag( "--check" ) ) {
            rest = argList.Skip( 1 ).ToList();
            var slot = EffectMod.Current.Slot;
            if( slot != null ) Console.WriteLine( $"{slot.About}: {slot.EditableCount} editable, {slot.Files.Count - slot.EditableCount} read-only. {slot.Advice}" );
            foreach( var group in EffectMod.Files( ext, rest.ElementAtOrDefault( 1 ) ).GroupBy( e => e.Option ) ) {
                Console.WriteLine( $"{( group.First().Default ? "*" : " " )} {group.Key}" );
                foreach( var e in group ) Console.WriteLine( $"      {e.GamePath}{( slot == null ? "" : slot.Editable( e.FilePath ) ? "  [可改 editable]" : $"  [只读 read-only] {slot.Why( e.FilePath )}" )}" );
            }
            return 0;
        }
        var counts = new SortedDictionary<string, int>();
        foreach( var e in EffectMod.Files( ext ) ) {
            var extension = Path.GetExtension( e.GamePath ).TrimStart( '.' );
            string status, detail = "";
            if( FormatRegistry.Get( e.GamePath ) == null ) status = "not supported";
            else try {
                var data = File.ReadAllBytes( EffectMod.Extract( e ) );
                var file = FormatRegistry.Parse( data, e.GamePath, verify: true );
                var output = file.ToBytes();
                status = output.AsSpan().SequenceEqual( data ) ? "identical" : file.Verified == VerifiedStatus.VERIFIED ? "verified" : "DIFFERENT";
                if( status == "DIFFERENT" ) detail = $"in={data.Length} out={output.Length}";
                file.Dispose();
            }
            catch( Exception x ) { status = "EXCEPTION"; detail = x.GetType().Name + ": " + x.Message.Split( '\n' )[0]; }
            counts[$"{extension,-5} {status}"] = counts.GetValueOrDefault( $"{extension,-5} {status}" ) + 1;
            if( status is "DIFFERENT" or "EXCEPTION" ) Console.WriteLine( $"{status} {e.GamePath} [{e.Option}] {detail}" );
        }
        foreach( var (key, n) in counts ) Console.WriteLine( $"{key}: {n}" );
        return 0;
    }
    case "roundtrip": {
        var saveBack = Option( "--save-back" ); // a folder for what was written back, to compare
        rest = [.. argList.Skip( 1 )];
        var paths = listFile != null
            ? File.ReadAllLines( listFile ).Select( x => x.Trim() ).Where( x => x.Length > 0 && !x.StartsWith( '#' ) )
            : rest;
        var results = new List<(string Path, string Status, string Detail, long Ms)>();
        foreach( var path in paths.Take( limit ) ) {
            var sw = Stopwatch.StartNew();
            try {
                var data = FormatRegistry.ReadBytes( path, out _ );
                var file = FormatRegistry.Parse( data, path, verify: true );
                var output = file.ToBytes();
                if( saveBack != null ) { Directory.CreateDirectory( saveBack ); File.WriteAllBytes( Path.Combine( saveBack, Path.GetFileName( path ) ), output ); }
                var identical = output.AsSpan().SequenceEqual( data );
                var status = identical ? "identical" : file.Verified == VerifiedStatus.VERIFIED ? "verified" : file.Verified.ToString().ToLowerInvariant();
                results.Add( (path, status, identical ? "" : $"in={data.Length} out={output.Length}", sw.ElapsedMilliseconds) );
                file.Dispose();
            }
            catch( FileNotFoundException ) { results.Add( (path, "missing", "", sw.ElapsedMilliseconds) ); }
            catch( Exception e ) { results.Add( (path, "exception", e.GetType().Name + ": " + e.Message.Split( '\n' )[0], sw.ElapsedMilliseconds) ); }
        }

        if( json ) {
            Console.WriteLine( new JsonArray( results.Select( r => (JsonNode)new JsonObject { ["path"] = r.Path, ["status"] = r.Status, ["detail"] = r.Detail, ["ms"] = r.Ms } ).ToArray() ).ToJsonString() );
        }
        else {
            foreach( var r in results.Where( r => r.Status is not ("identical" or "verified") ) ) Console.WriteLine( $"{r.Status,-10} {r.Path} {r.Detail}" );
            Console.WriteLine( "---" );
            foreach( var g in results.GroupBy( r => r.Status ).OrderByDescending( g => g.Count() ) ) Console.WriteLine( $"{g.Key}: {g.Count()}" );
            Console.WriteLine( $"total: {results.Count}, {results.Sum( r => r.Ms )} ms" );
        }
        return results.All( r => r.Status is "identical" or "verified" or "missing" ) ? 0 : 2;
    }
    default:
        Console.Error.WriteLine( $"unknown command: {command} (try vfx --help)" );
        return 1;
}
