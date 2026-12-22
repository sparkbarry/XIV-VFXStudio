using SharpGLTF.Schema2;
using SharpGLTF.Transforms;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;
using VfxEditor.Formats.MdlFormat;
using VfxEditor.Formats.MdlFormat.Lod;
using VfxEditor.Formats.MdlFormat.Mesh;
using VfxEditor.Formats.MdlFormat.Mesh.Base;
using VfxEditor.Formats.MdlFormat.Vertex;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Takes a .mdl to Blender and back. Every vertex carries which mesh it is (_FFXIV_MESH) and its number there plus one
    /// (_FFXIV_INDEX), so what comes back is written into the same vertices: their places, normals and texture coordinates
    /// change; the vertex and triangle counts, materials, weights and shape keys stay as the model has them.
    /// Human models come with their race's skeleton, skinned, so they can be posed to check the shape.
    /// </summary>
    public static class ModelGltf {
        public const string MeshAttribute = "_FFXIV_MESH", IndexAttribute = "_FFXIV_INDEX";

        private static readonly FieldInfo MeshesField = typeof( MdlLod ).GetField( "Meshes", BindingFlags.Instance | BindingFlags.NonPublic );
        private static readonly FieldInfo IndexDataField = typeof( MdlMeshDrawable ).GetField( "RawIndexData", BindingFlags.Instance | BindingFlags.NonPublic );
        private static T Field<T>( MdlMesh mesh, string name ) => ( T )typeof( MdlMesh ).GetField( name, BindingFlags.Instance | BindingFlags.NonPublic )!.GetValue( mesh );

        internal static List<MdlMesh> Meshes( MdlFile file ) {
            var lod = file.UsedLods.FirstOrDefault() ?? file.AllLods.FirstOrDefault();
            return lod != null && MeshesField?.GetValue( lod ) is List<MdlMesh> meshes ? meshes : [];
        }

        private static MdlFile Read( byte[] data ) {
            using var reader = new BinaryReader( new MemoryStream( data ) );
            return new MdlFile( reader, false );
        }

        /// <summary>The model as glTF. <paramref name="gamePath"/> tells the race whose skeleton comes along (none for others).</summary>
        /// <returns>Meshes written, and whether a skeleton came along.</returns>
        public static (int Meshes, bool Skinned) Export( byte[] mdl, string gamePath, string path ) {
            var file = Read( mdl );
            try {
                var model = ModelRoot.CreateModel();
                var scene = model.UseScene( 0 );
                HavokSkeleton skeleton = null;
                if( Regex.Match( gamePath ?? "", @"c\d{4}" ) is { Success: true } race ) {
                    try { skeleton = CharacterSetup.LoadSkeleton( race.Value, vanilla: true ); }
                    catch( Exception ) { skeleton = null; }
                }
                Node[] joints = null;
                if( skeleton != null && skeleton.Names.Length > 0 ) {
                    var armature = scene.CreateNode( "Armature" );
                    joints = new Node[skeleton.Names.Length];
                    for( var i = 0; i < joints.Length; i++ ) {
                        var parent = skeleton.Parents[i] < 0 ? armature : joints[skeleton.Parents[i]];
                        joints[i] = parent.CreateNode( skeleton.Names[i] );
                        var pose = skeleton.ReferencePose[i];
                        joints[i].LocalTransform = new AffineTransform( pose.Scale, pose.Rotation, pose.Translation );
                    }
                }

                var meshes = Meshes( file );
                var written = 0;
                for( var m = 0; m < meshes.Count; m++ ) {
                    var mesh = meshes[m];
                    if( mesh.GetIndexCount() < 3 || IndexDataField?.GetValue( mesh ) is not byte[] rawIndex ) continue;
                    var v = Decode( file, mesh );
                    var count = Math.Min( ( int )mesh.GetIndexCount(), rawIndex.Length / 2 ) / 3 * 3;
                    var indices = new List<int>( count );
                    for( var i = 0; i < count; i += 3 ) {
                        int a = BitConverter.ToUInt16( rawIndex, i * 2 ), b = BitConverter.ToUInt16( rawIndex, i * 2 + 2 ), c = BitConverter.ToUInt16( rawIndex, i * 2 + 4 );
                        if( a < v.Count && b < v.Count && c < v.Count && a != b && b != c && a != c ) indices.AddRange( [a, b, c] );
                    }
                    if( indices.Count == 0 ) continue;
                    var material = Field<Parsing.ParsedString>( mesh, "Material" )?.Value ?? "";
                    var name = $"mesh {m} {Path.GetFileNameWithoutExtension( material ).TrimStart( '/' )}".Trim();
                    var primitive = model.CreateMesh( name ).CreatePrimitive()
                        .WithVertexAccessor( "POSITION", v.Positions )
                        .WithVertexAccessor( "NORMAL", [.. v.Normals.Select( n => n.LengthSquared() > 1e-8f ? Vector3.Normalize( n ) : Vector3.UnitY )] )
                        .WithVertexAccessor( "TEXCOORD_0", v.Uvs )
                        .WithVertexAccessor( MeshAttribute, [.. Enumerable.Repeat( ( float )m, v.Count )] )
                        .WithVertexAccessor( IndexAttribute, [.. Enumerable.Range( 1, v.Count ).Select( i => ( float )i )] )
                        .WithIndicesAccessor( PrimitiveType.TRIANGLES, indices )
                        .WithMaterial( model.CreateMaterial( material.Length > 0 ? material : name ).WithDefault() );
                    var node = scene.CreateNode( name );
                    List<Vector4> jointData = null, weightData = null;
                    if( joints != null && Skin( file, mesh, v, skeleton, out jointData, out weightData ) ) {
                        // JOINTS_0 must be whole numbers
                        var accessor = model.CreateAccessor();
                        accessor.SetVertexData( model.UseBufferView( Joints( jointData ), 8, BufferMode.ARRAY_BUFFER ), 0, jointData.Count, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT, false );
                        primitive.SetVertexAccessor( "JOINTS_0", accessor );
                        primitive.WithVertexAccessor( "WEIGHTS_0", weightData );
                        node.WithSkinnedMesh( primitive.LogicalParent, Matrix4x4.Identity, joints );
                    }
                    else node.Mesh = primitive.LogicalParent;
                    written++;
                }
                if( written == 0 ) throw new ArgumentException( "模型里没有可导出的网格 / the model has no meshes to export" );
                Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( path ) )! );
                if( path.EndsWith( ".glb", StringComparison.OrdinalIgnoreCase ) ) model.SaveGLB( path );
                else model.SaveGLTF( path );
                return (written, joints != null);
            }
            finally { file.Dispose(); }
        }

        internal static byte[] Joints( List<Vector4> joints ) {
            var bytes = new byte[joints.Count * 8];
            for( var i = 0; i < joints.Count; i++ ) {
                BitConverter.TryWriteBytes( bytes.AsSpan( i * 8 ), ( ushort )joints[i].X );
                BitConverter.TryWriteBytes( bytes.AsSpan( i * 8 + 2 ), ( ushort )joints[i].Y );
                BitConverter.TryWriteBytes( bytes.AsSpan( i * 8 + 4 ), ( ushort )joints[i].Z );
                BitConverter.TryWriteBytes( bytes.AsSpan( i * 8 + 6 ), ( ushort )joints[i].W );
            }
            return bytes;
        }

        /// <summary>Each vertex's four strongest bones as skeleton indices; bones the skeleton lacks (gear's own) are left out.</summary>
        private static bool Skin( MdlFile file, MdlMesh mesh, Vertices v, HavokSkeleton skeleton, out List<Vector4> joints, out List<Vector4> weights ) {
            joints = []; weights = [];
            var table = Field<Parsing.ParsedInt>( mesh, "BoneTableIndex" ).Value;
            if( table < 0 || table >= file.BoneTables.Tables.Count || v.Joints.All( j => j == null ) ) return false;
            var palette = file.BoneTables.Tables[table].Bones.Select( b => skeleton.IndexOf( b.Value ) ).ToArray();
            var fallback = Math.Max( 0, skeleton.IndexOf( "j_kosi" ) );
            for( var i = 0; i < v.Count; i++ ) {
                var list = new List<(int Bone, float Weight)>();
                for( var k = 0; v.Joints[i] != null && v.Weights[i] != null && k < Math.Min( v.Joints[i].Length, v.Weights[i].Length ); k++ ) {
                    if( v.Weights[i][k] == 0 || v.Joints[i][k] >= palette.Length || palette[v.Joints[i][k]] < 0 ) continue;
                    list.Add( (palette[v.Joints[i][k]], v.Weights[i][k] / 255f) );
                }
                list = [.. list.GroupBy( x => x.Bone ).Select( g => (g.Key, g.Sum( x => x.Weight )) ).OrderByDescending( x => x.Item2 ).Take( 4 )];
                if( list.Count == 0 ) list.Add( (fallback, 1f) );
                var sum = list.Sum( x => x.Weight );
                while( list.Count < 4 ) list.Add( (0, 0) );
                joints.Add( new( list[0].Bone, list[1].Bone, list[2].Bone, list[3].Bone ) );
                weights.Add( new Vector4( list[0].Weight, list[1].Weight, list[2].Weight, list[3].Weight ) / sum );
            }
            return true;
        }

        private sealed class Vertices {
            public int Count;
            public Vector3[] Positions, Normals;
            public Vector2[] Uvs;
            public byte[][] Weights, Joints;
        }

        private static Vertices Decode( MdlFile file, MdlMesh mesh ) {
            int count = Field<ushort>( mesh, "VertexCount" );
            var streams = Field<List<byte[]>>( mesh, "RawVertexData" );
            var strides = Field<byte[]>( mesh, "Strides" );
            var v = new Vertices { Count = count, Positions = new Vector3[count], Normals = new Vector3[count], Uvs = new Vector2[count], Weights = new byte[count][], Joints = new byte[count][] };
            foreach( var element in Elements( mesh, streams ) ) {
                using var reader = new BinaryReader( new MemoryStream( streams[element.Stream] ) );
                var influences = element.Type == VertexType.UShort4 ? 8 : 4;
                for( var i = 0; i < count; i++ ) {
                    reader.BaseStream.Position = i * strides[element.Stream] + element.Offset;
                    switch( element.Usage ) {
                        case VertexUsage.Position: { var p = element.Read( reader ); v.Positions[i] = new( p.X, p.Y, p.Z ); break; }
                        case VertexUsage.Normal: {
                            var n = element.Read( reader );
                            v.Normals[i] = element.Type == VertexType.ByteFloat4 ? new Vector3( n.X, n.Y, n.Z ) * 2 - Vector3.One : new( n.X, n.Y, n.Z );
                            break;
                        }
                        case VertexUsage.UV: { var uv = element.Read( reader ); v.Uvs[i] = new( uv.X, uv.Y ); break; }
                        case VertexUsage.BlendWeights: v.Weights[i] = reader.ReadBytes( influences ); break;
                        case VertexUsage.BlendIndices: v.Joints[i] = reader.ReadBytes( influences ); break;
                    }
                }
            }
            return v;
        }

        private static IEnumerable<MdlVertexElement> Elements( MdlMesh mesh, List<byte[]> streams ) => mesh.Format.Elements.TakeWhile( e => e.Stream != 255 )
            .Where( e => !e.NoData && e.UsageIndex == 0 && e.Stream < streams.Count && e.Usage is VertexUsage.Position or VertexUsage.Normal or VertexUsage.UV or VertexUsage.BlendWeights or VertexUsage.BlendIndices );

        public sealed record Result( byte[] Data, int Meshes, int Moved, int Ignored, List<string> Skipped );

        /// <summary>Writes a glTF file's vertices back into the model they came from.</summary>
        /// <returns>The new model, how many vertices moved, how many in the file were not from the model (new ones are left out), and what could not be written.</returns>
        public static Result Import( string path, byte[] mdl ) {
            var gltf = ModelRoot.Load( path, new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.Skip } );
            var file = Read( mdl );
            try {
                var meshes = Meshes( file );
                var sums = meshes.Select( m => new (Vector3 P, Vector3 N, Vector2 Uv, int Count)[Field<ushort>( m, "VertexCount" )] ).ToArray();
                var ignored = 0;
                var found = false;
                foreach( var node in gltf.LogicalNodes.Where( n => n.Mesh != null ) ) {
                    var world = node.Skin == null ? node.WorldMatrix : Matrix4x4.Identity;
                    foreach( var primitive in node.Mesh.Primitives ) {
                        var index = primitive.GetVertexAccessor( IndexAttribute )?.AsScalarArray();
                        var which = primitive.GetVertexAccessor( MeshAttribute )?.AsScalarArray();
                        var positions = primitive.GetVertexAccessor( "POSITION" )?.AsVector3Array();
                        if( positions == null ) continue;
                        if( index == null || which == null ) { ignored += positions.Count; continue; }
                        found = true;
                        var normals = primitive.GetVertexAccessor( "NORMAL" )?.AsVector3Array();
                        var uvs = primitive.GetVertexAccessor( "TEXCOORD_0" )?.AsVector2Array();
                        for( var i = 0; i < positions.Count; i++ ) {
                            var m = ( int )MathF.Round( which[i] );
                            var k = ( int )MathF.Round( index[i] ) - 1;
                            // New vertices have no number (0) or a blend of two (from subdividing): they cannot be written.
                            if( MathF.Abs( index[i] - ( k + 1 ) ) > 0.01f || m < 0 || m >= sums.Length || k < 0 || k >= sums[m].Length ) { ignored++; continue; }
                            var s = sums[m][k];
                            sums[m][k] = (s.P + Vector3.Transform( positions[i], world ), s.N + ( normals != null ? Vector3.TransformNormal( normals[i], world ) : Vector3.Zero ), s.Uv + ( uvs != null ? uvs[i] : Vector2.Zero ), s.Count + 1);
                        }
                    }
                }
                if( !found ) throw new ArgumentException( $"文件里没有从编辑器发出的模型（缺少 {IndexAttribute}）：导出 glTF 时要勾选“属性/Attributes” / the file has no model from the editor (no {IndexAttribute}); export glTF with Attributes on" );

                var moved = 0;
                var skipped = new HashSet<string>();
                for( var m = 0; m < meshes.Count; m++ ) {
                    var mesh = meshes[m];
                    var streams = Field<List<byte[]>>( mesh, "RawVertexData" );
                    var strides = Field<byte[]>( mesh, "Strides" );
                    var old = Decode( file, mesh );
                    foreach( var element in Elements( mesh, streams ) ) {
                        if( element.Usage is VertexUsage.BlendWeights or VertexUsage.BlendIndices ) continue;
                        for( var i = 0; i < sums[m].Length; i++ ) {
                            var (p, n, uv, count) = sums[m][i];
                            if( count == 0 ) continue;
                            // Only what changed is written, so untouched vertices keep their exact bits.
                            var same = element.Usage switch {
                                VertexUsage.Position => Vector3.DistanceSquared( p / count, old.Positions[i] ) < 1e-12f,
                                VertexUsage.Normal => n.LengthSquared() < 1e-12f || old.Normals[i].LengthSquared() > 1e-12f && Vector3.Dot( Vector3.Normalize( n ), Vector3.Normalize( old.Normals[i] ) ) > 0.99999f,
                                _ => Vector2.DistanceSquared( uv / count, old.Uvs[i] ) < 1e-12f,
                            };
                            if( same ) continue;
                            var at = i * strides[element.Stream] + element.Offset;
                            var data = streams[element.Stream];
                            var ok = element.Usage switch {
                                VertexUsage.Position => Write( data, at, element.Type, new Vector4( p / count, 1 ), true ),
                                VertexUsage.Normal => Write( data, at, element.Type, new Vector4( Vector3.Normalize( n ), 0 ), false ),
                                _ => Write( data, at, element.Type, new Vector4( uv / count, 0, 0 ), false ),
                            };
                            if( !ok ) { skipped.Add( $"{element.Usage} ({element.Type})" ); break; }
                            if( element.Usage == VertexUsage.Position ) moved++;
                        }
                    }
                }
                return new Result( file.ToBytes(), meshes.Count, moved, ignored, [.. skipped] );
            }
            finally { file.Dispose(); }
        }

        /// <summary>A value into a vertex field of the given type; the parts of the field the value does not cover keep theirs.</summary>
        private static bool Write( byte[] data, int at, VertexType type, Vector4 value, bool position ) {
            var span = data.AsSpan( at );
            switch( type ) {
                case VertexType.Single3:
                    BitConverter.TryWriteBytes( span, value.X ); BitConverter.TryWriteBytes( span[4..], value.Y ); BitConverter.TryWriteBytes( span[8..], value.Z );
                    return true;
                case VertexType.Single4:
                    BitConverter.TryWriteBytes( span, value.X ); BitConverter.TryWriteBytes( span[4..], value.Y );
                    if( value.Z != 0 || position ) BitConverter.TryWriteBytes( span[8..], value.Z );
                    return true;
                case VertexType.Half2:
                    BitConverter.TryWriteBytes( span, ( Half )value.X ); BitConverter.TryWriteBytes( span[2..], ( Half )value.Y );
                    return true;
                case VertexType.Half4:
                    BitConverter.TryWriteBytes( span, ( Half )value.X ); BitConverter.TryWriteBytes( span[2..], ( Half )value.Y );
                    // A texture coordinate in four halves is two sets: only the first comes from the file.
                    if( position || value.Z != 0 || value.W != 0 ) BitConverter.TryWriteBytes( span[4..], ( Half )value.Z );
                    return true;
                case VertexType.ByteFloat4:
                    // Normals kept as bytes, 0..1 for -1..1
                    for( var k = 0; k < 3; k++ ) span[k] = ( byte )Math.Clamp( MathF.Round( ( value[k] * 0.5f + 0.5f ) * 255 ), 0, 255 );
                    return true;
                default:
                    return false;
            }
        }
    }
}
