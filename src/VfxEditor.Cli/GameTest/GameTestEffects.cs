using System.Numerics;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli.GameTest;

/// <summary>
/// Effects the second round plays through the plugin: each in a folder of its own under "特效", laid out by game path, and a menu
/// that sends the one asked for. Nothing of them goes into the test's mod.
/// </summary>
public sealed class GameTestEffects( GameTestFolder folder ) {
    public const string Place = "game_test_place", Fields = "game_test_fields", Original = "game_test_original", Changed = "game_test_changed";
    private const string FromTheGame = "vfx/action/mgc_stone1/eff/mgc_ston1t0h.avfx"; // a hit of a few seconds that has been in the game from the start

    private sealed record Choice( string Key, string Text, string Effect, string At = "self", bool Loop = false );
    private static readonly Choice[] Choices = [
        new( "1", "魔法阵，放在自己身上，放一遍", Place ),
        new( "2", "魔法阵，放在当前目标上，放一遍", Place, "target" ),
        new( "3", "魔法阵，放在地面，一直循环", Place, "ground", true ),
        new( "4", "魔法阵，放在自己身上，一直循环", Place, "self", true ),
        new( "5", "一排新效果", Fields ),
        new( "6", "游戏原版特效，一直循环", Original, "self", true ),
        new( "7", "改过颜色和大小的同一个特效，一直循环", Changed, "self", true ),
    ];

    public bool Any => Directory.Exists( folder.Effects ) && Directory.EnumerateDirectories( folder.Effects ).Any();
    private bool Has( string name ) => Directory.Exists( Path.Combine( folder.Effects, name ) );
    private static string PathOf( string name ) => $"vfx/custom/{name}/{name}.avfx";

    // ===== In the game =====

    /// <summary>Asks until told to close. What goes wrong is said, and the menu goes on.</summary>
    public int Ask( TextReader input ) {
        while( true ) {
            Console.WriteLine();
            foreach( var choice in Choices.Where( c => Has( c.Effect ) ) ) Console.WriteLine( $"  {choice.Key}  {choice.Text}" );
            Console.WriteLine( "  0  停止\n  q  关闭这个窗口" );
            Console.Write( "输入编号，按回车：" );
            var line = input.ReadLine()?.Trim().ToLowerInvariant();
            if( line is null or "q" ) return 0;
            try {
                if( line == "0" ) {
                    GameBridge.Stop();
                    Console.WriteLine( "已停止。" );
                }
                else if( Array.Find( Choices, c => c.Key == line && Has( c.Effect ) ) is { } choice ) Play( choice );
                else Console.WriteLine( "没有这个编号。" );
            }
            catch( Exception e ) when( e is ArgumentException or IOException or InvalidOperationException or OperationCanceledException ) { Console.WriteLine( e.Message.Split( " / " )[0] ); }
        }
    }

    private void Play( Choice choice ) {
        var root = Path.Combine( folder.Effects, choice.Effect );
        var files = Directory.GetFiles( root, "*", SearchOption.AllDirectories ).Select( f => new ModExport.Item( Path.GetRelativePath( root, f ).Replace( '\\', '/' ), File.ReadAllBytes( f ) ) ).ToList();
        var path = PathOf( choice.Effect );
        double? every = null;
        if( choice.Loop ) {
            var file = ( AvfxFile )FormatRegistry.Parse( files.Single( f => f.GamePath == path ).Data, path, verify: false );
            every = EffectStaging.SecondsOf( file );
        }
        var reply = GameBridge.Push( files, GameBridge.PlayRequest( "effect", path, new EffectStaging( choice.At, choice.Loop, every ) ) );
        Console.WriteLine( reply["note"]?.ToString().Split( " / " )[0] ?? $"已发给游戏：{choice.Text}" );
    }

    // ===== Making them =====

    public void MakePlace() {
        SkillReplace.Clear();
        Data( new EditorSession().MakeTemplate( "magic_circle", new EffectTemplates.Options( Main: new( 0.2f, 0.6f, 1 ), Name: Place, Replaces: PathOf( Place ) ) ) );
        Keep( Place );
    }

    /// <summary>What sets them apart is only seen in the game when the game reads the same values as the preview, so there is a picture to compare with.</summary>
    /// <returns>The picture's name, or "" when it could not be drawn.</returns>
    public string MakeFields() {
        SkillReplace.Clear();
        var parts = Directory.CreateDirectory( Path.Combine( folder.Materials, "新效果" ) ).FullName;
        File.WriteAllBytes( Path.Combine( parts, "strip.png" ), Strip() );
        File.WriteAllBytes( Path.Combine( parts, "grey.png" ), Grey() );
        var session = new EditorSession();
        var id = Data( session.MakeEffect( FieldsSpec(), folder: parts ) )["document"]!["id"]!.ToString();
        Keep( Fields, clear: false );
        var picture = Picture( "一排新效果.png", () => session.RenderFrame( id, new() { Frame = 90, View = "front", Width = 1280, Height = 560, Distance = 3.6f, Middle = new( 0, 1.1f, 0 ), ShowGrid = false } ).Png );
        SkillReplace.Clear();
        return picture;
    }

    /// <summary>One of the game's own as it is, and again in green and half as big again.</summary>
    public string MakeChanged() {
        SkillReplace.Clear();
        var session = new EditorSession();
        var opened = session.Open( FromTheGame );
        var id = Data( opened )["id"]!.ToString();
        byte[] Now() => session.OpenDocuments.First( d => d.Id == id ).File.ToBytes();
        Write( Original, PathOf( Original ), Now() );
        Data( session.Adjust( id, main: new( 0.1f, 1, 0.2f ), size: 1.5f ) );
        Write( Changed, PathOf( Changed ), Now() );
        Keep( Changed ); // textures that were painted anew
        return Picture( "改过的特效.png", () => session.Look( id, compare: "begun", view: "front" ).Png );
    }

    private void Keep( string name, bool clear = true ) {
        foreach( var item in SkillReplace.Items( [] ) ) Write( name, item.GamePath, item.Data );
        if( clear ) SkillReplace.Clear();
    }

    private void Write( string name, string path, byte[] data ) {
        var to = Path.Combine( folder.Effects, name, path );
        Directory.CreateDirectory( Path.GetDirectoryName( to )! );
        File.WriteAllBytes( to, data );
    }

    private string Picture( string name, Func<byte[]> draw ) {
        try {
            File.WriteAllBytes( folder.At( name ), draw() );
            return name;
        }
        catch( Exception e ) {
            Console.WriteLine( $"  预览图没有画出来：{e.Message}" ); // the effect itself is fine
            return "";
        }
    }

    /// <summary>What a row of new fields looks like, from the character's right to its left, for ten seconds.</summary>
    public static JsonObject FieldsSpec() {
        const int end = 300;
        var x = -1.8f;
        JsonObject Put( string name, string rest, float y = 1.1f ) {
            var made = JsonNode.Parse( $"{{{rest}}}" )!.AsObject();
            (made["name"], made["position"]) = (name, new JsonArray( x, y, 0 ));
            if( !made.ContainsKey( "life" ) ) (made["start"], made["end"]) = (0, end);
            made["bind"] = new JsonObject { ["to"] = "caster", ["point"] = "ground", ["follow"] = true };
            x += 0.9f;
            return made;
        }
        const string fades = "\"alpha\":[{\"time\":0,\"value\":0},{\"time\":10,\"value\":1},{\"time\":280,\"value\":1},{\"time\":300,\"value\":0}]";
        var list = new JsonArray(
            // Two textures over each other, a bright rim
            Put( "亮边球", $$"""
                "model":"shape:ball", "scale":0.4, "texture":"make:FbmNoise2?size=128&tiling=1", "color":"#ff8040", {{fades}},
                "layers":[{"texture":"parts/hex.png","color":"multiply","alpha":"Max","scroll":[0.01,0]}], "fresnel":{"edge":[1,1,1],"middle":"main","power":2}
                """ ),
            // A mask that runs up it
            Put( "遮罩圆筒", $$"""
                "model":"shape:tube?bottom=0.3&top=0.3&height=1.2", "texture":"parts/strands.png", "mask":"parts/cracks.png", "maskScroll":[0,0.01], "maskBorder":"Repeat", "border":"Repeat", "blend":"Blend", "doubleSided":true, "color":"#40a0ff", {{fades}}
                """, 0.5f ),
            // Its picture pulled about by another
            Put( "扭曲光斑", $$"""
                "model":"shape:plane?width=0.4&height=0.4", "texture":"parts/hex.png", "color":"#60ff80", "distortion":{"texture":"parts/smoke.png","power":0.2,"uvOf":0}, {{fades}}
                """ ),
            // Grey turned into colours by a strip
            Put( "调色板", $$"""
                "model":"shape:plane?width=0.4&height=0.4", "texture":"grey.png", "palette":{"texture":"strip.png"}, {{fades}}
                """ ),
            // Many copies, each turned and placed its own way, slowing down
            Put( "随机花瓣", """
                "model":"parts/petal.glb", "texture":"parts/petal.png", "blend":"Blend", "solid":true, "scale":0.12, "color":"#ff80c0", "life":60, "interval":6, "count":2, "start":0, "end":240,
                "emitFrom":"shape:rise", "emitScale":0.4, "speed":0.03, "speedScale":[{"time":0,"value":1},{"time":60,"value":0}], "positionRandom":[0.1,0,0.1], "rotationRandom":[180,180,180]
                """, 0.6f ) );
        return new() { ["name"] = Fields, ["replaces"] = PathOf( Fields ), ["main"] = "#ff8040", ["elements"] = list };
    }

    /// <summary>From black through violet and orange to light yellow, 256 × 4.</summary>
    private static byte[] Strip() {
        Vector3[] stops = [new( 0, 0, 0 ), new( 120, 0, 200 ), new( 255, 110, 0 ), new( 255, 250, 160 )];
        var rgba = new byte[256 * 4 * 4];
        for( var i = 0; i < 256 * 4; i++ ) {
            var at = i % 256 / 255f * ( stops.Length - 1 );
            var from = Math.Min( ( int )at, stops.Length - 2 );
            var colour = Vector3.Lerp( stops[from], stops[from + 1], at - from );
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = (( byte )colour.X, ( byte )colour.Y, ( byte )colour.Z, 255);
        }
        return FrameCapture.EncodePng( 256, 4, rgba );
    }

    /// <summary>White in the middle, black at the rim. The texture maker's own keep their shape in alpha, which a palette needs in the colours.</summary>
    private static byte[] Grey() {
        const int side = 128;
        var rgba = new byte[side * side * 4];
        for( var y = 0; y < side; y++ ) for( var x = 0; x < side; x++ ) {
            var light = 1 - Math.Min( 1, Vector2.Distance( new( x + 0.5f, y + 0.5f ), new( side / 2f ) ) * 2 / side );
            Array.Fill( rgba, ( byte )( light * 255 ), ( y * side + x ) * 4, 3 );
            rgba[( y * side + x ) * 4 + 3] = 255;
        }
        return FrameCapture.EncodePng( side, side, rgba );
    }

    private static JsonObject Data( JsonObject result ) => result["ok"]?.GetValue<bool>() == true ? result["data"]!.AsObject() : throw new InvalidOperationException( result["error"]?["message"]?.ToString() ?? result.ToJsonString() );
}
