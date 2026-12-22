using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli.GameTest;

/// <summary>What the player's character wears and has with it right now, so that a test changes things that are on the screen anyway.</summary>
public sealed partial class WornCharacter {
    /// <param name="Race">Whose model is worn (c0101…), "" for weapons and creatures.</param>
    /// <param name="Modded">Another mod has changed this model already.</param>
    public sealed record Piece( ModelSwap.Thing Thing, string Model, string Race, bool Modded );

    public string Race = "";
    public readonly List<Piece> Pieces = [];

    public Piece Of( params string[] kinds ) => kinds.Select( k => Pieces.Find( p => p.Thing.Kind == k ) ).FirstOrDefault( p => p != null );

    [GeneratedRegex( @"^chara/(?:equipment/e|accessory/a)(\d{4})/model/(c\d{4})[ea]\d{4}_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)\.mdl$" )]
    private static partial Regex Gear();
    [GeneratedRegex( @"^chara/(weapon/w|monster/m)(\d{4})/obj/body/b(\d{4})/model/[^/]+\.mdl$" )]
    private static partial Regex Whole();
    [GeneratedRegex( @"^chara/demihuman/d(\d{4})/obj/equipment/e(\d{4})/model/[^/]+\.mdl$" )]
    private static partial Regex Pieced();
    [GeneratedRegex( @"^chara/human/(c\d{4})/skeleton/base/b0001/" )]
    private static partial Regex Body();
    [GeneratedRegex( @"/material/v(\d{4})/" )]
    private static partial Regex Look();

    private static readonly Dictionary<string, string> KindOf = new() {
        ["met"] = "head", ["top"] = "body", ["glv"] = "hands", ["dwn"] = "legs", ["sho"] = "feet", ["ear"] = "ears", ["nek"] = "neck", ["wrs"] = "wrists", ["rir"] = "ring", ["ril"] = "ring",
    };

    /// <summary>From the plugin's answer to "character".</summary>
    public static WornCharacter Read( JsonObject reply ) {
        var worn = new WornCharacter();
        foreach( var one in reply["objects"]?.AsArray().OfType<JsonObject>() ?? [] ) {
            var files = ( one["files"]?.AsArray().OfType<JsonObject>() ?? [] ).Select( f => (Game: Clean( f["gamePath"] ), Actual: Clean( f["actualPath"] )) ).ToList();
            foreach( var (game, _) in files ) if( worn.Race.Length == 0 && Body().Match( game ) is { Success: true } body ) worn.Race = body.Groups[1].Value;
            foreach( var (game, actual) in files ) {
                var (kinds, type, model, piece, race) = Gear().Match( game ) is { Success: true } g ? (new[] { KindOf[g.Groups[3].Value] }, game[6], Number( g, 1 ), 0, g.Groups[2].Value)
                    : Whole().Match( game ) is { Success: true } w ? (game[6] == 'w' ? new[] { "weapon", "offHand" } : ["minion", "mount", "ornament"], game[6], Number( w, 2 ), Number( w, 3 ), "")
                    : Pieced().Match( game ) is { Success: true } d ? (["minion", "mount", "ornament"], 'd', Number( d, 1 ), Number( d, 2 ), "") : (null, ' ', 0, 0, "");
                if( kinds == null ) continue;
                // Several things share a model; the folder of its materials says which look is worn
                var root = game[..game.IndexOf( "/model/" )] + "/material/";
                var look = files.Where( f => f.Game.StartsWith( root ) ).Select( f => Look().Match( f.Game ) ).Where( m => m.Success ).Select( m => Number( m, 1 ) ).FirstOrDefault();
                var same = kinds.Select( k => ModelSwap.All().Where( t => t.Kind == k && t.Type == type && t.Model == model && ( type is 'e' or 'a' || t.Body == piece ) ).DistinctBy( t => t.Variant ).ToList() ).FirstOrDefault( l => l.Count > 0 );
                if( same == null ) continue;
                var thing = same.Count == 1 || look == 0 ? same[0] : same.Find( t => ModelSwap.Parts( t ).Any( p => p.Role == "material" && p.Look == look ) ) ?? same[0];
                if( worn.Pieces.All( p => p.Thing.Key != thing.Key ) ) worn.Pieces.Add( new( thing, game, race, actual.Length > 0 && actual != game ) );
            }
        }
        return worn;

        static string Clean( JsonNode path ) => ( path?.ToString() ?? "" ).Replace( '\\', '/' ).ToLowerInvariant();
        static int Number( Match m, int group ) => int.Parse( m.Groups[group].Value );
    }

    /// <summary>Puts something named by hand in the place of what the game says.</summary>
    public void Use( string kind, string name, string race ) {
        var thing = ModelSwap.Find( kind, name );
        var models = ModelSwap.Parts( thing ).Where( p => p.Role == "model" ).ToList();
        var model = models.Find( m => m.Race == race ) ?? models.FirstOrDefault() ?? throw new ArgumentException( $"游戏里没有 {thing.Name} 的模型" );
        Pieces.RemoveAll( p => p.Thing.Kind == kind );
        Pieces.Add( new( thing, model.Path, model.Race, false ) );
    }
}
