using System.Text;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli;

/// <summary>
/// Self-check of material settings and presets with a shader package and materials made up here, so that it runs without the game.
/// The numbers mean nothing; that the game's own packages list all of their constants is for "vfx material survey" to show.
/// </summary>
internal static class MaterialCheck {
    private const uint Alpha = 0x29AC0223, KeyA = 0xB616DC5A, KeyB = 0xD2777173, On = 0x5CC605B5, Off = 0x600EF9DF, Plain = 0x4242B842;
    private const string Shader = "vfxcheck.shpk", Material = "chara/equipment/e9999/material/v0001/mt_c0101e9999_top_a.mtrl";
    private const int Constants = 81;

    public static int Run( string files ) {
        var bad = 0;
        void Check( string what, bool fine ) { if( !fine ) bad++; Console.WriteLine( $"{( fine ? "PASS" : "FAIL" )}  {what}" ); }
        static bool Refused( Action action ) { try { action(); return false; } catch( ArgumentException ) { return true; } }

        var folder = files ?? Path.Combine( StudioPaths.WorkTempDir, $"material-check-{Guid.NewGuid():N}" );
        Directory.CreateDirectory( folder );
        var library = Environment.GetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR" );
        var mod = Path.Combine( folder, "material-check.pmp" );
        try {
            // A mod with the package and a material in it; the package is found through the mod, as one of the game's would be
            var (package, bytes) = (Path.Combine( folder, Shader ), Path.Combine( folder, "check.mtrl" ));
            File.WriteAllBytes( package, Package() );
            File.WriteAllBytes( bytes, Mtrl( Shader, [(Alpha, [0.5f]), (0x1000u + 2, [1, 2, 3])], [(KeyA, Off)], [("g_SamplerNormal", "chara/equipment/e9999/texture/v01_c0101e9999_top_n.tex")] ) );
            var made = new EditorSession().ExportMod( mod, new ModExport.Info( "Material check" ), null, [$"shader/sm5/shpk/{Shader}={package}", $"{Material}={bytes}"], false, true, false );
            Check( $"the test mod is written {( made["ok"]!.GetValue<bool>() ? "" : made.ToJsonString() )}", made["ok"]!.GetValue<bool>() );
            EffectMod.Use( mod );
            Environment.SetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR", Path.Combine( folder, "data" ) );

            var original = File.ReadAllBytes( bytes );
            MtrlFile Open( byte[] data ) => ( MtrlFile )FormatRegistry.Parse( data, Material, verify: true );
            var file = Open( original );
            Check( "a material reads and writes back the same", file.Verified == VfxEditor.Utils.VerifiedStatus.VERIFIED && file.ToBytes().AsSpan().SequenceEqual( original ) );

            // ----- everything the shader takes -----
            var constants = MaterialSettings.Constants( file );
            Check( $"all {Constants} constants are listed, with a default each", constants.Count == Constants && constants.All( c => c.Default?.Length == c.Count && c.Supported ) );
            Check( "defaults are read from the right place", constants.Single( c => c.Id == 0x1000 + 7 ).Default.SequenceEqual( Default( 7 ) ) && constants.Single( c => c.Id == Alpha ).Default.SequenceEqual( Default( 0 ) ) );
            Check( "two are written, both not the default", constants.Count( c => c.InFile ) == 2 && constants.Count( c => c.Changed ) == 2 );
            var keys = MaterialSettings.Keys( file );
            Check( "keys list the values the package has programs for", keys.Count == 2 && keys[0].Values.SequenceEqual( [On, Off] ) && keys[1].Values.SequenceEqual( [Plain] ) && keys[0].Current == Off && !keys[1].InFile );
            var samplers = MaterialSettings.Samplers( file );
            Check( "textures the material lacks are marked, the game's own are left out", samplers.Count == 3 && samplers.Count( s => s.Missing ) == 2 && samplers.All( s => s.Name != "g_SamplerScene" ) );
            Check( "vertex data is read from the program for the keys", ShaderFacts.Of( Shader ).VertexInputs( [(KeyA, On)] ).SetEquals( ["POSITION0", "COLOR0", "TEXCOORD1"] ) && ShaderFacts.Of( Shader ).VertexInputs( [(KeyA, Off)] ).SetEquals( ["POSITION0", "COLOR0"] ) );

            // ----- one at a time, and undo -----
            var every = Open( original );
            var step = true;
            foreach( var c in constants ) {
                var was = every.ToBytes();
                MaterialSettings.SetConstant( every, c.Id, [.. c.Default.Select( v => v + 3 )] );
                var now = MaterialSettings.Constants( every ).Single( o => o.Id == c.Id );
                step &= now.Changed && Open( every.ToBytes() ).Verified == VfxEditor.Utils.VerifiedStatus.VERIFIED;
                every.Command.TryUndo();
                step &= every.ToBytes().AsSpan().SequenceEqual( was );
                every.Command.TryRedo();
            }
            Check( $"each of the {Constants} can be set, and one undo takes it back", step && MaterialSettings.Constants( every ).All( c => c.Changed ) );
            foreach( var c in constants ) MaterialSettings.ResetConstant( every, c.Id );
            Check( "each can be put back to its default, which takes it out of the file", MaterialSettings.Constants( every ).All( c => !c.InFile && c.Current.SequenceEqual( c.Default ) ) );
            Check( "wrong values are refused", Refused( () => MaterialSettings.SetConstant( file, Alpha, [1, 2] ) ) && Refused( () => MaterialSettings.SetConstant( file, Alpha, [float.NaN] ) ) && Refused( () => MaterialSettings.SetConstant( file, 0xDEAD, [1] ) ) && Refused( () => MaterialSettings.SetKey( file, KeyB, 1 ) ) && Refused( () => MaterialSettings.SetTexture( file, 0xDEAD, "a/b.tex" ) ) && !file.Command.CanUndo );

            var longer = Open( Mtrl( Shader, [(0x1000u + 4, [1, 2, 3])], [], [("g_SamplerNormal", "x_n.tex")] ) );
            var only = MaterialSettings.Constants( longer ).Single( c => c.InFile );
            MaterialSettings.SetConstant( longer, only.Id, [7] );
            Check( "a constant written with too many numbers is shown and set with as many as the shader takes", only.Current.SequenceEqual( [1f] ) && longer.ConstantList.Single().Values.Count == 1 );

            // ----- through the session, as the command line, AI clients and the editor do -----
            var session = new EditorSession();
            var id = session.Open( Material )["data"]!["id"]!.ToString();
            Check( "refused changes leave nothing behind", session.MaterialSet( id, null, new Dictionary<string, float[]> { ["透明阈值"] = [0.25f], ["0xDEAD"] = [1] }, null, null, null )["ok"]!.GetValue<bool>() == false && session.Undo( id )["data"]!["changed"]!.GetValue<bool>() == false );
            var set = session.MaterialSet( id, null, new Dictionary<string, float[]> { ["透明阈值"] = [0.25f] }, new Dictionary<string, string> { [$"0x{KeyA:X8}"] = $"0x{On:X8}" }, new Dictionary<string, string> { ["g_SamplerMask"] = "chara/a_m.tex" }, ["0x00001002"] );
            Check( $"several changes at once {( set["ok"]!.GetValue<bool>() ? "" : set.ToJsonString() )}", set["ok"]!.GetValue<bool>() && set["data"]!["constantsInFile"]!.GetValue<int>() == 1 && set["data"]!["missingTextures"]!.AsArray().Count == 1 );
            var output = Path.Combine( folder, "undone.mtrl" );
            session.Undo( id );
            session.Save( id, output, true );
            Check( "are one undo step", File.ReadAllBytes( output ).AsSpan().SequenceEqual( original ) );

            // ----- presets -----
            var other = Open( Mtrl( Shader, [(0x1000u + 9, [9])], [(KeyA, On), (KeyB, Plain)], [("g_SamplerNormal", "x_n.tex"), ("g_SamplerMask", "chara/common/texture/shared_m.tex"), ("g_SamplerIndex", "x_id.tex")], 0x1D ) );
            var preset = MaterialPreset.FromJson( System.Text.Json.Nodes.JsonNode.Parse( MaterialPreset.From( other, "x", "y" ).ToJson().ToJsonString() ) );
            var plan = preset.Look( file );
            Check( "a preset says what it lacks: one texture the game has a stand-in for, one it does not", plan.Changes.Count > 0 && plan.Missing.Count == 2 && plan.Missing.Count( m => m.Default.Length > 0 ) == 1 );
            preset.Apply( file );
            Check( "written, it says nothing is left to change", preset.Look( file ).Changes.Count == 0 && Open( file.ToBytes() ).Verified == VfxEditor.Utils.VerifiedStatus.VERIFIED );
            Check( "textures stay", MaterialSettings.Samplers( file ).Single( s => s.Name == "g_SamplerNormal" ).Texture.EndsWith( "_top_n.tex" ) );
            file.Command.TryUndo();
            Check( "one undo gives the same file back", file.ToBytes().AsSpan().SequenceEqual( original ) && !file.Command.CanUndo );
            preset.Apply( file, fill: true );
            Check( "filled, only the texture without a stand-in is missing", MaterialSettings.Samplers( file ).Where( s => s.Missing ).Select( s => s.Name ).SequenceEqual( ["g_SamplerIndex"] ) );
            file.Command.TryUndo();
            Check( "and one undo gives the same file back", file.ToBytes().AsSpan().SequenceEqual( original ) );

            // ----- the user's own -----
            var kept = MaterialLibrary.Save( MaterialPreset.From( other, " 我的 ", Material ) );
            var again = MaterialLibrary.Find( "我的" );
            Check( "a preset is kept and found by name", again.Id == kept.Id && again.ToJson().ToJsonString() == kept.ToJson().ToJsonString() );
            Check( "the same name is only written over when asked", Refused( () => MaterialLibrary.Save( MaterialPreset.From( file, "我的", "" ) ) ) && MaterialLibrary.Save( MaterialPreset.From( file, "我的", "" ), true ).Name == "我的" && MaterialLibrary.Mine().Count == 1 && MaterialLibrary.Find( "我的" ).Constants.Count == 2 );
            PresetLibrary.Delete( PresetLibrary.Find( "我的", MaterialLibrary.Kind ) );
            MaterialLibrary.Refresh();
            Check( "and taken away", MaterialLibrary.Mine().Count == 0 && Refused( () => MaterialLibrary.Find( "我的" ) ) );

            // ----- counting -----
            var quick = MaterialData.Read( original );
            Check( "the quick reader reads the same as the editor's", quick.Shader == Shader && quick.Flags == file.AllFlags && quick.ColourRows == file.ColourRows && quick.Constants.Count == 2 && quick.Constants[1].Values.SequenceEqual( [1f, 2, 3] ) && quick.Keys.SequenceEqual( [(KeyA, Off)] ) && quick.Samplers.Single().Texture.EndsWith( "_top_n.tex" ) );
            GameMaterials.Sample Of( string path, float alpha, uint key, string tag ) => new( path, MaterialData.Read( Mtrl( Shader, [(Alpha, [alpha])], [(KeyA, key)], [("g_SamplerNormal", path + "_n.tex"), ("g_SamplerMask", "chara/common/texture/shared_m.tex")], 0xC ) ), ["gear", tag] );
            GameMaterials.Sample[] all = [Of( "a", 0.1f, On, "cloth" ), Of( "b", 0.2f, On, "cloth" ), Of( "c", 0.2f, On, "cloth" ), Of( "d", 0.9f, Off, "cloth" ), Of( "e", 0.7f, Off, "metal" )];
            var survey = MaterialSurvey.Make( all, ShaderFacts.Of, "check" );
            var collected = Path.Combine( folder, "collected.json.gz" );
            GameMaterials.Collect( all, _ => File.ReadAllBytes( package ), "check", collected, Console.WriteLine );
            var (game, samples, packages) = GameMaterials.Read( collected );
            string Written( MaterialSurvey s ) { var to = Path.Combine( folder, "compare.json" ); s.Save( to ); return File.ReadAllText( to ); }
            Check( "counted from a collected file, the result is the same", packages.Count == 1 && Written( MaterialSurvey.Make( samples, s => packages.GetValueOrDefault( s ), game ) ) == Written( survey ) );
            var saved = Path.Combine( folder, "survey.json" );
            survey.Save( saved );
            survey = MaterialSurvey.Load( saved );
            Check( "a kind's preset is a real material of its most common setup, with the usual values", survey.Presets.Find( p => p.Id == "cloth" ) is { Source: "b", Of: 4, Like: 3 } cloth && cloth.Constants.Single().Values[0] == 0.2f && survey.Presets.Find( p => p.Id == "metal" )?.Source == "e" && survey.Presets.Count == 2 );
            Check( "and knows a shared texture", survey.Presets[0].Samplers.Count( s => s.Default == "chara/common/texture/shared_m.tex" ) == 1 && survey.Common( Shader, Alpha ) && !survey.Common( Shader, 0x1000 ) );
        }
        finally {
            Environment.SetEnvironmentVariable( "VFXSTUDIO_CACHE_DIR", library );
            EffectMod.Use( null );
            if( files == null ) try { Directory.Delete( folder, true ); } catch( IOException ) { } catch( UnauthorizedAccessException ) { }
        }
        Console.WriteLine( $"material settings and presets: {bad} problems" );
        return bad == 0 ? 0 : 1;
    }

    // ===== Files made up for it =====

    private static int Size( int i ) => i == 0 ? 1 : i % 4 + 1;
    private static float[] Default( int i ) => [.. Enumerable.Range( 0, Size( i ) ).Select( n => i + n * 0.25f )];

    /// <summary>A package of 81 constants, two keys, four samplers of which one is the game's, and a program for each value of the first key.</summary>
    private static byte[] Package() {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter( stream );
        var (names, code, known) = (new MemoryStream(), new MemoryStream(), new Dictionary<string, int>());
        void Resource( string name, int kind, int slot, int size ) {
            var there = !known.TryAdd( name, ( int )names.Length );
            w.Write( Lumina.Misc.Crc32.Get( name, 0xFFFFFFFFu ) ); w.Write( known[name] ); w.Write( ( ushort )name.Length ); w.Write( ( ushort )kind ); w.Write( ( ushort )slot ); w.Write( ( ushort )size );
            if( !there ) names.Write( Encoding.UTF8.GetBytes( name + "\0" ) );
        }
        string[] programs = ["POSITION COLOR TEXCOORD1", "POSITION COLOR"];
        string[] samplers = ["g_SamplerNormal", "g_SamplerMask", "g_SamplerIndex", "g_SamplerScene"];
        w.Write( 0x6B506853u ); w.Write( 0x0B01u ); w.Write( 0x31315844u );
        w.Write( 0 ); w.Write( 0 ); w.Write( 0 ); // size, programs, names: below
        w.Write( programs.Length ); w.Write( 0 );
        w.Write( Constants * 16 ); w.Write( ( ushort )Constants ); w.Write( ( ushort )1 );
        w.Write( 0 ); w.Write( ( ushort )samplers.Length ); w.Write( ( ushort )0 ); w.Write( 0 );
        w.Write( 0 ); w.Write( 0 ); w.Write( 2 );
        w.Write( programs.Length ); w.Write( 0 );
        foreach( var program in programs ) {
            var data = Program( program.Split( ' ' ) );
            w.Write( ( int )code.Length ); w.Write( data.Length + 8 );
            w.Write( ( ushort )1 ); w.Write( ( ushort )0 ); w.Write( ( ushort )0 ); w.Write( ( ushort )0 ); w.Write( 1u );
            Resource( "g_JointMatrixArray", 0, 0, 192 );
            code.Write( new byte[8] ); code.Write( data );
        }
        for( var i = 0; i < Constants; i++ ) { w.Write( i == 0 ? Alpha : 0x1000u + ( uint )i ); w.Write( ( ushort )( i * 16 ) ); w.Write( ( ushort )( Size( i ) * 4 ) ); }
        for( var i = 0; i < Constants; i++ ) for( var n = 0; n < 4; n++ ) w.Write( n < Size( i ) ? Default( i )[n] : 0f );
        foreach( var s in samplers ) Resource( s, 0, s == "g_SamplerScene" ? 1 : 2, 0 );
        foreach( var (key, value) in new[] { (KeyA, On), (KeyB, Plain) } ) { w.Write( key ); w.Write( value ); }
        w.Write( 1u ); w.Write( 1u );
        for( var i = 0; i < programs.Length; i++ ) {
            w.Write( 0x100u + ( uint )i ); w.Write( 1 ); w.Write( new byte[16] );
            foreach( var v in new[] { 1u, 1u, i == 0 ? On : Off, Plain } ) w.Write( v );
            w.Write( 0 ); w.Write( 0 );
            w.Write( 0u ); w.Write( ( uint )i ); w.Write( 0u ); w.Write( 0 ); w.Write( 0 ); w.Write( 0 );
        }
        var programsAt = ( int )stream.Length; w.Write( code.ToArray() );
        var namesAt = ( int )stream.Length; w.Write( names.ToArray() );
        stream.Position = 12;
        w.Write( ( int )stream.Length ); w.Write( programsAt ); w.Write( namesAt );
        return stream.ToArray();
    }

    /// <summary>Only what says which vertex data a program reads.</summary>
    private static byte[] Program( string[] inputs ) {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter( stream );
        w.Write( 0x43425844u ); w.Write( new byte[16] ); w.Write( 1 ); w.Write( 0 ); w.Write( 1 ); w.Write( 36 );
        w.Write( 0x4E475349u ); w.Write( 0 );
        w.Write( inputs.Length ); w.Write( 8 );
        var text = new MemoryStream();
        foreach( var input in inputs ) {
            var name = input.TrimEnd( '0', '1' );
            w.Write( 8 + inputs.Length * 24 + ( int )text.Length ); w.Write( name == input ? 0 : input[^1] - '0' ); w.Write( 0 ); w.Write( 3 ); w.Write( 0 ); w.Write( ( byte )15 ); w.Write( ( byte )15 ); w.Write( ( short )0 );
            text.Write( Encoding.ASCII.GetBytes( name + "\0" ) );
        }
        w.Write( text.ToArray() );
        return stream.ToArray();
    }

    private static byte[] Mtrl( string shader, (uint Id, float[] Values)[] constants, (uint Id, uint Value)[] keys, (string Sampler, string Texture)[] samplers, uint flags = 0xD ) {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter( stream );
        var text = new MemoryStream();
        ushort Text( string s ) { var at = ( ushort )text.Length; text.Write( Encoding.UTF8.GetBytes( s + "\0" ) ); return at; }
        var textures = samplers.Select( s => Text( s.Texture ) ).ToArray();
        var name = Text( shader );
        while( text.Length % 4 != 0 ) text.WriteByte( 0 );
        w.Write( 0x01030000u ); w.Write( ( ushort )0 ); w.Write( ( ushort )0 ); w.Write( ( ushort )text.Length ); w.Write( name );
        w.Write( ( byte )textures.Length ); w.Write( ( byte )0 ); w.Write( ( byte )0 ); w.Write( ( byte )4 );
        foreach( var t in textures ) { w.Write( t ); w.Write( ( ushort )0 ); }
        w.Write( text.ToArray() );
        w.Write( 0 ); // no colour table
        w.Write( ( ushort )( constants.Sum( c => c.Values.Length ) * 4 ) ); w.Write( ( ushort )keys.Length ); w.Write( ( ushort )constants.Length ); w.Write( ( ushort )samplers.Length );
        w.Write( flags );
        foreach( var (id, value) in keys ) { w.Write( id ); w.Write( value ); }
        var at = 0;
        foreach( var (id, values) in constants ) { w.Write( id ); w.Write( ( ushort )at ); w.Write( ( ushort )( values.Length * 4 ) ); at += values.Length * 4; }
        foreach( var (s, i) in samplers.Select( ( s, i ) => (s, i) ) ) { w.Write( Lumina.Misc.Crc32.Get( s.Sampler, 0xFFFFFFFFu ) ); w.Write( 0x000F8340u ); w.Write( i ); }
        foreach( var v in constants.SelectMany( c => c.Values ) ) w.Write( v );
        stream.Position = 4;
        w.Write( ( ushort )stream.Length );
        return stream.ToArray();
    }
}
