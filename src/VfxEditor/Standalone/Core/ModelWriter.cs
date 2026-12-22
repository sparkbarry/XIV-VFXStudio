using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Writes a .mdl (version 6, one level of detail) from nothing but its meshes. Laid out after what this editor reads
    /// (MdlFile) and the square of <see cref="ShaderEffect"/>; no other program's code is in it.
    /// </summary>
    public sealed class ModelWriter {
        public const int MaxVertices = ushort.MaxValue, MaxBones = 128, MaxAttributes = 32, MaxMaterials = 10;

        public struct Vertex {
            public Vector3 Position, Normal, Binormal;
            /// <summary>Which way the third axis goes: 1 or -1.</summary>
            public float Handedness;
            public Vector4 Color, Uv; // two sets of coordinates
            /// <summary>Numbers in the mesh's own <see cref="Mesh.Bones"/>, strongest first; the weights add up to 255.</summary>
            public (byte Bone, byte Weight)[] Skin;
        }

        public sealed class Part {
            public string Name = "";
            public List<string> Attributes = [];
            public List<ushort> Indices = [];
        }

        public sealed class Mesh {
            public string Material;
            public List<string> Bones = [];
            public List<Vertex> Vertices = [];
            public List<Part> Parts = [];
            /// <summary>Room for eight bones on each vertex, not four.</summary>
            public bool Wide => Vertices.Any( v => v.Skin.Length > 4 );
        }

        /// <summary>A point other things hold on to: what stays of the model this one is made after.</summary>
        public sealed record BindPoint( uint Id, string Bone, byte[] Place );

        public readonly List<Mesh> Meshes = [];
        public List<BindPoint> BindPoints = [];
        public byte Flags = 4; // the wind does not move it
        public float ClipOut, ShadowClipOut;

        private const int FileHeader = 68, DeclarationSize = 17 * 8, LodSize = 60;

        public byte[] ToBytes() {
            Check();
            var materials = Meshes.Select( m => m.Material ).Distinct().ToList();
            var bones = Meshes.SelectMany( m => m.Bones ).Distinct().ToList();
            var attributes = Meshes.SelectMany( m => m.Parts ).SelectMany( p => p.Attributes ).Distinct().ToList();

            var text = new MemoryStream();
            var places = new Dictionary<string, uint>();
            foreach( var s in attributes.Concat( bones ).Concat( materials ).Concat( BindPoints.Select( b => b.Bone ) ) ) {
                if( !places.TryAdd( s, ( uint )text.Length ) ) continue;
                text.Write( Encoding.UTF8.GetBytes( s + "\0" ) );
            }
            while( text.Length % 4 != 0 ) text.WriteByte( 0 );

            using var stream = new MemoryStream();
            using var w = new BinaryWriter( stream );
            void Shorts( params int[] of ) { foreach( var v in of ) w.Write( checked( ( ushort )v ) ); }

            w.Write( new byte[FileHeader] ); // below, once the sizes are known
            foreach( var mesh in Meshes ) Declaration( w, mesh.Wide );
            Shorts( places.Count, 0 );
            w.Write( ( uint )text.Length );
            w.Write( text.ToArray() );

            var points = Meshes.SelectMany( m => m.Vertices ).Select( v => v.Position ).ToList();
            var radius = points.Max( p => p.Length() );
            Vector3 low = points.Aggregate( Vector3.Min ), high = points.Aggregate( Vector3.Max );
            w.Write( radius );
            Shorts( Meshes.Count, attributes.Count, Meshes.Sum( m => m.Parts.Count ), materials.Count, bones.Count, Meshes.Count, 0, 0, 0 );
            w.Write( ( byte )1 ); // levels of detail
            w.Write( Flags );
            Shorts( BindPoints.Count );
            w.Write( ( byte )0 ); w.Write( ( byte )0 );
            w.Write( ClipOut ); w.Write( ShadowClipOut );
            Shorts( 0, 0 );
            w.Write( 0u );
            Shorts( Meshes.Sum( m => Even( m.Bones.Count ) ), 0, 0 ); // the bone tables' length
            w.Write( new byte[6] );
            foreach( var point in BindPoints ) { w.Write( point.Id ); w.Write( places[point.Bone] ); w.Write( point.Place ); }

            var lods = stream.Position;
            w.Write( new byte[3 * LodSize] ); // below

            uint vertexAt = 0, indexAt = 0, part = 0;
            foreach( var (mesh, number) in Meshes.Select( ( m, i ) => (m, i) ) ) {
                var count = mesh.Parts.Sum( p => p.Indices.Count );
                Shorts( mesh.Vertices.Count, 0 );
                w.Write( ( uint )count );
                Shorts( materials.IndexOf( mesh.Material ), ( int )part, mesh.Parts.Count, number );
                w.Write( indexAt );
                var (first, second) = Strides( mesh.Wide );
                w.Write( vertexAt ); w.Write( vertexAt + ( uint )( first * mesh.Vertices.Count ) ); w.Write( 0u );
                w.Write( [( byte )first, ( byte )second, 0, 2] );
                vertexAt += ( uint )( ( first + second ) * mesh.Vertices.Count );
                indexAt += Aligned( count );
                part += ( uint )mesh.Parts.Count;
            }
            foreach( var a in attributes ) w.Write( places[a] );
            indexAt = 0;
            foreach( var mesh in Meshes ) {
                var at = indexAt;
                foreach( var p in mesh.Parts ) {
                    w.Write( at );
                    w.Write( ( uint )p.Indices.Count );
                    w.Write( p.Attributes.Aggregate( 0u, ( mask, a ) => mask | 1u << attributes.IndexOf( a ) ) );
                    Shorts( 0xFFFF, 0 ); // its own list of bones: none
                    at += ( uint )p.Indices.Count;
                }
                indexAt += Aligned( mesh.Parts.Sum( p => p.Indices.Count ) );
            }
            foreach( var m in materials ) w.Write( places[m] );
            foreach( var b in bones ) w.Write( places[b] );

            // The bone tables: where each starts, in fours of bytes from here, and how many it has; then the bones
            var offset = Meshes.Count;
            foreach( var (mesh, number) in Meshes.Select( ( m, i ) => (m, i) ) ) {
                Shorts( offset - number, mesh.Bones.Count );
                offset += Even( mesh.Bones.Count ) / 2;
            }
            foreach( var mesh in Meshes ) {
                foreach( var b in mesh.Bones ) Shorts( bones.IndexOf( b ) );
                if( mesh.Bones.Count % 2 != 0 ) Shorts( 0 );
            }
            w.Write( 0u ); // the submeshes' bones
            var pad = ( int )( 15 - stream.Position % 16 );
            w.Write( ( byte )pad ); w.Write( new byte[pad] );

            void Box( Vector3 a, Vector3 b ) { foreach( var v in new[] { a, b } ) { w.Write( v.X ); w.Write( v.Y ); w.Write( v.Z ); w.Write( 1f ); } }
            Box( Vector3.Min( low, Vector3.Zero ), Vector3.Max( high, Vector3.Zero ) );
            Box( low, high );
            w.Write( new byte[64] ); // water, fog
            foreach( var bone in bones ) {
                var on = Meshes.SelectMany( m => m.Bones.IndexOf( bone ) is >= 0 and var i ? m.Vertices.Where( v => v.Skin.Any( s => s.Bone == i ) ) : [] ).Select( v => v.Position ).ToList();
                var half = on.Count == 0 ? Vector3.Zero : ( on.Aggregate( Vector3.Max ) - on.Aggregate( Vector3.Min ) ) / 2;
                Box( -half, half );
            }

            var vertices = ( uint )stream.Position;
            foreach( var mesh in Meshes ) Vertices( w, mesh );
            var indices = ( uint )stream.Position;
            foreach( var mesh in Meshes ) {
                foreach( var i in mesh.Parts.SelectMany( p => p.Indices ) ) w.Write( i );
                while( ( stream.Position - indices ) % 16 != 0 ) w.Write( ( byte )0 );
            }
            uint end = ( uint )stream.Position, vertexSize = indices - vertices, indexSize = end - indices;

            stream.Position = lods;
            for( var lod = 0; lod < 3; lod++ ) {
                var used = lod == 0;
                Shorts( used ? 0 : Meshes.Count, used ? Meshes.Count : 0 );
                w.Write( 0f ); w.Write( used ? 100f : 0f );
                Shorts( Meshes.Count, 0, Meshes.Count, 0, 0, 0, Meshes.Count, 0 );
                w.Write( 0u ); w.Write( used ? indices : 0 ); w.Write( 0u ); w.Write( 0u );
                if( used ) foreach( var v in new[] { vertexSize, indexSize, vertices, indices } ) w.Write( v );
                else w.Write( new byte[16] );
            }
            var stack = ( uint )( DeclarationSize * Meshes.Count );
            stream.Position = 0;
            w.Write( Formats.MdlFormat.MdlFile.VERSION_6 );
            w.Write( stack );
            w.Write( vertices - FileHeader - stack );
            Shorts( Meshes.Count, materials.Count );
            foreach( var v in new[] { vertices, 0u, 0u, indices, 0u, 0u, vertexSize, 0u, 0u, indexSize, 0u, 0u } ) w.Write( v );
            w.Write( [1, 0, 0, 0] );
            return stream.ToArray();
        }

        private static int Even( int n ) => n + n % 2;
        private static uint Aligned( int indices ) => ( uint )( indices + 7 ) / 8 * 8; // each mesh's start on 16 bytes
        private static (int First, int Second) Strides( bool wide ) => (wide ? 28 : 20, 36);

        // Stream, offset, type, usage: position, weights, bones; normal, binormal, colour, coordinates
        private static void Declaration( BinaryWriter w, bool wide ) {
            var skin = wide ? 17 : 5;
            (int, int, int, int)[] elements = [(0, 0, 2, 0), (0, 12, skin, 1), (0, wide ? 20 : 16, skin, 2), (1, 0, 2, 3), (1, 12, 8, 6), (1, 16, 8, 7), (1, 20, 3, 4)];
            foreach( var (stream, offset, type, usage) in elements ) w.Write( [( byte )stream, ( byte )offset, ( byte )type, ( byte )usage, 0, 0, 0, 0] );
            for( var i = elements.Length; i < 17; i++ ) w.Write( [255, 0, 0, 0, 0, 0, 0, 0] );
        }

        private static void Vertices( BinaryWriter w, Mesh mesh ) {
            var room = mesh.Wide ? 8 : 4;
            foreach( var v in mesh.Vertices ) {
                w.Write( v.Position.X ); w.Write( v.Position.Y ); w.Write( v.Position.Z );
                for( var i = 0; i < room; i++ ) w.Write( i < v.Skin.Length ? v.Skin[i].Weight : ( byte )0 );
                for( var i = 0; i < room; i++ ) w.Write( i < v.Skin.Length ? v.Skin[i].Bone : ( byte )0 );
            }
            foreach( var v in mesh.Vertices ) {
                w.Write( v.Normal.X ); w.Write( v.Normal.Y ); w.Write( v.Normal.Z );
                Bytes( w, new Vector4( v.Binormal, v.Handedness ) * 0.5f + new Vector4( 0.5f ) );
                Bytes( w, v.Color );
                w.Write( v.Uv.X ); w.Write( v.Uv.Y ); w.Write( v.Uv.Z ); w.Write( v.Uv.W );
            }
        }

        private static void Bytes( BinaryWriter w, Vector4 v ) {
            for( var i = 0; i < 4; i++ ) w.Write( ( byte )Math.Clamp( MathF.Round( v[i] * 255 ), 0, 255 ) );
        }

        // What the format has no room for must have been dealt with before
        private void Check() {
            if( Meshes.Count == 0 || Meshes.Any( m => m.Vertices.Count == 0 || m.Parts.Count == 0 ) ) throw new InvalidDataException( "没有网格¦No meshes" );
            foreach( var mesh in Meshes ) {
                if( mesh.Vertices.Count > MaxVertices ) throw new InvalidDataException( $"{mesh.Material}: {mesh.Vertices.Count} > {MaxVertices} 个顶点¦{mesh.Material}: {mesh.Vertices.Count} > {MaxVertices} vertices" );
                if( mesh.Bones.Count is 0 or > MaxBones ) throw new InvalidDataException( $"{mesh.Material}: {mesh.Bones.Count} 根骨骼，要在 1 到 {MaxBones} 之间¦{mesh.Material}: {mesh.Bones.Count} bones, not 1 to {MaxBones}" );
                if( mesh.Parts.Any( p => p.Indices.Count % 3 != 0 || p.Indices.Any( i => i >= mesh.Vertices.Count ) ) ) throw new InvalidDataException( "三角形指向不存在的顶点¦Triangles without vertices" );
                if( mesh.Vertices.Any( v => v.Skin.Length is 0 or > 8 || v.Skin.Sum( s => s.Weight ) != 255 || v.Skin.Any( s => s.Bone >= mesh.Bones.Count ) ) ) throw new InvalidDataException( "骨骼权重不对¦Bad bone weights" );
            }
            if( Meshes.SelectMany( m => m.Parts ).SelectMany( p => p.Attributes ).Distinct().Count() > MaxAttributes ) throw new InvalidDataException( $"属性超过 {MaxAttributes} 个¦More than {MaxAttributes} attributes" );
        }

        /// <summary>Bind points and drawing settings of a model, for one made in its place.</summary>
        public void After( byte[] mdl ) {
            using var r = new BinaryReader( new MemoryStream( mdl ) );
            r.BaseStream.Position = 4;
            r.BaseStream.Position = FileHeader + r.ReadUInt32(); // past the vertex layouts
            r.ReadUInt32();
            var size = r.ReadUInt32();
            var text = r.ReadBytes( ( int )size );
            string Text( uint at ) => at < size ? Encoding.UTF8.GetString( text, ( int )at, Math.Max( 0, Array.IndexOf( text, ( byte )0, ( int )at ) - ( int )at ) ) : "";
            r.ReadBytes( 4 + 9 * 2 + 1 );
            Flags = r.ReadByte();
            var points = r.ReadUInt16();
            r.ReadBytes( 2 );
            (ClipOut, ShadowClipOut) = (r.ReadSingle(), r.ReadSingle());
            r.ReadBytes( 20 );
            BindPoints = [];
            for( var i = 0; i < points; i++ ) {
                var point = new BindPoint( r.ReadUInt32(), Text( r.ReadUInt32() ), r.ReadBytes( 24 ) );
                if( point.Bone.Length > 0 ) BindPoints.Add( point );
            }
        }
    }
}
