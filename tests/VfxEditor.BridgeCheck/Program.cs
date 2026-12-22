// Checks the parts of the game plugin that know nothing of the game, against a stand-in for it: where an effect goes, looping,
// stopping. Needs no game install. With the path to vfx(.exe or .dll) it also checks that the command line asks for the same things.
// Usage: VfxEditor.BridgeCheck [path to vfx.exe | vfx.dll]
using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using VfxStudio;

var failures = 0;
void Check( bool condition, string what ) {
    Console.WriteLine( $"{( condition ? "PASS" : "FAIL" )}  {what}" );
    if( !condition ) failures++;
}
string Refused( Action action ) {
    try { action(); return ""; }
    catch( Exception e ) when( e is ArgumentException or InvalidOperationException ) { return e.Message; }
}

const string Fire = "vfx/common/eff/fire.avfx";
var npc = new Body( 5, 0x1000, 77, "Moogle" );
Spot At( float x ) => new( new Vector3( x, 0, 0 ), x );

(FakeWorld World, EffectStage Stage) Fresh() {
    var world = new FakeWorld { Character = At( 1 ) };
    world.Bodies[npc] = At( 10 );
    return (world, new EffectStage( world ));
}

// ----- requests -----
var plain = EffectRequest.Parse( new JsonObject { ["target"] = " VFX\\Common\\eff\\Fire.avfx " } );
Check( plain == new EffectRequest( Fire ), "an older editor's request plays once on the character" );
var full = EffectRequest.Parse( new JsonObject { ["target"] = Fire, ["place"] = "ground", ["loop"] = true, ["every"] = 1.5, ["stay"] = true } );
Check( full == new EffectRequest( Fire, EffectPlace.Ground, true, 1.5, true ), "place, loop, every and stay are read" );
Check( Refused( () => EffectRequest.Parse( new JsonObject { ["target"] = Fire, ["place"] = "moon" } ) ).Contains( "moon" ), "an unknown place is refused" );
Check( Refused( () => EffectRequest.Parse( new JsonObject { ["target"] = Fire, ["every"] = 0.01 } ) ).Length > 0, "an interval that would flood the game is refused" );
Check( Refused( () => EffectRequest.Parse( new JsonObject { ["target"] = "a.tmb" } ) ).Length > 0, "only effects" );

// ----- places -----
{
    var (world, stage) = Fresh();
    stage.Play( new( Fire ), 0 );
    world.Character = At( 2 );
    stage.Tick( 0.1 );
    Check( world.Shown == 1 && world.Spot == At( 2 ), "on the character: follows" );
}
{
    var (world, stage) = Fresh();
    Check( Refused( () => stage.Play( new( Fire, EffectPlace.Target ), 0 ) ).Length > 0 && !world.Showing, "on a target: asks for one when there is none" );
    stage.Play( new( Fire ), 0 );
    Refused( () => stage.Play( new( Fire, EffectPlace.Target ), 0 ) );
    Check( world.Showing && stage.Playing?.Place == EffectPlace.Self, "without a target, what plays goes on" );
    world.Targeted = npc;
    stage.Play( new( Fire, EffectPlace.Target ), 0 );
    Check( world.Spot == At( 10 ) && stage.On == "Moogle" && world.Alive == 1, "on the target, in place of the one before" );
    world.Targeted = null;
    world.Bodies[npc] = At( 11 );
    stage.Tick( 0.1 );
    Check( world.Spot == At( 11 ), "follows it, also when it is not targeted any more" );
    world.Bodies.Remove( npc );
    stage.Tick( 0.2 );
    Check( !world.Showing && stage.Playing == null && stage.Ended.Length > 0, "goes, and says why, when the target is gone" );
}
{
    var (world, stage) = Fresh();
    stage.Play( new( Fire, EffectPlace.Ground, true, 1 ), 0 );
    world.State = EffectState.Ready;
    world.Character = At( 3 );
    stage.Tick( 0.5 );
    stage.Tick( 1.1 );
    Check( world.Spot == At( 1 ) && world.Shown == 2, "on the ground: stays there, repeats too" );
    stage.Rest(); // as when changed files are sent
    stage.Play( new( Fire, EffectPlace.Ground, Stay: true ), 2 );
    Check( world.Spot == At( 1 ), "the changed effect comes back in the same place" );
    stage.Play( new( Fire, EffectPlace.Ground ), 3 );
    Check( world.Spot == At( 3 ), "asked for anew, it goes where the character stands" );
    stage.Stop();
    world.Character = At( 4 );
    stage.Play( new( Fire, EffectPlace.Ground, Stay: true ), 4 );
    Check( world.Spot == At( 4 ), "after a stop the place is forgotten" );
    world.Map = 2;
    world.Character = At( 5 );
    stage.Tick( 5 );
    Check( !world.Showing && stage.Playing == null, "another map: it goes" );
}
{
    var (world, stage) = Fresh();
    world.Targeted = npc;
    stage.Play( new( Fire, EffectPlace.Target ), 0 );
    world.Targeted = null;
    stage.Rest();
    stage.Play( new( Fire, EffectPlace.Target, Stay: true ), 1 );
    Check( world.Spot == At( 10 ), "the changed effect stays on a target let go of" );
    world.Character = null;
    stage.Tick( 2 );
    Check( !world.Showing && stage.Playing == null, "logged out: it goes" );
}

// ----- looping and stopping -----
{
    var (world, stage) = Fresh();
    stage.Play( new( Fire, Loop: true, Every: 2 ), 0 );
    stage.Tick( 5 );
    Check( world.Shown == 1, "the time counts from when it is loaded" );
    world.State = EffectState.Ready;
    stage.Tick( 6 );
    stage.Tick( 7.1 );
    Check( world.Shown == 2 && world.Alive == 1, "repeats after its interval, one at a time" );
    world.State = EffectState.Ready;
    world.GameRemoves();
    stage.Tick( 8 );
    Check( world.Shown == 2, "ended by the game: waits for its time" );
    stage.Tick( 9.2 );
    Check( world.Shown == 3 && world.Alive == 1 && world.Wrong == 0, "and is then started again, not removed twice" );
    stage.Loop( false, 10 );
    world.State = EffectState.Ready;
    stage.Tick( 100 );
    Check( world.Shown == 3, "looping can be turned off" );
    stage.Loop( true, 100 );
    stage.Tick( 102.1 );
    Check( world.Shown == 4, "and on again" );
    stage.Stop();
    stage.Tick( 200 );
    Check( !world.Showing && world.Shown == 4 && world.Alive == 0, "stop ends the loop" );
}
{
    var (world, stage) = Fresh();
    stage.Play( new( Fire, Loop: true, Every: 0 ), 0 );
    world.State = EffectState.Ready;
    stage.Tick( 1000 );
    Check( world.Shown == 1, "one that goes on by itself is left alone" );
    world.GameRemoves();
    stage.Tick( 1001 );
    stage.Tick( 1001.2 );
    Check( world.Shown == 2, "until the game ends it" );
    world.State = EffectState.Failed;
    stage.Tick( 1002 );
    stage.Tick( 2000 );
    Check( world.Shown == 2, "one the game cannot read is not tried over and over" );
}
{
    var (world, stage) = Fresh();
    stage.Play( new( Fire ), 0 );
    world.GameRemoves();
    stage.Tick( 1 );
    Check( stage.Playing == null && stage.Ended == "" && world.Wrong == 0, "played once, and over" );
}

// ----- the command line, talking to the plugin's own server -----
if( args.Length > 0 ) {
    JsonObject? got = null;
    var old = false;
    var pipe = $"ffxiv-vfx-bridge-check-{Environment.ProcessId}";
    using var server = new BridgeServer( request => {
        got = request;
        var reply = new JsonObject { ["ok"] = true, ["played"] = "playing" };
        if( !old ) reply["place"] = request["place"]?.ToString() ?? "self";
        return Task.FromResult( reply );
    }, pipe );
    (int Code, JsonNode? Reply) Vfx( params string[] words ) {
        got = null;
        var dll = args[0].EndsWith( ".dll", StringComparison.OrdinalIgnoreCase );
        var start = new ProcessStartInfo( dll ? "dotnet" : args[0], [.. dll ? new[] { args[0] } : [], "game", .. words] ) { RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
        start.Environment["FFXIV_VFX_PIPE"] = pipe;
        using var process = Process.Start( start )!;
        var text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        try { return (process.ExitCode, JsonNode.Parse( text )); }
        catch( System.Text.Json.JsonException ) { Console.WriteLine( text ); return (process.ExitCode, null); }
    }
    Vfx( "play", "effect", Fire );
    Check( got?["place"] == null && got?["loop"] == null && got?["target"]?.ToString() == Fire, "vfx game play: once on the character, as before" );
    var asked = Vfx( "play", "effect", Fire, "--on", "target", "--loop", "--every", "2.5" );
    Check( asked.Code == 0 && asked.Reply?["note"] == null && got != null && EffectRequest.Parse( got ) == new EffectRequest( Fire, EffectPlace.Target, true, 2.5 ), "vfx game play --on target --loop --every 2.5" );
    Check( Vfx( "play", "effect", Fire, "--on", "moon" ).Code != 0 && got == null, "an unknown place is refused before the game is asked" );
    Check( Vfx( "play", "effect", Fire, "--loop", "--every", "0.01" ).Code != 0 && got == null, "so is an interval that is too short" );
    old = true;
    Check( Vfx( "play", "effect", Fire, "--on", "ground" ).Reply?["note"]?.ToString().Contains( "1.3.0" ) == true, "a plugin that is too old for places is pointed out" );
    Check( Vfx( "stop" ).Code == 0 && got?["command"]?.ToString() == "stop", "vfx game stop" );
}

Console.WriteLine( failures == 0 ? "ALL PASSED" : $"{failures} FAILED" );
return failures == 0 ? 0 : 1;

/// <summary>Stands in for the game, and counts what would crash it.</summary>
internal sealed class FakeWorld : IEffectWorld {
    public readonly Dictionary<Body, Spot> Bodies = [];
    public Spot? Character { get; set; }
    public uint Map { get; set; } = 1;
    public Body? Targeted { get; set; }
    public EffectState State { get; set; }
    public Spot Spot;
    public int Shown, Alive, Wrong;
    public bool Showing => Alive > 0;

    public Spot? Find( Body body ) => Bodies.TryGetValue( body, out var spot ) ? spot : null;
    public void Show( string path, Spot spot ) { Shown++; Alive++; if( Alive > 1 ) Wrong++; Spot = spot; State = EffectState.Loading; }
    public void Move( Spot spot ) { if( Alive == 0 ) Wrong++; Spot = spot; }
    public void Hide() { if( Alive == 0 ) return; Alive--; State = EffectState.None; }
    public void GameRemoves() { Alive--; State = EffectState.None; }
}
