using System.Numerics;
using System.Reflection;
using System.Text;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;
using VfxEditor.Formats.MdlFormat;
using VfxEditor.Formats.MdlFormat.Lod;
using VfxEditor.Formats.MdlFormat.Mesh;
using VfxEditor.Formats.MdlFormat.Vertex;
using VfxEditor.Parsing;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli {
    /// <summary>
    /// Models made from glTF, read back by the editor's own .mdl reader, which shares no code with what wrote them, and posed next to
    /// the glTF they came from. Whether the game shows them can only be seen in the game.
    /// </summary>
    internal static class ModelCheck {
        // ===== What a .mdl holds =====

        internal sealed record Vertex( Vector3 Position, Vector3 Normal, Vector4 Binormal, Vector4 Color, Vector4 Uv, Dictionary<string, float> Skin );
        internal sealed record Mesh( string Material, int Bones, List<Vertex> Vertices, int[] Indices, List<(int Start, int Count, List<string> Attributes)> Parts, string Layout );

        private static T Field<T>( object of, string name ) {
            for( var type = of.GetType(); type != null; type = type.BaseType )
                if( type.GetField( name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public ) is { } field ) return ( T )field.GetValue( of );
            throw new MissingFieldException( name );
        }

        private static MdlFile Open( byte[] data ) => new( new BinaryReader( new MemoryStream( data ) ), false );

        internal static List<Mesh> Read( byte[] data ) {
            var file = Open( data );
            var all = new List<Mesh>();
            foreach( var mesh in Field<List<MdlMesh>>( file.UsedLods[0], "Meshes" ) ) {
                int count = Field<ushort>( mesh, "VertexCount" );
                var streams = Field<List<byte[]>>( mesh, "RawVertexData" );
                var strides = Field<byte[]>( mesh, "Strides" );
                var table = Field<ParsedInt>( mesh, "BoneTableIndex" ).Value;
                var bones = table < 0 ? [] : file.BoneTables.Tables[table].Bones.Select( b => b.Value ).ToArray();
                var vertices = new List<Vertex>();
                var elements = mesh.Format.Elements.TakeWhile( e => e.Stream != 255 ).Where( e => e.UsageIndex == 0 ).ToList();
                var readers = streams.Select( s => new BinaryReader( new MemoryStream( s ) ) ).ToArray();
                for( var i = 0; i < count; i++ ) {
                    var values = new Dictionary<VertexUsage, Vector4>();
                    byte[] weights = [], joints = [];
                    foreach( var e in elements ) {
                        var r = readers[e.Stream];
                        r.BaseStream.Position = i * strides[e.Stream] + e.Offset;
                        var wide = e.Type == VertexType.UShort4 ? 8 : 4;
                        if( e.Usage == VertexUsage.BlendWeights ) weights = r.ReadBytes( wide );
                        else if( e.Usage == VertexUsage.BlendIndices ) joints = r.ReadBytes( wide );
                        else values[e.Usage] = e.Read( r );
                    }
                    var skin = new Dictionary<string, float>();
                    for( var k = 0; k < weights.Length; k++ ) if( weights[k] > 0 ) skin[bones[joints[k]]] = skin.GetValueOrDefault( bones[joints[k]] ) + weights[k] / 255f;
                    Vector4 Of( VertexUsage u ) => values.GetValueOrDefault( u );
                    var normal = elements.FirstOrDefault( e => e.Usage == VertexUsage.Normal )?.Type == VertexType.ByteFloat4 ? Of( VertexUsage.Normal ) * 2 - Vector4.One : Of( VertexUsage.Normal );
                    vertices.Add( new( Xyz( Of( VertexUsage.Position ) ), Xyz( normal ), Of( VertexUsage.Tangent1 ) * 2 - Vector4.One, Of( VertexUsage.Color ), Of( VertexUsage.UV ), skin ) );
                }
                var raw = Field<byte[]>( mesh, "RawIndexData" );
                var indices = Enumerable.Range( 0, ( int )mesh.GetIndexCount() ).Select( i => ( int )BitConverter.ToUInt16( raw, i * 2 ) ).ToArray();
                var parts = Field<List<MdlSubMesh>>( mesh, "Submeshes" ).Select( p => (( int )( p.IndexBufferOffset - mesh.IndexBufferOffset ) / 2, ( int )p.GetIndexCount(), p.Attributes.Select( a => a.Value ).ToList()) ).ToList();
                all.Add( new( Field<ParsedString>( mesh, "Material" ).Value, bones.Length, vertices, indices, parts, string.Join( " ", elements.Select( e => $"{e.Stream}+{e.Offset}:{e.Usage}={e.Type}" ) ) ) );
            }
            return all;
        }

        private static Vector3 Xyz( Vector4 v ) => new( v.X, v.Y, v.Z );

        // ===== Two models next to each other =====

        /// <summary>
        /// How far two models differ, each vertex against the nearest one of the other with the same place on the texture. For a game model
        /// against the same one taken out to glTF and built anew, which tells whether binormals and weights are written as the game has them.
        /// </summary>
        public static (string Text, bool Same) Compare( byte[] first, byte[] second ) {
            List<Mesh> a = Read( first ), b = Read( second );
            var text = new StringBuilder();
            foreach( var (name, model) in new[] { ("a", a), ("b", b) } ) foreach( var m in model )
                text.AppendLine( $"{name}: {m.Material}  {m.Vertices.Count} vertices, {m.Indices.Length / 3} triangles, {m.Bones} bones, {m.Parts.Count} parts\n   {m.Layout}" );
            // By rounded place, so that only close ones are looked at
            static (int, int, int) Cell( Vector3 p ) => (( int )MathF.Floor( p.X * 500 ), ( int )MathF.Floor( p.Y * 500 ), ( int )MathF.Floor( p.Z * 500 ));
            var cells = b.SelectMany( m => m.Vertices.Select( v => (m.Material, V: v) ) ).ToLookup( x => (x.Material, Cell( x.V.Position )) );
            int count = 0, missing = 0, normal = 0, weights = 0, binormal = 0, mirrored = 0;
            foreach( var mesh in a ) foreach( var i in mesh.Indices.Distinct() ) {
                var v = mesh.Vertices[i];
                count++;
                var (x, y, z) = Cell( v.Position );
                var near = new List<Vertex>();
                for( var c = 0; c < 27; c++ ) near.AddRange( cells[(mesh.Material, (x + c % 3 - 1, y + c / 3 % 3 - 1, z + c / 9 - 1))].Select( n => n.V ) );
                static float Off( Vertex p, Vertex q ) => Vector3.Distance( p.Position, q.Position ) + 0.01f * Vector2.Distance( new( p.Uv.X, p.Uv.Y ), new( q.Uv.X, q.Uv.Y ) ) + 0.001f * Vector3.Distance( p.Normal, q.Normal );
                if( near.MinBy( n => Off( v, n ) ) is not { } other || Vector3.Distance( v.Position, other.Position ) > 0.0005f || Vector2.Distance( new( v.Uv.X, v.Uv.Y ), new( other.Uv.X, other.Uv.Y ) ) > 0.002f ) { missing++; continue; }
                if( Vector3.Dot( v.Normal, other.Normal ) < 0.98f ) normal++;
                if( v.Skin.Keys.Union( other.Skin.Keys ).Any( k => MathF.Abs( v.Skin.GetValueOrDefault( k ) - other.Skin.GetValueOrDefault( k ) ) > 0.02f ) ) weights++;
                if( Vector3.Dot( Vector3.Normalize( Xyz( v.Binormal ) ), Vector3.Normalize( Xyz( other.Binormal ) ) ) < 0.8f ) binormal++;
                if( v.Binormal.W > 0 != other.Binormal.W > 0 ) mirrored++;
            }
            string Share( int n ) => $"{n} ({100f * n / Math.Max( 1, count ):0.0}%)";
            text.Append( $"{count} vertices: {Share( missing )} without a match; {Share( normal )} other normals; {Share( weights )} other weights; {Share( binormal )} binormals over 37° off; {Share( mirrored )} the other handedness" );
            return (text.ToString(), missing + normal + weights + binormal + mirrored <= count / 20);
        }

        // ===== glTF files to try =====

        internal sealed record Joint( string Name, int Parent, Vector3 At );
        internal static readonly Joint[] Spine = [new( "n_root", -1, default ), new( "j_kosi", 0, new( 0, 1, 0 ) ), new( "j_sebo_a", 1, new( 0, 0.15f, 0 ) ), new( "j_sebo_b", 2, new( 0, 0.15f, 0.01f ) ), new( "j_sebo_c", 3, new( 0, 0.15f, 0 ) )];

        internal sealed class Scene {
            public readonly ModelRoot Model = ModelRoot.CreateModel();
            public readonly SharpGLTF.Schema2.Scene Root;
            public readonly Node Armature;
            public readonly Node[] Joints;
            public Scene( Joint[] joints, Matrix4x4? armature = null ) {
                Root = Model.UseScene( 0 );
                Armature = Root.CreateNode( "Armature" );
                Armature.LocalMatrix = armature ?? Matrix4x4.Identity;
                Joints = new Node[joints.Length];
                for( var i = 0; i < joints.Length; i++ ) {
                    Joints[i] = ( joints[i].Parent < 0 ? Armature : Joints[joints[i].Parent] ).CreateNode( joints[i].Name );
                    // Bones of the game are turned in all ways
                    Joints[i].LocalTransform = new AffineTransform( Vector3.One, Quaternion.CreateFromYawPitchRoll( 0.3f * i, 0.2f, 0.1f * i ), joints[i].At );
                }
            }

            /// <summary>A sheet of so many squares around the upright axis, its weights running up the bones.</summary>
            public Node Tube( string material, int around, int high, int influences, bool tangents = true, int[] only = null, Node bare = null ) {
                List<Vector3> p = [], n = []; List<Vector2> uv = []; List<int> index = [];
                List<Vector4>[] joints = [[], []], weights = [[], []];
                var bones = only ?? [.. Enumerable.Range( 1, Joints.Length - 1 )];
                for( var y = 0; y <= high; y++ ) for( var x = 0; x <= around; x++ ) {
                    var (u, v) = (( float )x / around, ( float )y / high);
                    var out_ = new Vector3( MathF.Sin( u * MathF.Tau ), 0, MathF.Cos( u * MathF.Tau ) );
                    p.Add( out_ * 0.2f + new Vector3( 0, 0.9f + v * 0.7f, 0 ) );
                    n.Add( out_ );
                    uv.Add( new( u, 1 - v ) );
                    var on = bones.Select( ( b, i ) => (Bone: b, Weight: MathF.Exp( -MathF.Pow( v * ( bones.Length - 1 ) - i, 2 ) )) ).OrderByDescending( b => b.Weight ).Take( influences ).ToList();
                    var sum = on.Sum( b => b.Weight );
                    while( on.Count < 8 ) on.Add( (0, 0) );
                    for( var s = 0; s < 2; s++ ) {
                        joints[s].Add( new( on[s * 4].Bone, on[s * 4 + 1].Bone, on[s * 4 + 2].Bone, on[s * 4 + 3].Bone ) );
                        weights[s].Add( new Vector4( on[s * 4].Weight, on[s * 4 + 1].Weight, on[s * 4 + 2].Weight, on[s * 4 + 3].Weight ) / sum );
                    }
                    if( x == around || y == high ) continue;
                    int a = y * ( around + 1 ) + x, b1 = a + 1, c = a + around + 1, d = c + 1;
                    index.AddRange( [a, b1, d, a, d, c] );
                }
                var primitive = Model.CreateMesh( "tube" ).CreatePrimitive().WithVertexAccessor( "POSITION", p ).WithVertexAccessor( "NORMAL", n ).WithVertexAccessor( "TEXCOORD_0", uv )
                    .WithIndicesAccessor( PrimitiveType.TRIANGLES, index ).WithMaterial( Model.CreateMaterial( material ) );
                if( tangents ) primitive.WithVertexAccessor( "TANGENT", n.Select( m => new Vector4( m.Z, 0, -m.X, 1 ) ).ToList() );
                if( bare != null ) { bare.Mesh = primitive.LogicalParent; return bare; }
                for( var s = 0; s < ( influences > 4 ? 2 : 1 ); s++ ) {
                    var bytes = joints[s].SelectMany( j => new[] { j.X, j.Y, j.Z, j.W } ).SelectMany( j => BitConverter.GetBytes( ( ushort )j ) ).ToArray();
                    var accessor = Model.CreateAccessor();
                    accessor.SetVertexData( Model.UseBufferView( bytes, 8, BufferMode.ARRAY_BUFFER ), 0, p.Count, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT, false );
                    primitive.SetVertexAccessor( $"JOINTS_{s}", accessor );
                    primitive.WithVertexAccessor( $"WEIGHTS_{s}", weights[s] );
                }
                var node = Root.CreateNode( "tube" );
                // Bound as Blender does it: the mesh in the armature's space
                node.WithSkinnedMesh( primitive.LogicalParent, Armature.WorldMatrix, Joints );
                return node;
            }
        }

        // ===== The checks =====

        /// <param name="game">Also models of the game, taken out to glTF and made anew: these show whether binormals and weights are written the game's way.</param>
        public static int Run( bool game = false ) {
            var work = Directory.CreateDirectory( Path.Combine( Path.GetTempPath(), $"vfx-model-{Guid.NewGuid():N}" ) ).FullName;
            var failures = 0;
            void Check( string what, bool good, string more = "" ) { if( !good ) failures++; Console.WriteLine( $"{( good ? "PASS" : "FAIL" )}  {what}{( more.Length > 0 ? $"  ({more})" : "" )}" ); }

            (ModelBuild.Result Made, List<Mesh> Back) Make( Scene scene, ModelBuild.Options options = null ) {
                var file = Path.Combine( work, "a.glb" );
                scene.Model.SaveGLB( file );
                var made = ModelBuild.Build( file, options );
                return (made, Read( made.Data ));
            }
            string Error( Action what ) { try { what(); return null; } catch( Exception e ) { return e.Message; } }

            // The model posed by its bone names, against the glTF posed the same way
            float Posed( Scene scene, Node node, List<Mesh> back ) {
                var skin = node.Skin;
                var joints = Enumerable.Range( 0, skin.JointsCount ).Select( skin.GetJoint ).ToArray();
                var rest = joints.ToDictionary( j => j.Joint.Name, j => j.Joint.WorldMatrix );
                var space = joints[0].InverseBindMatrix * joints[0].Joint.WorldMatrix;
                foreach( var (j, i) in joints.Select( ( j, i ) => (j.Joint, i) ).Skip( 1 ) ) {
                    var t = j.LocalTransform.GetDecomposed();
                    j.LocalTransform = new AffineTransform( t.Scale, t.Rotation * Quaternion.CreateFromAxisAngle( Vector3.Normalize( new( 1, i % 3, 0.5f ) ), 0.35f ), t.Translation );
                }
                var primitive = node.Mesh.Primitives[0];
                var p = primitive.GetVertexAccessor( "POSITION" ).AsVector3Array();
                Vector4[][] at = [.. Enumerable.Range( 0, 2 ).Select( s => primitive.GetVertexAccessor( $"JOINTS_{s}" )?.AsVector4Array().ToArray() ).Where( x => x != null )];
                Vector4[][] on = [.. Enumerable.Range( 0, 2 ).Select( s => primitive.GetVertexAccessor( $"WEIGHTS_{s}" )?.AsVector4Array().ToArray() ).Where( x => x != null )];
                // Where each vertex should be, found by where it was
                var expected = new Dictionary<(int, int, int, int), Vector3>();
                static (int, int, int, int) Key( Vector3 v, float u ) => (( int )MathF.Round( v.X * 5000 ), ( int )MathF.Round( v.Y * 5000 ), ( int )MathF.Round( v.Z * 5000 ), ( int )MathF.Round( u * 5000 ));
                var uv = primitive.GetVertexAccessor( "TEXCOORD_0" ).AsVector2Array();
                for( var i = 0; i < p.Count; i++ ) {
                    var sum = Vector3.Zero;
                    for( var s = 0; s < at.Length; s++ ) for( var k = 0; k < 4; k++ ) {
                        var joint = joints[( int )at[s][i][k]];
                        sum += on[s][i][k] * Vector3.Transform( p[i], joint.InverseBindMatrix * joint.Joint.WorldMatrix );
                    }
                    expected[Key( Vector3.Transform( p[i], space ), uv[i].X )] = sum;
                }
                var worst = 0f;
                foreach( var v in back.SelectMany( m => m.Vertices ) ) {
                    if( !expected.TryGetValue( Key( v.Position, v.Uv.X ), out var want ) ) return float.PositiveInfinity;
                    var now = Vector3.Zero;
                    foreach( var (bone, weight) in v.Skin ) {
                        Matrix4x4.Invert( rest[bone], out var back2 );
                        now += weight * Vector3.Transform( v.Position, back2 * joints.First( j => j.Joint.Name == bone ).Joint.WorldMatrix );
                    }
                    worst = MathF.Max( worst, Vector3.Distance( now, want ) );
                }
                return worst;
            }

            try {
                // 1. The box
                var box = Path.Combine( work, "box.glb" );
                ModelBuild.Box( box, "j_kao", new( 0, 1.9f, 0 ), 0.2f );
                var made = ModelBuild.Build( box, new() { For = "chara/equipment/e0002/model/c0101e0002_met.mdl" } );
                var back = Read( made.Data );
                Check( "box: one mesh on one bone", back is [{ Bones: 1, Vertices.Count: 72, Indices.Length: 108 }] && back[0].Vertices.All( v => v.Skin is { Count: 1 } s && s["j_kao"] == 1 ) );
                Check( "box: material named after its place", back[0].Material == "/mt_c0101e0002_met_a.mtrl", back[0].Material );
                Check( "box: faces look outwards", Outwards( back[0] ) );
                Check( "box: nose in front, ear on the left", MathF.Abs( back[0].Vertices.Max( v => v.Position.Z ) - 0.2f ) < 1e-5f && MathF.Abs( back[0].Vertices.Max( v => v.Position.X ) - 0.15f ) < 1e-5f && back[0].Vertices.Min( v => v.Position.X ) > -0.1001f );
                Layout( "box", made.Data );

                // 2. A sleeve over several bones, posed; under an armature that is turned and scaled
                foreach( var (name, influences, armature) in new[] { ("4 bones a vertex", 4, Matrix4x4.Identity), ("8 bones a vertex", 8, Matrix4x4.Identity), ("armature scaled and turned", 4, Matrix4x4.CreateScale( 0.01f ) * Matrix4x4.CreateRotationX( -MathF.PI / 2 )) } ) {
                    var bones = influences > 4 ? Enumerable.Range( 0, 11 ).Select( i => new Joint( i == 0 ? "n_root" : $"j_test_{i}", i - 1, i == 0 ? default : new( 0, i == 1 ? 0.9f : 0.07f, 0 ) ) ).ToArray() : Spine;
                    var scene = new Scene( bones, armature );
                    var node = scene.Tube( "mt_c0201e6016_top_a", 24, 20, influences );
                    if( armature != Matrix4x4.Identity ) node.Skin.GetJoint( 0 ); // the mesh is in the armature's own space
                    (made, back) = Make( scene );
                    Layout( name, made.Data );
                    var off = Posed( scene, node, back );
                    Check( $"sleeve, {name}: bends as in the glTF", off < 0.004f, $"at most {off * 1000:0.00} mm off" );
                    Check( $"sleeve, {name}: vertex layout", back[0].Layout.Contains( influences > 4 ? "BlendWeights=UShort4" : "BlendWeights=UInt" ), back[0].Layout );
                }

                // 3. Tangents: the file's and one's own agree
                (_, back) = Make( Sleeve( true ) );
                var (_, own) = Make( Sleeve( false ) );
                Check( "binormals: own agree with the file's", back[0].Vertices.Zip( own[0].Vertices ).All( v => Vector4.Distance( v.First.Binormal, v.Second.Binormal ) < 0.15f ) );
                Check( "binormals point up the picture", own[0].Vertices.All( v => v.Binormal.Y > 0.95f && v.Binormal.W > 0 ) );
                static Scene Sleeve( bool tangents ) { var s = new Scene( Spine ); s.Tube( "mt_a_a", 24, 20, 4, tangents ); return s; }

                // 4. More than a mesh holds
                {
                    var scene = new Scene( Spine );
                    var node = scene.Tube( "mt_big_a", 400, 200, 4 );
                    (made, back) = Make( scene );
                    Check( "80,000 vertices: cut into meshes, no triangle lost", back.Count == 2 && back.Sum( m => m.Indices.Length ) == 400 * 200 * 6 && back.All( m => m.Vertices.Count <= 65535 ), $"{back.Count} meshes, {made.Vertices} vertices" );
                    Check( "80,000 vertices: said so", made.Notes.Any( n => n.Contains( "cut into" ) ) );
                    Layout( "80,000 vertices", made.Data );
                    var bones = Enumerable.Range( 0, 201 ).Select( i => new Joint( i == 0 ? "n_root" : $"j_many_{i}", i == 0 ? -1 : 0, new( 0, i * 0.005f, 0 ) ) ).ToArray();
                    scene = new Scene( bones );
                    node = scene.Tube( "mt_many_a", 12, 400, 4 );
                    (made, back) = Make( scene );
                    var off = Posed( scene, node, back );
                    Check( "200 bones: cut into meshes of at most 128", back.Count >= 2 && back.All( m => m.Bones <= 128 ) && off < 0.005f, $"{string.Join( "+", back.Select( m => m.Bones ) )} bones, {off * 1000:0.00} mm off" );
                    Layout( "200 bones", made.Data );
                }

                // 5. Materials, parts and attributes; things hanging from bones; mirrored ones
                {
                    var scene = new Scene( Spine );
                    scene.Tube( "mt_c0201e6016_top_a.001", 8, 4, 4 ).Extras = System.Text.Json.Nodes.JsonNode.Parse( """{"atr_tv_a":true,"atr_tv_b":false,"other":true}""" );
                    scene.Tube( "mt_c0201e6016_top_a", 8, 4, 4 );
                    scene.Tube( "Cloth", 8, 4, 4 );
                    var hung = scene.Joints[4].CreateNode( "badge" );
                    hung.LocalTransform = new AffineTransform( new Vector3( -0.1f, 0.1f, 0.1f ), Quaternion.Identity, Vector3.Zero );
                    scene.Tube( "Cloth", 8, 4, 4, true, null, hung );
                    (made, back) = Make( scene, new() { For = "chara/equipment/e6016/model/c0201e6016_top.mdl" } );
                    Check( "materials: Blender's copies are one, others take a free name", back.Select( m => m.Material ).Order().SequenceEqual( ["/mt_c0201e6016_top_a.mtrl", "/mt_c0201e6016_top_b.mtrl"] ), string.Join( " ", back.Select( m => m.Material ) ) );
                    var (named, free) = (back.First( m => m.Material.EndsWith( "_a.mtrl" ) ), back.First( m => m.Material.EndsWith( "_b.mtrl" ) ));
                    Check( "parts and attributes", named.Parts is [{ Attributes: ["atr_tv_a"] }, { Attributes.Count: 0 }] );
                    var badge = free.Parts[1];
                    var on = free.Indices.Skip( badge.Start ).Take( badge.Count ).Distinct().Select( i => free.Vertices[i] ).ToList();
                    Check( "a thing hanging from a bone stays on it", on.Count > 0 && on.All( v => v.Skin is { Count: 1 } s && s.ContainsKey( "j_sebo_c" ) ) );
                    Check( "a mirrored thing is not inside out", Facing( free, badge.Start, badge.Count ) && Facing( free, 0, free.Parts[0].Count ) );
                    Layout( "parts", made.Data );

                    // Left in a pose: the same model comes out
                    var rested = Compare( made.Data, made.Data ).Text;
                    foreach( var j in scene.Joints.Skip( 2 ) ) { var t = j.LocalTransform.GetDecomposed(); j.LocalTransform = new AffineTransform( t.Scale, t.Rotation * Quaternion.CreateFromYawPitchRoll( 0.4f, 0.3f, 0 ), t.Translation ); }
                    var pose = Make( scene, new() { For = "chara/equipment/e6016/model/c0201e6016_top.mdl" } ).Made;
                    Check( "exported in a pose: the rest shape, also of what hangs from bones", Compare( made.Data, pose.Data ).Text == rested && pose.Notes.Any( n => n.Contains( "in a pose" ) ), Compare( made.Data, pose.Data ).Text.Split( '\n' )[^1] );

                    // In the place of another model: its materials, bind points and settings
                    var like = new ModelWriter { Flags = 0x20, ClipOut = 12, BindPoints = [new( 77, "n_hara", new byte[24] )] };
                    like.Meshes.Add( new() { Material = "/mt_c0201b0001_a.mtrl", Bones = ["j_kosi"], Vertices = [.. Enumerable.Range( 0, 3 ).Select( i => new ModelWriter.Vertex { Position = new( i, i * i, 0 ), Normal = Vector3.UnitZ, Skin = [(0, 255)] } )], Parts = [new() { Indices = [0, 1, 2] }] } );
                    like.Meshes.Add( new() { Material = "/mt_c0201e0100_top_a.mtrl", Bones = ["j_kosi"], Vertices = like.Meshes[0].Vertices, Parts = [new() { Indices = [0, 1, 2] }] } );
                    (made, back) = Make( Sleeve2(), new() { Like = like.ToBytes() } );
                    static Scene Sleeve2() { var s = new Scene( Spine ); s.Tube( "Cloth", 8, 4, 4 ); return s; }
                    var file = Open( made.Data );
                    Check( "in place of a model: its material, not the skin", back[0].Material == "/mt_c0201e0100_top_a.mtrl", back[0].Material );
                    Check( "in place of a model: its bind points", file.Eids is [{ ElementId.Value: 77, ParentBone.Value: "n_hara" }] );
                    Layout( "in place of a model", made.Data );
                }

                // 6. Bones the game does not have
                {
                    Joint[] joints = [.. Spine, new( "Bow:Left", 4, new( 0, 0.1f, 0 ) )];
                    var scene = new Scene( joints );
                    scene.Tube( "mt_x_a", 8, 6, 4 );
                    (made, back) = Make( scene );
                    Check( "a bone of one's own: its weight goes to the one above, and it says so", back[0].Vertices.All( v => !v.Skin.ContainsKey( "Bow:Left" ) ) && made.Notes.Any( n => n.Contains( "Bow:Left→j_sebo_c" ) ) );
                    var mixamo = new Scene( [new( "mixamorig:Hips", -1, new( 0, 1, 0 ) ), new( "mixamorig:Spine", 0, new( 0, 0.2f, 0 ) )] );
                    mixamo.Tube( "x", 8, 6, 4 );
                    Check( "none of the game's bones: refused with their names", Error( () => Make( mixamo ) ) is { } e && e.Contains( "mixamorig:Hips" ) || Error( () => Make( mixamo ) )?.Contains( "mixamorig:Spine" ) == true );
                    var bare = new Scene( [new( "Empty", -1, default )] );
                    bare.Tube( "x", 8, 6, 4, true, null, bare.Root.CreateNode( "lonely" ) );
                    Check( "bound to nothing: refused, unless a bone is named", Error( () => Make( bare ) )?.Contains( "lonely" ) == true && Make( bare, new() { Bone = "j_te_r" } ).Back[0].Vertices.All( v => v.Skin.ContainsKey( "j_te_r" ) ) );
                    File.WriteAllText( Path.Combine( work, "bad.glb" ), "not a model" );
                    Check( "not a glTF file: refused", Error( () => ModelBuild.Build( Path.Combine( work, "bad.glb" ) ) )?.Contains( "bad.glb" ) == true );
                }

                // 7. The comparison itself: the same is the same, other weights are not
                {
                    var (one, _) = Make( Sleeve( true ) );
                    Check( "comparison: a model with itself", Compare( one.Data, one.Data ).Same );
                    var other = new Scene( Spine );
                    other.Tube( "mt_a_a", 24, 20, 4, true, [4, 3, 2, 1] );
                    Check( "comparison: other weights are seen", !Compare( one.Data, Make( other ).Made.Data ).Same );
                }
                if( game ) foreach( var path in new[] { "chara/equipment/e6016/model/c0201e6016_top.mdl", "chara/equipment/e0002/model/c0101e0002_top.mdl", "chara/equipment/e0002/model/c0101e0002_dwn.mdl", "chara/human/c0101/obj/body/b0001/model/c0101b0001_top.mdl" } ) {
                    if( global::VfxEditor.Dalamud.DataManager?.FileExists( path ) != true ) { Check( path, false, "no such game file" ); continue; }
                    var original = global::VfxEditor.Dalamud.DataManager.GetFile( path ).Data;
                    var glb = Path.Combine( work, "game.glb" );
                    ModelGltf.Export( original, path, glb );
                    var again = ModelCommands.Build( glb, path );
                    var (text, same) = Compare( original, again.Data );
                    Check( path, same );
                    Console.WriteLine( "      " + text.Replace( "\n", "\n      " ) );
                    foreach( var note in again.Notes ) Console.WriteLine( "      ! " + note );
                    Layout( path, again.Data );
                }
            }
            finally { Directory.Delete( work, true ); }
            Console.WriteLine( $"models from glTF: {failures} problems" );
            return failures == 0 ? 0 : 1;

            // Every length and place in the file, and that the editor's own writer makes the same of it
            void Layout( string what, byte[] data ) {
                var problems = new List<string>();
                uint U( int at ) => BitConverter.ToUInt32( data, at );
                uint stack = U( 4 ), runtime = U( 8 ), vertices = U( 16 ), indices = U( 28 ), vertexSize = U( 40 ), indexSize = U( 52 );
                if( 68 + stack + runtime != vertices ) problems.Add( "the runtime part does not end where the vertices start" );
                if( vertices + vertexSize != indices || indices + indexSize != data.Length ) problems.Add( "vertices and indices do not fill the file" );
                var file = Open( data );
                var again = file.ToBytes();
                // The model editor compares these on opening, and says so when they differ
                if( !again.AsSpan().SequenceEqual( data ) ) problems.Add( $"the editor writes {again.Length} bytes for {data.Length}, other ones from {again.Zip( data ).TakeWhile( x => x.First == x.Second ).Count()}" );
                if( Field<List<MdlMesh>>( file.UsedLods[0], "Meshes" ).Sum( m => m.GetIndexCount() ) == 0 ) problems.Add( "no triangles" );
                Check( $"{what}: file layout", problems.Count == 0, string.Join( "; ", problems ) );
            }
            // Triangles turn the way their normals point
            static bool Facing( Mesh m, int start, int count ) => Enumerable.Range( start / 3, count / 3 ).All( t => {
                var (a, b, c) = (m.Vertices[m.Indices[t * 3]], m.Vertices[m.Indices[t * 3 + 1]], m.Vertices[m.Indices[t * 3 + 2]]);
                return Vector3.Dot( Vector3.Cross( b.Position - a.Position, c.Position - a.Position ), a.Normal + b.Normal + c.Normal ) > 0;
            } );
            static bool Outwards( Mesh m ) => Facing( m, 0, m.Indices.Length );
        }
    }
}
