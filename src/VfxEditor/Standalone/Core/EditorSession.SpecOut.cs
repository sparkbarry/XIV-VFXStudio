using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.AvfxFormat;
using VfxEditor.FileManager;
using VfxEditor.Formats.TextureFormat;
using VfxEditor.Standalone.Preview;
using static VfxEditor.AvfxFormat.Enums;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Takes an effect apart into a description (the format ImportSpec reads): the effect is played once, and every particle
    /// that appears is written with the movement and colours it had. Those without a mesh (sparks, ribbons, sprites) get a stand-in
    /// to move about, and stay what they are.
    /// </summary>
    public sealed partial class EditorSession {
        private const int MostElements = 200;

        private sealed class Recorded {
            public ParticleState Particle;
            public int Start;
            public string Model;
            public int Texture = -1;
            public readonly List<(Matrix4x4 World, Vector4 Color)> Frames = [];
        }

        /// <summary>The document id of a file open in the editor, or null.</summary>
        public string IdOf( FileManagerFile file ) => On( () => { lock( Lock ) { Follow(); return Documents.Values.FirstOrDefault( d => ReferenceEquals( d.File, file ) )?.Id; } } );

        /// <param name="keep">Which particles to take; null for all of them.</param>
        public JsonObject ExportSpec( string effect, string output, int frames, bool overwrite, Func<ParticleState, bool> keep = null ) => Run( () => {
            if( !output.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) ) throw new ArgumentException( "output must be .json" );
            if( File.Exists( output ) && !overwrite ) throw new ArgumentException( $"{output} 已存在 / exists" );
            var known = OpenDocuments.FirstOrDefault( d => d.Id == effect );
            var source = known?.Target ?? known?.SourcePath ?? effect;
            var file = known?.File as AvfxFile ?? FormatRegistry.Parse( FormatRegistry.ReadBytes( effect, out _ ), effect, verify: false ) as AvfxFile ?? throw new ArgumentException( "需要 .avfx 特效 / an .avfx effect is needed" );
            var main = file.Main;

            var seen = new Dictionary<ParticleState, Recorded>();
            var left = new HashSet<ParticleState>();
            var runtime = new AvfxRuntime( file );
            for( var f = 0; f < Math.Clamp( frames, 1, 1200 ) && !runtime.Finished; f++ ) {
                runtime.Step();
                foreach( var p in runtime.Particles.Where( p => p.Age > 0 && ( keep == null || keep( p ) ) ) ) {
                    if( !seen.ContainsKey( p ) && seen.Count >= MostElements ) { left.Add( p ); continue; }
                    if( !seen.TryGetValue( p, out var r ) ) seen[p] = r = new Recorded { Particle = p, Start = f, Texture = p.Layers.FirstOrDefault( l => l.On && l.Texture >= 0 ).Texture };
                    if( p.Layers.All( l => !l.On || l.Texture < 0 ) ) r.Texture = -1;
                    // What faces the camera keeps its own turn; which way it faces is settled again in the game.
                    var world = p.World;
                    if( p.IsBillboard ) world = p.Facing with { M41 = p.Position.X, M42 = p.Position.Y, M43 = p.Position.Z };
                    r.Frames.Add( (world, p.Color) );
                }
            }
            // What was never visible is of no use in Blender.
            var elements = seen.Values.Where( r => r.Frames.Any( x => x.Color.W > 0.001f && x.Color.X + x.Color.Y + x.Color.Z > 0.001f && MathF.Abs( x.World.GetDeterminant() ) > 1e-12f ) ).OrderBy( r => r.Start ).ToList();
            if( elements.Count == 0 && keep != null ) throw new ArgumentException( "选中的部分在播放中没有看得见的粒子 / nothing visible comes from the selection" );
            if( elements.Count == 0 ) throw new ArgumentException( "这个特效里没有看得见的东西 / nothing visible in this effect" );

            var folder = Path.GetDirectoryName( Path.GetFullPath( output ) )!;
            var name = Path.GetFileNameWithoutExtension( output );
            Directory.CreateDirectory( folder );
            var models = new Dictionary<(int, AvfxParticle), string>();
            var images = new Dictionary<int, string>();
            var list = new JsonArray();
            foreach( var r in elements ) {
                var p = r.Particle;
                var mesh = p.Simple == null && p.ModelIndex >= 0 && p.ModelIndex < main.Models.Count && main.Models[p.ModelIndex].Indexes.Indexes.Count > 0;
                var flat = !mesh && p.Simple == null && !p.IsBillboard && p.Kind is ParticleType.Quad or ParticleType.Decal;
                if( !models.TryGetValue( (p.ModelIndex, p.Node), out r.Model ) ) {
                    models[(p.ModelIndex, p.Node)] = r.Model = $"{name}_m{models.Count}.glb";
                    SaveMesh( Path.Combine( folder, r.Model ), mesh ? main.Models[p.ModelIndex] : null, mesh || flat ? null : p );
                }
                var element = new JsonObject {
                    ["name"] = $"{p.Kind} {main.Particles.IndexOf( p.Node )}", ["model"] = r.Model, ["start"] = r.Start, ["end"] = r.Start + r.Frames.Count,
                    ["blend"] = p.Mode.ToString(), ["doubleSided"] = p.Node.CullingTypeType.Value == CullingType.None,
                    ["bind"] = new JsonObject { ["to"] = "caster", ["point"] = 0, ["follow"] = true },
                };
                // Its material (all the texture layers) is taken from the effect again when the description is built.
                element["look"] = $"{( known == null ? effect : source )}#{main.Particles.IndexOf( p.Node )}";
                if( !mesh && !flat ) element["proxy"] = true;
                else if( p.IsBillboard ) element["facing"] = p.Base.ToString();
                if( r.Texture >= 0 && r.Texture < main.Textures.Count ) {
                    element["texture"] = main.Textures[r.Texture].Path.Value.TrimEnd( ( char )0 );
                    if( !images.TryGetValue( r.Texture, out var image ) ) images[r.Texture] = image = SaveImage( folder, $"{name}_t{images.Count}.png", element["texture"]!.ToString() );
                    if( image != null ) element["image"] = image; // for Blender to show
                }
                List<(Vector3 T, Quaternion R, Vector3 S)> moves = [];
                foreach( var (world, _) in r.Frames ) {
                    if( Matrix4x4.Decompose( flat ? Plane( p.Base ) * world : world, out var s, out var q, out var t ) ) moves.Add( (t, moves.Count > 0 && Quaternion.Dot( moves[^1].R, q ) < 0 ? -q : q, s) );
                    else moves.Add( (world.Translation, moves.Count > 0 ? moves[^1].R : Quaternion.Identity, Vector3.Zero) );
                }
                JsonNode Track<T>( IEnumerable<T> values, Func<T, float[]> numbers ) {
                    var all = values.Select( v => numbers( v ).Select( n => MathF.Round( n, 5 ) ).ToArray() ).ToList();
                    var keys = Enumerable.Range( 0, all.Count ).Where( i => i == 0 || i == all.Count - 1 || !( all[i].SequenceEqual( all[i - 1] ) && all[i].SequenceEqual( all[i + 1] ) ) ).ToList();
                    JsonNode Value( float[] v ) => v.Length == 1 ? v[0] : Numbers( v );
                    return all.All( v => v.SequenceEqual( all[0] ) ) ? Value( all[0] ) : new JsonArray( keys.Select( i => ( JsonNode )new JsonObject { ["time"] = i, ["value"] = Value( all[i] ) } ).ToArray() );
                }
                element["position"] = Track( moves, m => [m.T.X, m.T.Y, m.T.Z] );
                element["quaternion"] = Track( moves, m => [m.R.X, m.R.Y, m.R.Z, m.R.W] );
                element["scale"] = Track( moves, m => [m.S.X, m.S.Y, m.S.Z] );
                // Colours up to 1, what is brighter as brightness.
                float Bright( Vector4 c ) => MathF.Max( 1, MathF.Max( c.X, MathF.Max( c.Y, c.Z ) ) );
                element["color"] = Track( r.Frames, f => [f.Color.X / Bright( f.Color ), f.Color.Y / Bright( f.Color ), f.Color.Z / Bright( f.Color )] );
                element["brightness"] = Track( r.Frames, f => [Bright( f.Color )] );
                element["alpha"] = Track( r.Frames, f => [f.Color.W] );
                list.Add( element );
            }
            var spec = new JsonObject { ["format"] = "ffxiv-vfx-spec", ["version"] = 1, ["name"] = name };
            if( source.StartsWith( "vfx/", StringComparison.OrdinalIgnoreCase ) || source.StartsWith( "bg", StringComparison.OrdinalIgnoreCase ) ) spec["replaces"] = source;
            spec["elements"] = list;
            SlotFxMod.BeforeWrite( output );
            File.WriteAllText( output, spec.ToJsonString( new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ) );
            return Wire.Success( new JsonObject {
                ["written"] = Path.GetFullPath( output ), ["elements"] = elements.Count, ["models"] = models.Count, ["textures"] = images.Count,
                ["leftOut"] = left.Count,
                ["note"] = ( left.Count > 0 ? $"粒子太多，只带出前 {MostElements} 个 / only the first {MostElements} particles. " : "" ) + "火花、光带和贴片用占位物体表示，材质沿用原特效 / sparks, ribbons and sprites have stand-ins; materials stay the effect's own",
            } );
        } );

        private static JsonArray Numbers( params float[] values ) => new( values.Select( v => ( JsonNode )MathF.Round( v, 5 ) ).ToArray() );

        /// <summary>Turns a plane drawn in X and Y to the one a particle lies in.</summary>
        private static Matrix4x4 Plane( RotationDirectionBase facing ) => facing switch {
            RotationDirectionBase.X => new( 0, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 1 ),
            RotationDirectionBase.Y => new( 1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1 ),
            _ => Matrix4x4.Identity,
        };

        private static void SaveMesh( string path, AvfxModel model, ParticleState standIn ) {
            var mesh = new MeshBuilder<VertexPositionNormalTangent, VertexColor1Texture4>( "mesh" );
            var primitive = mesh.UsePrimitive( new MaterialBuilder( "effect" ).WithDoubleSide( true ) );
            var middle = new Vector2( 0.5f ); // the game measures from the texture's centre
            (VertexPositionNormalTangent, VertexColor1Texture4) Corner( Vector3 at, Vector3 normal, Vector3 tangent, Vector4 color, Vector2 a, Vector2 b, Vector2 c, Vector2 d ) =>
                (new( at, normal.LengthSquared() > 0 ? Vector3.Normalize( normal ) : Vector3.UnitY, new Vector4( tangent.LengthSquared() > 0 ? Vector3.Normalize( tangent ) : Vector3.UnitX, 1 ) ), new( color, a + middle, b + middle, c + middle, d + middle ));
            if( standIn != null ) {
                // A strip along a ribbon, a small diamond for a burst of sparks, a square for a sprite.
                var ribbon = standIn.Simple == null && standIn.Kind is ParticleType.Line or ParticleType.Laser or ParticleType.Polyline;
                var size = standIn.Simple != null ? 0.15f : 0.5f * PreviewCalibration.PlaneSize;
                var along = standIn.Kind == ParticleType.Laser ? Vector3.UnitZ : Vector3.UnitY;
                var (from, to, side) = ribbon ? (Vector3.Zero, along * Math.Clamp( MathF.Abs( standIn.Length ), 0.1f, 20 ), Vector3.UnitX * Math.Clamp( standIn.WidthCenter * PreviewCalibration.RibbonWidth / 2, 0.02f, 1 ))
                    : (-Vector3.UnitY * size, Vector3.UnitY * size, Vector3.UnitX * size);
                (VertexPositionNormalTangent, VertexColor1Texture4) P( Vector3 at, float u, float v ) { var uv = new Vector2( u, v ) - middle; return Corner( at, Vector3.UnitZ, Vector3.UnitX, Vector4.One, uv, uv, uv, uv ); }
                var corners = standIn.Simple != null ? new[] { P( from, 0.5f, 1 ), P( side, 1, 0.5f ), P( to, 0.5f, 0 ), P( -side, 0, 0.5f ) }
                    : ribbon ? [P( from - side, 0, 0 ), P( from + side, 0, 1 ), P( to + side, 1, 1 ), P( to - side, 1, 0 )] : [P( from - side, 0, 1 ), P( from + side, 1, 1 ), P( to + side, 1, 0 ), P( to - side, 0, 0 )];
                primitive.AddTriangle( corners[0], corners[1], corners[2] );
                primitive.AddTriangle( corners[0], corners[2], corners[3] );
            }
            else if( model == null ) {
                var half = PreviewCalibration.PlaneSize / 2;
                (VertexPositionNormalTangent, VertexColor1Texture4) C( float x, float y ) {
                    var uv = new Vector2( x / 2, -y / 2 );
                    return Corner( new( x * half, y * half, 0 ), Vector3.UnitZ, Vector3.UnitX, Vector4.One, uv, uv, uv, uv );
                }
                primitive.AddTriangle( C( -1, -1 ), C( 1, -1 ), C( 1, 1 ) );
                primitive.AddTriangle( C( -1, -1 ), C( 1, 1 ), C( -1, 1 ) );
            }
            else {
                var corners = model.Vertexes.Vertexes.Select( v => Corner( new( v.Position.X, v.Position.Y, v.Position.Z ), new( v.Normal[0], v.Normal[1], v.Normal[2] ), new( v.Tangent[0], v.Tangent[1], v.Tangent[2] ),
                    new Vector4( v.Color[0], v.Color[1], v.Color[2], v.Color[3] ) / 255f, v.Uv1, v.Uv2, v.Uv3, v.Uv4 ) ).ToList();
                foreach( var t in model.Indexes.Indexes ) if( Math.Max( t.I1, Math.Max( t.I2, t.I3 ) ) < corners.Count ) primitive.AddTriangle( corners[t.I1], corners[t.I2], corners[t.I3] );
            }
            var scene = new SceneBuilder();
            scene.AddRigidMesh( mesh, Matrix4x4.Identity );
            scene.ToGltf2().SaveGLB( path );
        }

        private static string SaveImage( string folder, string file, string texture ) {
            try {
                var local = EffectMod.Resolve( texture );
                var data = local != null ? TextureDataFile.LoadFromLocal( local ) : Dalamud.DataManager.GetFile<TextureDataFile>( texture );
                File.WriteAllBytes( Path.Combine( folder, file ), FrameCapture.EncodePng( data.Header.Width, data.Header.Height, data.ImageData ) );
                return file;
            }
            catch( Exception e ) {
                Dalamud.Error( e, $"Could not write {texture}" );
                return null;
            }
        }
    }
}
