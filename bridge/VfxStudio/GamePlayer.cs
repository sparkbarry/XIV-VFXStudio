using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Lumina.Excel.Sheets;

namespace VfxStudio;

/// <summary>
/// Plays things in the game: an effect on the player's character, on a target or on the ground, and an action timeline (a
/// skill's or an animation's) or an emote on the character. Calls the game's own functions. An effect is a free-standing one that
/// this plugin made and removes itself; <see cref="EffectStage"/> says where it goes, every frame. The one hook, on the game's own
/// removing of such effects, is there to know when the game took this one away, so that it is never removed twice.
/// </summary>
internal sealed unsafe class GamePlayer : IEffectWorld, IDisposable {
    // From VFXEditor (Interop/Constants.cs): starting and removing a free-standing effect.
    private const string StaticVfxRunSig = "E8 ?? ?? ?? ?? B0 02 EB 02";
    private const string StaticVfxRemoveSig = "40 53 48 83 EC 20 48 8B D9 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 28 33 D2 E8 ?? ?? ?? ?? 48 8B 8B ?? ?? ?? ?? 48 85 C9";
    private const string Pool = "Client.System.Scheduler.Instance.VfxObject";

    private delegate nint StaticVfxRunDelegate( VfxObject* vfx, float a1, uint a2 );
    private delegate nint StaticVfxRemoveDelegate( VfxObject* vfx );

    private readonly IObjectTable objects;
    private readonly ITargetManager targets;
    private readonly IClientState client;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly StaticVfxRunDelegate? run;
    private readonly StaticVfxRemoveDelegate? remove;
    private readonly Hook<StaticVfxRemoveDelegate>? removed;
    private Dictionary<string, uint>? timelines;
    private bool moving; // a timeline or emote was started since the last stop

    private VfxObject* effect;
    public readonly EffectStage Stage;
    /// <summary>What can't be played after a game update moved the functions, or "" when everything can.</summary>
    public string Missing { get; } = "";

    public GamePlayer( ISigScanner scanner, IGameInteropProvider interop, IObjectTable objects, ITargetManager targets, IClientState client, IDataManager data, IPluginLog log ) {
        this.objects = objects;
        this.targets = targets;
        this.client = client;
        this.data = data;
        this.log = log;
        Stage = new EffectStage( this );
        if( scanner.TryScanText( StaticVfxRunSig, out var runAddress ) && scanner.TryScanText( StaticVfxRemoveSig, out var removeAddress ) ) {
            run = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<StaticVfxRunDelegate>( runAddress );
            remove = System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<StaticVfxRemoveDelegate>( removeAddress );
            try {
                removed = interop.HookFromAddress<StaticVfxRemoveDelegate>( removeAddress, OnRemoved );
                removed.Enable();
            }
            catch( Exception e ) { log.Warning( e, "Cannot see when the game ends an effect" ); } // effects still play
        }
        else Missing = "effects (the game update moved them; the plugin needs new signatures)";
        if( Missing.Length > 0 ) log.Warning( $"Cannot play {Missing}" );
    }

    private Character* Player => objects.LocalPlayer is { } player ? ( Character* )player.Address : null;

    private static double Now => Environment.TickCount64 / 1000.0;

    /// <summary>An effect, in place of the one played before.</summary>
    public string PlayEffect( EffectRequest request ) {
        if( run == null || remove == null ) throw new InvalidOperationException( $"Cannot play {Missing}" );
        if( !data.FileExists( request.Path ) ) log.Info( $"{request.Path} is not a game file; it plays if a mod provides it" );
        Stage.Play( request, Now );
        return $"playing {request.Path}" + request.Place switch { EffectPlace.Target => $" on {Stage.On}", EffectPlace.Ground => " on the ground", _ => "" } + ( request.Loop ? ", looping" : "" );
    }

    public void Loop( bool on ) => Stage.Loop( on, Now );

    /// <summary>Once a frame: the effect stays where it belongs, and starts again when it loops.</summary>
    public void Follow() => Stage.Tick( Now );

    // ===== What the stage asks of the game =====

    Spot? IEffectWorld.Character => objects.LocalPlayer is { } player ? SpotOf( player ) : null;
    uint IEffectWorld.Map => client.TerritoryType;

    /// <summary>In group pose, the one chosen there: the usual target is out of reach.</summary>
    Body? IEffectWorld.Targeted => ( targets.GPoseTarget ?? targets.Target ?? targets.SoftTarget ) is { } target
        ? new Body( target.ObjectIndex, target.Address, target.GameObjectId, target.Name.TextValue ) : null;

    Spot? IEffectWorld.Find( Body body ) => objects[body.Index] is { } found && found.Address == body.Address && found.GameObjectId == body.Id ? SpotOf( found ) : null;

    private static Spot SpotOf( IGameObject thing ) => new( thing.Position, thing.Rotation );

    void IEffectWorld.Show( string path, Spot spot ) {
        effect = VfxObject.Create( path, Pool );
        if( effect == null ) throw new InvalidOperationException( $"the game could not make {path}" );
        Place( spot ); // the place first, then the start, as the game does
        run!( effect, 0, 0xFFFFFFFF );
    }

    void IEffectWorld.Move( Spot spot ) => Place( spot );

    private void Place( Spot spot ) {
        if( effect == null ) return;
        effect->Position = spot.Position;
        effect->Rotation = FFXIVClientStructs.FFXIV.Common.Math.Quaternion.CreateFromYawPitchRoll( spot.Facing, 0, 0 );
        // "Moved": the game then works out the places the effect's binders hang from. Not UpdateTransforms: that clears the mark
        // before the game sees it, and everything bound to the caster stays at the map's origin, out of sight.
        effect->ObjectFlags |= 2;
    }

    void IEffectWorld.Hide() {
        var gone = effect;
        effect = null; // first: the hook below sees this removal too
        if( gone != null && remove != null ) remove( gone );
    }

    /// <summary>The game removes a free-standing effect; if it is the one played here, it is not ours to touch any more.</summary>
    private nint OnRemoved( VfxObject* vfx ) {
        if( vfx != null && vfx == effect ) effect = null;
        return removed!.Original( vfx );
    }

    EffectState IEffectWorld.State => effect == null ? VfxStudio.EffectState.None
        : ( effect->OutlineFlags & 0xF ) switch { 3 => VfxStudio.EffectState.Ready, 4 => VfxStudio.EffectState.Failed, _ => VfxStudio.EffectState.Loading };

    /// <summary>Whether the game could read the effect played last: "loading", "ready", "failed", or "" without one.</summary>
    public string EffectState => ( ( IEffectWorld )this ).State is var state and not VfxStudio.EffectState.None ? state.ToString().ToLowerInvariant() : "";

    /// <summary>
    /// An action timeline on the character: a skill's (its .tmb, with the effects and sounds it starts) or an animation's.
    /// Takes the timeline's key ("magic/mgc_stone1"), a game path (chara/action/….tmb, …/bt_common/emote/clap.pap) or a row number.
    /// </summary>
    public string PlayTimeline( string text ) {
        var player = Player;
        if( player == null ) throw new InvalidOperationException( "no character: log in first" );
        var id = TimelineId( text ) ?? throw new ArgumentException( $"no action timeline for {text}" );
        player->Timeline.TimelineSequencer.PlayTimeline( ( ushort )id, null );
        moving = true;
        return $"playing timeline {id} ({text})";
    }

    /// <summary>An emote by its name or text command (clap, /clap, 鼓掌).</summary>
    public string PlayEmote( string text ) {
        var wanted = text.Trim().TrimStart( '/' ).ToLowerInvariant();
        foreach( var emote in data.GetExcelSheet<Emote>() ) {
            var command = emote.TextCommand.ValueNullable?.Command.ExtractText().TrimStart( '/' ).ToLowerInvariant();
            if( emote.Name.ExtractText().ToLowerInvariant() != wanted && command != wanted ) continue;
            var timeline = emote.ActionTimeline[0].RowId;
            if( timeline == 0 ) continue;
            var player = Player;
            if( player == null ) throw new InvalidOperationException( "no character: log in first" );
            player->Timeline.TimelineSequencer.PlayTimeline( ( ushort )timeline, null );
            moving = true;
            return $"playing emote {emote.Name.ExtractText()}";
        }
        throw new ArgumentException( $"no emote called {text}" );
    }

    /// <summary>The effect gone, and the character back to standing; when no timeline or emote was played, the character is left as it is (sitting, posing…).</summary>
    public string Stop() {
        Stage.Stop();
        if( moving && Player is var player && player != null && TimelineId( "normal/idle" ) is { } idle ) player->Timeline.TimelineSequencer.PlayTimeline( ( ushort )idle, null );
        moving = false;
        return "stopped";
    }

    /// <summary>The action timelines the character is playing now (base, upper body, face, …): id and key.</summary>
    public List<(uint Id, string Key)> Playing() {
        var player = Player;
        if( player == null ) return [];
        var names = Timelines().GroupBy( t => t.Value ).ToDictionary( g => g.Key, g => g.First().Key );
        var result = new List<(uint, string)>();
        var sequencer = player->Timeline.TimelineSequencer;
        for( var i = 0; i < 14; i++ ) {
            uint id = sequencer.TimelineIds[i];
            if( id == 0 || result.Any( r => r.Item1 == id ) ) continue;
            result.Add( (id, names.GetValueOrDefault( id, "" )) );
        }
        return result;
    }

    /// <summary>Action timeline keys that contain <paramref name="text"/>, for finding one.</summary>
    public IEnumerable<(string Key, uint Id)> Find( string text ) =>
        Timelines().Where( t => t.Key.Contains( text.Trim().ToLowerInvariant() ) ).Take( 50 ).Select( t => (t.Key, t.Value) );

    private Dictionary<string, uint> Timelines() {
        if( timelines != null ) return timelines;
        timelines = new( StringComparer.OrdinalIgnoreCase );
        foreach( var row in data.GetExcelSheet<ActionTimeline>() ) {
            var key = row.Key.ExtractText();
            if( key.Length > 0 ) timelines.TryAdd( key, row.RowId );
        }
        return timelines;
    }

    private uint? TimelineId( string text ) {
        text = text.Trim().Replace( '\\', '/' );
        if( uint.TryParse( text, out var number ) ) return number;
        var all = Timelines();
        foreach( var key in Keys( text ) ) if( all.TryGetValue( key, out var id ) ) return id;
        return null;
    }

    /// <summary>The keys a path can stand for: chara/action/magic/mgc_stone1.tmb is magic/mgc_stone1, …/bt_common/emote/clap.pap is emote/clap.</summary>
    private static IEnumerable<string> Keys( string text ) {
        var plain = Regex.Replace( text, @"\.(tmb|pap)$", "", RegexOptions.IgnoreCase );
        yield return plain;
        if( Regex.Match( plain, @"chara/action/(.+)$", RegexOptions.IgnoreCase ) is { Success: true } action ) yield return action.Groups[1].Value;
        if( Regex.Match( plain, @"/bt_[^/]+/(.+)$", RegexOptions.IgnoreCase ) is { Success: true } animation ) {
            yield return animation.Groups[1].Value;
            yield return "[SKL_ID]/" + animation.Groups[1].Value;
        }
    }

    public void Dispose() {
        Stage.Stop();
        removed?.Dispose();
    }
}
