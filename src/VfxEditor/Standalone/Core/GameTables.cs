using System;
using System.Collections.Generic;
using System.Linq;

namespace VfxEditor.Standalone.Core {
    /// <summary>One entry of an .imc table: which materials, attributes, effect and sound a variant has.</summary>
    public readonly record struct ImcEntry( byte Material, byte Decal, ushort Attributes, byte Effect, byte Animation );

    /// <summary>An .imc: a count and a mask of the parts, then for the default and each variant one entry a part.</summary>
    public sealed class ImcTable {
        public readonly int Count;
        private readonly byte[] Data;
        private readonly List<int> Parts;

        public ImcTable( byte[] data ) {
            Data = data;
            Count = BitConverter.ToUInt16( data, 0 );
            var mask = BitConverter.ToUInt16( data, 2 );
            Parts = [.. Enumerable.Range( 0, 16 ).Where( p => ( mask & 1 << p ) != 0 )];
            Count = Math.Min( Count, Parts.Count == 0 ? 0 : ( data.Length - 4 ) / 6 / Parts.Count - 1 );
        }

        public bool Has( int part ) => Parts.Contains( part );
        public IEnumerable<int> All => Parts;

        /// <summary>A variant's entry; one the table does not have shows the default (0).</summary>
        public ImcEntry this[int variant, int part] {
            get {
                if( !Has( part ) || Count < 0 ) return default;
                var at = 4 + ( ( variant > Count ? 0 : variant ) * Parts.Count + Parts.IndexOf( part ) ) * 6;
                return new( Data[at], Data[at + 1], BitConverter.ToUInt16( Data, at + 2 ), Data[at + 4], Data[at + 5] );
            }
        }
    }

    /// <summary>
    /// The game's tables about gear: for which races a set has its own model (.eqdp), the extra skeleton its model needs (.est),
    /// what it hides (.eqp) and how its visor moves (.gmp).
    /// </summary>
    public static class GameTables {
        /// <summary>The playable races as the game numbers them, with their names in Penumbra's settings.</summary>
        public static readonly (string Code, string Race, string Gender)[] Races = [.. new[] { "Midlander", "Highlander", "Elezen", "Miqote", "Roegadyn", "Lalafell", "AuRa", "Hrothgar", "Viera" }
            .SelectMany( ( race, i ) => new[] { ($"c{i * 2 + 1:00}01", race, "Male"), ($"c{i * 2 + 2:00}01", race, "Female") } )];

        /// <summary>Where a race's body animations are; works without the game's data, unlike <see cref="VfxEditor.Select.SelectDataUtils"/>.</summary>
        public static string AnimationPath( string race, string path ) => $"chara/human/{race}/animation/a0001/{path}";

        private static readonly Dictionary<string, byte[]> Known = [];

        private static byte[] Table( string path ) {
            lock( Known ) {
                if( Known.TryGetValue( path, out var data ) ) return data;
                return Known[path] = Dalamud.GameFileExists( path ) ? Dalamud.DataManager.GetFile( path ).Data : null;
            }
        }

        /// <summary>Two bits a slot: it has its own material, it has its own model.</summary>
        public static int Models( string race, bool accessory, int set ) {
            var data = Table( $"chara/xls/charadb/{( accessory ? "accessory" : "equipment" )}deformerparameter/{race}.eqdp" );
            if( data == null ) return 0;
            int size = BitConverter.ToUInt16( data, 2 ), blocks = BitConverter.ToUInt16( data, 4 ), block = set / size;
            if( block >= blocks || BitConverter.ToUInt16( data, 6 + block * 2 ) is var offset && offset == 0xFFFF ) return 0;
            var at = 6 + blocks * 2 + ( offset + set % size ) * 2;
            return at + 2 <= data.Length ? BitConverter.ToUInt16( data, at ) : 0;
        }

        /// <summary>The extra skeleton for a set's head or body piece; 0 for none.</summary>
        public static int Skeleton( bool head, string race, int set ) {
            var data = Table( $"chara/xls/charadb/extra_{( head ? "met" : "top" )}.est" );
            if( data == null ) return 0;
            var count = BitConverter.ToInt32( data, 0 );
            var number = int.Parse( race.AsSpan( 1 ) );
            for( var i = 0; i < count; i++ )
                if( BitConverter.ToUInt16( data, 4 + i * 4 ) == set && BitConverter.ToUInt16( data, 6 + i * 4 ) == number ) return BitConverter.ToUInt16( data, 4 + count * 4 + i * 2 );
            return 0;
        }

        // Blocks of 160 entries; the first number says which blocks there are
        private static ulong Entry( string file, int set, ulong absent ) {
            var data = Table( $"chara/xls/equipmentparameter/{file}" );
            if( data == null || set / 160 >= 64 ) return absent;
            var there = BitConverter.ToUInt64( data, 0 );
            var block = set / 160;
            if( ( there >> block & 1 ) == 0 ) return absent;
            var at = ( System.Numerics.BitOperations.PopCount( there & ( 1ul << block ) - 1 ) * 160 + set % 160 ) * 8;
            return at + 8 <= data.Length ? BitConverter.ToUInt64( data, at ) : absent;
        }

        public static ulong Hides( int set ) => Entry( "equipmentparameter.eqp", set, 0x3fe00070603f00 );
        public static ulong Visor( int set ) => Entry( "gimmickparameter.gmp", set, 0 );

        /// <summary>The part of an .eqp entry about one slot (head, body, hands, legs, feet).</summary>
        public static ulong HidesMask( int part ) => part switch { 0 => 0xFFFFFF0000000000, 1 => 0xFFFF, 2 => 0xFF000000, 3 => 0xFF0000, 4 => 0xFF00000000, _ => 0 };
    }
}
