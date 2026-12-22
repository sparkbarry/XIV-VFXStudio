using System.Numerics;
using System.Text;
using FlatSharp;
using VfxEditor.Flatbuffer;
using VfxEditor.Formats.PhybFormat.Extended.Ephb;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Collision.Capsule;
using VfxEditor.PhybFormat.Collision.Ellipsoid;
using VfxEditor.PhybFormat.Collision.NormalPlane;
using VfxEditor.PhybFormat.Collision.Sphere;
using VfxEditor.PhybFormat.Collision.ThreePointPlane;
using VfxEditor.PhybFormat.Simulator;
using VfxEditor.PhybFormat.Simulator.Attract;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.PhybFormat.Simulator.CollisionData;
using VfxEditor.PhybFormat.Simulator.Connector;
using VfxEditor.PhybFormat.Simulator.Pin;
using VfxEditor.PhybFormat.Simulator.PostAlignment;
using VfxEditor.PhybFormat.Simulator.Spring;
using VfxEditor.SklbFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VfxEditor.Utils.PackStruct;

/// <summary>The physics and skeleton panels' edits, on made-up files with every kind of part in them.</summary>
internal static class Rigging {
    // ===== A made-up physics file =====

    /// <summary>A head of hair: a pair of strands, one in the middle, shapes of every kind, and one of each rare part.</summary>
    private static byte[] Physics( bool extended ) {
        var file = Read( [1, 0, 0, 0, 1, 0, 0, 0, 16, 0, 0, 0, 16, 0, 0, 0] );
        var simulator = new PhybSimulator( file );
        simulator.Params.Gravity.Value = new( 0, -9.8f, 0 );
        (simulator.Params.ConstraintLoop.Value, simulator.Params.CollisionLoop.Value, simulator.Params.Flags.Value, simulator.Params.Group.Value) = (2, 1, SimulatorFlags.Simulating | SimulatorFlags.Fixed_Length, 3);
        file.Simulation.Simulators.Add( simulator );
        var n = 0f;
        float Next() => n += 0.013f;
        Vector3 Three() => new( Next(), Next(), Next() );
        void Chain( params string[] bones ) {
            var chain = new PhybChain( file, simulator );
            foreach( var value in new[] { chain.Dampening, chain.MaxSpeed, chain.Friction, chain.CollisionDampening, chain.RepulsionStrength } ) value.Value = Next();
            chain.LastBoneOffset.Value = Three();
            foreach( var bone in bones.Append( "" ) ) {
                var node = new PhybNode( file, simulator );
                node.BoneName.Value = bone;
                foreach( var value in new[] { node.Radius, node.AttractByAnimation, node.WindScale, node.GravityScale, node.ConeMaxAngle } ) value.Value = Next();
                (node.ConeAxisOffset.Value, node.ConstraintPlaneNormal.Value, node.CollisionFlag.Value, node.ContinuousCollisionFlag.Value) = (Three(), Three(), 0b101, 0b10);
                chain.Nodes.Add( node );
            }
            simulator.Chains.Add( chain );
        }
        Chain( "j_kami_a" ); Chain( "j_kami_f_r", "j_kami_g_r" ); Chain( "j_kami_f_l", "j_kami_g_l" );
        foreach( var name in new[] { "kubi", "sako_l", "wall" } ) {
            var mention = new PhybCollisionData( file, simulator );
            (mention.CollisionName.Value, mention.Type.Value) = (name, CollisionType.Outside);
            simulator.CollisionObjects.Add( mention );
        }
        var own = new PhybCollisionData( file, simulator );
        own.CollisionName.Value = "sako_l";
        simulator.Chains[1].Collisions.Add( own );
        void Capsule( string name, string bone ) {
            var made = new PhybCapsule( file );
            (made.Name.Value, made.StartBone.Value, made.EndBone.Value, made.StartOffset.Value, made.EndOffset.Value, made.Radius.Value) = (name, bone, bone, Three(), Three(), Next());
            file.Collision.Capsules.Add( made );
        }
        Capsule( "kubi", "j_kubi" ); Capsule( "sako_l", "j_sako_l" ); Capsule( "sako_r", "j_sako_r" );
        var sphere = new PhybSphere( file );
        (sphere.Name.Value, sphere.Bone.Value, sphere.BoneOffset.Value, sphere.Thickness.Value) = ("head", "j_kao", Three(), Next());
        file.Collision.Spheres.Add( sphere );
        var ellipsoid = new PhybEllipsoid( file );
        (ellipsoid.Name.Value, ellipsoid.Bone.Value, ellipsoid.Offset1.Value, ellipsoid.Radius.Value) = ("egg", "j_kao", Three(), Next());
        file.Collision.Ellipsoids.Add( ellipsoid );
        var plane = new PhybNormalPlane( file );
        (plane.Name.Value, plane.Bone.Value, plane.BoneOffset.Value, plane.Normal.Value, plane.Thickness.Value) = ("wall", "j_sebo_c", Three(), Three(), Next());
        file.Collision.NormalPlanes.Add( plane );
        var three = new PhybThreePointPlane( file );
        (three.Name.Value, three.Bone.Value, three.BoneOffset.Value, three.Thickness.Value) = ("board", "j_sebo_b", Three(), Next());
        file.Collision.ThreePointPlanes.Add( three );
        var connector = new PhybConnector( file, simulator );
        (connector.ChainId1.Value, connector.ChainId2.Value, connector.NodeId1.Value, connector.NodeId2.Value, connector.CollisionFlag.Value) = (1, 2, 1, 1, 0b110);
        simulator.Connectors.Add( connector );
        var spring = new PhybSpring( file, simulator );
        (spring.ChainId1.Value, spring.ChainId2.Value, spring.StretchStiffness.Value) = (0, 1, Next());
        simulator.Springs.Add( spring );
        var attract = new PhybAttract( file, simulator );
        (attract.BoneName.Value, attract.ChainId.Value, attract.NodeId.Value, attract.Stiffness.Value) = ("j_kao", 2, 1, Next());
        simulator.Attracts.Add( attract );
        var pin = new PhybPin( file, simulator );
        (pin.BoneName.Value, pin.ChainId.Value, pin.NodeId.Value) = ("j_kao", 0, 1);
        simulator.Pins.Add( pin );
        var post = new PhybPostAlignment( file, simulator );
        (post.CollisionName.Value, post.ChainId.Value, post.NodeId.Value) = ("kubi", 1, 2);
        simulator.PostAlignments.Add( post );
        var bytes = file.ToBytes();
        if( !extended ) return bytes;
        var table = new EphbData { Unknown1 = 1, Unknown2 = 2, Alpha = [new EphbAlpha { A = "a", B = "b", C = 3, Beta = [new EphbBeta { Gamma = [new EphbGamma { Bone = 7 }] }] }] };
        var data = new byte[EphbData.Serializer.GetMaxSize( table )];
        Array.Resize( ref data, EphbData.Serializer.Write( data, table ) );
        using var packed = new MemoryStream();
        var w = new BinaryWriter( packed );
        w.Write( bytes );
        while( packed.Length % 8 != 0 ) w.Write( ( byte )0 );
        Pack.Write( w, PhybFile.ExtendedType, 1, data, ( int )packed.Length - bytes.Length );
        return packed.ToArray();
    }

    private static PhybFile Read( byte[] bytes ) => new( new BinaryReader( new MemoryStream( bytes ) ), "", false );

    /// <summary>Which bytes differ, or everything when the length does.</summary>
    private static List<int> Differ( byte[] a, byte[] b ) => a.Length != b.Length ? [.. Enumerable.Range( 0, Math.Max( a.Length, b.Length ) )] : [.. Enumerable.Range( 0, a.Length ).Where( i => a[i] != b[i] )];

    // ===== A made-up skeleton file =====

    private const int Byte = 1, Int = 2, Pose = 6, Pointer = 8, Struct = 9, Text = 10, Array16 = 16;

    /// <summary>The skeleton as the game packs it: a header, layers of bone numbers, and a Havok tag file with a mapping onto a smaller skeleton.</summary>
    private static byte[] Skeleton( HavokSkeleton body, int[][] layers ) {
        using var havok = new MemoryStream();
        var known = new Dictionary<string, int> { [""] = 1 };
        void Number( long value ) {
            var rest = Math.Abs( value );
            var first = ( rest & 63 ) << 1 | ( value < 0 ? 1L : 0 );
            for( rest >>= 6; ; rest >>= 7 ) {
                havok.WriteByte( ( byte )( first | ( rest > 0 ? 128L : 0 ) ) );
                if( rest == 0 ) return;
                first = rest & 127;
            }
        }
        void String( string text ) {
            if( known.TryGetValue( text, out var index ) ) { Number( -index ); return; }
            known[text] = known.Count + 1;
            Number( Encoding.UTF8.GetByteCount( text ) );
            havok.Write( Encoding.UTF8.GetBytes( text ) );
        }
        void Type( string name, params (string Name, int Kind, string Class)[] members ) {
            Number( 2 ); String( name ); Number( 0 ); Number( 0 ); Number( members.Length );
            foreach( var (member, kind, of) in members ) { String( member ); Number( kind ); if( ( kind & 15 ) is Pointer or Struct ) String( of ); }
        }
        void All( int count ) => havok.WriteByte( ( byte )( ( 1 << count ) - 1 ) );
        void Place( BoneTransform t ) { foreach( var v in new[] { t.Translation.X, t.Translation.Y, t.Translation.Z, 0.25f, t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W, t.Scale.X, t.Scale.Y, t.Scale.Z, 1 } ) havok.Write( BitConverter.GetBytes( v ) ); }
        void Bones( string name, HavokSkeleton s ) {
            Number( 4 ); Number( 2 ); All( 4 );
            String( name );
            Number( s.Count ); Number( 2 ); foreach( var p in s.Parents ) Number( p );
            Number( s.Count ); All( 2 ); foreach( var b in s.Names ) String( b ); for( var i = 0; i < s.Count; i++ ) havok.WriteByte( ( byte )( i % 3 == 0 ? 1 : 0 ) );
            Number( s.Count ); foreach( var p in s.ReferencePose ) Place( p );
        }
        havok.Write( Convert.FromHexString( "1e0db0cacefa11d0" ) );
        Number( 1 ); Number( 3 );
        Type( "hkaBone", ("name", Text, null), ("lockTranslation", Byte, null) ); // 1
        Type( "hkaSkeleton", ("name", Text, null), ("parentIndices", Array16 | Int, null), ("bones", Array16 | Struct, "hkaBone"), ("referencePose", Array16 | Pose, null) ); // 2
        Type( "hkaAnimationContainer", ("skeletons", Array16 | Pointer, "hkaSkeleton") ); // 3
        Type( "hkaSkeletonMapperDataSimpleMapping", ("boneA", Int, null), ("boneB", Int, null), ("aFromBTransform", Pose, null) ); // 4
        Type( "hkaSkeletonMapperData", ("skeletonA", Pointer, "hkaSkeleton"), ("skeletonB", Pointer, "hkaSkeleton"), ("simpleMappings", Array16 | Struct, "hkaSkeletonMapperDataSimpleMapping"), ("unmappedBones", Array16 | Int, null) ); // 5
        Type( "hkaSkeletonMapper", ("mapping", Struct, "hkaSkeletonMapperData") ); // 6
        Bones( "skeleton", body );
        Bones( "small", new HavokSkeleton { Names = ["n_root", "n_hara"], Parents = [-1, 0], ReferencePose = [BoneTransform.Identity, BoneTransform.Identity] } );
        Number( 4 ); Number( 3 ); All( 1 ); Number( 1 ); Number( 1 );
        Number( 4 ); Number( 6 ); All( 1 ); All( 4 ); Number( 2 ); Number( 1 );
        Number( 2 ); All( 3 ); Number( 4 ); Number( 0 ); Number( 1 ); Number( 4 ); Number( 0 ); Number( body.IndexOf( "j_kao" ) ); Place( BoneTransform.Identity ); Place( BoneTransform.Identity );
        Number( 2 ); Number( 2 ); Number( body.IndexOf( "j_kubi" ) ); Number( body.IndexOf( "j_te_r" ) );
        Number( 7 );

        using var bytes = new MemoryStream();
        var w = new BinaryWriter( bytes );
        w.Write( "blks"u8 ); w.Write( ( short )0x3030 ); w.Write( ( short )0x3133 );
        w.Write( 0x18 + 4 ); w.Write( 0 ); w.Write( ( short )7 ); w.Write( ( short )0 ); w.Write( 0x00010065 ); w.Write( 0x00010065 );
        while( bytes.Length % 16 != 0 ) w.Write( ( byte )0 );
        w.Write( 0x616C7068 ); w.Write( ( short )layers.Length );
        var offset = 6 + 2 * layers.Length;
        foreach( var layer in layers ) { w.Write( ( short )offset ); offset += 6 + 2 * layer.Length; }
        for( var i = 0; i < layers.Length; i++ ) { w.Write( i ); w.Write( ( short )layers[i].Length ); foreach( var bone in layers[i] ) w.Write( ( short )bone ); }
        while( bytes.Length % 16 != 0 ) w.Write( ( byte )0 );
        var at = ( int )bytes.Length;
        w.Write( havok.ToArray() );
        bytes.Position = 12;
        w.Write( at );
        return bytes.ToArray();
    }

    private static SklbFile ReadSkeleton( byte[] bytes ) => new( new BinaryReader( new MemoryStream( bytes ) ), Path.Combine( Path.GetTempPath(), $"vfx-rig-{Environment.ProcessId}.hkx" ), true, false );

    // ===== Checks =====

    public static void Run( Action<bool, string> report ) {
        Console.WriteLine( "Physics files" );
        foreach( var extended in new[] { false, true } ) {
            var bytes = Physics( extended );
            var file = Read( bytes );
            var rows = PhybParts.Shapes( file );
            foreach( var part in PhybParts.ShapesOf( file ).Concat( PhybParts.ChainsOf( file ) ) ) { PhybParts.Related( file, part ); PhybEdit.Copy( part ); PhybParts.TwinOf( file, part ); }
            report( file.ToBytes().SequenceEqual( bytes ), $"looked at and not changed, a file {( extended ? "with" : "without" )} extended physics is saved byte for byte ({bytes.Length} bytes, {rows.Count} rows of shapes, {PhybParts.Others( file ).Count} others)" );
        }
        Parts( report );
        Bones( report );
        Baking( report );
    }

    /// <summary>Files to try the panels on by hand: a skeleton with the game's bone names, and physics for its hair, skirt and tail.</summary>
    public static void Samples( string folder ) {
        var body = StandInBody.Make( "c0801" );
        Directory.CreateDirectory( folder );
        File.WriteAllBytes( Path.Combine( folder, "skl_c0801b0001.sklb" ), Skeleton( body, [[0, 1, 2, 3], [body.IndexOf( "j_kao" ), body.IndexOf( "j_kami_a" ), body.IndexOf( "j_kami_b" )]] ) );
        var file = Read( [1, 0, 0, 0, 1, 0, 0, 0, 16, 0, 0, 0, 16, 0, 0, 0] );
        var edit = new PhybEdit( file, body, null, [], "" );
        foreach( var bone in new[] { "j_kami_a", "j_ex_h0101_ke_l", "j_ex_h0101_ke_r" } ) edit.AddChain( body.IndexOf( bone ), PhysicsFeel.All[0] );
        foreach( var part in "fsb" ) foreach( var side in "lr" ) edit.AddChain( body.IndexOf( $"j_sk_{part}_a_{side}" ), PhysicsFeel.All[3] );
        edit.AddChain( body.IndexOf( "n_sippo_a" ), PhysicsFeel.All[2] );
        foreach( var bone in new[] { "j_kao", "j_kubi", "j_sebo_c", "j_sebo_b", "j_sako_l", "j_sako_r", "j_ude_a_l", "j_ude_a_r", "j_asi_a_l", "j_asi_a_r" } ) _ = bone == "j_kao" ? edit.AddSphere( body.IndexOf( bone ) ) : ( object )edit.AddCapsule( body.IndexOf( bone ) );
        edit.AddShape( PhybParts.Shape.NormalPlane, "j_sebo_c" );
        foreach( var chain in PhybParts.ChainsOf( file ).ToList() ) edit.Avoid( chain, chain.Nodes[0].BoneName.Value.Contains( "_sk_" ) ? $"asi_a_{chain.Nodes[0].BoneName.Value[^1]}" : "kao", true );
        File.WriteAllBytes( Path.Combine( folder, "phy_c0801b0001.phyb" ), file.ToBytes() );
    }

    private static void Parts( Action<bool, string> report ) {
        var before = Physics( true );
        var file = Read( before );
        var body = Body.Make();
        var edit = new PhybEdit( file, body, null, [], "" );
        var simulator = file.Simulation.Simulators[0];
        bool Back() { var one = file.Command.TryUndo() && file.ToBytes().SequenceEqual( before ); while( file.Command.TryUndo() ) { } return one; }

        var chains = PhybParts.Chains( file );
        var shapes = PhybParts.Shapes( file );
        report( chains.Count == 2 && chains.Exists( r => r.Name == "j_kami_f_l/r" && ReferenceEquals( r.Part, simulator.Chains[2] ) && ReferenceEquals( r.Twin, simulator.Chains[1] ) )
            && shapes.Count == 6 && shapes.Exists( r => r.Name == "sako_l/r" && r.Twin != null ), "left and right are one row, the left one first, chains and shapes alike" );

        var kubi = file.Collision.Capsules[0];
        edit.Run( () => PhybEdit.Set( kubi.Radius, 0.5f ) );
        var changed = Differ( before, file.ToBytes() );
        report( changed.Count is > 0 and <= 4 && changed[^1] - changed[0] < 4, $"a radius changed: only its {changed.Count} bytes differ" );
        report( Back(), "one undo gives the file back byte for byte" );

        edit.SetBone( file.Collision.Capsules[1], 1, "j_ude_a_l", file.Collision.Capsules[2] );
        report( file.Collision.Capsules[2].EndBone.Value == "j_ude_a_r" && Differ( before, file.ToBytes() ) is { Count: > 0 and <= 64 } && Back(), "a bone picked for one side goes to the other too: only the two names differ, one undo" );

        edit.Rename( kubi, "neck" );
        report( simulator.CollisionObjects[0].CollisionName.Value == "neck" && simulator.PostAlignments[0].CollisionName.Value == "neck" && Read( file.ToBytes() ).Collision.Capsules[0].Name.Value == "neck" && Back(), "a renamed shape is renamed wherever it is mentioned" );
        var refused = false;
        try { edit.Rename( kubi, "head" ); } catch( InvalidOperationException ) { refused = true; }
        report( refused && !file.Command.CanUndo, "a name taken already is refused, and nothing changes" );

        edit.DeleteAll( [kubi, simulator.Chains[1]] );
        var after = Read( file.ToBytes() ).Simulation.Simulators[0];
        report( after.Chains.Count == 2 && after.CollisionObjects.Count == 2 && after.Chains[0].Nodes[0].CollisionFlag.Value == 0b10 && after.Chains[0].Nodes[0].ContinuousCollisionFlag.Value == 0b1
            && after.Connectors.Count == 0 && after.Springs.Count == 0 && after.PostAlignments.Count == 0 && after.Attracts[0].ChainId.Value == 1 && Back(), "deleting several: what counts chains and shapes counts again; one undo" );

        foreach( var (_, part, name) in PhybParts.Others( file ).Where( o => o.Part is not PhybFile ) ) {
            if( part is VfxEditor.Formats.PhybFormat.Extended.PhybExtended ) continue;
            edit.Delete( part );
            report( !PhybParts.Contains( file, part ) && Read( file.ToBytes() ) != null && Back(), $"deleted and undone: {name.Split( '¦' )[^1]}" );
        }
        foreach( var kind in new[] { PhybParts.Extra.Connector, PhybParts.Extra.Spring, PhybParts.Extra.Attract, PhybParts.Extra.Pin, PhybParts.Extra.PostAlignment } )
            if( edit.AddExtra( kind, simulator ) is not { } made || !PhybParts.Contains( file, made ) || Read( file.ToBytes() ) == null || !Back() ) report( false, $"adding {kind}" );
        foreach( var (kind, _) in PhybParts.Kinds.Skip( 2 ) )
            if( edit.AddShape( kind, "j_kao" ) is not { } made || PhybParts.ShapeOf( made ) != kind || Read( file.ToBytes() ) == null || !Back() ) report( false, $"adding {kind}" );

        var copied = PhybEdit.Copy( simulator.Chains[0] );
        edit.Paste( [simulator.Chains[1], simulator.Chains[2], kubi], copied );
        report( simulator.Chains[1].Dampening.Value == simulator.Chains[0].Dampening.Value && simulator.Chains[2].Nodes[^1].Radius.Value == simulator.Chains[0].Nodes[^1].Radius.Value && Back(), "values pasted on chains of another length, not on a shape; one undo" );

        // Mirrored on a body whose bones are turned: the copy lies across the middle
        var made2 = edit.MirrorAll( [file.Collision.Capsules[1]] );
        Vector3 At( string bone, Vector3 offset ) => Vector3.Transform( offset, body.WorldMatrices()[body.IndexOf( bone )] );
        var (from, to) = (file.Collision.Capsules[1], ( PhybCapsule )made2[0]);
        var there = At( from.StartBone.Value, from.StartOffset.Value );
        report( Vector3.Distance( At( to.StartBone.Value, to.StartOffset.Value ), there with { X = -there.X } ) < 1e-4f && Back(), "a mirrored shape lies across the middle of the body" );
        var by = new Vector3( 0.01f, 0.02f, 0.03f );
        Vector3 World( string bone, Vector3 v ) => Vector3.TransformNormal( v, body.WorldMatrices()[body.IndexOf( bone )] );
        var (left, right) = (World( "j_sako_l", by ), World( "j_sako_r", edit.Across( "j_sako_l", "j_sako_r", by ) ));
        report( Vector3.Distance( left with { X = -left.X }, right ) < 1e-5f, "a move on one side is the mirrored move on the other" );

        // Shapes made into another kind; chains go on keeping off them
        var capsule = file.Collision.Capsules[1];
        var spheres = edit.Reshape( [capsule, file.Collision.Capsules[2]], PhybParts.Shape.Sphere );
        var reread = Read( file.ToBytes() );
        report( spheres.All( x => x is PhybSphere ) && reread.Collision.Capsules.Count == 1 && reread.Collision.Spheres.Exists( x => x.Name.Value == "sako_l" && x.Bone.Value == "j_sako_l" && x.Thickness.Value == capsule.Radius.Value )
            && reread.Simulation.Simulators[0].CollisionObjects[1].CollisionName.Value == "sako_l" && Back(), "two capsules made into spheres: same names, bones and size, still mentioned; one undo" );
        edit.RenameBoth( file.Collision.Capsules[1], "collar_l", file.Collision.Capsules[2], "collar_r" );
        report( file.Collision.Capsules[1].Name.Value == "collar_l" && file.Collision.Capsules[2].Name.Value == "collar_r" && simulator.Chains[1].Collisions[0].CollisionName.Value == "collar_l" && Back(), "a pair renamed together, in one undo" );
        edit.ApplyAll( simulator.Chains, PhysicsFeel.All[1] );
        report( simulator.Chains.All( c => c.Dampening.Value == simulator.Chains[0].Dampening.Value ) && Back(), "one feel for several chains, one undo" );
        PhybEdit.Without( file ).Avoid( [simulator.Chains[1], simulator.Chains[2]], ["head", "egg"], true );
        report( edit.Avoids( simulator.Chains[1], "head" ) && edit.Avoids( simulator.Chains[2], "egg" ) && !edit.Avoids( simulator.Chains[0], "head" ) && Back(), "two chains told to keep off two shapes, one undo" );
        edit.Load( simulator.ToBytes() );
        report( Read( file.ToBytes() ).Simulation.Simulators is { Count: 2 } two && two[1].Chains.Count == 3 && two[1].Chains[2].Nodes[1].BoneName.Value == "j_kami_g_l" && two[1].Attracts[0].BoneName.Value == "j_kao" && Back(), "a simulator saved as .phybsim and put in a file, one undo" );

        // Without a character the panels still edit
        var alone = PhybEdit.Without( file );
        alone.Rename( kubi, "neck" );
        alone.Avoid( simulator.Chains[0], "head", true );
        report( !alone.Worn && alone.Avoids( simulator.Chains[0], "head" ) && file.Command.TryUndo() && Back(), "a file nobody wears is edited just the same" );
    }

    private static void Bones( Action<bool, string> report ) {
        Console.WriteLine( "Skeleton files" );
        var body = Body.Make();
        int hand = body.IndexOf( "j_te_l" ), head = body.IndexOf( "j_kao" ), last = body.Count - 1;
        var bytes = Skeleton( body, [[0, 1, head], [hand, last]] );
        var file = ReadSkeleton( bytes );
        var bones = file.Bones.Bones;
        var edit = new SklbEdit( file );
        bool Back() => file.Command.TryUndo() && file.ToBytes().SequenceEqual( bytes );
        string[] Layer( int i ) => [.. file.Layers.All[i].Bones.Select( b => bones[b.Bone.Value].Name.Value )];
        report( bones.Count == body.Count && file.ToBytes().SequenceEqual( bytes ), $"not changed, it is saved byte for byte ({bytes.Length} bytes, {bones.Count} bones, 2 layers, a mapping)" );

        file.Command.ExecuteAutomation( () => PhybEdit.Set( file.Bones.Named( "j_kao" ).Position, new Vector4( 1, 2, 3, 0 ) ) );
        var changed = Differ( bytes, file.ToBytes() );
        report( changed.Count is > 0 and <= 16 && changed[^1] - changed[0] < 16 && Back(), $"a bone moved: only {changed.Count} bytes differ, and one undo gives the file back" );

        var arm = file.Bones.Named( "j_ude_a_l" );
        var count = edit.Delete( arm );
        var read = ReadSkeleton( file.ToBytes() );
        report( bones.Count == body.Count - count && Layer( 0 ).SequenceEqual( ["n_root", "n_hara", "j_kao"] ) && Layer( 1 ).SequenceEqual( [body.Names[last]] )
            && read.Bones.Bones.Count == bones.Count && read.Layers.All[1].Bones[0].Bone.Value == bones.Count - 1 && Back(), $"a bone deleted with the {count - 1} on it: layers go on naming the same bones" );

        // The left arm hung on the last bone, which comes after it
        var end = bones[^1];
        var moved = edit.SetParent( arm, end );
        var again = ReadSkeleton( file.ToBytes() ).Bones.Bones;
        report( moved && arm.Parent == end && again.All( b => b.Parent == null || again.IndexOf( b.Parent ) < again.IndexOf( b ) ) && again.Find( b => b.Name.Value == "j_ude_a_l" ).Parent.Name.Value == end.Name.Value
            && Layer( 1 ).SequenceEqual( ["j_te_l", body.Names[last]] ) && Back(), "a parent that comes later: the bones are put in order, layers follow, one undo" );
        var loops = 0;
        foreach( var bad in new[] { arm, file.Bones.Named( "j_te_l" ) } ) try { edit.SetParent( arm, bad ); } catch( InvalidOperationException ) { loops++; }
        report( loops == 2 && !file.Command.CanUndo, "a bone cannot hang on itself or below itself" );

        var up = bones.IndexOf( end.Parent );
        edit.Move( end, up + 1 );
        report( bones[up + 1] == end && Layer( 0 ).SequenceEqual( ["n_root", "n_hara", "j_kao"] ) && Layer( 1 ).SequenceEqual( ["j_te_l", end.Name.Value] )
            && ReadSkeleton( file.ToBytes() ).Bones.Bones[up + 1].Name.Value == end.Name.Value && Back(), "a bone put elsewhere in the order: layers go on naming the same bones, one undo" );
        var early = false;
        try { edit.Move( end, 0 ); } catch( InvalidOperationException ) { early = true; }
        report( early && !file.Command.CanUndo, "a bone cannot come before its parent" );

        var made = edit.Add( arm );
        report( ReadSkeleton( file.ToBytes() ).Bones.Bones[^1] is { } add && add.Name.Value == made.Name.Value && add.Parent.Name.Value == "j_ude_a_l" && Back(), "a bone added and undone" );
    }

    private static void Baking( Action<bool, string> report ) {
        Console.WriteLine( "Baking chosen chains" );
        // Two strands on the head: bones of the made-up person's, and four more
        var body = Body.Make();
        int kao = body.IndexOf( "j_kao" ), n = body.Count;
        BoneTransform Along( float x, float z ) => new() { Rotation = Quaternion.Identity, Translation = new( x, 0, z ), Scale = Vector3.One };
        var skeleton = new HavokSkeleton {
            Names = [.. body.Names, "j_kami_f_l", "j_kami_g_l", "j_kami_f_r", "j_kami_g_r"], Parents = [.. body.Parents, kao, n, kao, n + 2],
            ReferencePose = [.. body.ReferencePose, Along( 0.1f, 0.1f ), Along( 0.1f, 0 ), Along( 0.1f, -0.1f ), Along( 0.1f, 0 )],
        };
        var file = Read( [1, 0, 0, 0, 1, 0, 0, 0, 16, 0, 0, 0, 16, 0, 0, 0] );
        var edit = new PhybEdit( file, skeleton, null, [], "" );
        PhybChain left = edit.AddChain( n, PhysicsFeel.All[1] ), right = edit.AddChain( n + 2, PhysicsFeel.All[1] );
        PoseLayer.Clear();
        var opened = PhysicsSway.Opened;
        (PreviewScene.ActorSkeleton, PreviewScene.ActorPose, PhysicsSway.Opened, PhysicsSway.Enabled) = (skeleton, skeleton.WorldMatrices(), () => [("made-up.phyb", file)], true);
        PreviewScene.Generation++;
        try {
            // The body turns from side to side, so the hair swings
            foreach( var (frame, turn) in new[] { (0, 0f), (15, 70f), (30, 0f), (45, -70f), (60, 0f) } ) PoseLayer.Set( "n_root", frame, new( 0, turn, 0 ), default, true, null, PoseLayer.TurnKey );
            var player = new SkillPlayer( new SkillTimeline() );
            float Swing( SkillPlayer p, int bone ) => p.Sway.Turns.TryGetValue( bone, out var t ) ? 2 * MathF.Acos( Math.Min( 1, MathF.Abs( t.W ) ) ) * 180 / MathF.PI : 0;
            var most = 0f;
            for( var f = 0; f <= 60; f++ ) { player.Pose( f, true ); most = Math.Max( most, Swing( player, n ) ); }
            report( player.Sway?.Swinging.Count() == 2 && most > 3, $"both strands swing live ({most:0}° at most)" );
            PoseLayer.Remember();
            var baked = player.BakeSway( 0, 60, "sway", only: [.. left.Nodes.Select( x => x.BoneName.Value )] );
            var layer = PoseLayer.Layers[^1];
            report( baked is { Bones: 2 } && layer.Bones.Keys.Order().SequenceEqual( ["j_kami_f_l", "j_kami_g_l"] ) && PhysicsSway.Enabled, $"only the chosen strand is keyed ({baked?.Keys} keys); live physics stays on" );
            // Played: the baked strand goes by its keys alone, the other sways as before
            player.Reset();
            float held = 0, free = 0;
            for( var f = 0; f <= 60; f++ ) {
                player.Pose( f, true );
                var pose = ( BoneTransform[] )skeleton.ReferencePose.Clone();
                PoseLayer.Apply( pose, skeleton, f );
                var world = skeleton.WorldMatrices( pose );
                held = Math.Max( held, Vector3.Distance( world[n + 1].Translation, player.Scene.Caster.Pose[n + 1].Translation ) );
                free = Math.Max( free, Vector3.Distance( world[n + 3].Translation, player.Scene.Caster.Pose[n + 3].Translation ) );
            }
            report( held < 1e-5f && free > 0.005f, $"the baked strand does not sway twice ({held * 1000:0.00} mm), the other goes on ({free * 100:0.0} cm)" );
            var path = Path.GetTempFileName();
            PoseLayer.Save( path ); PoseLayer.Load( path ); File.Delete( path );
            report( PoseLayer.Layers[^1].Sways.Count == 2 && PoseLayer.Swaying.Count == 2, "a saved pose still knows which strands are baked" );
            PoseLayer.Layers[^1].Mute = true;
            report( PoseLayer.Swaying.Count == 0, "muted, the strand sways live again" );
            PoseLayer.Undo();
            report( player.BakeSway( 0, 60, "none", only: ["j_te_l"] ) == null && player.BakeSway( 0, 60, "all" ) is { Bones: 4 } && !PhysicsSway.Enabled, "nothing to bake makes no layer; without a choice all is baked and live physics goes off, as before" );
        }
        finally {
            (PreviewScene.ActorSkeleton, PreviewScene.ActorPose, PhysicsSway.Opened, PhysicsSway.Enabled) = (null, null, opened, true);
            PreviewScene.Generation++;
            PoseLayer.Clear();
        }
    }
}
