using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Simple meshes that an effect description can name instead of a file: "shape:ring?inner=0.8". Each has two sets of UVs, normals and
    /// tangents, as effects need them. One metre in radius (or half as wide) unless told otherwise, so "scale" reads as metres.
    /// </summary>
    public static class EffectShapes {
        public const string Prefix = "shape:";

        public sealed record Option( string Name, float Value, float Low, float High, string Help );
        public sealed record Shape( string Id, string Help, Option[] Options, Action<Func<string, float>, Builder> Make );

        private static Option Around => new( "sides", 48, 3, 128, "how round it is" );

        public static readonly Shape[] All = [
            new( "plane", "a square standing up, facing +Z; for pictures that face the camera", [new( "width", 1, 0.01f, 100, "half its width" ), new( "height", 1, 0.01f, 100, "half its height" )],
                ( v, b ) => b.Grid( 1, 1, ( x, y ) => (new( ( x * 2 - 1 ) * v( "width" ), ( y * 2 - 1 ) * v( "height" ), 0 ), Vector3.UnitZ, new( x, 1 - y )) ) ),
            new( "ground", "a square lying on the ground, the picture's top ahead of the character; for magic circles and floor light", [new( "width", 1, 0.01f, 100, "half its width" )],
                ( v, b ) => b.Grid( 1, 1, ( x, y ) => (new( ( 1 - x * 2 ) * v( "width" ), 0, ( y * 2 - 1 ) * v( "width" ) ), Vector3.UnitY, new( x, 1 - y )) ) ),
            new( "ring", "a flat ring on the ground; the picture's width runs round it, its top is the outer edge", [new( "inner", 0.8f, 0, 0.99f, "inner radius, the outer one is 1" ), new( "repeat", 1, 1, 32, "times the picture goes round" ), new( "degrees", 360, 5, 360, "less than all the way round: an arc, its middle ahead of the character" ), Around],
                ( v, b ) => b.Grid( ( int )v( "sides" ), 1, ( x, y ) => {
                    var angle = ( x - 0.5f ) * v( "degrees" ) * MathF.PI / 180;
                    var out1 = new Vector3( MathF.Sin( angle ), 0, MathF.Cos( angle ) );
                    return (out1 * float.Lerp( v( "inner" ), 1, y ), Vector3.UnitY, new( x * v( "repeat" ), 1 - y ));
                } ) ),
            new( "tube", "an upright wall in a circle without top or bottom, 1 high; the picture's width runs round it", [new( "top", 1, 0, 10, "radius at the top" ), new( "bottom", 1, 0, 10, "radius at the bottom" ), new( "height", 1, 0.01f, 100, "how high" ), new( "repeat", 1, 1, 32, "times the picture goes round" ), Around],
                ( v, b ) => b.Grid( ( int )v( "sides" ), 4, ( x, y ) => {
                    var angle = x * MathF.Tau;
                    var out1 = new Vector3( MathF.Sin( angle ), 0, MathF.Cos( angle ) );
                    return (out1 * float.Lerp( v( "bottom" ), v( "top" ), y ) + Vector3.UnitY * y * v( "height" ), Vector3.Normalize( out1 * v( "height" ) + Vector3.UnitY * ( v( "bottom" ) - v( "top" ) ) ), new( x * v( "repeat" ), 1 - y ));
                } ) ),
            new( "ball", "a ball round its own middle; the picture is wrapped round it", [new( "sides", 32, 6, 96, "how round it is" )],
                ( v, b ) => b.Grid( ( int )v( "sides" ), Math.Max( 3, ( int )v( "sides" ) / 2 ), ( x, y ) => {
                    float angle = x * MathF.Tau, tilt = ( y - 0.5f ) * MathF.PI;
                    var at = new Vector3( MathF.Sin( angle ) * MathF.Cos( tilt ), MathF.Sin( tilt ), MathF.Cos( angle ) * MathF.Cos( tilt ) );
                    return (at, at, new( x, 1 - y ));
                } ) ),
            new( "beam", "a tube along +Z, 1 long, starting at its own place; the picture's width runs along it", [Around],
                ( v, b ) => b.Grid( 4, ( int )v( "sides" ), ( x, y ) => {
                    var out1 = new Vector3( MathF.Cos( y * MathF.Tau ), MathF.Sin( y * MathF.Tau ), 0 );
                    return (out1 + Vector3.UnitZ * x, out1, new( x, y ));
                } ) ),
            new( "spray", "for emitFrom: points all round a small ball, so that copies fly off in every direction", [new( "radius", 0.1f, 0.001f, 100, "of the ball" ), new( "points", 120, 4, 1000, "places to leave from" )],
                ( v, b ) => b.Scatter( ( int )v( "points" ), i => {
                    float y = 1 - 2 * ( i + 0.5f ) / ( int )v( "points" ), around = MathF.Sqrt( 1 - y * y ), angle = i * 2.399963f;
                    var at = new Vector3( MathF.Cos( angle ) * around, y, MathF.Sin( angle ) * around );
                    return (at * v( "radius" ), at);
                } ) ),
            new( "rise", "for emitFrom: points spread over a round patch of ground, so that copies rise straight up", [new( "radius", 1, 0.001f, 100, "of the patch" ), new( "inner", 0, 0, 0.99f, "part of the radius left empty in the middle" ), new( "points", 160, 4, 1000, "places to leave from" )],
                ( v, b ) => b.Scatter( ( int )v( "points" ), i => {
                    float hole = v( "inner" ) * v( "inner" ), out1 = MathF.Sqrt( hole + ( 1 - hole ) * ( i + 0.5f ) / ( int )v( "points" ) ), angle = i * 2.399963f;
                    return (new Vector3( MathF.Cos( angle ), 0, MathF.Sin( angle ) ) * out1 * v( "radius" ), Vector3.UnitY);
                } ) ),
            new( "fall", "for emitFrom: points spread over a round patch, so that copies fall straight down; place them with carry", [new( "radius", 1, 0.001f, 100, "of the patch" ), new( "points", 160, 4, 1000, "places to leave from" )],
                ( v, b ) => b.Scatter( ( int )v( "points" ), i => {
                    float out1 = MathF.Sqrt( ( i + 0.5f ) / ( int )v( "points" ) ), angle = i * 2.399963f;
                    return (new Vector3( MathF.Cos( angle ), 0, MathF.Sin( angle ) ) * out1 * v( "radius" ), -Vector3.UnitY);
                } ) ),
        ];

        /// <summary>Collects a mesh.</summary>
        public sealed class Builder {
            internal readonly MeshBuilder<VertexPositionNormalTangent, VertexColor1Texture2> Mesh = new( "shape" );
            private readonly PrimitiveBuilder<MaterialBuilder, VertexPositionNormalTangent, VertexColor1Texture2, VertexEmpty> Primitive;

            public Builder() => Primitive = Mesh.UsePrimitive( new MaterialBuilder( "effect" ).WithDoubleSide( true ) );

            private static (VertexPositionNormalTangent, VertexColor1Texture2) Corner( Vector3 at, Vector3 normal, Vector3 along, Vector2 uv ) {
                along -= normal * Vector3.Dot( normal, along );
                if( along.LengthSquared() < 1e-8f ) along = Vector3.Cross( normal, MathF.Abs( normal.Y ) < 0.9f ? Vector3.UnitY : Vector3.UnitX );
                return (new( at, normal, new Vector4( Vector3.Normalize( along ), 1 ) ), new( Vector4.One, uv, uv ));
            }

            /// <param name="at">Place, normal and UV for x and y from 0 to 1.</param>
            public void Grid( int wide, int high, Func<float, float, (Vector3 Place, Vector3 Normal, Vector2 Uv)> at ) {
                (VertexPositionNormalTangent, VertexColor1Texture2) V( int x, int y ) {
                    var (place, normal, uv) = at( x / ( float )wide, y / ( float )high );
                    // The way the picture's width runs
                    var (from, to) = (at( Math.Max( 0, x - 1 ) / ( float )wide, y / ( float )high ), at( Math.Min( wide, x + 1 ) / ( float )wide, y / ( float )high ));
                    return Corner( place, normal, ( to.Place - from.Place ) * ( to.Uv.X >= from.Uv.X ? 1 : -1 ), uv );
                }
                for( var y = 0; y < high; y++ ) for( var x = 0; x < wide; x++ ) {
                    var (a, b, c, d) = (V( x, y ), V( x + 1, y ), V( x + 1, y + 1 ), V( x, y + 1 ));
                    Primitive.AddTriangle( a, b, c );
                    Primitive.AddTriangle( a, c, d );
                }
            }

            /// <summary>Places to leave from, each as a corner of a triangle too small to matter.</summary>
            public void Scatter( int count, Func<int, (Vector3 Place, Vector3 Normal)> at ) {
                for( var i = 0; i < count; i += 3 ) {
                    var corners = Enumerable.Range( i, 3 ).Select( n => at( Math.Min( n, count - 1 ) ) ).Select( p => Corner( p.Place, p.Normal, Vector3.UnitX, Vector2.Zero ) ).ToList();
                    if( count - i < 3 ) corners = [corners[0], Corner( at( i ).Place + new Vector3( 1e-3f, 0, 0 ), at( i ).Normal, Vector3.UnitX, Vector2.Zero ), Corner( at( i ).Place + new Vector3( 0, 0, 1e-3f ), at( i ).Normal, Vector3.UnitX, Vector2.Zero )];
                    Primitive.AddTriangle( corners[0], corners[1], corners[2] );
                }
            }
        }

        /// <summary>"name?a=1&amp;b=2" taken apart.</summary>
        internal static (string Name, Dictionary<string, float> Values) Parse( string text ) {
            var question = text.IndexOf( '?' );
            var values = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
            if( question >= 0 ) foreach( var pair in text[( question + 1 )..].Split( '&', StringSplitOptions.RemoveEmptyEntries ) ) {
                var parts = pair.Split( '=' );
                values[parts[0].Trim()] = parts.Length == 2 && float.TryParse( parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) && float.IsFinite( v ) ? v : throw new ArgumentException( $"{text}: '{pair}' 应写成 名称=数字 / expected name=number" );
            }
            return ((question < 0 ? text : text[..question]).Trim(), values);
        }

        /// <summary>The shape a text names and all its options.</summary>
        internal static (Shape Shape, Dictionary<string, float> Values) Read( string text ) {
            var (name, given) = Parse( text[Prefix.Length..] );
            var shape = All.FirstOrDefault( s => s.Id.Equals( name, StringComparison.OrdinalIgnoreCase ) ) ?? throw new ArgumentException( $"没有这个形状 / no such shape: {name} ({string.Join( ", ", All.Select( s => s.Id ) )})" );
            foreach( var (key, value) in given ) {
                var option = shape.Options.FirstOrDefault( o => o.Name.Equals( key, StringComparison.OrdinalIgnoreCase ) ) ?? throw new ArgumentException( $"{text}: {shape.Id} 没有 {key} / has no {key} ({string.Join( ", ", shape.Options.Select( o => o.Name ) )})" );
                if( value < option.Low || value > option.High ) throw new ArgumentException( $"{text}: {option.Name} {option.Low}..{option.High}" );
            }
            return (shape, shape.Options.ToDictionary( o => o.Name, o => given.GetValueOrDefault( o.Name, o.Value ), StringComparer.OrdinalIgnoreCase ));
        }

        /// <summary>Writes the mesh a text names.</summary>
        public static void Save( string text, string glb ) {
            var (shape, values) = Read( text );
            var builder = new Builder();
            shape.Make( name => values[name], builder );
            var scene = new SceneBuilder();
            scene.AddRigidMesh( builder.Mesh, Matrix4x4.Identity );
            scene.ToGltf2().SaveGLB( glb );
        }
    }
}
