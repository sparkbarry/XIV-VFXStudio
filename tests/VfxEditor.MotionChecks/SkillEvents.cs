using System.Numerics;
using System.Text.Json;
using VfxEditor.Parsing;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VfxEditor.TmbFormat;
using VfxEditor.TmbFormat.Actor;
using VfxEditor.TmbFormat.Entries;

/// <summary>Events of a skill's own timeline: found again after a change, changed by one undoable step, and another effect in their place.</summary>
internal static class SkillEvents {
    private const string Folder = "chara/action/";

    private static TmbFile Read( byte[] data ) => new( new BinaryReader( new MemoryStream( data ) ), false );

    private static void Set<T>( object entry, string field, T value ) => ( SkillTimeline.Field<T>( entry, field ) ?? throw new ArgumentException( field ) ).Value = value;

    /// <summary>A timeline with effects and sounds at the frames asked for.</summary>
    internal static byte[] Timeline( int length, (int At, int Length, string Path, Vector3 Where)[] effects, (int At, string Path)[] sounds, string clip = null ) {
        var tmb = Read( File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Files", "default_pap_tmb.tmb" ) ) );
        tmb.AllEntries.Clear();
        foreach( var old in tmb.AllTracks ) old.Entries.Clear();
        if( tmb.Actors.Count == 0 ) tmb.Actors.Add( new Tmac( tmb ) );
        void Add( TmbEntry entry ) {
            var track = new Tmtr( tmb );
            track.Entries.Add( entry );
            tmb.AllEntries.Add( entry );
            tmb.AllTracks.Add( track );
            tmb.Actors[0].Tracks.Add( track );
        }
        foreach( var e in effects ) {
            var entry = new C012( tmb );
            Set( entry, "Time", e.At );
            Set( entry, "Duration", e.Length );
            Set( entry, "Path", e.Path );
            Set( entry, "Position", e.Where );
            Add( entry );
        }
        if( clip != null ) {
            var entry = new C010( tmb );
            Set( entry, "Duration", length );
            Set( entry, "Path", clip );
            Add( entry );
        }
        foreach( var s in sounds ) {
            var entry = new C063( tmb );
            Set( entry, "Time", s.At );
            Set( entry, "Path", s.Path );
            Add( entry );
        }
        Set( tmb.HeaderTmdh, "Length", length );
        tmb.RefreshIds();
        return tmb.ToBytes();
    }

    private const string Motion = "chara/human/c0101/animation/a0001/bt_common/ws/bt_2sw_emp/ws_s01.pap";

    /// <summary>The stand-in body swinging its right arm for three seconds.</summary>
    private static byte[] Swing() {
        var body = StandInBody.Make( "c0101" );
        int[] bones = [.. Enumerable.Range( 0, body.Count )];
        BoneTransform Turned( int bone, int frame ) => body.ReferencePose[bone] with { Rotation = Quaternion.Normalize( body.ReferencePose[bone].Rotation
            * Quaternion.CreateFromAxisAngle( Vector3.UnitX, body.Names[bone] is "j_ude_a_r" or "j_ude_b_r" ? -1.2f * MathF.Sin( frame * MathF.PI / 90 ) : 0 ) ) };
        return Pap.Write( [new( "cbbt_slash", bones, [.. Enumerable.Range( 0, 91 ).Select( f => bones.Select( b => Turned( b, f ) ).ToArray() )] )], _ => Timeline( 90, [], [] ) );
    }

    /// <summary>A small mod with two skills of its own, to look at the skill workspace with where there is no game.</summary>
    public static void WriteMod( string folder ) {
        var files = new Dictionary<string, string>();
        void Put( string gamePath, byte[] data ) {
            var file = Path.Combine( folder, "files", Path.GetFileName( gamePath ) );
            Directory.CreateDirectory( Path.GetDirectoryName( file )! );
            File.WriteAllBytes( file, data );
            files[gamePath] = $"files\\{Path.GetFileName( gamePath )}";
        }
        byte[] Bundled( string name ) => File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Files", name ) );
        Put( Folder + "ws/bt_2sw_emp/ws_s01.tmb", Timeline( 90, [(4, 40, "vfx/action/test_slash/eff/test_slash_start.avfx", new( 0, 1, 0.5f )), (18, 60, "vfx/action/test_slash/eff/test_slash_hit.avfx", new( 0, 0.8f, 1.5f ))], [(6, "sound/test/test_slash.scd"), (20, "sound/test/test_hit.scd")], "cbbt_slash" ) );
        Put( Motion, Swing() );
        Put( Folder + "ability/2sw_test/abl001.tmb", Timeline( 60, [(0, 55, "vfx/action/test_slash/eff/test_aura.avfx", default)], [(2, "sound/test/test_hit.scd")] ) );
        foreach( var effect in new[] { "test_slash_start", "test_slash_hit", "test_aura" } ) Put( $"vfx/action/test_slash/eff/{effect}.avfx", Bundled( "default_vfx.avfx" ) );
        foreach( var sound in new[] { "test_slash", "test_hit" } ) Put( $"sound/test/{sound}.scd", Bundled( "default_scd_audio.scd" ) );
        File.WriteAllText( Path.Combine( folder, "meta.json" ), JsonSerializer.Serialize( new { FileVersion = 3, Name = "Skill test", Author = "", Description = "", Version = "1", Website = "", ModTags = Array.Empty<string>() } ) );
        File.WriteAllText( Path.Combine( folder, "default_mod.json" ), JsonSerializer.Serialize( new { Name = "", Description = "", Files = files, FileSwaps = new { }, Manipulations = Array.Empty<object>() } ) );
        File.WriteAllBytes( Path.Combine( folder, "my_own.avfx" ), Bundled( "default_weapon.avfx" ) );
    }

    public static void Check( Action<bool, string> report ) {
        Console.WriteLine( "Skill events" );
        var folder = Path.Combine( Path.GetTempPath(), "vfx-skill-" + Guid.NewGuid().ToString( "N" ) );
        // Files taken out of a mod are kept where the settings say; the rest of the program, which needs a graphics card, is not started
        var settings = ( VfxEditor.Configuration )System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject( typeof( VfxEditor.Configuration ) );
        settings.WriteLocation = Path.Combine( folder, "cache" );
        typeof( VfxEditor.Plugin ).GetProperty( "Configuration" )!.SetValue( null, settings );
        try {
            WriteMod( folder );
            EffectMod.Use( folder );
            StandInBody.On = true;
            const string path = Folder + "ws/bt_2sw_emp/ws_s01.tmb";
            var skill = SkillTimeline.Load( path, "c0101" );
            report( skill.Effects.Count == 2 && skill.Sounds.Count == 2 && skill.Effects[1].Start == 18 && skill.Motions.Count == 1 && skill.PapOf( skill.Motions[0] ) == Motion, $"a made-up skill plays {skill.Motions.Count} motion, {skill.Effects.Count} effects and {skill.Sounds.Count} sounds {string.Join( ", ", skill.Notes )}" );
            var all = skill.Effects.Cast<object>().Concat( skill.Sounds.Cast<object>() ).Concat( skill.Motions ).ToList();
            report( all.All( item => skill.PlaceOf( item ) is { } at && Equals( skill.ItemAt( at ), item ) ), "every event is found again by its place" );

            // One value of one event, as the panel on the right does it
            var place = skill.PlaceOf( skill.Effects[1] )!.Value;
            var file = Read( File.ReadAllBytes( EffectMod.Resolve( path ) ) );
            var entry = file.Actors[place.Actor].Tracks[place.Track].Entries[place.Entry];
            SkillTimeline.Editing = asked => asked == path ? file.ToBytes() : null;
            var before = file.ToBytes();
            file.Command.AddAndExecute( new ParsedSimpleCommand<Vector3>( SkillTimeline.Field<Vector3>( entry, "Position" ), new( 0, 2, 3 ) ) );
            file.Command.AddAndExecute( new ParsedSimpleCommand<int>( SkillTimeline.Field<int>( entry, "Time" ), 25 ) );
            var changed = SkillTimeline.Load( path, "c0101" );
            report( changed.ItemAt( place ) is SkillTimeline.Effect { Start: 25 } moved && moved.Position == new Vector3( 0, 2, 3 ) && changed.Effects.Count( e => e.Start == 4 ) == 1, "a changed event is the same one afterwards, with its new values, and the other one is as it was" );
            file.Command.TryUndo();
            file.Command.TryUndo();
            report( file.ToBytes().AsSpan().SequenceEqual( before ), "undone, the timeline is as it was, byte for byte" );

            // Every value the panel offers is there to be changed
            string[] missing = [.. new[] { "Time", "Duration", "BindId1" }.Where( f => SkillTimeline.Field<int>( entry, f ) == null ), .. new[] { "Position", "Rotation", "Scale" }.Where( f => SkillTimeline.Field<Vector3>( entry, f ) == null ),
                .. SkillTimeline.Field<Vector4>( entry, "RGBA" ) == null ? ["RGBA"] : Array.Empty<string>(), .. SkillTimeline.Field<BindUser>( entry, "BindOrigin1" ) == null ? ["BindOrigin1"] : Array.Empty<string>(), .. SkillTimeline.Field<string>( entry, "Path" ) == null ? ["Path"] : Array.Empty<string>()];
            report( missing.Length == 0, $"an effect's values can all be reached {string.Join( ", ", missing )}" );

            // One's own effect in place of the skill's, and back
            var effect = skill.Effects[0].Path;
            var own = File.ReadAllBytes( Path.Combine( folder, "my_own.avfx" ) );
            var original = File.ReadAllBytes( EffectMod.Resolve( effect ) );
            SkillReplace.Put( effect, own );
            var stands = File.ReadAllBytes( EffectMod.Resolve( effect ) ).AsSpan().SequenceEqual( own ) && SkillReplace.Items( [] ).Any( i => i.GamePath == effect );
            SkillReplace.Take( effect );
            report( stands && File.ReadAllBytes( EffectMod.Resolve( effect ) ).AsSpan().SequenceEqual( original ), "one's own effect stands in for the skill's, is exported, and can be taken away again" );
        }
        finally {
            SkillTimeline.Editing = null;
            StandInBody.On = false;
            SkillReplace.Clear();
            EffectMod.Use( null );
            Directory.Delete( folder, true );
        }
    }
}
