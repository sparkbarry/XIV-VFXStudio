using System.Numerics;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using Motion = VfxEditor.Standalone.Preview.BvhImport.Motion;

/// <summary>Motions made on bodies of other proportions, put on the game's.</summary>
internal static class Retargeting {
    /// <summary>A Mixamo body in a T pose, in centimetres, its feet on the ground at 0 unless it hangs from its hips.</summary>
    internal sealed record Person( string Name, float Thigh, float Shin, float Ankle, float FootLength, float Width, bool Hangs = false );

    /// <summary>What it does at a frame: hips against standing, each foot's place against standing, how far its heel is up (degrees), the fingers' curl.</summary>
    internal sealed record Moment( Vector3 Hips, Vector3 Left, Vector3 Right, float LeftHeel = 0, float RightHeel = 0, float Curl = 0, float HipsTurn = 0 );

    private static readonly string[] FingerNames = ["Index", "Middle", "Ring", "Pinky"];

    internal static Motion Make( Person who, IEnumerable<Moment> moments, float rate = 30 ) {
        var motion = new Motion { FrameTime = 1 / rate };
        var names = new List<string>();
        int Joint( string name, string parent, Vector3 offset ) {
            names.Add( name );
            motion.Joints.Add( new() { Name = "mixamorig:" + name, Parent = parent == null ? -1 : names.IndexOf( parent ), Offset = offset, First = motion.Joints.Count * 7, Channels = ["Xposition", "Yposition", "Zposition", "qx", "qy", "qz", "qw"] } );
            return names.Count - 1;
        }
        var height = who.Thigh + who.Shin + who.Ankle + 5;
        Joint( "Hips", null, who.Hangs ? default : new( 0, height, 0 ) );
        Joint( "Spine", "Hips", new( 0, 10, 0 ) ); Joint( "Spine1", "Spine", new( 0, 12, 0 ) ); Joint( "Spine2", "Spine1", new( 0, 13, 0 ) );
        Joint( "Neck", "Spine2", new( 0, 15, 0 ) ); Joint( "Head", "Neck", new( 0, 10, 0 ) );
        foreach( var (side, x) in new[] { ("Left", 1f), ("Right", -1f) } ) {
            Joint( side + "Shoulder", "Spine2", new( 5 * x, 11, 0 ) ); Joint( side + "Arm", side + "Shoulder", new( 12 * x, 0, 0 ) );
            Joint( side + "ForeArm", side + "Arm", new( 27 * x, 0, 0 ) ); Joint( side + "Hand", side + "ForeArm", new( 27 * x, 0, 0 ) );
            for( var i = 0; i < 4; i++ ) {
                Joint( $"{side}Hand{FingerNames[i]}1", side + "Hand", new( 9 * x, 0, 3 - 2 * i ) );
                for( var n = 2; n <= 3; n++ ) Joint( $"{side}Hand{FingerNames[i]}{n}", $"{side}Hand{FingerNames[i]}{n - 1}", new( 3 * x, 0, 0 ) );
            }
            Joint( side + "HandThumb1", side + "Hand", new( 2 * x, -1, 3 ) ); Joint( side + "HandThumb2", side + "HandThumb1", new( 3 * x, -1, 3 ) ); Joint( side + "HandThumb3", side + "HandThumb2", new( 3 * x, 0, 2 ) );
            Joint( side + "UpLeg", "Hips", new( who.Width * x, -5, 0 ) ); Joint( side + "Leg", side + "UpLeg", new( 0, -who.Thigh, 0 ) );
            Joint( side + "Foot", side + "Leg", new( 0, -who.Shin, 0 ) ); Joint( side + "ToeBase", side + "Foot", new( 0, 2 - who.Ankle, who.FootLength ) );
        }
        foreach( var m in moments ) {
            var turns = Enumerable.Repeat( Quaternion.Identity, names.Count ).ToArray();
            var hips = new Vector3( 0, height, 0 ) + m.Hips;
            var turned = Quaternion.CreateFromAxisAngle( Vector3.UnitY, m.HipsTurn * MathF.PI / 180 );
            turns[0] = turned;
            foreach( var (side, x, foot, heel) in new[] { ("Left", 1f, m.Left, m.LeftHeel), ("Right", -1f, m.Right, m.RightHeel) } ) {
                // Rolls over its toes: they stay, the ankle goes up and forward
                var roll = Quaternion.CreateFromAxisAngle( Vector3.UnitX, heel * MathF.PI / 180 );
                var toe = new Vector3( 0, 2 - who.Ankle, who.FootLength );
                var ankle = new Vector3( who.Width * x, who.Ankle, 0 ) + foot + toe - Vector3.Transform( toe, roll );
                var hip = hips + Vector3.Transform( new( who.Width * x, -5, 0 ), turned );
                var reach = ankle - hip;
                var length = Math.Min( reach.Length(), who.Thigh + who.Shin - 0.01f );
                var bend = MathF.Acos( Math.Clamp( ( who.Thigh * who.Thigh + length * length - who.Shin * who.Shin ) / ( 2 * who.Thigh * length ), -1, 1 ) );
                var knee = MathF.Acos( Math.Clamp( ( length * length - who.Thigh * who.Thigh - who.Shin * who.Shin ) / ( 2 * who.Thigh * who.Shin ), -1, 1 ) );
                var aim = PoseIk.FromTo( -Vector3.UnitY, reach );
                var thigh = aim * Quaternion.CreateFromAxisAngle( Vector3.UnitX, -bend );
                var shin = thigh * Quaternion.CreateFromAxisAngle( Vector3.UnitX, knee );
                turns[names.IndexOf( side + "UpLeg" )] = Quaternion.Inverse( turned ) * thigh;
                turns[names.IndexOf( side + "Leg" )] = Quaternion.Inverse( thigh ) * shin;
                turns[names.IndexOf( side + "Foot" )] = Quaternion.Inverse( shin ) * roll;
                foreach( var finger in FingerNames ) for( var n = 1; n <= 3; n++ ) turns[names.IndexOf( $"{side}Hand{finger}{n}" )] = Quaternion.CreateFromAxisAngle( Vector3.UnitZ, -x * m.Curl * MathF.PI / 180 );
            }
            var frame = new float[names.Count * 7];
            for( var j = 0; j < names.Count; j++ ) {
                var at = j == 0 ? hips : motion.Joints[j].Offset;
                float[] values = [at.X, at.Y, at.Z, turns[j].X, turns[j].Y, turns[j].Z, turns[j].W];
                values.CopyTo( frame, j * 7 );
            }
            motion.Frames.Add( frame );
        }
        return motion;
    }

    /// <summary>A walk ahead: a foot planted while the other goes, the heel coming up behind.</summary>
    internal static IEnumerable<Moment> Walk( int frames, float stride, float low ) {
        for( var f = 0; f < frames; f++ ) {
            (Vector3, float) Foot( float phase ) {
                var (step, part) = (MathF.Floor( phase ), phase - MathF.Floor( phase ));
                var go = Math.Clamp( ( part - 0.6f ) / 0.4f, 0, 1 );
                var lift = MathF.Sin( go * MathF.PI );
                var heel = part < 0.4f ? 0 : part < 0.6f ? ( part - 0.4f ) / 0.2f * 30 : 30 * ( 1 - go );
                return (new( 0, 8 * lift, ( step + go * go * ( 3 - 2 * go ) ) * stride ), heel);
            }
            var at = f / 30f;
            var ((left, leftHeel), (right, rightHeel)) = (Foot( at ), Foot( at + 0.5f ));
            yield return new( new( 0, -low + 1.5f * MathF.Sin( at * 4 * MathF.PI ), ( at - 0.2f ) * stride ), left, right - new Vector3( 0, 0, 0.5f * stride ), leftHeel, rightHeel );
        }
    }

    public static int Run( HavokSkeleton skeleton ) {
        var failed = 0;
        void Report( bool ok, string what ) { if( !ok ) failed++; Console.WriteLine( $"{( ok ? "PASS" : "FAIL" )}  {what}" ); }
        int Bone( string name ) => skeleton.IndexOf( name );
        Matrix4x4[] PoseAt( int f ) => PoseTools.PoseAt( skeleton, null, f );
        static float Angle( Vector3 a, Vector3 b ) => MathF.Acos( Math.Clamp( Vector3.Dot( Vector3.Normalize( a ), Vector3.Normalize( b ) ), -1, 1 ) ) * 180 / MathF.PI;
        var rest = skeleton.WorldMatrices();
        var soles = PoseBalance.Soles( skeleton );
        (float Left, float Right) Heights( int f ) { var feet = PoseBalance.At( skeleton, PoseAt( f ), Matrix4x4.Identity, soles ).Feet; return (feet[0]!.Value.Height, feet[1]!.Value.Height); }
        // How far the lower foot is from the ground at worst, one way and the other
        (float Up, float Down) Ground( int frames ) {
            var lowest = Enumerable.Range( 0, frames ).Select( f => Heights( f ) is var (l, r) ? Math.Min( l, r ) : 0 ).ToArray();
            return (lowest.Max(), lowest.Min());
        }
        string Slides( int frames, out int count ) {
            var found = PoseBalance.Check( skeleton, PoseAt, Matrix4x4.Identity, 0, frames - 1 ).Where( x => x.Kind != PoseBalance.Problem.Balance ).ToList();
            count = found.Count;
            return $"{count} slides or feet through the ground";
        }

        Person[] people = [
            new( "long legs", 48, 47, 9, 15, 10 ), new( "short legs, long shins", 28, 34, 6, 10, 7 ), new( "wide hips, long thighs", 46, 36, 10, 13, 15 ),
            new( "hanging from its hips at rest", 42, 42, 9, 13, 9, true ),
        ];
        foreach( var who in people ) {
            PoseLayer.Clear();
            var size = ( who.Thigh + who.Shin ) / 90;
            var (frames, bones) = BvhImport.Apply( Make( who, Walk( 90, 45 * size, 6 * size ) ), skeleton );
            var (up, down) = Ground( frames );
            var slides = Slides( frames, out var count );
            var gone = PoseAt( frames - 1 )[Bone( "j_kosi" )].Translation.Z - PoseAt( 0 )[Bone( "j_kosi" )].Translation.Z;
            Report( up < 0.006f && down > -0.006f && count == 0 && gone > 0.8f, $"{who.Name}: walking {gone:0.0} m the lower foot stays {down * 1000:0.0} to {up * 1000:0.0} mm over the ground, {slides}" );
        }
        {
            // Starts crouching: the lowest it is in the first frame must not be taken for standing
            PoseLayer.Clear();
            var who = people[0];
            var (frames, _) = BvhImport.Apply( Make( who, Enumerable.Range( 0, 31 ).Select( f => new Moment( new( 0, -40 + f * 40 / 30f, 0 ), default, default ) ) ), skeleton );
            var (up, down) = Ground( frames );
            var rise = PoseAt( 30 )[Bone( "j_kosi" )].Translation.Y - PoseAt( 0 )[Bone( "j_kosi" )].Translation.Y;
            Report( up < 0.005f && down > -0.005f && rise > 0.3f, $"getting up from a crouch: feet {down * 1000:0.0} to {up * 1000:0.0} mm, the hips rise {rise:0.00} m" );
            // A jump keeps its height
            PoseLayer.Clear();
            ( frames, _ ) = BvhImport.Apply( Make( who, Enumerable.Range( 0, 31 ).Select( f => new Vector3( 0, f is < 10 or > 20 ? 0 : 30 * MathF.Sin( ( f - 10 ) * MathF.PI / 10 ), 0 ) ).Select( v => new Moment( v - new Vector3( 0, 3, 0 ), v, v ) ) ), skeleton );
            var peak = Heights( 15 ).Left;
            var scale = 0.83f / 95;
            Report( MathF.Abs( peak - 30 * scale ) < 0.02f && MathF.Abs( Heights( 0 ).Left ) < 0.005f, $"a 30 cm jump of a long-legged body is {peak * 100:0} cm for the character" );
            // Feet that never touch the floor the body stands on at rest
            PoseLayer.Clear();
            BvhImport.Apply( Make( who, Enumerable.Repeat( new Moment( new( 0, 20, 0 ), new( 0, 40, 0 ), new( 0, 40, 0 ) ), 10 ) ), skeleton );
            Report( MathF.Abs( Heights( 5 ).Left - 40 * scale ) < 0.02f, $"feet kept 40 cm off the floor are not put on it ({Heights( 5 ).Left * 100:0} cm)" );
        }
        {
            // Turning on the spot on both feet, hips only: the feet stay
            PoseLayer.Clear();
            var (frames, _) = BvhImport.Apply( Make( people[2], Enumerable.Range( 0, 41 ).Select( f => new Moment( new( 8 * MathF.Sin( f * 0.3f ), -8, 0 ), default, default, HipsTurn: 25 * MathF.Sin( f * 0.2f ) ) ) ), skeleton );
            var first = PoseAt( 0 );
            var stray = Enumerable.Range( 0, frames ).Max( f => PoseAt( f ) is var m ? new[] { "j_asi_d_l", "j_asi_d_r", "j_asi_e_l", "j_asi_e_r" }.Max( b => Vector3.Distance( m[Bone( b )].Translation, first[Bone( b )].Translation ) ) : 0 );
            Report( stray < 0.004f, $"hips swaying and twisting over planted feet: the feet stay within {stray * 1000:0.0} mm" );
        }
        {
            // In place: the hips do not move, the legs still walk
            PoseLayer.Clear();
            var walk = Make( people[0], Walk( 60, 45, 6 ) );
            var (frames, _) = BvhImport.Apply( walk, skeleton, 0, false );
            var still = Enumerable.Range( 0, frames ).Max( f => Vector3.Distance( PoseAt( f )[Bone( "j_kosi" )].Translation, rest[Bone( "j_kosi" )].Translation ) );
            var swing = Enumerable.Range( 0, frames ).Select( f => PoseAt( f )[Bone( "j_asi_d_l" )].Translation.Z ).ToArray();
            var foot = walk.Joints.FindIndex( j => j.Name.EndsWith( "LeftFoot" ) );
            var theirs = walk.Frames.Select( f => BvhImport.World( walk, f ).Places ).Select( p => p[foot].Z - p[0].Z ).ToArray();
            var (ours, wanted) = (swing.Max() - swing.Min(), ( theirs.Max() - theirs.Min() ) * 0.83f / 95);
            Report( still < 1e-4f && MathF.Abs( ours - wanted ) < 0.01f, $"with the hips held the feet swing {ours * 100:0.0} cm under them (the file's, scaled: {wanted * 100:0.0})" );
        }
        {
            // Another frame rate: an even move stays even
            PoseLayer.Clear();
            var (frames, _) = BvhImport.Apply( Make( people[0], Enumerable.Range( 0, 49 ).Select( f => new Moment( new( f, -5, 0 ), new( f, 0, 0 ), new( f, 0, 0 ) ) ), 24 ), skeleton );
            var steps = Enumerable.Range( 1, frames - 1 ).Select( f => PoseAt( f )[Bone( "j_kosi" )].Translation.X - PoseAt( f - 1 )[Bone( "j_kosi" )].Translation.X ).ToArray();
            Report( frames == 61 && steps.Max() - steps.Min() < 0.0005f, $"24 frames a second become {frames} even ones (steps {steps.Min() * 1000:0.0} to {steps.Max() * 1000:0.0} mm)" );
        }

        // Hands: every finger bone against the file's, and which way the palms face
        void Hands( Motion motion, string what, Func<string, string, string> joint, int[] frames, float most ) {
            PoseLayer.Clear();
            BvhImport.Apply( motion, skeleton );
            int File( string name ) => motion.Joints.FindIndex( j => j.Name == name );
            var (worstFinger, worstPalm, worstTip) = (0f, 0f, 0f);
            var fileRest = BvhImport.World( motion, null ).Turns;
            foreach( var f in frames ) {
                var game = PoseAt( f );
                var (turns, places) = BvhImport.World( motion, motion.Frames[f] );
                foreach( var side in new[] { "l", "r" } ) {
                    Vector3 Game( string bone ) => game[Bone( $"{bone}_{side}" )].Translation;
                    Vector3 Place( string bone ) => places[File( joint( bone, side ) )];
                    foreach( var finger in new[] { "j_hito", "j_naka", "j_kusu", "j_ko" } ) {
                        // The first bone goes as the file's first does
                        var turn = turns[File( joint( finger + "_a", side ) )] * Quaternion.Inverse( fileRest[File( joint( finger + "_a", side ) )] );
                        var restWay = BvhImport.World( motion, null ).Places is var r ? r[File( joint( finger + "_b", side ) )] - r[File( joint( finger + "_a", side ) )] : default;
                        worstFinger = Math.Max( worstFinger, Angle( Game( finger + "_b" ) - Game( finger + "_a" ), Vector3.Transform( restWay, turn ) ) );
                        // The end turns as much as the file's
                        var tip = turns[File( joint( finger + "_b", side ) )] * Quaternion.Inverse( fileRest[File( joint( finger + "_b", side ) )] );
                        var gameTip = Quaternion.CreateFromRotationMatrix( game[Bone( $"{finger}_b_{side}" )] ) * Quaternion.Inverse( Quaternion.CreateFromRotationMatrix( PoseAt( frames[0] )[Bone( $"{finger}_b_{side}" )] ) );
                        worstTip = Math.Max( worstTip, 2 * MathF.Acos( Math.Min( 1, MathF.Abs( ( Quaternion.Inverse( tip ) * gameTip ).W ) ) ) * 180 / MathF.PI );
                    }
                    Vector3 Palm( Func<string, Vector3> at ) => Vector3.Cross( at( "j_hito_a" ) + at( "j_ko_a" ) - 2 * at( "j_te" ), at( "j_hito_a" ) - at( "j_ko_a" ) );
                    worstPalm = Math.Max( worstPalm, Angle( Palm( Game ), Palm( Place ) ) );
                    worstFinger = Math.Max( worstFinger, Angle( Game( "j_oya_b" ) - Game( "j_oya_a" ), Place( "j_oya_b" ) - Place( "j_oya_a" ) ) );
                }
            }
            Report( worstFinger < most && worstPalm < most && worstTip < most, $"{what}: fingers at most {worstFinger:0.0}° off the file's, fingertips {worstTip:0.0}°, palms {worstPalm:0.0}°" );
        }
        string Mixamo( string bone, string side ) {
            var (s, name) = (side == "l" ? "Left" : "Right", bone[..^2]);
            return "mixamorig:" + s + "Hand" + ( bone == "j_te" ? "" : name switch { "j_oya" => "Thumb", "j_hito" => "Index", "j_naka" => "Middle", "j_kusu" => "Ring", _ => "Pinky" } + ( bone.EndsWith( "_a" ) ? name == "j_oya" ? "2" : "1" : "3" ) );
        }
        Hands( Make( people[0], [new( default, default, default ), new( default, default, default, Curl: 30 ), new( default, default, default, Curl: 80 )] ), "Mixamo's T pose closing its fists", Mixamo, [0, 1, 2], 1.5f );

        // The same for MMD: leg IK, body moving over planted feet, fists closing
        var fist = new List<Vmd.Bone>();
        foreach( var (side, x) in new[] { ("左", 1f), ("右", -1f) } ) foreach( var finger in new[] { "人指", "中指", "薬指", "小指" } ) foreach( var n in "１２３" ) {
            fist.Add( new( $"{side}{finger}{n}", 0, default, Quaternion.Identity ) );
            // About the model's front, the way it closes in MMD's own space
            fist.Add( new( $"{side}{finger}{n}", 20, default, Quaternion.CreateFromAxisAngle( Vector3.UnitZ, -x * 1.2f ) ) );
        }
        string Mmd( string bone, string side ) {
            var (s, name) = (side == "l" ? "左" : "右", bone[..^2]);
            return s + ( bone == "j_te" ? "手首" : name switch { "j_oya" => "親指", "j_hito" => "人指", "j_naka" => "中指", "j_kusu" => "薬指", _ => "小指" } + ( bone.EndsWith( "_a" ) ? "１" : name == "j_oya" ? "２" : "３" ) );
        }
        Hands( VmdImport.Parse( Vmd.Write( fist ), out _ ), "MMD closing its fists", Mmd, [0, 10, 20], 1.5f );
        {
            PoseLayer.Clear();
            var dance = new List<Vmd.Bone> { new( "左足ＩＫ", 0, default, Quaternion.Identity ), new( "右足ＩＫ", 0, default, Quaternion.Identity ), new( "センター", 0, default, Quaternion.Identity ) };
            // Down, across and round over both feet, then a step to the side
            dance.AddRange( [new( "センター", 15, new( 1, -2.5f, 0.5f ), Quaternion.Identity ), new( "センター", 30, new( -1, -1, -0.5f ), Quaternion.CreateFromAxisAngle( Vector3.UnitY, 0.4f ) ), new( "センター", 45, new( 2, -1.5f, 0 ), Quaternion.Identity ), new( "センター", 60, new( 4, 0, 0 ), Quaternion.Identity )] );
            dance.AddRange( [new( "左足ＩＫ", 30, default, Quaternion.Identity ), new( "左足ＩＫ", 37, new( 2, 1.5f, 0 ), Quaternion.Identity ), new( "左足ＩＫ", 45, new( 4, 0, 0 ), Quaternion.Identity )] );
            dance.AddRange( [new( "右足ＩＫ", 45, default, Quaternion.Identity ), new( "右足ＩＫ", 52, new( 2, 1.5f, 0 ), Quaternion.Identity ), new( "右足ＩＫ", 60, new( 4, 0, 0 ), Quaternion.Identity )] );
            var (frames, _) = BvhImport.Apply( VmdImport.Parse( Vmd.Write( dance ), out _ ), skeleton );
            var (up, down) = Ground( frames );
            var slides = Slides( frames, out var count );
            Report( up < 0.006f && down > -0.006f && count == 0, $"an MMD dance on leg IK: the lower foot stays {down * 1000:0.0} to {up * 1000:0.0} mm over the ground, {slides}" );
        }
        {
            // Wild moves: nothing breaks, no knee bends backwards, no foot is thrown
            var (finite, backwards, thrown) = (true, 0, 0f);
            for( var seed = 0; seed < 12; seed++ ) {
                var random = new Random( seed );
                Vector3 Some( float x, float y ) => new( ( random.NextSingle() * 2 - 1 ) * x, random.NextSingle() * y, ( random.NextSingle() * 2 - 1 ) * x );
                var keys = Enumerable.Range( 0, 8 ).Select( _ => new Moment( Some( 25, -45 ), Some( 45, 60 ), Some( 45, 60 ), 60 * random.NextSingle(), 60 * random.NextSingle(), 0, 120 * random.NextSingle() ) ).ToArray();
                var moments = Enumerable.Range( 0, 141 ).Select( f => {
                    var (a, b, t) = (keys[f / 20 % 8], keys[( f / 20 + 1 ) % 8], f % 20 / 20f);
                    float Mix( float x, float y ) => x + ( y - x ) * t;
                    return new Moment( Vector3.Lerp( a.Hips, b.Hips, t ), Vector3.Lerp( a.Left, b.Left, t ), Vector3.Lerp( a.Right, b.Right, t ), Mix( a.LeftHeel, b.LeftHeel ), Mix( a.RightHeel, b.RightHeel ), 0, Mix( a.HipsTurn, b.HipsTurn ) );
                } );
                var motion = Make( people[seed % 4], moments );
                PoseLayer.Clear();
                var (frames, _) = BvhImport.Apply( motion, skeleton );
                var before = PoseAt( 0 );
                for( var f = 0; f < frames; f++ ) {
                    var at = PoseAt( f );
                    finite &= at.All( m => float.IsFinite( m.M11 + m.M41 + m.M42 + m.M43 ) );
                    foreach( var side in new[] { "l", "r" } ) {
                        var (thigh, shin, foot) = (Bone( $"j_asi_a_{side}" ), Bone( $"j_asi_c_{side}" ), Bone( $"j_asi_d_{side}" ));
                        var across = Vector3.TransformNormal( Vector3.UnitX, Matrix4x4.Invert( rest[thigh], out var back ) ? back * at[thigh] : default );
                        var hinge = Vector3.Cross( Vector3.Normalize( at[shin].Translation - at[thigh].Translation ), Vector3.Normalize( at[foot].Translation - at[shin].Translation ) );
                        if( Vector3.Dot( hinge, across ) < -0.02f ) backwards++;
                        thrown = Math.Max( thrown, Vector3.Distance( at[foot].Translation, before[foot].Translation ) );
                    }
                    before = at;
                }
            }
            Report( finite && backwards == 0 && thrown < 0.1f, $"12 wild motions: every number finite, knees bent backwards in {backwards} frames, a foot goes {thrown * 100:0.0} cm a frame at most" );
        }
        PoseLayer.Clear();
        return failed;
    }
}
