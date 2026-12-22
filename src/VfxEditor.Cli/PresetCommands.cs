#nullable enable
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Formats.TextureFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VfxEditor.Utils;

namespace VfxEditor.Cli;

/// <summary>`vfx preset`: the user's own presets from the command line, and the checks on them.</summary>
internal static class PresetCommands {
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static bool Good( JsonObject result ) => result["ok"]!.GetValue<bool>();

    private static int Show( JsonObject result ) {
        Console.WriteLine( result.ToJsonString( Pretty ) );
        return Good( result ) ? 0 : 2;
    }

    public static int Run( List<string> args, Dictionary<string, string?> options, bool overwrite ) {
        var session = new EditorSession();
        var action = args.Count == 0 ? "list" : args[0].ToLowerInvariant();
        string Named( string what ) => args.Count > 1 ? args[1] : throw new ArgumentException( $"vfx preset {action} <{what}>" );
        string Opened( string path ) {
            var opened = session.Open( path );
            return Good( opened ) ? opened["data"]!["id"]!.GetValue<string>() : throw new ArgumentException( opened["error"]!["message"]!.ToString() );
        }
        switch( action ) {
            case "list": {
                foreach( var p in PresetLibrary.List( options["--kind"] ) ) {
                    var seconds = p.Info["frames"] is JsonValue frames ? $" ({frames.GetValue<int>() / 30f:0.0} s)" : "";
                    Console.WriteLine( $"{p.Id}  {p.Kind,-8} {( p.Category.Length > 0 ? $"[{p.Category}] " : "" )}{p.Name}{seconds}{( p.Description.Length > 0 ? $"  {p.Description}" : "" )}" );
                }
                return 0;
            }
            case "save":
                return Show( session.SavePreset( Opened( Named( "effect" ) ), options["--name"] ?? "", options["--category"], options["--about"], options["--nodes"]?.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) ) );
            case "make": {
                float Times( string option ) => options[option] is not { } text ? 1 : float.TryParse( text, CultureInfo.InvariantCulture, out var v ) ? v : throw new ArgumentException( $"{option}: {text}" );
                var chosen = new EffectTemplates.Options( EffectTemplates.ParseColour( options["--main"] ), EffectTemplates.ParseColour( options["--accent"] ), Times( "--size" ), Times( "--length" ), options["--name"], options["--replaces"] );
                var into = options["--into"] is { } other ? Opened( other ) : null;
                var made = session.ApplyPreset( Named( "preset" ), chosen, into );
                if( Show( made ) != 0 ) return 2;
                var id = into ?? made["data"]!["document"]!["id"]!.GetValue<string>();
                if( options["--render"] is { } picture ) {
                    var frames = PresetLibrary.Find( args[1], "effect" ).Info["frames"]?.GetValue<int>() ?? 60;
                    File.WriteAllBytes( picture, session.RenderSequence( id, 0, Math.Max( 9, ( int )( frames * chosen.Length ) - 1 ), 12, 400, 300, new EditorSession.RenderRequest { View = options["--view"] ?? "side" } ).Png );
                }
                if( options["--out"] is not { } output ) return 0;
                return Show( output.EndsWith( ".avfx" ) ? session.Save( id, output, overwrite ) : session.ExportMod( output, new ModExport.Info( Path.GetFileNameWithoutExtension( output ) ), null, null, false, overwrite, false ) );
            }
            case "edit": return Show( session.UpdatePreset( Named( "preset" ), options["--name"], options["--category"], options["--about"] ) );
            case "delete": return Show( session.DeletePreset( Named( "preset" ) ) );
            case "export": return Show( session.ExportPresets( [.. args.Skip( 2 )], Named( "x.vfxpreset" ), overwrite ) );
            case "import": return Show( session.ImportPresets( Named( "x.vfxpreset" ) ) );
            default: throw new ArgumentException( "vfx preset [list|save|make|edit|delete|export|import]" );
        }
    }

    // ===== Checks =====

    /// <summary>
    /// `vfx preset-check`: builds an effect that needs no game files and takes it through everything presets do. Works in a folder of its
    /// own; the user's presets are not touched. `--out folder` also keeps pictures of what it made and the shared file.
    /// </summary>
    public static int Check( string? output ) {
        var folder = Path.Combine( Path.GetTempPath(), $"vfx-preset-check-{Guid.NewGuid():N}" );
        Directory.CreateDirectory( folder );
        var before = Environment.GetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR" );
        Environment.SetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR", folder );
        try { return Check( folder, output ); }
        finally {
            Environment.SetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR", before );
            Directory.Delete( folder, true );
        }
    }

    private static int Check( string folder, string? output ) {
        var (session, bad) = (new EditorSession(), 0);
        void Expect( bool fine, string what, string detail = "" ) {
            if( !fine ) bad++;
            Console.WriteLine( $"{( fine ? "ok  " : "FAIL" )} {what}{( detail.Length > 0 ? $": {detail}" : "" )}" );
        }
        JsonObject Data( JsonObject result ) => Good( result ) ? result["data"]!.AsObject() : throw new InvalidOperationException( result.ToJsonString( Pretty ) );
        bool Refused( Func<JsonObject> action ) => !Good( action() );
        static JsonArray Keys( params (int Time, float Value)[] keys ) => new( [.. keys.Select( k => ( JsonNode )new JsonObject { ["time"] = k.Time, ["value"] = k.Value } )] );
        static JsonArray Colours( params (int Time, float R, float G, float B)[] keys ) => new( [.. keys.Select( k => ( JsonNode )new JsonObject { ["time"] = k.Time, ["value"] = new JsonArray( k.R, k.G, k.B ) } )] );
        static AvfxFile Read( byte[] data ) => ( AvfxFile )FormatRegistry.Parse( data, "x.avfx", verify: true );
        AvfxFile Made( string path ) => Read( File.ReadAllBytes( SkillReplace.Resolve( path )! ) );
        static float Hue( Vector3 c ) => EffectAdjust.ToHsv( c ).X;
        static bool Near( float a, float b, float by = 0.02f ) => MathF.Abs( a - b ) <= by * MathF.Max( 1, MathF.Abs( b ) );
        static Vector3 Colour( JsonNode? node ) => new( node![0]!.GetValue<float>(), node[1]!.GetValue<float>(), node[2]!.GetValue<float>() );

        // A red spray that flies up out of a ball and a blue ring of sparks beside it, with a red and a grey texture of their own
        var id = Data( session.Open( Path.Combine( AppContext.BaseDirectory, "Files", "default_vfx.avfx" ) ) )["id"]!.GetValue<string>();
        var file = ( AvfxFile )session.OpenDocuments.First( d => d.Id == id ).File;
        var links = new EffectLinks( file );
        links.CreateSet();
        links.CreateSet();
        void Set( string path, JsonNode value ) => Data( session.Set( id, new JsonObject { ["path"] = $"Main.{path}.Value", ["value"] = value } ) );
        void Curve( string path, JsonArray keys ) => Data( session.Curve( id, $"Main.{path}", keys, "Const", "Const", null ) );
        for( var i = 0; i < 2; i++ ) {
            Set( $"Emitters[{i}].Life.Value", 20 );
            Curve( $"Emitters[{i}].CreateInterval", Keys( (0, 4) ) );
            Curve( $"Emitters[{i}].CreateCount", Keys( (0, 1) ) );
            Set( $"Particles[{i}].Life.Value", 30 );
            Set( $"Timelines[0].Items[{i}].EndTime", 40 );
            Set( $"Emitters[{i}].Particles[0].CreateTime", 0 ); // at the interval
        }
        Set( "Emitters[0].Type", "SphereModel" );
        var ball = ( AvfxEmitterDataSphereModel )file.Main.Emitters[0].GetData();
        EffectBatch.SetKeys( file, [(ball.Radius, [(AvfxFormat.Enums.KeyType.Linear, 0, new( 1, 1, 0.5f ))]), (ball.InjectionSpeed, [(AvfxFormat.Enums.KeyType.Linear, 0, new( 1, 1, 0.05f ))])] );
        Curve( "Emitters[0].Position.Y", Keys( (0, 1), (20, 2) ) );
        Curve( "Particles[0].Gravity", Keys( (0, -0.002f) ) );
        Curve( "Particles[0].Scale.X", Keys( (0, 0.4f), (30, 0.1f) ) );
        Curve( "Particles[0].Color.RGB", Colours( (0, 1, 0.3f, 0.2f), (30, 0.6f, 0.05f, 0) ) );
        Curve( "Particles[1].Color.RGB", Colours( (0, 0.2f, 0.4f, 1), (30, 1, 1, 1) ) );
        Curve( "Particles[1].Position.X", Keys( (0, 1.5f) ) );
        static byte[] Picture( Func<int, int, (int R, int G, int B)> at ) {
            var pixels = new byte[64 * 64 * 4];
            for( var y = 0; y < 64; y++ ) for( var x = 0; x < 64; x++ ) {
                var (r, g, b) = at( x, y );
                (pixels[( y * 64 + x ) * 4], pixels[( y * 64 + x ) * 4 + 1], pixels[( y * 64 + x ) * 4 + 2], pixels[( y * 64 + x ) * 4 + 3]) = (( byte )r, ( byte )g, ( byte )b, ( byte )Math.Clamp( 280 - 9 * Math.Sqrt( ( x - 32 ) * ( x - 32 ) + ( y - 32 ) * ( y - 32 ) ), 0, 255 ));
            }
            return FrameCapture.EncodePng( 64, 64, pixels );
        }
        EditorSession.UseImage( file, Picture( ( x, _ ) => x < 32 ? (240, 60, 40) : (255, 255, 255) ), "red", [file.Main.Particles[0]] );
        EditorSession.UseImage( file, Picture( ( x, y ) => (x * 4, x * 4, x * 4) ), "grey", [file.Main.Particles[1]] );
        new EffectBatch( file, file.Main.Textures.Where( t => t.Parents.Count == 0 ).ToList() ).Delete(); // the ones new particles start with
        // The blue one bursts into sparks that fly off and fall
        Set( "Particles[1].Type", "Powder" );
        Set( "Particles[1].SimpleAnimEnable", true );
        var burst = file.Main.Particles[1].Simple;
        burst.SetAssigned( true );
        foreach( var (field, value) in new[] { (burst.CreateCount, 60), (burst.CreateIntervalCount, 60), (burst.CreateIntervalLife, 30), (burst.BlockNum, 1), (burst.UvCellU, 1), (burst.UvCellV, 1) } ) { field.SetAssigned( true ); field.Value = value; }
        foreach( var (field, value) in new[] {
            (burst.VelMin, 0.04f), (burst.VelMax, 0.06f), (burst.CoordAccuracyX, 0.995f), (burst.CoordAccuracyY, 0.995f), (burst.CoordAccuracyZ, 0.995f), (burst.CoordGraY, -0.003f), (burst.CreateAreaX, 0.2f),
            (burst.ScaleXStart, 0.1f), (burst.ScaleYStart, 0.1f), (burst.ScaleXEnd, 0.05f), (burst.ScaleYEnd, 0.05f), (burst.ScaleRandX0, 1), (burst.ScaleRandX1, 1), (burst.ScaleRandY0, 1), (burst.ScaleRandY1, 1), (burst.ScaleCurve, 1),
        } ) { field.SetAssigned( true ); field.Value = value; }
        burst.Colors.SetAssigned( true );
        burst.Frames.SetAssigned( true );
        (burst.Colors.Color1.Value, burst.Colors.Color2.Value, burst.Colors.Color3.Value, burst.Colors.Color4.Value) = (new( 0.2f, 0.4f, 1, 1 ), Vector4.One, Vector4.One, new( 1, 1, 1, 0 ));
        (burst.Frames.Frame1.Value, burst.Frames.Frame2.Value, burst.Frames.Frame3.Value, burst.Frames.Frame4.Value) = (0, 10, 20, 30);
        file.Main.Particles[0].Renamed = "红色喷泉";
        file.Main.Particles[1].Renamed = "蓝色";
        var source = file.ToBytes();

        // ----- keeping -----
        var saved = Data( session.SavePreset( id, "测试特效", "战斗", "说明" ) );
        var kept = saved["preset"]!;
        Expect( file.ToBytes().AsSpan().SequenceEqual( source ), "keeping an effect leaves it alone" );
        Expect( Near( Hue( Colour( kept["info"]!["main"] ) ), 6, 8 ) && Near( Hue( Colour( kept["info"]!["accent"] ) ), 225, 0.05f ), "main and second colour found", $"{kept["info"]!["main"]!.ToJsonString()} {kept["info"]!["accent"]?.ToJsonString()}" );
        Expect( kept["files"]!.AsArray().Count == 2 && kept["files"]!.AsArray().All( f => f!["path"]!.ToString().StartsWith( "vfx/custom/preset/" ) ), "both textures come along", kept["files"]!.ToJsonString() );
        Expect( kept["thumbnail"] != null || saved["warnings"]!.AsArray().Any( w => w!.ToString().Contains( "thumbnail" ) ), "thumbnail", kept["thumbnail"]?.ToString() ?? "none can be drawn here" );
        Expect( PresetLibrary.Root.StartsWith( Path.GetFullPath( folder ), StringComparison.OrdinalIgnoreCase ), "in a folder of its own" );
        Expect( Data( session.SavePreset( id, "测试特效" ) )["preset"]!["name"]!.ToString() == "测试特效 2", "a second one of the same name gets a number" );

        // ----- parts -----
        var part = Read( PresetLibrary.Find( Data( session.SavePreset( id, "只有蓝色", nodes: ["particle:1"] ) )["preset"]!["id"]!.ToString() ).ReadMain() );
        Expect( part.Main.Particles.Count == 1 && part.Main.Emitters.Count == 1 && part.Main.Timelines.Count == 1 && part.Main.Timelines[0].Items.Count == 1 && part.Main.Binders.Count == 1 && part.Main.Textures.Count == 1 && part.Verified == VerifiedStatus.VERIFIED,
            "one particle takes only its own chain", $"{part.Main.Particles.Count} particles, {part.Main.Emitters.Count} emitters, {part.Main.Timelines[0].Items.Count} entries, {part.Main.Textures.Count} textures" );
        Expect( Refused( () => session.SavePreset( id, "x", nodes: ["texture:0"] ) ), "a texture alone is refused" );

        // ----- the same again -----
        SkillReplace.Clear(); // as if the program had been started anew
        var same = Data( session.ApplyPreset( "测试特效", new() ) );
        Expect( File.ReadAllBytes( SkillReplace.Resolve( same["effect"]!.ToString() )! ).AsSpan().SequenceEqual( PresetLibrary.Find( "测试特效" ).ReadMain() ), "nothing chosen changes nothing" );
        Expect( same["warnings"]!.AsArray().Count == 0 && same["textures"]!.AsArray().Count == 2, "its textures are there without the first effect", same["warnings"]!.ToJsonString() );
        var opened = ( AvfxFile )session.OpenDocuments.First( d => d.Id == same["document"]!["id"]!.ToString() ).File;
        Expect( opened.Main.Particles[0].Renamed == "红色喷泉", "names are kept", opened.Main.Particles[0].Renamed );

        // ----- other colours -----
        var green = Data( session.ApplyPreset( "测试特效", new( new( 0.1f, 1, 0.1f ), new( 1, 0.9f, 0.1f ), Name: "green" ) ) );
        var recoloured = Made( green["effect"]!.ToString() );
        Vector3 Key( int p, int k ) => recoloured.Main.Particles[p].Color.RGB.Keys[k].Data.Value;
        Expect( Near( Hue( Key( 0, 0 ) ), 120, 0.1f ) && Near( Hue( Key( 0, 1 ) ), 120, 0.1f ) && Near( Hue( Key( 1, 0 ) ), 54, 0.1f ), "both colours change", $"{Key( 0, 0 )} {Key( 0, 1 )} {Key( 1, 0 )}" );
        var spark = recoloured.Main.Particles[1].Simple.Colors;
        Expect( Near( Hue( new( spark.Color1.Value.X, spark.Color1.Value.Y, spark.Color1.Value.Z ) ), 54, 0.1f ) && spark.Color4.Value == new Vector4( 1, 1, 1, 0 ), "so do the sparks", $"{spark.Color1.Value}" );
        Expect( Key( 1, 1 ) == Vector3.One, "white stays white" );
        var painted = green["textures"]!.AsArray().Select( t => t!.ToString() ).Single( t => t.StartsWith( "vfx/custom/green/" ) );
        var texture = TextureDataFile.LoadFromLocal( SkillReplace.Resolve( painted ) );
        Vector3 Pixel( int x ) => new( texture.ImageData[( 32 * 64 + x ) * 4], texture.ImageData[( 32 * 64 + x ) * 4 + 1], texture.ImageData[( 32 * 64 + x ) * 4 + 2] );
        Expect( Near( Hue( Pixel( 16 ) ), 120, 0.12f ) && Pixel( 48 ).X > 240 && Pixel( 48 ).Z > 240, "the coloured texture is painted over", $"{Pixel( 16 )} {Pixel( 48 )}" );
        Expect( green["textures"]!.AsArray().Count == 2, "and the old one is not left behind", green["textures"]!.ToJsonString() );

        // An effect without a colour of its own is multiplied with the new one, once
        var plain = Data( session.Open( Path.Combine( AppContext.BaseDirectory, "Files", "default_vfx.avfx" ) ) )["id"]!.GetValue<string>();
        new EffectLinks( ( AvfxFile )session.OpenDocuments.First( d => d.Id == plain ).File ).CreateSet();
        Data( session.SavePreset( plain, "白色" ) );
        var tinted = Made( Data( session.ApplyPreset( "白色", new( new( 1, 0.5f, 0 ) ) ) )["effect"]!.ToString() );
        var shades = new AvfxRuntime( tinted );
        for( var i = 0; i < 5; i++ ) shades.Step();
        var shade = shades.Particles.Select( p => p.Color ).FirstOrDefault();
        Expect( shade.X > 0 && Near( shade.Y / shade.X, 0.5f ) && shade.Z == 0, "a white effect takes the colour", $"{shade}" );
        Data( session.DeletePreset( "白色" ) );

        // ----- size and length: the same picture, larger and slower -----
        foreach( var (size, length) in new[] { (2f, 1f), (0.5f, 1f), (1f, 2f), (1f, 0.5f), (3f, 3f) } ) {
            var changed = Made( Data( session.ApplyPreset( "测试特效", new( Size: size, Length: length, Name: "sized" ) ) )["effect"]!.ToString() );
            AvfxRuntime one = new( Made( same["effect"]!.ToString() ) ), other = new( changed );
            const int At = 24;
            for( var i = 0; i < At; i++ ) one.Step();
            for( var i = 0; i < ( int )( At * length ); i++ ) other.Step();
            static float Reach( AvfxRuntime r ) => r.Particles.Where( p => p.Node.GetIdx() == 0 ).Max( p => p.Position.Length() );
            static float Largest( AvfxRuntime r ) => r.Particles.Max( p => p.Size.X );
            // The oldest burst: how far its sparks are from where it is, how far they have fallen and how large they are
            static (float Far, float Fallen, float Large) Sparks( AvfxRuntime r ) {
                var p = r.Particles.Where( p => p.Simple != null ).MaxBy( p => p.Age )!;
                var live = p.Simple.Sparks.Where( s => s.Live ).ToList();
                var places = live.Select( s => p.Simple.WorldPosition( s, p.World ) - p.Position ).ToList();
                return (places.Average( v => v.Length() ), places.Average( v => v.Y ), live.Average( s => s.Size.X ));
            }
            var (a, b) = (Sparks( one ), Sparks( other ));
            var text = $"{one.Particles.Count} and {other.Particles.Count} particles, reach {Reach( one ):0.00} and {Reach( other ):0.00}, {Largest( one ):0.00} and {Largest( other ):0.00} large, sparks {a} and {b}";
            var fine = one.Particles.Count >= 10 && Math.Abs( other.Particles.Count - one.Particles.Count ) <= 1 && Near( Reach( other ) / size, Reach( one ), 0.06f ) && Near( Largest( other ) / size, Largest( one ), 0.05f )
                && Near( b.Far / size / a.Far, 1, 0.15f ) && Math.Abs( b.Fallen / size - a.Fallen ) < 0.12f && Near( b.Large / size / a.Large, 1, 0.05f );
            for( var i = 0; i < 80 * length + 10; i++ ) other.Step();
            Expect( fine && other.Particles.Count == 0 && changed.Verified == VerifiedStatus.VERIFIED, $"size {size}, length {length}", $"{text}, {other.Particles.Count} left at the end" );
        }
        Expect( Refused( () => session.ApplyPreset( "测试特效", new( Size: 50 ) ) ) && Refused( () => session.ApplyPreset( "测试特效", new( Length: 100 ) ) ) && Refused( () => session.ApplyPreset( "没有", new() ) ), "impossible wishes are refused" );

        // ----- into an open effect -----
        var host = Data( session.Open( Path.Combine( AppContext.BaseDirectory, "Files", "default_weapon.avfx" ) ) )["id"]!.GetValue<string>();
        var weapon = ( AvfxFile )session.OpenDocuments.First( d => d.Id == host ).File;
        var (was, emitters, starts) = (weapon.ToBytes(), weapon.Main.Emitters.Count, weapon.Main.Schedulers[0].Items.Count);
        var added = Data( session.ApplyPreset( "测试特效", new( Size: 2 ), host ) );
        var merged = Read( weapon.ToBytes() );
        Expect( merged.Verified == VerifiedStatus.VERIFIED && merged.Main.Emitters.Count == emitters + 2 && merged.Main.Schedulers[0].Items.Count == starts + 1 && merged.Main.Particles.Count == 2, "added to an open effect", added["added"]!.ToJsonString() );
        Expect( weapon.Main.Particles.Any( p => p.Renamed == "红色喷泉" ), "names come along", string.Join( ", ", weapon.Main.Particles.Select( p => p.Renamed ) ) );
        var both = new AvfxRuntime( merged );
        for( var i = 0; i < 10; i++ ) both.Step();
        Expect( both.Particles.Count > 0, "and it plays there", $"{both.Particles.Count} particles" );
        Data( session.Undo( host ) );
        Expect( weapon.ToBytes().AsSpan().SequenceEqual( was ), "one undo takes it out again" );

        // ----- the library -----
        var name = Data( session.UpdatePreset( "测试特效 2", "改了名", "日常" ) )["preset"]!;
        Expect( name["name"]!.ToString() == "改了名" && name["category"]!.ToString() == "日常" && Data( session.ListPresets( category: "日常" ) )["presets"]!.AsArray().Count == 1, "renamed and sorted" );
        var pack = Path.Combine( folder, "all.vfxpreset" );
        Data( session.ExportPresets( [], pack ) );
        Expect( Refused( () => session.ExportPresets( [], pack ) ), "an export is not written over by accident" );
        Expect( Data( session.ImportPresets( pack ) )["alreadyHere"]!.AsArray().Count == 3, "what is here is not taken in twice" );
        var original = PresetLibrary.Find( "测试特效" );
        var data = original.ReadMain();
        Data( session.DeletePreset( original.Id ) );
        Expect( Refused( () => session.ApplyPreset( "测试特效", new() ) ), "deleted" );
        Expect( Data( session.ImportPresets( pack ) )["added"]!.AsArray().Count == 1 && PresetLibrary.Find( original.Id ).ReadMain().AsSpan().SequenceEqual( data ), "and back from the file, the same" );
        Expect( Data( session.ApplyPreset( original.Id, new( Name: "back" ) ) )["textures"]!.AsArray().Count == 2, "with its textures" );

        // Other kinds use the same library
        var material = PresetLibrary.Add( "material", "金属", "", "", "material.json", "{}"u8.ToArray(), [(new( "a.tex", "chara/a.tex", "" ), [1, 2, 3])] );
        Expect( PresetLibrary.List( "material" ).Count == 1 && material.Read( "a.tex" ).Length == 3 && Refused( () => session.ApplyPreset( "金属", new() ) ), "a material preset sits beside them" );

        // ----- files made to do harm, or broken -----
        string Broken( string what, Action<ZipArchive> change ) {
            var path = Path.Combine( folder, $"{what}.vfxpreset" );
            File.Copy( pack, path );
            using var zip = ZipFile.Open( path, ZipArchiveMode.Update );
            change( zip );
            return path;
        }
        static void Rewrite( ZipArchive zip, string entry, Func<string, string> change ) {
            string text;
            using( var reader = new StreamReader( zip.GetEntry( entry )!.Open() ) ) text = reader.ReadToEnd();
            zip.GetEntry( entry )!.Delete();
            using var writer = new StreamWriter( zip.CreateEntry( entry ).Open() );
            writer.Write( change( text ) );
        }
        var about = $"{original.Id}/preset.json";
        var count = PresetLibrary.List().Count;
        Expect( Refused( () => session.ImportPresets( Broken( "outside", z => Rewrite( z, about, t => t.Replace( "\"effect.avfx\"", "\"../../effect.avfx\"" ) ) ) ) ), "a path out of the folder is refused" );
        Expect( Refused( () => session.ImportPresets( Broken( "newer", z => Rewrite( z, "pack.json", t => t.Replace( "\"version\": 1", "\"version\": 99" ) ) ) ) ), "a newer version is refused" );
        Expect( Refused( () => session.ImportPresets( Broken( "missing", z => z.GetEntry( $"{original.Id}/effect.avfx" )!.Delete() ) ) ), "a missing file is noticed" );
        File.WriteAllBytes( Path.Combine( folder, "junk.vfxpreset" ), [1, 2, 3, 4] );
        Expect( Refused( () => session.ImportPresets( Path.Combine( folder, "junk.vfxpreset" ) ) ), "something else is refused" );
        Expect( PresetLibrary.List().Count == count, "and none of them left anything" );
        Data( session.DeletePreset( original.Id ) );
        var evil = Data( session.ImportPresets( Broken( "evil", z => Rewrite( z, about, t => t.Replace( "vfx/custom/preset/", "chara/human/" ) ) ) ) );
        Expect( evil["added"]!.AsArray().Count == 1 && Refused( () => session.ApplyPreset( original.Id, new() ) ) && !SkillReplace.Loose.Keys.Any( k => k.StartsWith( "chara/" ) ), "a preset cannot replace the game's files" );

        if( output != null ) {
            Directory.CreateDirectory( output );
            File.Copy( pack, Path.Combine( output, "presets.vfxpreset" ), true );
            Data( session.DeletePreset( original.Id ) );
            Data( session.ImportPresets( pack ) );
            foreach( var (called, options) in new (string, EffectTemplates.Options)[] { ("same", new()), ("green-yellow", new( new( 0.1f, 1, 0.1f ), new( 1, 0.9f, 0.1f ) )), ("larger", new( Size: 2 )), ("longer", new( Length: 2 )) } ) {
                var shown = Data( session.ApplyPreset( original.Id, options with { Name = called } ) )["document"]!["id"]!.ToString();
                File.WriteAllBytes( Path.Combine( output, $"{called}.png" ), session.RenderSequence( shown, 5, ( int )( 45 * options.Length ), 4, 400, 300, new EditorSession.RenderRequest() ).Png );
            }
        }

        Console.WriteLine( bad == 0 ? "presets: all fine" : $"presets: {bad} problems" );
        return bad == 0 ? 0 : 1;
    }
}
