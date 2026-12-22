#nullable enable
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli;

/// <summary>What the AI tools do, from the command line: `vfx adjust`, `vfx effect-guide` and the checks on all of it, `vfx ai-check`.</summary>
internal static class EffectCommands {
    internal static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static bool Good( JsonObject result ) => result["ok"]!.GetValue<bool>();

    internal static JsonObject Data( JsonObject result ) => Good( result ) ? result["data"]!.AsObject() : throw new InvalidOperationException( result.ToJsonString( Pretty ) );

    internal static string Id( JsonObject made ) => ( made["document"] ?? made )["id"]!.GetValue<string>();

    /// <summary>vfx adjust &lt;effect&gt; [--main #rrggbb --accent #rrggbb --size 1 --length 1 --brightness 1 --delay 0] [--picture x.png] [--out x.pmp|x.avfx]</summary>
    public static int Adjust( string path, Func<string, string?> option, bool overwrite ) {
        float Times( string name ) => option( name ) is { } text ? float.Parse( text, CultureInfo.InvariantCulture ) : 1;
        var session = new EditorSession();
        var id = Id( Data( session.Open( path ) ) );
        var adjusted = session.Adjust( id, EffectTemplates.ParseColour( option( "--main" ) ), EffectTemplates.ParseColour( option( "--accent" ) ), Times( "--size" ), Times( "--length" ), Times( "--brightness" ), int.TryParse( option( "--delay" ), out var later ) ? later : 0 );
        Console.WriteLine( adjusted.ToJsonString( Pretty ) );
        if( !Good( adjusted ) ) return 2;
        if( option( "--picture" ) is { } picture ) {
            var look = session.Look( id, view: option( "--view" ) ?? "side" );
            File.WriteAllBytes( picture, look.Png );
            Console.WriteLine( look.Info.ToJsonString( Pretty ) );
        }
        if( option( "--out" ) is not { } output ) return 0;
        var written = output.EndsWith( ".avfx" ) ? session.Save( id, output, overwrite ) : session.ExportMod( output, new ModExport.Info( Path.GetFileNameWithoutExtension( output ) ), null, null, false, overwrite, false );
        Console.WriteLine( written.ToJsonString( Pretty ) );
        return Good( written ) ? 0 : 2;
    }

    public static int Guide( string topic ) {
        var guide = new EditorSession().Guide( topic );
        Console.WriteLine( Good( guide ) ? guide["data"]!["guide"]!.ToString() : guide.ToJsonString( Pretty ) );
        return Good( guide ) ? 0 : 2;
    }

    /// <summary>
    /// vfx ai-check [--out folder]: everything an AI client can start from makes an effect that an export takes, wrong descriptions are
    /// refused with all of their mistakes, and changes of a whole effect do what they say and can be undone. Needs a graphics device, and
    /// the game or a mod with the effect that descriptions are built on.
    /// </summary>
    public static int Check( string? output ) {
        var bad = 0;
        void Expect( bool fine, string what, string detail = "" ) {
            if( !fine ) bad++;
            Console.WriteLine( $"{( fine ? "ok  " : "FAIL" )} {what}{( detail.Length > 0 ? $": {detail}" : "" )}" );
        }
        Console.WriteLine( $"built on {EffectStandIn.Use()}" );
        var session = new EditorSession();
        AvfxFile FileOf( string id ) => ( AvfxFile )session.OpenDocuments.First( d => d.Id == id ).File;
        if( output != null ) Directory.CreateDirectory( output );
        void Keep( string name, byte[] png ) { if( output != null ) File.WriteAllBytes( Path.Combine( output, $"{name}.png" ), png ); }

        // An effect that can be handed over: built without a word, seen, over at some time, and passed by the export's checks
        string? Whole( JsonObject made, string what, bool keep = false ) {
            if( !Good( made ) ) { Expect( false, what, made.ToJsonString( Pretty ) ); return null; }
            var data = made["data"]!;
            var id = Id( data.AsObject() );
            var measure = session.Measure( id );
            var written = session.ExportMod( Path.Combine( Path.GetTempPath(), $"vfx-ai-check-{Guid.NewGuid():N}.pmp" ), new ModExport.Info( "check" ), null, null, false, false, true );
            var said = data["warnings"]!.AsArray().Select( w => w!.ToString() ).Concat( written["data"]?["issues"]?.AsArray().Select( i => i!["message"]!.ToString() ) ?? [written.ToJsonString()] ).ToList();
            Expect( Good( written ) && said.Count == 0 && measure.Visible && measure.Ends, what, $"{measure.Frames} frames, {measure.Size:0.0} m, {EffectMeasure.Hex( measure.Main )}, at most {measure.Most}{( measure.Ends ? "" : ", never ends" )}{( said.Count > 0 ? $" — {string.Join( "; ", said )}" : "" )}" );
            if( keep ) return id;
            Data( session.Close( id ) );
            SkillReplace.Clear();
            return null;
        }

        // ----- the guide -----
        var guide = EffectGuide.Format();
        var parts = Directory.GetFiles( Path.Combine( EffectTemplates.Folder, "parts" ) ).Select( f => Path.GetFileName( f )! ).ToList();
        Expect( parts.Where( p => !guide.Contains( $"`{p}`" ) ).ToList() is { Count: 0 }, "the guide names every part", string.Join( ", ", parts.Where( p => !guide.Contains( $"`{p}`" ) ) ) );
        Expect( EffectShapes.All.All( s => guide.Contains( $"shape:{s.Id}" ) ) && TextureMaker.All.All( g => guide.Contains( g.Id ) ) && !guide.Contains( "{shapes}" ) && guide.Length < 40000, "every shape and generator", $"{guide.Length} characters" );
        Expect( EffectRecipe.Names.Where( n => !guide.Contains( n ) ).ToList() is { Count: 0 }, "and every field", string.Join( ", ", EffectRecipe.Names.Where( n => !guide.Contains( n ) ) ) );
        var sample = guide[( guide.IndexOf( "```json" ) + 7 )..];
        if( Whole( session.MakeEffect( JsonNode.Parse( sample[..sample.IndexOf( "```" )] )!.AsObject() ), "its example", true ) is { } shown ) { Keep( "guide", session.Look( shown, view: "front" ).Png ); Data( session.Close( shown ) ); SkillReplace.Clear(); }

        // ----- to start from -----
        foreach( var t in EffectTemplates.All() ) Whole( session.MakeEffect( Data( session.TemplateSpec( t.Id, new( new( 0.2f, 0.9f, 0.4f ), new( 1, 0.8f, 0.3f ), 1.5f, 0.75f ) ) )["spec"]!.AsObject() ), $"template {t.Id}, by its description" );
        foreach( var p in PresetLibrary.List( "effect" ) ) {
            Whole( session.ApplyPreset( p.Id, new( new( 0.2f, 0.9f, 0.4f ) ) ), $"preset {p.Name}" );
        }

        // ----- shapes, textures and fields -----
        static JsonObject Spec( string name, string elements ) => new() { ["name"] = name, ["main"] = "#3fa0ff", ["elements"] = JsonNode.Parse( elements ) };
        const string Fades = "\"alpha\":[{\"time\":0,\"value\":0},{\"time\":5,\"value\":1},{\"time\":30,\"value\":0}]";
        foreach( var s in EffectShapes.All ) Whole( session.MakeEffect( Spec( $"shape_{s.Id}", s.Help.StartsWith( "for emitFrom" )
            ? $"[{{\"model\":\"shape:plane\",\"texture\":\"parts/glow.png\",\"facing\":\"CameraBillboard\",\"scale\":0.1,\"count\":3,\"interval\":2,\"life\":20,\"emitFrom\":\"shape:{s.Id}?radius=0.8\",\"speed\":0.05,\"color\":\"main\"}}]"
            : $"[{{\"model\":\"shape:{s.Id}\",\"texture\":\"parts/wind.png\",\"position\":[0,1,0],\"doubleSided\":true,\"color\":\"main\",{Fades}}}]" ) ), $"shape {s.Id}" );
        Whole( session.MakeEffect( Spec( "fields", $$"""
            [{ "name": "layers", "model": "shape:ball", "texture": "make:FbmNoise2?size=128&tiling=1", "end": 40, "position": [0, 1, 0], "color": "#ff8040", "brightness": [{"time":0,"value":0.5},{"time":20,"value":2}], {{Fades}},
               "uv": { "scale": [2, 1], "scroll": [{"time":0,"value":[0,0]},{"time":40,"value":[1,0]}] }, "layers": [{ "texture": "parts/hex.png", "color": "multiply", "alpha": "Max", "scroll": [0.02, 0] }],
               "fresnel": { "edge": [1, 1, 1], "middle": "main", "power": 2 }, "distortion": { "texture": "parts/smoke.png", "power": 0.1, "uvOf": 0 } },
             { "name": "mask", "model": "shape:tube?top=0.5&height=2", "texture": "parts/strands.png", "mask": "parts/cracks.png", "maskScroll": [0, 0.02], "maskBorder": "Mirror", "border": "Repeat", "blend": "blend", "priority": 5, "start": 5, "end": 35, "doubleSided": true, "color": "accent-light", {{Fades}} },
             { "name": "copies", "model": "parts/petal.glb", "texture": "parts/petal.png", "blend": "Blend", "solid": true, "life": 30, "interval": 4, "count": 2, "emitFrom": "shape:rise", "speed": 0.04, "speedScale": [{"time":0,"value":1},{"time":30,"value":0}], "emitScale": 1.5,
               "positionRandom": [0.2, 0, 0.2], "rotationRandom": [180, 180, 180], "scale": 0.1, "carry": { "position": [0, 0.5, 0], "rotation": [{"time":0,"value":[0,0,0]},{"time":60,"value":[0,360,0]}] }, "color": "white-dark" },
             { "name": "palette", "model": "shape:plane", "texture": "parts/smoke.png", "facing": "CameraBillboard", "position": [0, 2, 0], "palette": { "texture": "make:Gradation?size=64", "offset": [{"time":0,"value":0},{"time":30,"value":0.5}] }, {{Fades}} },
             { "name": "flies", "model": "parts/quad.glb", "texture": "parts/star.png", "facing": "CameraBillboard", "scale": 0.3, "bind": { "to": "caster", "point": 33, "travel": 15 }, "end": 15, "color": "main" },
             { "name": "quaternion", "model": "shape:plane?height=0.2", "texture": "parts/beam.png", "quaternion": [0, 0, 0, 1], "position": [1, 1, 0], "life": 30, {{Fades}} }]
            """ ) ), "every field" );
        var strange = TextureMaker.All.Where( g => g.Id != "Image" ).Where( ( _, i ) => i % 6 == 0 ).ToList();
        Whole( session.MakeEffect( Spec( "made", $"[{string.Join( ",", strange.Select( ( g, i ) => $"{{\"name\":\"{g.Id}\",\"model\":\"shape:plane?width=0.4&height=0.4\",\"texture\":\"make:{g.Id}?size=64\",\"position\":[{( i % 6 - 2.5f ).ToString( CultureInfo.InvariantCulture )},{i / 6 + 0.5f},0],\"brightness\":2,{Fades}}}" ) )}]" ) ), $"textures made on the spot: {string.Join( ", ", strange.Select( g => g.Id ) )}" );

        // ----- mistakes -----
        var wrong = session.MakeEffect( Spec( "wrong", """
            [{ "name": "a", "model": "parts/quat.glb", "textur": "parts/glow.png", "start": 30, "end": 10 },
             { "name": "b", "model": "shape:rnig", "texture": "make:Ring?Radus=1", "blend": "Glow", "color": "red", "alpha": [{"time":0}], "scale": [1, 2] },
             { "name": "c", "texture": "parts/glow.png", "count": 0, "position": [{"time":0,"value":[0,0,0]},{"time":0,"value":[1,0,0]}] }]
            """ ) );
        var mistakes = wrong["data"]?["errors"]?.AsArray().Select( e => e!.ToString() ).ToList() ?? [];
        Expect( !Good( wrong ) && mistakes.Count == 11 && mistakes.Any( m => m.Contains( "quad.glb?" ) ) && mistakes.Any( m => m.Contains( "texture?" ) ), "all mistakes at once, with what was likely meant", $"{mistakes.Count}\n       {string.Join( "\n       ", mistakes )}" );
        Expect( session.OpenDocuments.Count == 0 && SkillReplace.Loose.Count == 0, "and nothing is left of it" );

        // ----- made again, changed, undone -----
        JsonObject Slash( float size = 1 ) => Data( session.TemplateSpec( "slash", new( Size: size ) ) )["spec"]!.AsObject();
        Data( session.MakeEffect( Slash(), "again" ) );
        Data( session.MakeEffect( Slash( 2 ), "again" ) );
        Expect( session.OpenDocuments.Count == 1, "the same name again replaces the first" );
        var late = session.OpenDocuments.First().Id;
        var (soon, bytes) = (session.Measure( late ), FileOf( late ).ToBytes());
        var started = session.Adjust( late, delay: 15 );
        var later = session.Measure( late );
        Expect( Good( started ) && later.First == soon.First + 15 && later.Frames == soon.Frames + 15, "it can start later", $"{soon.First}-{soon.Frames} → {later.First}-{later.Frames}{( Good( started ) ? "" : started.ToJsonString() )}" );
        Expect( !Good( session.Adjust( late, delay: -20 ) ), "but not before it begins" );
        Expect( Good( session.Undo( late ) ) && FileOf( late ).ToBytes().AsSpan().SequenceEqual( bytes ), "and back" );
        foreach( var d in session.OpenDocuments.ToList() ) Data( session.Close( d.Id ) );
        SkillReplace.Clear();

        foreach( var t in EffectTemplates.All() ) {
            var id = Id( Data( session.MakeTemplate( t.Id, new( new( 1, 0.25f, 0.1f ), new( 0.15f, 0.3f, 1 ) ) ) ) );
            var file = FileOf( id );
            var (start, before) = (file.ToBytes(), session.Measure( id ));
            var adjusted = session.Adjust( id, new( 0.1f, 1, 0.3f ), null, 1.5f, 0.5f, 0.8f );
            if( !Good( adjusted ) ) { Expect( false, $"change {t.Id}", adjusted.ToJsonString( Pretty ) ); continue; }
            var (changed, after) = (file.ToBytes(), session.Measure( id ));
            Data( session.Undo( id ) );
            var undone = file.ToBytes().AsSpan().SequenceEqual( start );
            Data( session.Redo( id ) );
            var redone = file.ToBytes().AsSpan().SequenceEqual( changed );
            float length = after.Frames / ( float )before.Frames, size = after.Size / before.Size;
            // Not all of what it measures grows: a trail flies as far as the target is away
            var green = EffectMeasure.HueApart( after.Main, new( 0.1f, 1, 0.3f ) ) < 15;
            Expect( undone && redone && Math.Abs( length - 0.5f ) < 0.06f && size is > 1.2f and < 1.65f && green && after.Ends, $"change {t.Id}", $"length ×{length:0.00}, size ×{size:0.00}, {EffectMeasure.Hex( before.Main )} → {EffectMeasure.Hex( after.Main )}{( undone ? "" : ", undo differs" )}{( redone ? "" : ", redo differs" )}" );
            if( t.Id is "slash" or "magic_circle" ) {
                var look = session.Look( id );
                Keep( t.Id, look.Png );
                Expect( look.Info["change"]!["length"]!.ToString().StartsWith( "×0.5" ) && look.Info["problems"]!.AsArray().Count == 0 && look.Info["now"]!["light"]!.GetValue<double>() > 0, $"look at {t.Id}", look.Info["change"]!.ToJsonString( Pretty )[..Math.Min( 700, look.Info["change"]!.ToJsonString( Pretty ).Length )] + " " + look.Info["problems"]!.ToJsonString( Pretty ) );
            }
            Data( session.Close( id ) );
            SkillReplace.Clear();
        }

        Console.WriteLine( bad == 0 ? "ai: all fine" : $"ai: {bad} problems" );
        return bad == 0 ? 0 : 1;
    }
}
