using System.Numerics;
using System.Text.Json.Nodes;

namespace VfxStudio;

/// <summary>Where an effect plays: with the player's character, with whoever is targeted, or staying where the character stood.</summary>
public enum EffectPlace { Self, Target, Ground }

/// <summary>
/// An effect as the editor asks for it: {"target": path, "place": "self" | "target" | "ground", "loop": bool, "every": seconds, "stay": bool}.
/// Everything but the path may be left out, as editors before 1.3.0 do: then it plays once on the character.
/// </summary>
public sealed record EffectRequest( string Path, EffectPlace Place = EffectPlace.Self, bool Loop = false, double Every = EffectRequest.DefaultEvery, bool Stay = false ) {
    public const double DefaultEvery = 3, Shortest = 0.2, Longest = 600;

    public static EffectRequest Parse( JsonObject request ) {
        var path = ( request["target"]?.ToString() ?? throw new ArgumentException( "target: what to play" ) ).Trim().Replace( '\\', '/' ).ToLowerInvariant();
        if( !path.EndsWith( ".avfx" ) ) throw new ArgumentException( $"not an effect: {path}" );
        var every = request["every"]?.GetValue<double>() ?? DefaultEvery;
        // 0: an effect that goes on by itself, started again only if the game ends it
        if( every != 0 && !( every >= Shortest && every <= Longest ) ) throw new ArgumentException( $"every: {Shortest} to {Longest} seconds, or 0" );
        return new( path, PlaceOf( request["place"]?.ToString() ), request["loop"]?.GetValue<bool>() ?? false, every, request["stay"]?.GetValue<bool>() ?? false );
    }

    public static EffectPlace PlaceOf( string? name ) => name switch {
        null or "" or "self" => EffectPlace.Self,
        "target" => EffectPlace.Target,
        "ground" => EffectPlace.Ground,
        _ => throw new ArgumentException( $"place {name}: self, target or ground" ),
    };
}

/// <summary>A place in the world and the way it faces.</summary>
public readonly record struct Spot( Vector3 Position, float Facing );

/// <summary>Someone in the game: a slot in its object table, and what tells that the same one is still in it.</summary>
public readonly record struct Body( int Index, nint Address, ulong Id, string Name );

public enum EffectState { None, Loading, Ready, Failed }

/// <summary>What the stage needs of the game. One effect shows at a time.</summary>
public interface IEffectWorld {
    /// <summary>Where the player's character is, or null without one (not logged in, or between two maps).</summary>
    Spot? Character { get; }
    /// <summary>The map the character is on.</summary>
    uint Map { get; }
    /// <summary>Who the player has targeted now.</summary>
    Body? Targeted { get; }
    /// <summary>Where someone is, or null when they are gone.</summary>
    Spot? Find( Body body );
    void Show( string path, Spot spot );
    void Move( Spot spot );
    /// <summary>Takes the effect away; does nothing when none shows.</summary>
    void Hide();
    /// <summary>The effect showing; None when there is none, also after the game took it away itself.</summary>
    EffectState State { get; }
}

/// <summary>
/// Keeps the effect that plays where it belongs, starts it again when it loops, and takes it away when what it stands on is
/// gone. Knows the game only through <see cref="IEffectWorld"/>, so it is tested without it.
/// </summary>
public sealed class EffectStage( IEffectWorld world ) {
    /// <summary>The pause before an effect that the game ended is started again.</summary>
    private const double Pause = 0.1;

    private Spot ground;
    private Body body;
    private uint map;
    private EffectPlace? place; // of the spot remembered above
    private double next = double.PositiveInfinity;

    /// <summary>What plays, or null.</summary>
    public EffectRequest? Playing { get; private set; }
    /// <summary>Why the last effect stopped without being told to, or "".</summary>
    public string Ended { get; private set; } = "";
    /// <summary>Who it plays on, when that is a target.</summary>
    public string On => Playing?.Place == EffectPlace.Target ? body.Name : "";

    /// <summary>Plays an effect in place of the one before. With Stay it goes where the last one was, if that is the same kind of place and still there.</summary>
    public void Play( EffectRequest request, double now ) {
        var here = world.Character ?? throw new InvalidOperationException( "请先登录角色 / no character: log in first" );
        // Checked before the effect that plays is taken away
        if( !( request.Stay && place == request.Place && map == world.Map && ( place != EffectPlace.Target || world.Find( body ) != null ) ) ) {
            if( request.Place == EffectPlace.Target )
                body = world.Targeted ?? throw new InvalidOperationException( "请先在游戏里选中一个目标 / choose a target in the game first" );
            ground = here;
            place = request.Place;
            map = world.Map;
        }
        Rest();
        Ended = "";
        world.Show( request.Path, SpotOf( request.Place )!.Value );
        Playing = request;
        next = double.PositiveInfinity;
        if( request.Loop ) Plan( now );
    }

    /// <summary>Turns looping on or off for what plays.</summary>
    public void Loop( bool on, double now ) {
        if( Playing == null || Playing.Loop == on ) return;
        Playing = Playing with { Loop = on };
        if( on ) Plan( now );
        else next = double.PositiveInfinity;
    }

    /// <summary>Once a frame.</summary>
    public void Tick( double now ) {
        if( Playing is not { } playing ) return;
        if( world.Character == null || world.Map != map ) { Stop(); return; } // the map goes, with everything on it
        if( SpotOf( playing.Place ) is not { } spot ) {
            Stop();
            Ended = "目标不在了，特效已停止 / the target is gone: the effect stopped";
            return;
        }
        switch( world.State ) {
            case EffectState.Failed: // the same file would fail again: it stays, for the state to be seen, and is not repeated
                next = double.PositiveInfinity;
                return;
            case EffectState.None when !playing.Loop:
                Playing = null;
                return;
            case EffectState.None when double.IsPositiveInfinity( next ):
                next = now + Pause;
                return;
            case EffectState.Loading:
                if( playing.Loop ) Plan( now ); // its time counts from when it can be seen
                break;
        }
        if( now >= next ) {
            world.Hide();
            world.Show( playing.Path, spot );
            next = double.PositiveInfinity;
            Plan( now );
        }
        else if( world.State != EffectState.None ) world.Move( spot );
    }

    /// <summary>Takes the effect away but remembers its place, for one that comes with Stay.</summary>
    public void Rest() {
        Playing = null;
        world.Hide();
    }

    public void Stop() {
        Rest();
        place = null;
        Ended = "";
    }

    private void Plan( double now ) => next = Playing is { Every: > 0 } playing ? now + playing.Every : double.PositiveInfinity;

    private Spot? SpotOf( EffectPlace at ) => at switch {
        EffectPlace.Self => world.Character,
        EffectPlace.Target => world.Find( body ),
        _ => ground,
    };
}
