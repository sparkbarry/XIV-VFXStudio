using System.Numerics;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using static VfxEditor.Standalone.Preview.PoseBalance;

Console.OutputEncoding = System.Text.Encoding.UTF8;
// A mod with skills of its own, for looking at the program where there is no game
if( args is ["--skill-mod", var folder] ) { SkillEvents.WriteMod( folder ); return 0; }
if( args is ["--skeletons", var skeletons] ) { Skeletons.Write( skeletons ); return 0; }
var failed = 0;
void Report( bool ok, string what ) { if( !ok ) failed++; Console.WriteLine( $"{( ok ? "PASS" : "FAIL" )}  {what}" ); }

// "rigging" alone: only the physics and skeleton panels' part, while working on them
if( args.Length > 0 && args[0] == "rigging" ) {
    if( args.Length > 1 ) { Rigging.Samples( args[1] ); return 0; } // sample files to open in the program
    Rigging.Run( Report );
    return failed == 0 ? 0 : 1;
}

var skeleton = Body.Make();
int Bone( string name ) => skeleton.IndexOf( name );
Matrix4x4[] PoseAt( int f ) => PoseTools.PoseAt( skeleton, null, f );
Vector3 At( string bone, int f ) => PoseAt( f )[Bone( bone )].Translation;
List<Finding> Checked( int last, Matrix4x4? world = null ) => Check( skeleton, PoseAt, world ?? Matrix4x4.Identity, 0, last );
List<Finding> Slid( int last, Matrix4x4? world = null ) => [.. Checked( last, world ).Where( x => x.Kind == Problem.Slide )];
// Keys in the space a bone moves in, from a way through the character's space
void Move( string bone, int frame, Vector3 by ) {
    var parent = skeleton.WorldMatrices()[skeleton.Parents[Bone( bone )]];
    Matrix4x4.Invert( parent, out var back );
    PoseLayer.Set( bone, frame, default, Vector3.TransformNormal( by, back ), true, null, PoseLayer.MoveKey );
}
void Foot( int side, int frame, Vector3 at ) => PoseLayer.Set( PoseIk.Track( PoseIk.Chains[2 + side] ), frame, default, at, true, null, PoseLayer.MoveKey );
void Even() => PoseLayer.SetEase( [.. PoseLayer.Bones.SelectMany( b => b.Value.Select( k => (b.Key, k.Frame) ) )], PoseLayer.Linear );
var rest = skeleton.WorldMatrices();
var stand = new[] { rest[Bone( "j_asi_d_l" )].Translation, rest[Bone( "j_asi_d_r" )].Translation };

Console.WriteLine( "Feet" );
{
    // The whole body pushed along the ground: both feet slide all the way
    PoseLayer.Clear();
    Move( "n_hara", 0, default );
    Move( "n_hara", 30, new( 0.3f, 0, 0 ) );
    Even();
    var before = Slid( 30 );
    var plan = FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 30, before );
    var untouched = At( "j_kosi", 15 );
    Report( PoseLayer.Layers.Count == 1 && before.Count == 2, $"pushed 30 cm in a second, both feet slide ({string.Join( ", ", before.Select( x => $"{x.Worst * 100:0} cm" ) )}); working it out changes nothing" );
    PoseLayer.Remember();
    var keys = FootPlant.Put( plan, "pins" );
    var left = Checked( 30 );
    Report( left.All( x => x.Kind == Problem.Balance ), $"pinned: no slide or foot through the ground is left ({plan.Stretches} stretches, foot {plan.Furthest * 100:0.0} cm, hips down {plan.Drop * 100:0.0} cm, {keys} keys)" );
    var stray = Enumerable.Range( 0, 31 ).Max( f => Vector3.Distance( At( "j_asi_d_l", f ), At( "j_asi_d_l", 0 ) ) );
    Report( stray < 0.004f, $"the foot stays within {stray * 1000:0.0} mm of one spot" );
    PoseLayer.Layers[^1].Mute = true;
    Report( Slid( 30 ).Count == 2 && Vector3.Distance( At( "j_kosi", 15 ), untouched ) < 1e-5f, "muting the layer gives the motion back" );
    PoseLayer.Undo();
    Report( PoseLayer.Layers.Count == 1 && Slid( 30 ).Count == 2, "one undo takes it all away" );

    // A layer soloed: the pins must play too
    PoseLayer.Layers[0].Solo = true;
    FootPlant.Put( FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 30, Slid( 30 ) ), "pins" );
    Report( Slid( 30 ).Count == 0, "with another layer soloed the pins still play" );
}
{
    // One foot slides 8 cm in the middle; the other, and the frames well away, stay as they were
    PoseLayer.Clear();
    Foot( 0, 0, stand[0] ); Foot( 0, 40, stand[0] ); Foot( 0, 60, stand[0] + new Vector3( 0, 0, 0.08f ) ); Foot( 0, 120, stand[0] + new Vector3( 0, 0, 0.08f ) );
    Even();
    var before = Slid( 120 );
    var was = Enumerable.Range( 0, 121 ).Select( PoseAt ).ToArray();
    FootPlant.Put( FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 120, before ), "pins" );
    var other = Enumerable.Range( 0, 121 ).Max( f => Vector3.Distance( At( "j_asi_d_r", f ), was[f][Bone( "j_asi_d_r" )].Translation ) );
    Report( before.Count == 1 && Slid( 120 ).Count == 0 && other < 0.001f, $"one foot sliding 8 cm is pinned, the other moves {other * 1000:0.0} mm" );
}
{
    // Steps: planted, lifted, planted elsewhere, with a slide while planted. The pins must ease out while the foot is up
    PoseLayer.Clear();
    var at = stand[0];
    foreach( var (f, z, y) in new[] { (0, 0f, 0f), (20, 0.06f, 0f), (26, 0.2f, 0.1f), (32, 0.3f, 0f), (55, 0.36f, 0f) } ) Foot( 0, f, at + new Vector3( 0, y, z - 0.15f ) );
    Even();
    var before = Slid( 55 );
    var was = Enumerable.Range( 0, 56 ).Select( f => At( "j_asi_d_l", f ) ).ToArray();
    FootPlant.Put( FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 55, before ), "pins" );
    var offsets = Enumerable.Range( 0, 56 ).Select( f => At( "j_asi_d_l", f ) - was[f] ).ToArray();
    var jump = offsets.Zip( offsets.Skip( 1 ) ).Max( p => Vector3.Distance( p.First, p.Second ) );
    Report( before.Count == 2 && Slid( 55 ).Count == 0 && jump < 0.02f, $"two slides either side of a step are pinned on two spots, the correction changing {jump * 100:0.0} cm a frame at most" );
    Report( At( "j_asi_d_l", 26 ).Y > at.Y + 0.09f, "the step between keeps its height" );
}
{
    // A loop: ends as it starts, sliding over the seam
    PoseLayer.Clear();
    foreach( var (f, z) in new[] { (0, 0f), (15, 0.07f), (45, 0.07f), (60, 0f) } ) Foot( 0, f, stand[0] + new Vector3( 0, 0, z ) );
    Even();
    var was = (At( "j_asi_d_l", 0 ), At( "j_asi_d_l", 60 ));
    var before = Slid( 60 );
    FootPlant.Put( FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 60, before ), "pins" );
    var seam = Vector3.Distance( At( "j_asi_d_l", 0 ), At( "j_asi_d_l", 60 ) );
    Report( before.Count > 0 && Slid( 60 ).Count == 0 && seam < 0.002f, $"a loop still ends where it begins ({seam * 1000:0.0} mm)" );
}
{
    // The character standing turned and elsewhere on the stage
    PoseLayer.Clear();
    Move( "n_hara", 0, default ); Move( "n_hara", 30, new( 0.1f, 0, 0.1f ) );
    Even();
    var world = Matrix4x4.CreateRotationY( 1 ) * Matrix4x4.CreateTranslation( 2, 0, -3 );
    FootPlant.Put( FootPlant.Work( skeleton, PoseAt, world, 30, Slid( 30, world ) ), "pins" );
    Report( Slid( 30, world ).Count == 0, "a character turned and moved on the stage is pinned as well" );
}
{
    // Further than any leg reaches: said so, and nothing breaks
    PoseLayer.Clear();
    Move( "n_hara", 0, default ); Move( "n_hara", 150, new( 2.2f, 0, 0 ) );
    Even();
    var plan = FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 150, Slid( 150 ) );
    FootPlant.Put( plan, "pins" );
    var fine = Enumerable.Range( 0, 151 ).All( f => PoseAt( f ).All( m => float.IsFinite( m.M41 + m.M42 + m.M43 + m.M11 ) ) );
    Report( plan.OutOfReach && fine && plan.Drop <= FootPlant.DeepestDrop + 1e-4f, "sliding 2.2 m on the spot is out of reach: it says so, the hips stay within their limit" );
    Report( !FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, 150, [] ).Any, "nothing asked for, nothing done" );
}
{
    // Many made-up dances: steps, drifting and trembling feet, swaying hips. What is within reach must come out clean
    int clean = 0, dances = 40, slidBefore = 0, slidAfter = 0, throughMore = 0;
    var worstJump = 0f;
    for( var seed = 0; seed < dances; seed++ ) {
        PoseLayer.Clear();
        var random = new Random( seed );
        float Some( float most ) => ( random.NextSingle() * 2 - 1 ) * most;
        const int last = 240;
        for( var f = 0; f <= last; f += 12 ) Move( "n_hara", f, new( Some( 0.04f ), -0.06f + Some( 0.03f ), Some( 0.04f ) ) );
        for( var side = 0; side < 2; side++ ) {
            var at = stand[side];
            for( var f = side * 14; f <= last; ) {
                Foot( side, f, at );
                f += random.Next( 8, 30 );
                at += new Vector3( Some( 0.06f ), 0, Some( 0.06f ) ); // drifts while planted
                Foot( side, f, at );
                if( random.Next( 3 ) == 0 ) continue;
                Foot( side, f + 4, at + new Vector3( 0, 0.08f, 0 ) );
                at = stand[side] + new Vector3( Some( 0.1f ), 0, Some( 0.1f ) );
                f += 8;
            }
        }
        Even();
        var before = Checked( last );
        var was = Enumerable.Range( 0, last + 1 ).Select( PoseAt ).ToArray();
        FootPlant.Put( FootPlant.Work( skeleton, PoseAt, Matrix4x4.Identity, last, before ), "pins" );
        var after = Checked( last );
        slidBefore += before.Count( x => x.Kind == Problem.Slide );
        var remain = after.Count( x => x.Kind == Problem.Slide );
        slidAfter += remain;
        throughMore += Math.Max( 0, after.Count( x => x.Kind == Problem.Through ) - before.Count( x => x.Kind == Problem.Through ) );
        if( remain == 0 ) clean++;
        else Console.WriteLine( $"      dance {seed}: {string.Join( ", ", after.Where( x => x.Kind == Problem.Slide ).Select( x => $"{Sides[x.Side]} {x.From}-{x.To} {x.Worst * 100:0.0} cm" ) )}" );
        foreach( var ankle in new[] { Bone( "j_asi_d_l" ), Bone( "j_asi_d_r" ) } ) {
            var offsets = Enumerable.Range( 0, last + 1 ).Select( f => PoseAt( f )[ankle].Translation - was[f][ankle].Translation ).ToArray();
            // Within a held stretch the correction follows the slide itself, so only its change beyond the foot's own counts
            for( var f = 1; f <= last; f++ ) worstJump = Math.Max( worstJump, Vector3.Distance( offsets[f], offsets[f - 1] ) - Vector3.Distance( was[f][ankle].Translation, was[f - 1][ankle].Translation ) );
        }
    }
    Report( clean == dances && slidBefore > 50 && throughMore == 0, $"{dances} made-up dances: {slidBefore} slides before, {slidAfter} after; feet newly through the ground: {throughMore}" );
    Report( worstJump < 0.03f, $"no foot is thrown: the correction adds {worstJump * 100:0.0} cm a frame at most" );
}

Console.WriteLine( "Other bodies" );
failed += Retargeting.Run( skeleton );
Console.WriteLine( "Packing" );
failed += Packing.Run( skeleton );
BonePanel.Check( Report );
SkillEvents.Check( Report );

Console.WriteLine( "Camera" );
{
    PoseLayer.Clear();
    var scale = VmdCamera.ScaleFor( skeleton );
    var hips = skeleton.WorldMatrices()[Bone( "j_kosi" )].Translation;
    // The legs this scales by must be those of the model the body is laid over
    var dance = Vmd.Write( [new( "センター", 0, default, Quaternion.Identity ), new( "センター", 30, new( 5, 0, 3 ), Quaternion.Identity )], faces: 3 );
    var body = VmdImport.Parse( dance, out _ );
    var model = BvhImport.World( body, null ).Places;
    Vector3 Model( string joint ) => model[body.Joints.FindIndex( j => j.Name == joint )];
    var legs = Vector3.Distance( Model( "左足" ), Model( "左ひざ" ) ) + Vector3.Distance( Model( "左ひざ" ), Model( "左足首" ) );
    Report( MathF.Abs( legs - VmdCamera.ModelLegs ) < 1e-2f, $"the standard model's legs are {legs:0.00} units long, as the camera takes them" );

    // MMD's own first view: 45 units in front, looking level at the chest
    var file = Vmd.Write( [], [new( 0, -45, new( 0, 10, 0 ), default ), new( 30, -45, new( 5, 10, 3 ), new( 0, 0, 0 ) ), new( 31, -20, new( 0, 15, 0 ), new( 0.3f, 0.5f, 0.2f ), 45 ), new( 61, -20, new( 0, 15, 0 ), new( -0.3f, 0.5f, 0.2f ), 25, true )], 2 );
    Report( VmdCamera.Holds( file ) == (false, true) && VmdCamera.Holds( dance ) == (true, false), "a camera's file and a dance's are told apart" );
    var track = VmdCamera.Parse( file, scale, "cam" );
    var shot = track.At( 0 ).Value;
    Report( track.Keys.Count == 4 && Vector3.Distance( shot.Eye, new( 0, 10 * scale, 45 * scale ) ) < 1e-4f && Vector3.Distance( shot.Forward, -Vector3.UnitZ ) < 1e-5f && shot.Up.Y > 0.999f,
        $"the first view stands {shot.Eye.Z:0.00} m in front of the character (it faces +Z), looking at it" );
    // Dance and camera go sideways together: what the camera looks at stays by the hips
    BvhImport.Apply( body, skeleton );
    var moved = At( "j_kosi", 30 ) - At( "j_kosi", 0 );
    var followed = track.At( 30 ).Value.Eye - shot.Eye;
    Report( Vector3.Distance( moved, followed ) < 0.002f && moved.Length() > 0.3f, $"dance and camera going the same way move alike ({moved:F2} and {followed:F2})" );
    PoseLayer.Clear();

    var cut = (track.At( 30.9f ).Value, track.At( 31 ).Value);
    Report( Vector3.Distance( cut.Item1.Eye, track.At( 30 ).Value.Eye ) < 1e-5f && cut.Item2.Fov == 45, "keys on frames side by side cut, without anything in between" );
    Report( track.At( 31 ).Value is var low && low.Forward.Y > 0.25f && low.Eye.Y < 15 * scale, "a turn over 0 looks up from below, as in MMD" );
    Report( low.Eye.X > 0.1f, "a turn to the side goes round to the character's left" );
    Report( track.At( 61 ).Value.Flat && !track.At( 45 ).Value.Flat && track.At( 999 ).Value.Eye == track.At( 61 ).Value.Eye && track.At( -5 ).Value.Eye == shot.Eye, "flat views, and holding the first and last" );

    // Curves: x1 x2 y1 y2, six in a row; the distance is the fifth
    var curves = Enumerable.Range( 0, 24 ).Select( i => ( byte )( i % 2 == 0 ? 20 : 107 ) ).ToArray();
    (curves[16], curves[17], curves[18], curves[19]) = (0, 20, 100, 127); // off fast
    var eased = VmdCamera.Parse( Vmd.Write( [], [new( 0, -40, default, default ), new( 20, -20, new( 10, 0, 0 ), default, Curves: curves )] ), 1 ).At( 5 ).Value;
    Report( MathF.Abs( eased.Eye.X - 2.5f ) < 1e-3f && eased.Eye.Z < 27, $"each channel goes by its own curve (across {eased.Eye.X:0.0} of 10, in from 40 to {eased.Eye.Z:0.0} at a quarter)" );

    // On the preview's camera: exactly the same view, and turning by hand carries on from it
    var view = new OrbitCamera();
    var worst = 0f;
    foreach( var f in new[] { 0f, 12, 31, 40.5f, 61 } ) {
        var s = track.At( f ).Value.Placed( Matrix4x4.CreateRotationY( 0.8f ) * Matrix4x4.CreateTranslation( 1, 0, 2 ) );
        view.Show( s );
        var wanted = Matrix4x4.CreateLookAt( s.Eye, s.Eye + s.Forward, s.Up );
        foreach( var p in new[] { Vector3.Zero, hips, new( 1, 2, 3 ) } ) worst = Math.Max( worst, Vector3.Distance( Vector3.Transform( p, view.View ), Vector3.Transform( p, wanted ) ) );
    }
    Report( worst < 1e-3f, $"the preview shows the same view, rolled over and all (off by {worst * 1000:0.00} mm)" );
    var (eye, hands) = (view.Eye, view.ByHand);
    view.Pan( 0, 0 );
    Report( view.ByHand == hands + 1 && Vector3.Distance( view.Eye, eye ) < 1e-3f && view.Up == Vector3.UnitY, "taken over by hand it stands where it was, upright again" );

    // Undone, saved and read back with the pose
    PoseLayer.Remember();
    CameraTrack.Current = track;
    track.Start = 7;
    var saved = Path.GetTempFileName();
    PoseLayer.Save( saved );
    PoseLayer.Undo();
    var gone = CameraTrack.Current == null;
    PoseLayer.Redo();
    var again = CameraTrack.Current?.At( 47.5f )?.Eye == track.At( 47.5f )?.Eye;
    CameraTrack.Current = null;
    PoseLayer.Load( saved );
    File.Delete( saved );
    Report( gone && again && CameraTrack.Current is { Start: 7, Name: "cam" } read && read.At( 47.5f )?.Eye == track.At( 47.5f )?.Eye, "the camera is undone, redone, saved and read back with the pose" );
    CameraTrack.Current = null;

    // Broken files
    string Refused( byte[] bytes ) { try { VmdCamera.Parse( bytes, 1 ); return null; } catch( InvalidDataException e ) { return e.Message; } }
    Report( Refused( file[..^20] ) != null && Refused( new byte[200] ) != null && VmdCamera.Parse( dance, 1 ) == null, "cut short or not a VMD is refused; a dance without a camera gives none" );
}

Console.WriteLine( "Split view" );
SplitChecks.Run( Report );

Rigging.Run( Report );
Skeletons.Check( Report );

Console.WriteLine( failed == 0 ? "MOTION CHECKS PASSED" : $"{failed} FAILED" );
return failed == 0 ? 0 : 1;
