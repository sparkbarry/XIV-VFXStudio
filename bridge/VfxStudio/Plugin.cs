using System.Text.Json.Nodes;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace VfxStudio;

/// <summary>
/// Applies files from the standalone editor as a temporary Penumbra mod, plays effects (on the player's character, a target or
/// the ground), skills, animations and emotes, and reports which effects the game loads. /vfxstudio shows what it is doing.
/// </summary>
public sealed class Plugin : IDalamudPlugin {
    private const string Tag = "VFX Studio";
    private const int Priority = 9999; // over the installed mods
    private const string Command = "/vfxstudio";
    private static readonly string[] Followed = [".avfx", ".tmb", ".pap", ".scd"];

    internal sealed class Status {
        public DateTime LastRequest = DateTime.MinValue;
        public List<string> Files = [];
        public string Playing = "", Error = "";
        public JsonObject? LastPlay;
    }

    private readonly IDalamudPluginInterface dalamud;
    private readonly IFramework framework;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly AddTemporaryModAll addMod;
    private readonly RemoveTemporaryModAll removeMod;
    private readonly RedrawObject redraw;
    private readonly ApiVersion version;
    private readonly GetPlayerResourceTrees trees;
    private readonly Penumbra.Api.Helpers.EventSubscriber<nint, string, string> loaded;
    private readonly LinkedList<(string Path, string File, DateTime Time)> recent = [];
    private readonly BridgeServer server;
    private readonly WindowSystem windows = new( "VfxStudio" );
    private readonly StatusWindow window;
    internal readonly GamePlayer Player;
    private readonly BrioPose brio;
    internal readonly Status State = new();

    public Plugin( IDalamudPluginInterface dalamud, IFramework framework, ICommandManager commands, IPluginLog log, ISigScanner scanner, IGameInteropProvider interop, IObjectTable objects, IDataManager data, ITargetManager targets, IClientState client ) {
        this.dalamud = dalamud;
        this.framework = framework;
        this.commands = commands;
        this.log = log;
        addMod = new( dalamud );
        removeMod = new( dalamud );
        redraw = new( dalamud );
        version = new( dalamud );
        trees = new( dalamud );
        loaded = GameObjectResourcePathResolved.Subscriber( dalamud, OnLoaded );
        Player = new GamePlayer( scanner, interop, objects, targets, client, data, log );
        brio = new BrioPose( dalamud, targets, client );
        window = new StatusWindow( this );
        windows.AddWindow( window );
        dalamud.UiBuilder.Draw += windows.Draw;
        dalamud.UiBuilder.OpenMainUi += Toggle;
        commands.AddHandler( Command, new CommandInfo( ( _, _ ) => Toggle() ) { HelpMessage = "Shows what VFX Studio sent and plays / 显示 VFX Studio 发来的内容" } );
        framework.Update += OnUpdate;
        server = new BridgeServer( request => this.framework.RunOnFrameworkThread( () => Answer( request ) ) );
    }

    private void Toggle() => window.Toggle();

    private string EffectPlaying = "";

    private void OnUpdate( IFramework _ ) {
        if( Player.Stage.Playing == null ) return;
        try { Player.Follow(); }
        catch( Exception e ) { // once, not every frame
            Player.Stage.Stop();
            State.Error = e.Message;
            log.Warning( e, "The effect stopped" );
        }
        if( Player.Stage.Playing != null ) return;
        if( State.Playing == EffectPlaying ) State.Playing = ""; // an emote or a pose may have come after it
        if( Player.Stage.Ended.Length > 0 ) State.Error = Player.Stage.Ended;
    }

    private void OnLoaded( nint _, string gamePath, string file ) {
        if( !Followed.Contains( Path.GetExtension( gamePath ) ) ) return;
        lock( recent ) {
            for( var node = recent.First; node != null; node = node.Next ) if( node.Value.Path == gamePath ) { recent.Remove( node ); break; }
            recent.AddFirst( (gamePath, file, DateTime.UtcNow) );
            if( recent.Count > 200 ) recent.RemoveLast();
        }
    }

    /// <summary>Runs an action from the window, keeping what went wrong to show.</summary>
    internal void Try( Func<string> action ) {
        try {
            action();
            State.Error = "";
        }
        catch( Exception e ) {
            State.Error = e.Message;
            log.Warning( e, "VFX Studio" );
        }
    }

    private JsonObject Answer( JsonObject request ) {
        State.LastRequest = DateTime.Now;
        try {
            var reply = Handle( request );
            if( reply["playError"] == null ) State.Error = "";
            return reply;
        }
        catch( Exception e ) {
            State.Error = $"{request["command"]}: {e.Message}";
            log.Warning( e, $"Request {request["command"]} failed" );
            throw;
        }
    }

    private JsonObject Handle( JsonObject request ) {
        switch( request["command"]?.ToString() ) {
            case "status": {
                var (breaking, feature) = version.Invoke();
                return new JsonObject {
                    ["ok"] = true, ["penumbra"] = $"{breaking}.{feature}", ["plugin"] = GetType().Assembly.GetName().Version?.ToString(),
                    ["files"] = State.Files.Count, ["playing"] = State.Playing, ["effect"] = Player.EffectState, ["cannotPlay"] = Player.Missing,
                    ["place"] = Player.Stage.Playing?.Place.ToString().ToLowerInvariant(), ["on"] = Player.Stage.On, ["loop"] = Player.Stage.Playing?.Loop == true, ["ended"] = Player.Stage.Ended,
                };
            }
            case "push": {
                var files = ( request["files"] as JsonObject ?? [] ).ToDictionary( f => f.Key, f => f.Value!.ToString() );
                if( files.Count == 0 ) throw new ArgumentException( "no files" );
                foreach( var file in files.Values ) if( !Path.IsPathFullyQualified( file ) || !File.Exists( file ) ) throw new FileNotFoundException( $"no such file: {file}" );
                // An effect being shown keeps the old version: it goes, and comes back with the new one below.
                Player.Stage.Rest();
                var result = addMod.Invoke( Tag, files, "", Priority ); // the same tag replaces what was there
                if( result != PenumbraApiEc.Success ) throw new InvalidOperationException( $"Penumbra: {result}" );
                State.Files = [.. files.Keys.Order()];
                if( request["redraw"]?.GetValue<bool>() != false ) redraw.Invoke( 0 );
                var reply = new JsonObject { ["ok"] = true, ["files"] = files.Count };
                if( request["play"] is JsonObject play ) {
                    // The files are in the game whether or not this works: what went wrong is told apart
                    try { Played( reply, play ); }
                    catch( Exception e ) {
                        reply["playError"] = State.Error = e.Message;
                        log.Warning( e, "Sent, but not played" );
                    }
                }
                return reply;
            }
            case "play":
                return Played( new JsonObject { ["ok"] = true }, request );
            case "stop":
                return new JsonObject { ["ok"] = true, ["message"] = Stop() };
            case "clear":
                Clear();
                return new JsonObject { ["ok"] = true };
            case "timelines":
                return new JsonObject {
                    ["ok"] = true,
                    ["timelines"] = new JsonArray( [.. Player.Find( request["text"]?.ToString() ?? "" ).Select( t => ( JsonNode )new JsonObject { ["key"] = t.Key, ["id"] = t.Id } )] ),
                };
            case "pose": {
                // A pose from the editor's pose studio, put on through Brio (in group pose)
                var done = request["release"]?.GetValue<bool>() == true ? brio.Release() : brio.Apply( request["json"]?.ToString() ?? throw new ArgumentException( "json: the pose" ) );
                State.Playing = done;
                return new JsonObject { ["ok"] = true, ["message"] = done };
            }
            case "character":
                return Character();
            case "recent":
                lock( recent )
                    return new JsonObject { ["ok"] = true, ["loaded"] = new JsonArray( [.. recent.Select( r => ( JsonNode )new JsonObject { ["path"] = r.Path, ["file"] = r.File, ["secondsAgo"] = Math.Round( ( DateTime.UtcNow - r.Time ).TotalSeconds, 1 ) } )] ) };
            default: throw new ArgumentException( "unknown command" );
        }
    }

    /// <summary>Plays it and says so in the reply: also where, which tells the editor that this plugin knows places and loops.</summary>
    private JsonObject Played( JsonObject reply, JsonObject request ) {
        reply["played"] = Play( request );
        if( request["kind"]?.ToString() != "effect" ) return reply;
        reply["place"] = Player.Stage.Playing?.Place.ToString().ToLowerInvariant();
        reply["loop"] = Player.Stage.Playing?.Loop;
        return reply;
    }

    /// <summary>
    /// {"kind": "effect" | "timeline" | "emote", "target": path, key or name}: plays it on the character. An effect also takes
    /// a place, a loop and more, see <see cref="EffectRequest"/>.
    /// </summary>
    internal string Play( JsonObject request ) {
        var target = request["target"]?.ToString() ?? throw new ArgumentException( "target: what to play" );
        var kind = request["kind"]?.ToString();
        var effect = kind == "effect" ? EffectRequest.Parse( request ) : null;
        var last = new JsonObject { ["kind"] = kind, ["target"] = target };
        if( effect != null ) foreach( var name in new[] { "place", "loop", "every" } ) if( request[name] is { } value ) last[name] = value.DeepClone();
        State.LastPlay = last; // also when it fails: the window can then play it on a target chosen meanwhile
        State.Playing = kind switch {
            "effect" => Player.PlayEffect( effect! ),
            "timeline" => Player.PlayTimeline( target ),
            "emote" => Player.PlayEmote( target ),
            _ => throw new ArgumentException( $"kind {kind}: effect, timeline or emote" ),
        };
        if( kind == "effect" ) EffectPlaying = State.Playing;
        return State.Playing;
    }

    /// <summary>
    /// What the character (and its minion, mount, …) is made of right now, as Penumbra resolves it: every model, material,
    /// texture, skeleton and so on with the game path it stands for and the file it really is (a mod's, or the game's own),
    /// and the action timelines it is playing.
    /// </summary>
    private JsonObject Character() {
        var objects = new JsonArray();
        foreach( var (index, tree) in trees.Invoke( true ) ) {
            var files = new JsonArray();
            var seen = new HashSet<(string, string)>();
            void Walk( IEnumerable<Penumbra.Api.Helpers.ResourceNodeDto> nodes, int depth ) {
                foreach( var node in nodes ) {
                    var game = node.GamePath ?? "";
                    var actual = node.ActualPath ?? "";
                    if( ( game.Length > 0 || actual.Length > 0 ) && seen.Add( (game, actual) ) )
                        files.Add( new JsonObject { ["type"] = node.Type.ToString(), ["name"] = node.Name ?? "", ["gamePath"] = game, ["actualPath"] = actual, ["depth"] = depth } );
                    if( node.Children is { Count: > 0 } children ) Walk( children, depth + 1 );
                }
            }
            Walk( tree.Nodes, 0 );
            objects.Add( new JsonObject { ["index"] = index, ["name"] = tree.Name, ["race"] = tree.RaceCode, ["files"] = files } );
        }
        var playing = new JsonArray( [.. Player.Playing().Select( p => ( JsonNode )new JsonObject { ["id"] = p.Id, ["key"] = p.Key } )] );
        JsonArray animations;
        lock( recent ) animations = new JsonArray( [.. recent.Where( r => r.Path.EndsWith( ".pap" ) || r.Path.EndsWith( ".tmb" ) ).Take( 20 )
            .Select( r => ( JsonNode )new JsonObject { ["path"] = r.Path, ["file"] = r.File, ["secondsAgo"] = Math.Round( ( DateTime.UtcNow - r.Time ).TotalSeconds, 1 ) } )] );
        return new JsonObject { ["ok"] = true, ["objects"] = objects, ["playing"] = playing, ["recentAnimations"] = animations };
    }

    internal string Stop() {
        State.Playing = "";
        return Player.Stop();
    }

    internal string Clear() {
        Player.Stage.Stop();
        removeMod.Invoke( Tag, Priority );
        redraw.Invoke( 0 );
        State.Files = [];
        State.Playing = "";
        return "cleared";
    }

    public void Dispose() {
        server.Dispose();
        framework.Update -= OnUpdate;
        commands.RemoveHandler( Command );
        dalamud.UiBuilder.Draw -= windows.Draw;
        dalamud.UiBuilder.OpenMainUi -= Toggle;
        windows.RemoveAllWindows();
        loaded.Dispose();
        Player.Dispose();
        try { removeMod.Invoke( Tag, Priority ); }
        catch( Exception ) { } // Penumbra may already be gone
    }
}
