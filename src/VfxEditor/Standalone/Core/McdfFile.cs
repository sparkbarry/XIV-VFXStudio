using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A Mare character data file (.mcdf): a character's look (Glamourer's design), and every modded file it wore with the
    /// game paths it stood for. The whole file is lz4net's chunked stream; inside are "MCDF", a version, a JSON header,
    /// then each file's bytes one after the other in the header's order.
    /// </summary>
    public sealed class McdfFile {
        public sealed record Entry( string[] GamePaths, long Length, string Hash );

        public string Description = "";
        public string GlamourerData = "";
        public string CustomizePlusData = "";
        public readonly List<Entry> Files = [];
        /// <summary>Game paths that stand for another game path (Penumbra file swaps).</summary>
        public readonly List<(string[] GamePaths, string Swap)> Swaps = [];
        /// <summary>Where each game path's file was written by <see cref="Extract"/>.</summary>
        public readonly Dictionary<string, string> Extracted = new( StringComparer.OrdinalIgnoreCase );

        /// <summary>Reads the header, and with <paramref name="folder"/> writes every file there (named by hash), once.</summary>
        public static McdfFile Open( string path, string folder = null ) {
            using var file = File.OpenRead( path );
            using var stream = new Lz4LegacyStream( file );
            using var reader = new BinaryReader( stream );
            if( Encoding.ASCII.GetString( reader.ReadBytes( 4 ) ) != "MCDF" ) throw new InvalidDataException( "不是 MCDF 文件 / not an MCDF file" );
            var version = reader.ReadByte();
            if( version != 1 ) throw new InvalidDataException( $"不认识的 MCDF 版本 / unknown MCDF version {version}" );
            var length = reader.ReadInt32();
            var json = JObject.Parse( Encoding.UTF8.GetString( reader.ReadBytes( length ) ) );
            var result = new McdfFile {
                Description = json["Description"]?.ToString() ?? "",
                GlamourerData = json["GlamourerData"]?.ToString() ?? "",
                CustomizePlusData = json["CustomizePlusData"]?.ToString() ?? "",
            };
            foreach( var f in json["Files"] as JArray ?? [] )
                result.Files.Add( new( [.. ( f["GamePaths"] as JArray ?? [] ).Select( p => p.ToString().Replace( '\\', '/' ).ToLowerInvariant() )], f["Length"]?.Value<long>() ?? 0, f["Hash"]?.ToString() ?? "" ) );
            foreach( var s in json["FileSwaps"] as JArray ?? [] )
                result.Swaps.Add( ([.. ( s["GamePaths"] as JArray ?? [] ).Select( p => p.ToString().Replace( '\\', '/' ).ToLowerInvariant() )], s["FileSwapPath"]?.ToString().Replace( '\\', '/' ).ToLowerInvariant() ?? "") );
            if( folder == null ) return result;

            Directory.CreateDirectory( folder );
            var buffer = new byte[1 << 16];
            foreach( var entry in result.Files ) {
                if( entry.Length < 0 ) throw new InvalidDataException( "MCDF 文件损坏 / bad MCDF file" );
                var target = Path.Combine( folder, FileName( entry ) );
                var done = File.Exists( target ) && new FileInfo( target ).Length == entry.Length;
                using( var output = done ? null : File.Create( target ) ) {
                    for( var left = entry.Length; left > 0; ) {
                        var read = stream.Read( buffer, 0, ( int )Math.Min( buffer.Length, left ) );
                        if( read <= 0 ) throw new EndOfStreamException( $"MCDF 文件不完整 / the MCDF file ends early ({entry.GamePaths.FirstOrDefault()})" );
                        output?.Write( buffer, 0, read );
                        left -= read;
                    }
                }
                foreach( var gamePath in entry.GamePaths ) result.Extracted[gamePath] = target;
            }
            return result;
        }

        /// <summary>
        /// The name an entry is written under. Hash and extension come from the file, which strangers share: only plain letters and
        /// digits are used as they are, so nothing in them can lead out of the folder.
        /// </summary>
        private static string FileName( Entry entry ) {
            static bool Plain( string text, int most ) => text.Length > 0 && text.Length <= most && text.All( char.IsAsciiLetterOrDigit );
            var ext = entry.GamePaths.Select( Path.GetExtension ).FirstOrDefault( e => !string.IsNullOrEmpty( e ) ) ?? "";
            var name = entry.Hash.Length == 0 ? Guid.NewGuid().ToString( "N" )
                : Plain( entry.Hash, 128 ) ? entry.Hash : Convert.ToHexString( System.Security.Cryptography.SHA256.HashData( Encoding.UTF8.GetBytes( entry.Hash ) ) );
            return name + ( ext.Length > 1 && Plain( ext[1..], 8 ) ? ext : ".bin" );
        }

        // ===== The look =====

        public sealed record Look( int Race, int Clan, int Gender, int Face, int Hair, int Tail, Dictionary<string, (uint Item, int Set, int Variant)> Gear, uint MainHand ) {
            public int HairColour, Highlight, FeatureColour, Features, SkinColour, EyeColour;
            public bool Highlighted;
        }

        /// <summary>Glamourer's design as JSON.</summary>
        public JObject Design() {
            if( GlamourerData.Length == 0 ) return null;
            var bytes = Convert.FromBase64String( GlamourerData );
            JObject design;
            try {
                using var gzip = new GZipStream( new MemoryStream( bytes, 1, bytes.Length - 1 ), CompressionMode.Decompress );
                using var text = new StreamReader( gzip, Encoding.UTF8 );
                design = JObject.Parse( text.ReadToEnd() );
            }
            catch( Exception ) {
                using var gzip = new GZipStream( new MemoryStream( bytes ), CompressionMode.Decompress );
                using var text = new StreamReader( gzip, Encoding.UTF8 );
                design = JObject.Parse( text.ReadToEnd() );
            }
            return design;
        }

        public Look ReadLook() {
            if( Design() is not { } design ) return null;
            int Customize( string name ) => design["Customize"]?[name]?["Value"]?.Value<int>() ?? 0;
            var gear = new Dictionary<string, (uint, int, int)>();
            foreach( var slot in new[] { "Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RFinger", "LFinger" } ) {
                if( design["Equipment"]?[slot] is not JObject item ) continue;
                var id = item["ItemId"]?.Value<ulong>() ?? 0;
                // Glamourer keeps worn-but-not-an-item models as a big number: set | variant << 16 | 1 << 48 (approximately)
                if( id is >= uint.MaxValue - 512 and <= uint.MaxValue ) continue; // Glamourer's "nothing" items
                if( id > uint.MaxValue ) gear[slot] = (0, ( int )( id & 0xFFFF ), ( int )( id >> 16 & 0xFF ));
                else if( id != 0 ) gear[slot] = (( uint )id, 0, 0);
            }
            return new Look( Customize( "Race" ), Customize( "Clan" ), Customize( "Gender" ), Customize( "Face" ), Customize( "Hairstyle" ), Customize( "TailShape" ), gear,
                design["Equipment"]?["MainHand"]?["ItemId"]?.Value<uint>() ?? 0 ) {
                HairColour = Customize( "HairColor" ), Highlight = Customize( "HighlightsColor" ), Highlighted = Customize( "Highlights" ) != 0, FeatureColour = Customize( "TattooColor" ),
                SkinColour = Customize( "SkinColor" ), EyeColour = Customize( "EyeColorRight" ),
                Features = Enumerable.Range( 0, 7 ).Sum( i => Customize( $"FacialFeature{i + 1}" ) != 0 ? 1 << i : 0 ),
            };
        }

        /// <summary>The model code (c0101 …) of a race, clan and gender as the game numbers them.</summary>
        public static string RaceCode( int race, int clan, int gender ) {
            var number = race switch {
                1 => clan == 2 ? 3 : 1, // Hyur: Midlander, Highlander
                2 => 5, 3 => 11, 4 => 7, 5 => 9, 6 => 13, 7 => 15, 8 => 17,
                _ => 1,
            };
            return $"c{( number + ( gender == 1 ? 1 : 0 ) ):00}01";
        }

        // ===== lz4net's chunked stream =====

        /// <summary>
        /// Reads lz4net's LZ4Stream: chunks of [flags varint][length varint][compressed length varint if compressed][data],
        /// flag 1 meaning the data is an LZ4 block.
        /// </summary>
        private sealed class Lz4LegacyStream( Stream inner ) : Stream {
            private byte[] chunk = [];
            private int at, size;

            private ulong Varint() {
                ulong value = 0;
                for( var shift = 0; ; shift += 7 ) {
                    var b = inner.ReadByte();
                    if( b < 0 ) throw new EndOfStreamException();
                    value |= ( ulong )( b & 0x7F ) << shift;
                    if( ( b & 0x80 ) == 0 ) return value;
                }
            }

            private bool Next() {
                if( inner.Position >= inner.Length ) return false;
                var flags = Varint();
                var length = ( int )Varint();
                var compressed = ( flags & 1 ) != 0;
                var stored = compressed ? ( int )Varint() : length;
                var data = new byte[stored];
                inner.ReadExactly( data );
                if( chunk.Length < length ) chunk = new byte[length];
                if( compressed ) Decode( data, chunk, length );
                else Buffer.BlockCopy( data, 0, chunk, 0, length );
                (at, size) = (0, length);
                return true;
            }

            /// <summary>An LZ4 block: tokens of literals then a match back into what is written.</summary>
            private static void Decode( byte[] source, byte[] target, int length ) {
                int s = 0, t = 0;
                while( s < source.Length ) {
                    var token = source[s++];
                    var literals = token >> 4;
                    if( literals == 15 ) { int b; do { b = source[s++]; literals += b; } while( b == 255 ); }
                    Buffer.BlockCopy( source, s, target, t, literals );
                    s += literals; t += literals;
                    if( s >= source.Length || t >= length ) break;
                    var offset = source[s] | source[s + 1] << 8;
                    s += 2;
                    var match = ( token & 15 ) + 4;
                    if( ( token & 15 ) == 15 ) { int b; do { b = source[s++]; match += b; } while( b == 255 ); }
                    for( var i = 0; i < match; i++, t++ ) target[t] = target[t - offset];
                }
                if( t != length ) throw new InvalidDataException( "LZ4 数据损坏 / bad LZ4 data" );
            }

            public override int Read( byte[] buffer, int offset, int count ) {
                if( at >= size && !Next() ) return 0;
                var n = Math.Min( count, size - at );
                Buffer.BlockCopy( chunk, at, buffer, offset, n );
                at += n;
                return n;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek( long offset, SeekOrigin origin ) => throw new NotSupportedException();
            public override void SetLength( long value ) => throw new NotSupportedException();
            public override void Write( byte[] buffer, int offset, int count ) => throw new NotSupportedException();
        }
    }
}
