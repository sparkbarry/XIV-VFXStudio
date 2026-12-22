using System.Numerics;
using System.Text.Json.Nodes;
using Newtonsoft.Json.Linq;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli.GameTest;

/// <summary>Makes what the tests need. Each returns files for a mod; none of them knows about the others.</summary>
public sealed partial class GameTestMaker( GameTestFolder folder, string race ) {
    /// <summary>What one option of a mod holds.</summary>
    public sealed record Made( Dictionary<string, byte[]> Files, List<JObject> Settings, string About = "" );

    public const string RulerPath = "vfx/custom/game_test_ruler/game_test_ruler.avfx";
    public const int RulerFrames = 590; // the game keeps nothing longer than 600

    // ===== Files of one's own =====

    private static readonly string[] TextureRoles = ["base", "mask"];

    /// <summary>The texture that shows stripes best: the colours, or else the mask, whose stripes come out dark.</summary>
    public static ModelSwap.Part TextureOf( ModelSwap.Thing thing ) {
        var parts = ModelSwap.Parts( thing );
        return TextureRoles.Select( r => parts.Find( p => p.Role == r && p.Data != null ) ).FirstOrDefault( p => p != null );
    }

    /// <summary>The texture taken out as a .png, stripes painted on it, and put back the way "replace with local files" does.</summary>
    public Made Striped( ModelSwap.Thing thing, ModelSwap.Part part, string name, (byte R, byte G, byte B) colour, Func<int, int, bool> where ) {
        var (width, height, rgba) = TexImport.Picture( part.Data );
        Stripe( rgba, width, height, part.Role == "mask" ? default : colour, where );
        var file = Path.Combine( Directory.CreateDirectory( Path.Combine( folder.Materials, name ) ).FullName, ModelSwap.ExportName( part ) );
        File.WriteAllBytes( file, FrameCapture.EncodePng( width, height, rgba ) );
        SkillReplace.Clear();
        ModelSwap.Put( thing, part.Path, file, ModelSwap.Convert( part, file ) );
        return Taken();
    }

    /// <summary>Paints where asked, in sixteenths of the picture; what alpha means is left alone.</summary>
    public static void Stripe( byte[] rgba, int width, int height, (byte R, byte G, byte B) colour, Func<int, int, bool> where ) {
        for( var y = 0; y < height; y++ ) for( var x = 0; x < width; x++ ) {
            if( !where( x * 16 / width, y * 16 / height ) ) continue;
            var at = ( y * width + x ) * 4;
            (rgba[at], rgba[at + 1], rgba[at + 2]) = colour;
        }
    }

    /// <summary>A model file of other gear, saved to disk and put in this one's place with the materials it needs.</summary>
    public Made OwnModel( WornCharacter.Piece worn, out string from ) {
        var part = ModelSwap.Parts( worn.Thing ).Find( p => p.Role == "model" && p.Path.Equals( worn.Model, StringComparison.OrdinalIgnoreCase ) ) ?? throw new ArgumentException( $"找不到 {worn.Thing.Name} 的模型 {worn.Model}" );
        foreach( var source in Different( worn ) ) {
            if( ModelSwap.Parts( source ).Find( p => p.Role == "model" && p.Race == worn.Race ) is not { } model ) continue;
            var file = Path.Combine( Directory.CreateDirectory( Path.Combine( folder.Materials, "自己的模型" ) ).FullName, model.Name );
            File.WriteAllBytes( file, model.Data );
            SkillReplace.Clear();
            var (along, notes) = ModelSwap.Along( worn.Thing, part, file );
            if( notes.Any( n => n.StartsWith( "没有找到" ) ) ) continue;
            ModelSwap.Put( worn.Thing, part.Path, file, ModelSwap.Convert( part, file ), along );
            from = source.Name;
            return Taken();
        }
        throw new InvalidOperationException( $"没有找到能换到 {worn.Thing.Name} 上的模型" );
    }

    // ===== Replaced models =====

    public static Made Swapped( WornCharacter.Piece worn, out string from ) {
        foreach( var source in worn.Thing.Creature ? OtherCreatures( worn.Thing ) : Different( worn ) ) {
            SkillReplace.Clear();
            ModelSwap.Swap swap;
            try { swap = ModelSwap.Apply( worn.Thing, source ); }
            catch( ArgumentException ) { continue; } // these two do not go together
            if( swap.Notes.Any( n => n.StartsWith( "没有找到" ) || n.Contains( "可能会错位" ) ) ) continue;
            from = source.Name;
            return Taken();
        }
        throw new InvalidOperationException( $"没有找到能换给 {worn.Thing.Name} 的模型" );
    }

    /// <summary>Gear for the same slot that is sure to look different: of a spread sample, the ones with the most to them first.</summary>
    private static IEnumerable<ModelSwap.Thing> Different( WornCharacter.Piece worn ) {
        var target = worn.Thing;
        var all = ModelSwap.All().Where( t => t.Kind == target.Kind && t.Type == target.Type && t.Model != target.Model ).DistinctBy( t => t.Key )
            // The hundreds of a weapon's number are its kind; another kind is held another way
            .Where( t => target.Type != 'w' || t.Model / 100 == target.Model / 100 && ( t.Off == null ) == ( target.Off == null ) )
            .Where( t => target.Type is not ('e' or 'a') || ( GameTables.Models( worn.Race, target.Type == 'a', t.Model ) & 0x2AA ) != 0 ).ToList();
        var step = Math.Max( 1, all.Count / 40 );
        return all.Where( ( _, i ) => i % step == 0 ).Where( t => ModelSwap.Problem( target, t ).Length == 0 )
            .Select( t => (Thing: t, Size: ModelSwap.Parts( t ).Where( p => p.Role == "model" && ( worn.Race.Length == 0 || p.Race == worn.Race ) ).Select( p => p.Data.Length ).DefaultIfEmpty( 0 ).Max()) )
            .Where( t => t.Size > 0 ).OrderByDescending( t => t.Size ).Select( t => t.Thing );
    }

    /// <summary>Creatures of the same kind, of about the same size, so that a rider still fits.</summary>
    private static IEnumerable<ModelSwap.Thing> OtherCreatures( ModelSwap.Thing target ) {
        var height = ModelSwap.Height( target );
        return ModelSwap.All().Where( t => t.Kind == target.Kind && t.Code != target.Code && ModelSwap.Problem( target, t ).Length == 0 ).DistinctBy( t => t.Key )
            .Where( t => height <= 0 || ModelSwap.Height( t ) / height is > 0.6f and < 1.6f );
    }

    private static Made Taken() {
        var swap = ModelSwap.Swaps.Single();
        var made = new Made( new( swap.Files ), [.. swap.Settings], string.Join( "；", swap.Notes.Select( n => n.Split( '¦' )[0] ) ) );
        SkillReplace.Clear();
        return made;
    }

    // ===== Effects =====

    /// <summary>The patches, from the top row, each row from the character's side outwards; the same values as measured at night on 2026-12-19.</summary>
    public static readonly (string Name, Vector3 Colour, float Brightness)[] Patches = [
        ("灰 0.02", new( 0.02f ), 1), ("灰 0.05", new( 0.05f ), 1), ("灰 0.1", new( 0.1f ), 1), ("灰 0.2", new( 0.2f ), 1), ("灰 0.3", new( 0.3f ), 1),
        ("灰 0.4", new( 0.4f ), 1), ("灰 0.5", new( 0.5f ), 1), ("灰 0.6", new( 0.6f ), 1), ("红 0.2", new( 0.2f, 0, 0 ), 1), ("红 0.5", new( 0.5f, 0, 0 ), 1),
        ("红 1", new( 1, 0, 0 ), 1), ("绿 0.4", new( 0, 0.4f, 0 ), 1), ("绿 1", new( 0, 1, 0 ), 1), ("蓝 0.4", new( 0, 0, 0.4f ), 1), ("蓝 1", new( 0, 0, 1 ), 1),
        ("橙 亮度 0.5", new( 1, 0.4f, 0.1f ), 0.5f), ("橙 亮度 1", new( 1, 0.4f, 0.1f ), 1), ("橙 亮度 2", new( 1, 0.4f, 0.1f ), 2), ("橙 亮度 4", new( 1, 0.4f, 0.1f ), 4), ("青蓝", new( 0.2f, 0.5f, 1 ), 1),
    ];
    private const int Columns = 5;
    private const float Side = 0.22f, Gap = 0.26f, FirstX = 0.75f, TopY = 1.7f;

    /// <summary>Twenty patches of known colours beside the character, and a stick with a mark each half metre.</summary>
    public static JsonObject RulerSpec() {
        static JsonArray Three( float x, float y, float z ) => new( x, y, z );
        static JsonObject Flat( string name, string texture, JsonArray colour, float brightness, JsonArray at, JsonArray scale ) => new() {
            ["name"] = name, ["model"] = "quad.glb", ["texture"] = texture, ["start"] = 0, ["end"] = RulerFrames, ["blend"] = "Blend", ["color"] = colour, ["brightness"] = brightness, ["alpha"] = 1,
            ["position"] = at, ["scale"] = scale, ["bind"] = new JsonObject { ["to"] = "caster", ["point"] = "ground", ["follow"] = true },
        };
        var elements = new JsonArray();
        for( var i = 0; i < Patches.Length; i++ ) {
            var (name, colour, brightness) = Patches[i];
            // The square is two metres wide at scale 1
            elements.Add( ( JsonNode )Flat( name, "white.png", Three( colour.X, colour.Y, colour.Z ), brightness, Three( FirstX + i % Columns * Gap, TopY - i / Columns * Gap, 0 ), Three( Side / 2, Side / 2, 1 ) ) );
        }
        elements.Add( ( JsonNode )Flat( "标尺", "stick.png", Three( 0.4f, 0.4f, 0.4f ), 1, Three( FirstX - 0.25f, 1, 0 ), Three( 0.0625f, 1, 1 ) ) );
        return new() { ["format"] = "ffxiv-vfx-spec", ["version"] = 1, ["name"] = "game_test_ruler", ["replaces"] = RulerPath, ["elements"] = elements };
    }

    /// <summary>Two metres of stick, 32 × 512: a line up the middle and a bar each half metre.</summary>
    public static byte[] Stick() {
        const int width = 32, height = 512;
        var rgba = new byte[width * height * 4];
        for( var y = 0; y < height; y++ ) for( var x = 0; x < width; x++ ) {
            var toBar = Math.Min( y % 128, 128 - y % 128 );
            Array.Fill( rgba, ( byte )255, ( y * width + x ) * 4, 3 );
            rgba[( y * width + x ) * 4 + 3] = ( byte )( toBar <= 3 || x is >= 14 and < 18 ? 255 : 0 );
        }
        return FrameCapture.EncodePng( width, height, rgba );
    }

    /// <summary>Builds the ruler into its folder, laid out by game path, and draws how it should look. Returns the picture, or "" when it could not be drawn.</summary>
    public string Ruler() {
        var parts = Directory.CreateDirectory( Path.Combine( folder.Materials, "标尺" ) ).FullName;
        File.Copy( Path.Combine( EffectTemplates.Folder, "parts", "quad.glb" ), Path.Combine( parts, "quad.glb" ), true );
        File.WriteAllBytes( Path.Combine( parts, "white.png" ), FrameCapture.EncodePng( 16, 16, [.. Enumerable.Repeat( ( byte )255, 16 * 16 * 4 )] ) );
        File.WriteAllBytes( Path.Combine( parts, "stick.png" ), Stick() );
        var spec = Path.Combine( parts, "ruler.json" );
        File.WriteAllText( spec, RulerSpec().ToString() );
        SkillReplace.Clear();
        var session = new EditorSession();
        var built = Data( session.ImportSpec( spec ) );
        foreach( var item in SkillReplace.Items( [] ) ) {
            var to = Path.Combine( folder.Ruler, item.GamePath );
            Directory.CreateDirectory( Path.GetDirectoryName( to )! );
            File.WriteAllBytes( to, item.Data );
        }
        var picture = "";
        try {
            File.WriteAllBytes( folder.At( "标尺.png" ), session.RenderFrame( built["document"]!["id"]!.GetValue<string>(), new EditorSession.RenderRequest { Frame = 30, View = "front", Width = 960, Height = 720, ShowGrid = false } ).Png );
            picture = "标尺.png";
        }
        catch( Exception e ) { Console.WriteLine( $"  标尺的预览图没有画出来：{e.Message}" ); } // the effect itself is fine
        SkillReplace.Clear();
        return picture;
    }

    /// <summary>The flying template in place of one projectile of each job, so that whatever job is played has one.</summary>
    public Made Trail( out List<(string Job, string Skill)> skills ) {
        var paths = new List<string>();
        skills = [];
        foreach( var job in SkillCatalog.Search( "" ).Where( s => !s.Pvp && s.Job.Length > 0 && s.Hit != null ).GroupBy( s => s.Job ) ) {
            foreach( var skill in job.OrderBy( s => s.Id ).DistinctBy( s => s.Timeline ).Take( 25 ) ) {
                if( Projectile( skill.Timeline ) is not { } path ) continue;
                if( !paths.Contains( path ) ) paths.Add( path );
                skills.Add( (job.Key, skill.Name) );
                break;
            }
        }
        if( paths.Count == 0 ) throw new InvalidOperationException( "没有找到从自己飞向目标的技能特效" );
        SkillReplace.Clear();
        Data( new EditorSession().MakeTemplate( "trail", new EffectTemplates.Options( Main: new( 0.2f, 1, 0.3f ), Name: "game_test_trail", Replaces: paths[0] ) ) );
        var files = SkillReplace.Items( [] ).ToDictionary( i => i.GamePath, i => i.Data );
        foreach( var path in paths ) files[path] = files[paths[0]];
        SkillReplace.Clear();
        return new( files, [] );
    }

    /// <summary>The first effect a skill plays from its user towards its target.</summary>
    private string Projectile( string timeline ) {
        try {
            return SkillTimeline.Load( timeline, race ).Effects.Where( e => e.Origin == VfxEditor.TmbFormat.Entries.BindUser.Caster && e.Goal == VfxEditor.TmbFormat.Entries.BindUser.Target )
                .OrderBy( e => e.Start ).Select( e => e.Path.Replace( '\\', '/' ).ToLowerInvariant() ).FirstOrDefault( p => p.StartsWith( "vfx/" ) && p.EndsWith( ".avfx" ) && VfxEditor.Dalamud.GameFileExists( p ) );
        }
        catch( Exception ) { return null; } // a timeline the editor cannot read is no use here
    }

    // ===== Movement =====

    public sealed record Emote( string Name, string Command, string Pap, string Race );

    /// <summary>Emotes with a movement of their own for this race, the lively ones first. Never /joy: the shader sample uses it.</summary>
    public List<Emote> Emotes() {
        string[] lively = ["emote/cheer", "emote/psych", "emote/huzzah", "emote/clap", "emote/bow", "emote/goodbye"];
        var found = new List<(string Key, Emote Emote)>();
        foreach( var row in VfxEditor.Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>() ) {
            var key = row.ActionTimeline[0].ValueNullable?.Key.ToString() ?? "";
            if( !key.StartsWith( "emote/" ) || key == "emote/joy" || row.Name.ToString().Length == 0 || found.Any( f => f.Key == key ) ) continue;
            // A race without a file of its own plays that of the one it comes from
            var place = CharacterSetup.Ancestry( race ).Select( r => (Race: r, Pap: $"chara/human/{r}/animation/a0001/bt_common/{key}.pap") ).FirstOrDefault( p => VfxEditor.Dalamud.GameFileExists( p.Pap ) );
            if( place.Pap != null ) found.Add( (key, new( row.Name.ToString(), row.TextCommand.ValueNullable?.Command.ToString() ?? "", place.Pap, place.Race )) );
        }
        return [.. found.OrderBy( f => Array.IndexOf( lively, f.Key ) is >= 0 and var at ? at : lively.Length ).Select( f => f.Emote )];
    }

    public enum Physics { Sway, Wind, LimpArm }

    /// <summary>An emote with physics baked into it by the editor's own tools.</summary>
    public Made Baked( Emote emote, Physics what ) {
        ClearPose();
        try {
            var data = VfxEditor.Dalamud.DataManager.GetFile( emote.Pap ).Data;
            var skill = SkillTimeline.OfClip( data, 0, race, emote.Pap );
            if( what == Physics.Wind ) {
                PoseWind.ApplyPreset( "strong" );
                (PoseWind.YawDeg, PoseWind.PitchDeg, PoseWind.Enabled) = (90, 0, true); // from the character's right to its left
            }
            var player = new SkillPlayer( skill );
            var last = ( int )skill.Length;
            (int Frames, int Bones, int Keys)? baked;
            if( what == Physics.LimpArm ) {
                var skeleton = player.Scene.Caster.Skeleton ?? throw new InvalidOperationException( "预览角色没有骨架" );
                var arm = PoseRigidBody.AddFromBone( skeleton, "j_ude_a_l" );
                (arm.ChainLength, arm.Mass, arm.Stiffness) = (3, 0.6f, 6);
                baked = player.BakeRigidBodies( 0, last, "game test" );
            }
            else baked = player.BakeSway( 0, last, "game test" );
            if( baked is not { Bones: > 0 } done ) throw new InvalidOperationException( "没有能摆动的骨骼" );
            var pap = new PapEdit( data, emote.Pap );
            PoseLayer.Bake( pap, 0, emote.Race, addTracks: true );
            return new( new() { [emote.Pap] = pap.ToBytes() }, [], $"{done.Bones} 根骨骼，{done.Frames} 帧" );
        }
        finally { ClearPose(); }
    }

    private static void ClearPose() {
        while( PoseLayer.Layers.Count > 1 ) PoseLayer.RemoveLayer( PoseLayer.Layers.Count - 1 );
        PoseLayer.RemoveLayer( 0 ); // the last one is only emptied
        PoseRigidBody.Bodies.Clear();
        PoseRigidBody.Reset();
        PoseRigidBody.Enabled = true;
        PoseWind.Enabled = false;
        PhysicsSway.Wind = PhysicsSway.Steady = Vector3.Zero;
        PhysicsSway.Enabled = true;
    }

    private static JsonObject Data( JsonObject result ) => result["ok"]?.GetValue<bool>() == true ? result["data"]!.AsObject() : throw new InvalidOperationException( result["error"]?["message"]?.ToString() ?? result.ToJsonString() );
}
