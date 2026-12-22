using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>What a .mtrl file says, as plain numbers: quick to read for thousands of files, where the editor's own reader builds all its controls.</summary>
    public sealed class MaterialData {
        public string Shader = "";
        public uint Flags;
        /// <summary>Rows of colours: 32, 16 in older files, or none.</summary>
        public int ColourRows;
        public readonly List<(uint Id, uint Value)> Keys = [];
        public readonly List<(uint Id, float[] Values)> Constants = [];
        public readonly List<(uint Id, uint Flags, string Texture)> Samplers = [];
        /// <summary>The colour rows, 32 numbers each (16 in older files).</summary>
        public float[][] Rows = [];

        public static MaterialData Read( byte[] data ) {
            using var r = new BinaryReader( new MemoryStream( data ) );
            var m = new MaterialData();
            r.ReadUInt32(); r.ReadUInt16();
            int tables = r.ReadUInt16(), strings = r.ReadUInt16(), shader = r.ReadUInt16();
            int textures = r.ReadByte(), sets = r.ReadByte() + r.ReadByte(), extra = r.ReadByte();
            var names = new int[textures];
            for( var i = 0; i < textures; i++ ) { names[i] = r.ReadUInt16(); r.ReadUInt16(); }
            r.BaseStream.Position += sets * 4;
            var text = r.ReadBytes( strings );
            string At( int offset ) {
                if( offset >= text.Length ) return "";
                var end = Array.IndexOf( text, ( byte )0, offset );
                return Encoding.UTF8.GetString( text, offset, ( end < 0 ? text.Length : end ) - offset );
            }
            m.Shader = At( shader );
            var marks = r.ReadBytes( extra );
            var table = r.ReadBytes( tables );
            if( marks.Length > 0 && ( marks[0] & 4 ) != 0 ) m.ColourRows = table.Length >= 32 * 64 ? 32 : table.Length >= 16 * 32 ? 16 : 0;
            var width = m.ColourRows == 32 ? 32 : 16;
            m.Rows = [.. Enumerable.Range( 0, m.ColourRows ).Select( row => Enumerable.Range( 0, width ).Select( i => ( float )BitConverter.ToHalf( table, ( row * width + i ) * 2 ) ).ToArray() )];

            int size = r.ReadUInt16(), keys = r.ReadUInt16(), constants = r.ReadUInt16(), samplers = r.ReadUInt16();
            m.Flags = r.ReadUInt32();
            for( var i = 0; i < keys; i++ ) m.Keys.Add( (r.ReadUInt32(), r.ReadUInt32()) );
            var places = new List<(uint Id, int Offset, int Size)>();
            for( var i = 0; i < constants; i++ ) places.Add( (r.ReadUInt32(), r.ReadUInt16(), r.ReadUInt16()) );
            for( var i = 0; i < samplers; i++ ) {
                var (id, flags, texture) = (r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32() & 0xFF);
                m.Samplers.Add( (id, flags, texture < textures ? At( names[texture] ) : "") );
            }
            var values = r.ReadBytes( size );
            foreach( var (id, offset, bytes) in places ) m.Constants.Add( (id, [.. Enumerable.Range( 0, bytes / 4 ).Select( i => BitConverter.ToSingle( values, offset + i * 4 ) )]) );
            return m;
        }

        // Where these are in a row of the newer table
        private const int Emissive = 8, Roughness = 16, Metalness = 18;

        /// <summary>The share of its rows that give off light.</summary>
        public float Glow => Rows.Length == 0 ? 0 : Rows.Count( r => r[Emissive] + r[Emissive + 1] + r[Emissive + 2] > 0.01f ) / ( float )Rows.Length;
        /// <summary>The middle roughness and metalness of its rows, in the newer table.</summary>
        public (float Rough, float Metal)? Surface => ColourRows != 32 ? null : (Middle( Roughness ), Middle( Metalness ));
        private float Middle( int at ) => Rows.Select( r => r[at] ).Order().ElementAt( Rows.Length / 2 );
    }
}
