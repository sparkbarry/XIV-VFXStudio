using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VfxEditor.TmbFormat;
using VfxEditor.TmbFormat.Entries;

/// <summary>From a motion file to a mod: on a made-up game of two races with an emote, its start and a skill.</summary>
internal static class Packing {
    private const string Emote = "chara/action/emote/dance.tmb", Start = "chara/action/emote/dance_start.tmb", Skill = "chara/action/ws/bt_test/ws_s01.tmb";
    private static string Of( string race, string file ) => $"chara/human/{race}/animation/a0001/{file}.pap";

    private static byte[] Timeline( int length, params (string Clip, int Time, int Duration)[] motions ) {
        var tmb = Open( File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Files", "default_pap_tmb.tmb" ) ) );
        SkillTimeline.SetValue( tmb.HeaderTmdh, "Length", length );
        foreach( var entry in tmb.AllEntries.Where( e => e is C009 ) ) SkillTimeline.SetValue( entry, "Duration", length );
        foreach( var (clip, time, duration) in motions ) {
            var entry = new C010( tmb );
            entry.Time.Value = ( short )time;
            SkillTimeline.SetValue( entry, "Duration", duration );
            var path = typeof( C010 ).GetField( "Path", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic )!.GetValue( entry )!;
            path.GetType().GetField( "Value" )!.SetValue( path, clip );
            tmb.Actors[0].Tracks[0].Entries.Add( entry );
            tmb.AllEntries.Add( entry );
        }
        return tmb.ToBytes();
    }

    private static TmbFile Open( byte[] data ) => new( new BinaryReader( new MemoryStream( data ) ), false );
    private static List<(string Clip, int Time, int Duration)> Plays( byte[] data ) => [.. Open( data ).AllEntries.OfType<C010>().Select( e => (SkillTimeline.Value( e, "Path", "" ).TrimEnd( '\0' ), ( int )e.Time.Value, SkillTimeline.Value<int>( e, "Duration" )) )];
    private static int Length( byte[] timeline ) => SkillTimeline.Value<int>( Open( timeline ).HeaderTmdh, "Length" );

    /// <summary>The same body at another size.</summary>
    private static HavokSkeleton Sized( HavokSkeleton body, float size ) => new() {
        Names = body.Names, Parents = body.Parents, ReferencePose = [.. body.ReferencePose.Select( b => b with { Translation = b.Translation * size } )],
    };

    public static int Run( HavokSkeleton tall ) {
        var failed = 0;
        void Report( bool ok, string what ) { if( !ok ) failed++; Console.WriteLine( $"{( ok ? "PASS" : "FAIL" )}  {what}" ); }

        // ===== The made-up game =====
        var skeletons = new Dictionary<string, HavokSkeleton> { ["c0101"] = tall, ["c1101"] = Sized( tall, 0.55f ) };
        var game = new Dictionary<string, byte[]>();
        foreach( var (race, body) in skeletons ) {
            // The old movement leaves the toes and the left thumb without tracks, and turns a finger nobody else drives
            var bones = Enumerable.Range( 0, body.Count ).Where( i => !body.Names[i].StartsWith( "j_asi_e" ) && body.Names[i] != "j_oya_a_l" ).ToArray();
            BoneTransform[][] Old( int frames ) => [.. Enumerable.Range( 0, frames + 1 ).Select( f => bones.Select( b => body.ReferencePose[b] with { Rotation = Quaternion.Normalize( body.ReferencePose[b].Rotation * Quaternion.CreateFromAxisAngle( Vector3.UnitX, 0.2f * MathF.Sin( f * 0.2f + b ) ) ) } ).ToArray() )];
            byte[] Write( params (string Name, int Frames, bool Face)[] clips ) => Pap.Write( [.. clips.Select( c => new Pap.Clip( c.Name, bones, Old( c.Frames ), c.Face ) )], c => Timeline( c.Frames.Length - 1 ), int.Parse( race[1..] ) );
            game[Of( race, "bt_common/emote/dance" )] = Write( ("cfem_dance", 200, true), ("cbem_dance", 120, false) );
            game[Of( race, "bt_common/emote/dance_start" )] = Write( ("cbem_dance_start", 40, false) );
            game[Of( race, "bt_test/ws/bt_test/ws_s01" )] = Write( ("cbbt_first", 30, false), ("cbbt_second", 50, false) );
        }
        game[Emote] = Timeline( 125, ("cfem_dance", 0, 200), ("cbem_dance", 0, 120) );
        game[Start] = Timeline( 40, ("cbem_dance_start", 0, 40) );
        game[Skill] = Timeline( 200, ("cbbt_first", 5, 30), ("cbbt_second", 35, 50) );
        var source = game.ToDictionary( f => f.Key, f => f.Value.ToArray() );
        var files = new MotionMod.Game( game.GetValueOrDefault, game.ContainsKey, skeletons.GetValueOrDefault );
        var emote = new MotionTargets.Target( "dance", Emote, Start, Loops: true );

        HavokAnimation Animation( MotionMod.Result made, string path, string clip ) => new PapClips( made.Files[path], path ).Clips.First( c => c.Name == clip ).Animation;
        Matrix4x4[] PoseAt( HavokSkeleton body, HavokAnimation animation, int f ) {
            var local = ( BoneTransform[] )body.ReferencePose.Clone();
            var sample = animation.Sample( f / 30f );
            for( var t = 0; t < sample.Length; t++ ) local[animation.Bones[t]] = sample[t];
            return body.WorldMatrices( local );
        }
        // As the file plays: slides, and how far the lower foot is from the ground at worst
        (int Slides, float Ground) Played( HavokSkeleton body, HavokAnimation animation, int frames ) {
            var poses = Enumerable.Range( 0, frames ).Select( f => PoseAt( body, animation, f ) ).ToArray();
            var soles = PoseBalance.Soles( body );
            return (PoseBalance.Check( body, f => poses[f], Matrix4x4.Identity, 0, frames - 1 ).Count( x => x.Kind == PoseBalance.Problem.Slide ),
                poses.Max( p => MathF.Abs( PoseBalance.At( body, p, Matrix4x4.Identity, soles ).Feet.Min( x => x!.Value.Height ) ) ));
        }

        // ===== A Mixamo motion in place of an emote =====
        // Drifts sideways with both feet down, so they slide
        var who = new Retargeting.Person( "test", 44, 44, 9, 14, 9 );
        var drift = Retargeting.Make( who, Enumerable.Range( 0, 91 ).Select( f => new Vector3( Math.Clamp( f - 20, 0, 40 ) * 0.5f, 0, 0 ) ).Select( v => new Retargeting.Moment( v - new Vector3( 0, 4, 0 ), v, v ) ) );
        PoseLayer.Clear();
        PoseLayer.Set( "j_kao", 3, new Vector3( 10, 0, 0 ), default, true );
        var version = PoseLayer.Version;
        var done = 0f;
        var made = MotionMod.Make( drift, emote, new MotionMod.Options(), files, p => done = p );
        Report( PoseLayer.Version == version && PoseLayer.Bones.Count == 1 && game.All( f => f.Value.AsSpan().SequenceEqual( source[f.Key] ) ) && done == 1, "making the files touches neither the pose window's layers nor the game's files" );
        PoseLayer.Clear();
        Report( made.Files.Count == 6 && made.Frames == 91 && made.OldFrames == 121, $"an emote of two races: {made.Files.Count} files (each race's movement and start, two timelines), {made.OldFrames} frames became {made.Frames}" );
        Report( made.Races.All( r => r.Slides >= 2 && r.Left == 0 ), $"slides pinned by themselves: {string.Join( ", ", made.Races.Select( r => $"{r.Race} {r.Slides} → {r.Left}" ) )}" );
        foreach( var (race, body) in skeletons ) {
            var animation = Animation( made, Of( race, "bt_common/emote/dance" ), "cbem_dance" );
            var (slides, ground) = Played( body, animation, 91 );
            Report( MathF.Abs( animation.Duration - 3 ) < 1e-4f && slides == 0 && ground < 0.012f, $"{race} read back from its file: {animation.Duration:0.00} s, {slides} slides, feet within {ground * 1000:0.0} mm of the ground" );
            var start = Animation( made, Of( race, "bt_common/emote/dance_start" ), "cbem_dance_start" );
            var apart = PoseAt( body, start, MotionMod.IntroFrames ).Zip( PoseAt( body, animation, 0 ), ( a, b ) => Vector3.Distance( a.Translation, b.Translation ) ).Max();
            Report( MathF.Abs( start.Duration - MotionMod.IntroFrames / 30f ) < 1e-4f && apart < 0.002f, $"{race}: the start is {start.Duration:0.00} s and ends where the motion begins (off by {apart * 1000:0.0} mm)" );
        }
        var clips = new PapClips( made.Files[Of( "c0101", "bt_common/emote/dance" )], "" ).Clips;
        Report( clips.Count == 2 && MathF.Abs( clips[0].Animation.Duration - 200 / 30f ) < 1e-3f && SkillTimeline.Value<int>( clips[1].Timeline.HeaderTmdh, "Length" ) == 90, "the face's clip is left alone; the timeline inside the file is as long as the motion" );
        Report( Length( made.Files[Emote] ) == 95 && Plays( made.Files[Emote] ).Contains( ("cbem_dance", 0, 90) ) && Plays( made.Files[Emote] ).Any( p => p.Clip == "cfem_dance" ) && Length( made.Files[Start] ) == MotionMod.IntroFrames,
            $"the emote's timeline runs {Length( made.Files[Emote] )} frames (5 more than the movement, as before), its start {Length( made.Files[Start] )}" );

        var loose = MotionMod.Make( drift, emote, new MotionMod.Options( PinFeet: false, SkipIntro: false, Race: "c1101" ), files );
        Report( loose.Files.Count == 2 && loose.Races is [{ Race: "c1101", Slides: >= 2 } only] && only.Left == only.Slides && loose.Notes.Count > 0, "one race alone, without pinning and with the old start: its file and the timeline, and a word that the length is shared" );

        // ===== In place of a skill =====
        var skill = MotionMod.Make( drift, new( "skill", Skill ), new MotionMod.Options(), files );
        Report( Plays( skill.Files[Skill] ) is [("cbbt_first", 5, 90)] && Length( skill.Files[Skill] ) >= 200, "a skill of two movements in a row plays the new one alone and keeps the time its effects need" );
        string Refused( Action act ) { try { act(); return null; } catch( ArgumentException e ) { return e.Message; } }
        Report( Refused( () => MotionMod.Make( drift, new( "none", "chara/action/magic/none.tmb" ), null, files ) ) != null && Refused( () => MotionMod.Make( drift, emote, new( Race: "c0801" ), files ) ) != null, "a target without a file of its own, or not for that race, is refused" );
        var strange = new BvhImport.Motion { FrameTime = 1 / 30f };
        strange.Joints.Add( new() { Name = "abc", Parent = -1, Offset = default, First = 0, Channels = ["Xposition"] } );
        strange.Frames.Add( [0] );
        Report( Refused( () => MotionMod.Make( strange, emote, null, files ) ) != null, "a file whose joints nobody knows is refused" );

        // Lying over another movement: the legs stay out of it
        var upper = MotionMod.Make( drift, new( "wave", Emote, UpperBody: true ), new MotionMod.Options(), files );
        Report( Animation( upper, Of( "c0101", "bt_common/emote/dance" ), "cbem_dance" ).Bones.Length == new PapClips( game[Of( "c0101", "bt_common/emote/dance" )], "" ).Clips[1].Animation.Bones.Length, "an upper body's emote gets no tracks it did not have" );

        // ===== A dance of minutes from MMD =====
        const int beats = 360, beat = 15; // three minutes
        var keys = new List<Vmd.Bone>();
        for( var b = 0; b <= beats; b++ ) {
            var at = b * beat;
            keys.Add( new( "センター", at, new( 2 * MathF.Sin( b * 0.9f ), -1.5f + MathF.Cos( b * 1.7f ), MathF.Sin( b * 0.4f ) ), Quaternion.CreateFromAxisAngle( Vector3.UnitY, 0.3f * MathF.Sin( b * 0.5f ) ) ) );
            keys.Add( new( "上半身", at, default, Quaternion.CreateFromYawPitchRoll( 0.4f * MathF.Sin( b ), 0.2f * MathF.Cos( b * 1.3f ), 0.1f ) ) );
            foreach( var (side, way) in new[] { ("左", 1f), ("右", -1f) } ) {
                keys.Add( new( side + "腕", at, default, Quaternion.CreateFromYawPitchRoll( 0.5f * MathF.Sin( b * 1.1f ), 0, way * ( 0.6f + 0.5f * MathF.Cos( b ) ) ) ) );
                keys.Add( new( side + "ひじ", at, default, Quaternion.CreateFromAxisAngle( Vector3.UnitY, way * ( 0.8f + 0.6f * MathF.Sin( b * 0.7f ) ) ) ) );
                // A step every other beat; between, the foot drifts as captured ones do
                var turn = b + ( way > 0 ? 0 : 1 );
                var spot = turn / 2;
                var drifted = turn % 2 == 1 ? 0.8f : 0;
                keys.Add( new( side + "足ＩＫ", at, new( 1.5f * MathF.Sin( spot * 1.9f ) + drifted, 0, MathF.Cos( spot * 1.1f ) ), Quaternion.Identity ) );
                if( turn % 2 == 1 && b < beats ) keys.Add( new( side + "足ＩＫ", at + 7, new( 1.5f * MathF.Sin( ( spot + 0.5f ) * 1.9f ), 1.5f, MathF.Cos( ( spot + 0.5f ) * 1.1f ) ), Quaternion.Identity ) );
            }
        }
        var folder = Directory.CreateTempSubdirectory( "motion-checks" ).FullName;
        try {
            var vmd = Path.Combine( folder, "dance.vmd" );
            File.WriteAllBytes( vmd, Vmd.Write( keys ) );
            var clock = Stopwatch.StartNew();
            var dance = MotionMod.Make( MotionRetarget.Read( vmd ), emote, new MotionMod.Options(), files );
            var took = clock.Elapsed.TotalSeconds;
            var size = dance.Files.Sum( f => f.Value.Length ) / 1048576f;
            Report( dance.Frames == beats * beat + 1, $"a VMD of {dance.Seconds:0} s for two races took {took:0.0} s, {size:0.0} MB" );
            foreach( var fit in dance.Races ) {
                var (slides, ground) = Played( skeletons[fit.Race], Animation( dance, fit.Path, fit.Clip ), dance.Frames );
                // Rounding in the file may tip a foot on the brink of standing
                Report( slides <= fit.Slides / 100 && fit.Left == 0 && fit.Slides > 100, $"{fit.Race} read back: {fit.Slides} slides before, {fit.Left} after, {slides} in the file; hips down {fit.Drop * 100:0.0} cm" );
            }

            // ===== The mod =====
            // Its files are read back by the editors' own parsers, which want the program running (no window and no game, but a graphics device)
            try { VfxEditor.Plugin.Initialize( new VfxEditor.StandaloneOptions { RootLocation = AppContext.BaseDirectory, ConfigDirectory = Path.Combine( folder, "config" ), Headless = true } ); }
            catch( Exception e ) when( e is DllNotFoundException or SharpDX.SharpDXException ) {
                Console.WriteLine( "SKIP  writing the .pmp: needs Windows and a graphics device" );
                return failed;
            }
            var output = Path.Combine( folder, "dance.pmp" );
            var written = MotionMod.Export( dance, output, new ModExport.Info( "Dance" ) );
            foreach( var issue in written.Issues.Take( 5 ) ) Console.WriteLine( $"      {( issue.Error ? "error" : "warning" )} {issue.Path}: {issue.Message}" );
            Report( written.Ok && File.Exists( output ), "written as a .pmp, every file read back" );
            using var zip = ZipFile.OpenRead( output );
            using var json = System.Text.Json.JsonDocument.Parse( new StreamReader( zip.GetEntry( "default_mod.json" )!.Open(), Encoding.UTF8 ).ReadToEnd() );
            var listed = json.RootElement.GetProperty( "Files" ).EnumerateObject().ToDictionary( f => f.Name, f => f.Value.GetString()!.Replace( '\\', '/' ) );
            byte[] Packed( string path ) { using var copy = new MemoryStream(); using var stream = zip.GetEntry( listed[path] )!.Open(); stream.CopyTo( copy ); return copy.ToArray(); }
            Report( listed.Count == dance.Files.Count && dance.Files.All( f => Packed( f.Key ).AsSpan().SequenceEqual( f.Value ) ), $"the .pmp holds the {listed.Count} files, byte for byte" );
        }
        finally { try { Directory.Delete( folder, true ); } catch( IOException ) { } } // the log may still be open
        return failed;
    }
}
