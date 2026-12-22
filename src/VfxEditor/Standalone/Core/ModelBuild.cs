using SharpGLTF.Schema2;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A new .mdl from a glTF file: new meshes, weights and materials, unlike <see cref="ModelGltf"/>, which moves the vertices of a
    /// model that is there. The file is in metres, Y up, facing +Z, its bones named as the game names them.
    /// What the format has no room for is made to fit where that changes nothing to see (meshes are cut up), and said otherwise.
    /// </summary>
    public static class ModelBuild {
        public sealed class Options {
            /// <summary>The game path it will stand in for; materials without a name of the game's are named after it.</summary>
            public string For = "";
            /// <summary>The model it stands in for: its bind points, drawing settings and materials are kept.</summary>
            public byte[] Like;
            /// <summary>The bone for what has none of its own.</summary>
            public string Bone;
            /// <summary>The race's skeleton, to tell bones the game does not know and rest poses that are not its own.</summary>
            public HavokSkeleton Skeleton;
        }

        public sealed record Result( byte[] Data, int Meshes, int Vertices, int Triangles, List<string> Materials, List<string> Bones, List<string> Notes );

        private static readonly Regex Numbered = new( @"\.\d{3}$" ); // Blender's, for a second thing of the same name
        private static readonly Regex GameBone = new( @"^[a-z]{1,5}\d?_\w+$", RegexOptions.IgnoreCase );
        private static readonly Regex Skin = new( @"^/?mt_c\d{4}[bfhtz]\d{4}", RegexOptions.IgnoreCase );
        private static readonly Regex GameModel = new( @"^(c\d{4})?[eawmd]\d{4}(b\d{4}|e\d{4})?(_[a-z]{3})?$", RegexOptions.IgnoreCase );
        private const string Unweighted = "j_kosi";

        public static Result Build( string path, Options options = null ) {
            var work = new Work( options ?? new() );
            work.Read( Load( path ) );
            return work.Finish();
        }

        private static ModelRoot Load( string path ) {
            if( !File.Exists( path ) ) throw new FileNotFoundException( $"没有这个文件：{path}¦No such file: {path}", path );
            try { return ModelRoot.Load( path, new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.Skip } ); }
            catch( Exception e ) {
                throw new ArgumentException( $"读不了 {Path.GetFileName( path )}。从 Blender 导出时请关掉“压缩”（Draco），并把 .bin 和 .gltf 放在一起：{e.Message}¦Cannot read {Path.GetFileName( path )}. Export it from Blender without Compression (Draco), and keep the .bin beside the .gltf: {e.Message}" );
            }
        }

        // One vertex as it comes, its bones by name
        private struct Corner { public ModelWriter.Vertex V; public (string Bone, byte Weight)[] Skin; }

        private sealed class Work( Options options ) {
            private readonly ModelWriter writer = new();
            private readonly List<string> notes = [];
            // Meshes being filled, by material, in the order the materials come up
            private readonly List<(string Material, List<ModelWriter.Mesh> Meshes)> byMaterial = [];
            private readonly Dictionary<string, string> materials = [];
            private readonly Dictionary<string, string> moved = [];
            private readonly HashSet<string> strangers = [], misplaced = [];
            private readonly HashSet<string> likeNames = options.Like == null ? [] : [.. ModelSwap.Names( options.Like )];
            private int loose, skinned, posed, triangles;
            private Matrix4x4[] rest;
            private readonly Dictionary<SharpGLTF.Schema2.Node, Matrix4x4> atRest = [];

            private void Note( string text ) { if( !notes.Contains( text ) ) notes.Add( text ); }

            // ===== Reading =====

            public void Read( ModelRoot gltf ) {
                var scene = gltf.DefaultScene ?? gltf.LogicalScenes.FirstOrDefault() ?? throw new ArgumentException( "文件里没有场景¦The file has no scene" );
                rest = options.Skeleton?.WorldMatrices();
                var nodes = SharpGLTF.Schema2.Node.Flatten( scene ).Where( n => n.Mesh != null ).ToList();
                // Names of the game's first, so that no other material takes one of them
                foreach( var given in nodes.SelectMany( n => n.Mesh.Primitives ).Select( p => Plain( p.Material?.Name ) ).Distinct() ) if( GameName( given ) is { } name ) materials[given] = name;
                foreach( var node in nodes.OrderBy( n => n.Skin == null ) ) { // skinned ones tell where the bones rest
                    if( node.Mesh.Primitives.Any( p => p.MorphTargetsCount > 0 ) ) Note( $"{node.Name}: 形态键没有带过来¦{node.Name}: shape keys are left out" );
                    var space = Space( node );
                    foreach( var primitive in node.Mesh.Primitives ) Add( node, primitive, space );
                }
                if( triangles == 0 ) throw new ArgumentException( "文件里没有网格。导出时如果勾了“仅选中的物体”，要先选中模型¦The file has no meshes. If only selected objects were exported, select the model first" );
            }

            /// <summary>
            /// Where a mesh is in the model. A skinned one is where its bones have it at rest: the armature may be scaled or turned, but a
            /// pose left on it must not be baked in, since the game poses the model again.
            /// </summary>
            private Matrix4x4 Space( SharpGLTF.Schema2.Node node ) {
                if( node.Skin is not { JointsCount: > 0 } skin ) {
                    // What hangs from a bone goes back to rest with it
                    for( var up = node; up != null; up = up.VisualParent )
                        if( atRest.TryGetValue( up, out var bone ) && Matrix4x4.Invert( up.WorldMatrix, out var fromBone ) ) return node.WorldMatrix * fromBone * bone;
                    return node.WorldMatrix;
                }
                var joints = Enumerable.Range( 0, skin.JointsCount ).Select( skin.GetJoint ).ToList();
                var all = joints.Select( j => j.Joint ).ToHashSet();
                var top = joints.FirstOrDefault( j => j.Joint.VisualParent == null || !all.Contains( j.Joint.VisualParent ), joints[0] );
                var space = top.InverseBindMatrix * top.Joint.WorldMatrix;
                foreach( var (joint, inverse) in joints ) {
                    if( !Matrix4x4.Invert( inverse, out var bind ) ) continue;
                    atRest[joint] = bind * space;
                    var at = atRest[joint].Translation;
                    if( Vector3.Distance( at, joint.WorldMatrix.Translation ) > 0.005f ) posed++;
                    if( rest == null || options.Skeleton.IndexOf( Plain( joint.Name ) ) is not ( >= 0 and var known ) ) continue;
                    if( Vector3.Distance( at, rest[known].Translation ) > 0.02f ) misplaced.Add( Plain( joint.Name ) );
                }
                return space;
            }

            private void Add( SharpGLTF.Schema2.Node node, MeshPrimitive primitive, Matrix4x4 space ) {
                var label = node.Name ?? node.Mesh.Name ?? "mesh";
                var faces = primitive.GetTriangleIndices().ToList();
                var positions = primitive.GetVertexAccessor( "POSITION" )?.AsVector3Array();
                if( positions == null || faces.Count == 0 ) { Note( $"{label}: 没有三角形，跳过¦{label}: no triangles, left out" ); return; }
                var mirrored = space.GetDeterminant() < 0;
                if( mirrored ) faces = [.. faces.Select( f => (f.A, f.C, f.B) )];

                var corners = Corners( node, primitive, space, positions.ToArray(), faces );
                var part = new ModelWriter.Part { Name = label, Attributes = Attributes( node ) };
                var meshes = Material( primitive.Material );
                var current = meshes.LastOrDefault();
                var into = new Dictionary<int, ushort>();
                var before = meshes.Count;
                if( current != null ) current.Parts.Add( part );

                foreach( var (a, b, c) in faces ) {
                    if( a == b || b == c || a == c ) continue;
                    int[] face = [a, b, c];
                    var fresh = face.Where( i => !into.ContainsKey( i ) ).ToArray();
                    if( current == null || current.Vertices.Count + fresh.Length > ModelWriter.MaxVertices
                        || current.Bones.Union( fresh.SelectMany( i => corners[i].Skin ).Select( s => s.Bone ) ).Count() > ModelWriter.MaxBones ) {
                        // Full: the rest goes into another mesh of the same material
                        if( part.Indices.Count == 0 ) current?.Parts.Remove( part );
                        part = new() { Name = label, Attributes = part.Attributes };
                        meshes.Add( current = new() { Material = byMaterial.First( m => m.Meshes == meshes ).Material, Parts = [part] } );
                        into.Clear();
                        fresh = face;
                    }
                    foreach( var i in fresh ) {
                        into[i] = ( ushort )current.Vertices.Count;
                        var v = corners[i].V;
                        v.Skin = [.. corners[i].Skin.Select( s => {
                            var at = current.Bones.IndexOf( s.Bone );
                            if( at < 0 ) { at = current.Bones.Count; current.Bones.Add( s.Bone ); }
                            return (( byte )at, s.Weight);
                        } )];
                        current.Vertices.Add( v );
                    }
                    part.Indices.AddRange( face.Select( i => into[i] ) );
                    triangles++;
                }
                if( part.Indices.Count == 0 ) {
                    current?.Parts.Remove( part );
                    if( current is { Parts.Count: 0 } ) meshes.Remove( current );
                }
                if( before > 0 ? meshes.Count > before : meshes.Count > 1 ) Note( $"{label}: 顶点或骨骼超过一个网格的上限（{ModelWriter.MaxVertices} 个顶点、{ModelWriter.MaxBones} 根骨骼），已自动拆成几个¦{label}: more vertices or bones than one mesh holds ({ModelWriter.MaxVertices}, {ModelWriter.MaxBones}); cut into several" );
            }

            private Corner[] Corners( SharpGLTF.Schema2.Node node, MeshPrimitive primitive, Matrix4x4 space, Vector3[] positions, List<(int A, int B, int C)> faces ) {
                var count = positions.Length;
                var uv = primitive.GetVertexAccessor( "TEXCOORD_0" )?.AsVector2Array().ToArray();
                var second = primitive.GetVertexAccessor( "TEXCOORD_1" )?.AsVector2Array().ToArray();
                var colors = primitive.GetVertexAccessor( "COLOR_0" )?.AsColorArray().ToArray();
                if( uv == null ) Note( $"{node.Name}: 没有 UV，贴图会是一个颜色¦{node.Name}: no UVs, so textures show as one colour" );
                var normals = primitive.GetVertexAccessor( "NORMAL" )?.AsVector3Array().ToArray();
                if( normals == null ) {
                    normals = new Vector3[count];
                    foreach( var (a, b, c) in faces ) {
                        // The faces have been turned round already if the space is mirrored
                        var n = Vector3.Cross( positions[b] - positions[a], positions[c] - positions[a] ) * ( space.GetDeterminant() < 0 ? -1 : 1 );
                        normals[a] += n; normals[b] += n; normals[c] += n;
                    }
                }
                Matrix4x4.Invert( space, out var back );
                var turn = Matrix4x4.Transpose( back );
                var skins = Skins( node, primitive, count );
                var corners = new Corner[count];
                for( var i = 0; i < count; i++ ) {
                    var n = Vector3.TransformNormal( normals[i], turn );
                    corners[i] = new() {
                        Skin = skins[i],
                        V = new() {
                            Position = Vector3.Transform( positions[i], space ),
                            Normal = n.LengthSquared() > 1e-20f ? Vector3.Normalize( n ) : Vector3.UnitY,
                            Color = colors?[i] ?? Vector4.One,
                            Uv = new( uv?[i] ?? Vector2.Zero, second?[i].X ?? uv?[i].X ?? 0, second?[i].Y ?? uv?[i].Y ?? 0 ),
                        },
                    };
                }
                Binormals( corners, faces, primitive.GetVertexAccessor( "TANGENT" )?.AsVector4Array().ToArray(), space );
                return corners;
            }

            // The file's tangents, or ones along the texture's directions. The binormal points up the picture; glTF counts V downwards.
            private static void Binormals( Corner[] corners, List<(int A, int B, int C)> faces, Vector4[] tangents, Matrix4x4 space ) {
                var along = new Vector3[corners.Length];
                var up = new Vector3[corners.Length];
                if( tangents == null ) foreach( var (a, b, c) in faces ) {
                    Vector3 p = corners[b].V.Position - corners[a].V.Position, q = corners[c].V.Position - corners[a].V.Position;
                    Vector4 s = corners[b].V.Uv - corners[a].V.Uv, t = corners[c].V.Uv - corners[a].V.Uv;
                    var area = s.X * t.Y - t.X * s.Y;
                    if( MathF.Abs( area ) < 1e-12f ) continue;
                    Vector3 u = ( p * t.Y - q * s.Y ) / area, v = ( q * s.X - p * t.X ) / area;
                    foreach( var i in new[] { a, b, c } ) { along[i] += u; up[i] += v; }
                }
                for( var i = 0; i < corners.Length; i++ ) {
                    var n = corners[i].V.Normal;
                    Vector3 t;
                    float hand;
                    if( tangents != null ) {
                        t = Vector3.TransformNormal( new( tangents[i].X, tangents[i].Y, tangents[i].Z ), space );
                        hand = ( tangents[i].W < 0 ? -1 : 1 ) * ( space.GetDeterminant() < 0 ? -1 : 1 );
                    }
                    else {
                        t = along[i];
                        hand = Vector3.Dot( Vector3.Cross( n, t ), up[i] ) > 0 ? -1 : 1;
                    }
                    t -= n * Vector3.Dot( n, t );
                    if( t.LengthSquared() < 1e-20f ) t = Vector3.Cross( MathF.Abs( n.Y ) < 0.9f ? Vector3.UnitY : Vector3.UnitX, n );
                    corners[i].V.Binormal = Vector3.Normalize( Vector3.Cross( n, Vector3.Normalize( t ) ) ) * hand;
                    corners[i].V.Handedness = hand;
                }
            }

            // ===== Bones =====

            private (string, byte)[][] Skins( SharpGLTF.Schema2.Node node, MeshPrimitive primitive, int count ) {
                var skins = new (string, byte)[count][];
                if( node.Skin == null || primitive.GetVertexAccessor( "JOINTS_0" ) == null || primitive.GetVertexAccessor( "WEIGHTS_0" ) == null ) {
                    // Hanging from a bone, or given one
                    string held = null;
                    for( var up = node; up != null && held == null; up = up.VisualParent ) if( Known( up ) ) held = Plain( up.Name );
                    held ??= options.Bone ?? throw new ArgumentException( $"{node.Name} 没有绑定骨骼：在 Blender 里加上骨架修改器和权重，或者指定一根骨骼¦{node.Name} is not bound to bones: give it an armature and weights in Blender, or name one bone for it" );
                    for( var i = 0; i < count; i++ ) skins[i] = [(held, 255)];
                    skinned++;
                    return skins;
                }
                var names = Enumerable.Range( 0, node.Skin.JointsCount ).Select( j => Named( node.Skin.GetJoint( j ).Joint ) ).ToArray();
                var sets = Enumerable.Range( 0, 8 ).Select( s => (Joints: primitive.GetVertexAccessor( $"JOINTS_{s}" )?.AsVector4Array().ToArray(), Weights: primitive.GetVertexAccessor( $"WEIGHTS_{s}" )?.AsVector4Array().ToArray()) )
                    .TakeWhile( s => s.Joints != null && s.Weights != null ).ToArray();
                for( var i = 0; i < count; i++ ) {
                    var on = new Dictionary<string, float>();
                    foreach( var (joints, weights) in sets ) for( var k = 0; k < 4; k++ ) {
                        var joint = ( int )joints[i][k];
                        if( weights[i][k] is not ( > 0 and var weight ) || joint >= names.Length || names[joint] == null ) continue;
                        on[names[joint]] = on.GetValueOrDefault( names[joint] ) + weight;
                    }
                    if( on.Count == 0 ) { loose++; skins[i] = [(options.Bone ?? Unweighted, 255)]; continue; }
                    skinned++;
                    if( on.Count > 8 ) Note( $"{node.Name}: 有的顶点受 8 根以上骨骼影响，只保留最强的 8 根¦{node.Name}: some vertices have more than 8 bones; the 8 strongest are kept" );
                    skins[i] = Bytes( on );
                }
                return skins;
            }

            /// <summary>Whether a node is a bone of the game's.</summary>
            private bool Known( SharpGLTF.Schema2.Node node ) {
                var name = Plain( node.Name );
                if( likeNames.Contains( name ) ) return true;
                return options.Skeleton != null ? options.Skeleton.IndexOf( name ) >= 0 : node.Mesh == null && GameBone.IsMatch( name );
            }

            // The game's bone a joint stands for: itself, or the nearest one above it
            private string Named( SharpGLTF.Schema2.Node joint ) {
                for( var up = joint; up != null; up = up.VisualParent ) {
                    if( !Known( up ) ) continue;
                    if( up != joint ) moved[Plain( joint.Name )] = Plain( up.Name );
                    return Plain( up.Name );
                }
                strangers.Add( Plain( joint.Name ) );
                return null;
            }

            private static string Plain( string name ) => Numbered.Replace( name ?? "", "" );

            /// <summary>Weights as bytes that add up to exactly 255: rounded down, what is left over goes where most was cut off.</summary>
            private static (string, byte)[] Bytes( Dictionary<string, float> on ) {
                var strongest = on.OrderByDescending( x => x.Value ).ThenBy( x => x.Key, StringComparer.Ordinal ).Take( 8 ).ToArray();
                var sum = strongest.Sum( x => x.Value );
                var exact = strongest.Select( x => x.Value / sum * 255 ).ToArray();
                var bytes = exact.Select( x => ( int )x ).ToArray();
                foreach( var i in Enumerable.Range( 0, exact.Length ).OrderByDescending( i => exact[i] - bytes[i] ).Take( 255 - bytes.Sum() ) ) bytes[i]++;
                return [.. strongest.Zip( bytes, ( x, b ) => (x.Key, ( byte )b) ).Where( x => x.Item2 > 0 )];
            }

            // ===== Materials and attributes =====

            private List<ModelWriter.Mesh> Material( Material material ) {
                var given = Plain( material?.Name );
                if( !materials.TryGetValue( given, out var name ) ) materials[given] = name = MaterialName( given );
                var entry = byMaterial.Find( m => m.Material == name );
                if( entry.Meshes == null ) byMaterial.Add( entry = (name, []) );
                return entry.Meshes;
            }

            /// <summary>A material name as the game has it; null when it is not one.</summary>
            private static string GameName( string given ) {
                var file = given.Trim().Replace( '\\', '/' );
                if( !Regex.IsMatch( Path.GetFileName( file ), @"^mt_\w+(\.mtrl)?$", RegexOptions.IgnoreCase ) ) return null;
                if( !file.EndsWith( ".mtrl", StringComparison.OrdinalIgnoreCase ) ) file += ".mtrl";
                return file.Contains( '/' ) ? file : "/" + file;
            }

            // Any other name takes the next material of the model it stands in for, or a name after its place
            private string MaterialName( string given ) {
                var taken = materials.Values.ToHashSet( StringComparer.OrdinalIgnoreCase );
                var name = likeNames.Where( n => n.EndsWith( ".mtrl", StringComparison.OrdinalIgnoreCase ) && !Skin.IsMatch( n ) ).FirstOrDefault( n => !taken.Contains( n ) );
                if( name == null ) {
                    var stem = Path.GetFileNameWithoutExtension( options.For ?? "" );
                    if( !GameModel.IsMatch( stem ) ) stem = Regex.Replace( given.ToLowerInvariant(), @"[^a-z0-9_]+", "" ) is { Length: > 0 } plain ? plain : "new";
                    name = Enumerable.Range( 0, 26 ).Select( i => $"/mt_{stem}_{( char )( 'a' + i )}.mtrl" ).First( n => !taken.Contains( n ) );
                }
                Note( $"材质“{given}”用 {name}¦Material \"{given}\" uses {name}" );
                return name;
            }

            // Custom properties that are ticked: atr_ names, which the game shows and hides parts by
            private static List<string> Attributes( SharpGLTF.Schema2.Node node ) => [.. new[] { node.Extras, node.Mesh.Extras }.OfType<JsonObject>().SelectMany( e => e )
                .Where( p => p.Key.StartsWith( "atr_", StringComparison.Ordinal ) && p.Value is JsonValue v && ( v.TryGetValue<bool>( out var on ) ? on : v.TryGetValue<double>( out var n ) && n != 0 ) ).Select( p => p.Key ).Distinct()];

            // ===== The model =====

            public Result Finish() {
                if( skinned == 0 ) throw new ArgumentException( $"没有一根骨骼是游戏的：{List( strangers )}。骨骼要用游戏里的名字，例如 j_kosi、j_sebo_a¦None of the bones is one of the game's: {List( strangers )}. They need the game's names, such as j_kosi, j_sebo_a" );
                if( options.Like != null ) writer.After( options.Like );
                writer.Meshes.AddRange( byMaterial.SelectMany( m => m.Meshes ) );
                var used = writer.Meshes.Select( m => m.Material ).Distinct().ToList();
                if( used.Count > ModelWriter.MaxMaterials ) throw new ArgumentException( $"用了 {used.Count} 种材质，最多 {ModelWriter.MaxMaterials} 种¦{used.Count} materials, and {ModelWriter.MaxMaterials} is the most" );
                if( strangers.Count > 0 ) Note( $"游戏里没有这些骨骼，也找不到能代替的上级，权重分给了同一顶点的其他骨骼：{List( strangers )}¦Not bones of the game, nor under one; their weights went to the vertex's other bones: {List( strangers )}" );
                if( moved.Count > 0 ) Note( $"游戏里没有这些骨骼，权重并到了上级：{List( moved.Select( m => $"{m.Key}→{m.Value}" ) )}¦Not bones of the game; their weights went to the bone above: {List( moved.Select( m => $"{m.Key}→{m.Value}" ) )}" );
                if( loose > 0 ) Note( $"{loose} 个顶点没有权重，绑到了 {options.Bone ?? Unweighted}¦{loose} vertices have no weights and are bound to {options.Bone ?? Unweighted}" );
                if( posed > 0 ) Note( "骨架导出时不在静止姿势，已按静止姿势取形状。如果形状不对，在 Blender 里把当前姿势应用为静止姿势，再绑定一次¦The armature was exported in a pose; the rest shape is used. If it looks wrong, apply the pose as rest pose in Blender and bind again" );
                if( misplaced.Count > 0 ) Note( $"{misplaced.Count} 根骨骼的静止位置和游戏骨架差 2 厘米以上，穿上后会变形。确认用的是这个种族的骨架：{List( misplaced )}¦{misplaced.Count} bones rest over 2 cm from the game's skeleton, so the model will be bent out of shape. Check that it is this race's: {List( misplaced )}" );
                if( options.Skeleton == null ) Note( "没有游戏骨架可以对照，骨骼名和静止位置没有核对¦No game skeleton to compare with: bone names and rest positions are not checked" );
                var points = writer.Meshes.SelectMany( m => m.Vertices ).Select( v => v.Position ).ToList();
                var size = points.Aggregate( Vector3.Max ) - points.Aggregate( Vector3.Min );
                if( MathF.Max( size.X, MathF.Max( size.Y, size.Z ) ) is > 10 or < 0.005f ) Note( $"模型的大小是 {size.X:0.###}×{size.Y:0.###}×{size.Z:0.###} 米，检查单位¦The model is {size.X:0.###}×{size.Y:0.###}×{size.Z:0.###} m; check its units" );
                return new( writer.ToBytes(), writer.Meshes.Count, points.Count, triangles, used, [.. writer.Meshes.SelectMany( m => m.Bones ).Distinct()], notes );
            }

            private static string List( IEnumerable<string> of ) {
                var all = of.ToList();
                return string.Join( ", ", all.Take( 8 ) ) + ( all.Count > 8 ? $" … ({all.Count})" : "" );
            }
        }

        // ===== The smallest thing to try =====

        /// <summary>
        /// A box on one bone as glTF, with a small nose to its front (+Z) and a smaller ear to its left (+X), so that a turned or
        /// mirrored result shows. With a skeleton the bone is where it rests there, and <paramref name="at"/> counts from it.
        /// </summary>
        public static void Box( string path, string bone, Vector3 at, float size, HavokSkeleton skeleton = null ) {
            var model = ModelRoot.CreateModel();
            var scene = model.UseScene( 0 );
            var armature = scene.CreateNode( "Armature" );
            SharpGLTF.Schema2.Node[] joints;
            if( skeleton != null ) {
                if( skeleton.IndexOf( bone ) < 0 ) throw new ArgumentException( $"骨架里没有 {bone}¦The skeleton has no {bone}" );
                joints = new SharpGLTF.Schema2.Node[skeleton.Count];
                for( var i = 0; i < joints.Length; i++ ) {
                    joints[i] = ( skeleton.Parents[i] < 0 ? armature : joints[skeleton.Parents[i]] ).CreateNode( skeleton.Names[i] );
                    var pose = skeleton.ReferencePose[i];
                    joints[i].LocalTransform = new SharpGLTF.Transforms.AffineTransform( pose.Scale, pose.Rotation, pose.Translation );
                }
                at += skeleton.WorldMatrices()[skeleton.IndexOf( bone )].Translation;
            }
            else joints = [armature.CreateNode( bone )];
            var joint = Array.FindIndex( joints, j => j.Name == bone );

            List<Vector3> positions = [], normals = [];
            List<Vector2> uvs = [];
            List<int> indices = [];
            void Cuboid( Vector3 middle, Vector3 half ) {
                foreach( var n in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ } ) {
                    var up = MathF.Abs( n.Y ) > 0.5f ? Vector3.UnitZ : Vector3.UnitY;
                    var right = Vector3.Cross( up, n );
                    var start = positions.Count;
                    foreach( var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) } ) {
                        positions.Add( middle + ( n + right * x + up * y ) * half );
                        normals.Add( n );
                        uvs.Add( new( x * 0.5f + 0.5f, 0.5f - y * 0.5f ) );
                    }
                    indices.AddRange( new[] { 0, 1, 2, 0, 2, 3 }.Select( i => start + i ) );
                }
            }
            var h = size / 2;
            Cuboid( at, new( h ) );
            Cuboid( at + new Vector3( 0, 0, h * 1.5f ), new( h * 0.3f, h * 0.3f, h * 0.5f ) );
            Cuboid( at + new Vector3( h * 1.25f, 0, 0 ), new( h * 0.25f, h * 0.15f, h * 0.15f ) );

            var primitive = model.CreateMesh( "box" ).CreatePrimitive()
                .WithVertexAccessor( "POSITION", positions ).WithVertexAccessor( "NORMAL", normals ).WithVertexAccessor( "TEXCOORD_0", uvs )
                .WithIndicesAccessor( PrimitiveType.TRIANGLES, indices ).WithMaterial( model.CreateMaterial( "box" ).WithDefault() );
            var bones = model.CreateAccessor();
            var on = Enumerable.Repeat( new Vector4( joint, 0, 0, 0 ), positions.Count ).ToList();
            bones.SetVertexData( model.UseBufferView( ModelGltf.Joints( on ), 8, BufferMode.ARRAY_BUFFER ), 0, on.Count, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT, false );
            primitive.SetVertexAccessor( "JOINTS_0", bones );
            primitive.WithVertexAccessor( "WEIGHTS_0", Enumerable.Repeat( Vector4.UnitX, on.Count ).ToArray() );
            scene.CreateNode( "box" ).WithSkinnedMesh( primitive.LogicalParent, Matrix4x4.Identity, joints );
            if( path.EndsWith( ".glb", StringComparison.OrdinalIgnoreCase ) ) model.SaveGLB( path ); else model.SaveGLTF( path );
        }
    }
}
