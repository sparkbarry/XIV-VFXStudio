using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone.Preview {
    /// <summary>Which rows of its colour table a material uses at each place of its textures: always a mix of two of them.</summary>
    public sealed class RowMap {
        public readonly int Width, Height, Rows;
        private readonly byte[] First, Second, Mix; // Mix: how much of the second, 0-255
        private readonly double[] Shares;

        private RowMap( int width, int height, int rows, byte[] pixels, bool old ) {
            (Width, Height, Rows) = (width, height, rows);
            (First, Second, Mix, Shares) = (new byte[width * height], new byte[width * height], new byte[width * height], new double[rows]);
            for( var i = 0; i < First.Length; i++ ) {
                (First[i], Second[i], Mix[i]) = old ? OfAlpha( pixels[i * 4 + 3], rows ) : OfId( pixels[i * 4], pixels[i * 4 + 1], rows );
                Shares[First[i]] += 255 - Mix[i];
                Shares[Second[i]] += Mix[i];
            }
            for( var r = 0; r < rows; r++ ) Shares[r] /= 255.0 * First.Length;
        }

        /// <summary>The id texture's red picks a pair of rows (17 a pair); full green is the first of the two (A), none the second (B).</summary>
        private static (byte, byte, byte) OfId( byte red, byte green, int rows ) {
            var pair = Math.Clamp( ( int )MathF.Round( red / 17f ), 0, rows / 2 - 1 );
            return (( byte )( pair * 2 ), ( byte )( pair * 2 + 1 ), ( byte )( 255 - green ));
        }

        /// <summary>Before Dawntrail the normal map's alpha went through the rows from the first to the last, blending from one to the next.</summary>
        private static (byte, byte, byte) OfAlpha( byte alpha, int rows ) {
            var at = alpha / 255f * ( rows - 1 );
            var first = Math.Min( ( int )at, rows - 1 );
            return (( byte )first, ( byte )Math.Min( first + 1, rows - 1 ), ( byte )MathF.Round( ( at - first ) * 255 ));
        }

        public static RowMap FromId( int width, int height, byte[] rgba, int rows ) => new( width, height, rows, rgba, false );
        public static RowMap FromAlpha( int width, int height, byte[] rgba, int rows ) => new( width, height, rows, rgba, true );

        /// <summary>The two rows at a pixel, and how much of the second there is (0-1).</summary>
        public (int First, int Second, float Mix) At( int x, int y ) {
            var i = y * Width + x;
            return (First[i], Second[i], Mix[i] / 255f);
        }

        /// <summary>The row there is most of at texture coordinates, which repeat.</summary>
        public int RowAt( Vector2 uv ) {
            static int Place( float at, int size ) => Math.Clamp( ( int )( ( at - MathF.Floor( at ) ) * size ), 0, size - 1 );
            var (first, second, mix) = At( Place( uv.X, Width ), Place( uv.Y, Height ) );
            return mix > 0.5f ? second : first;
        }

        /// <summary>How much of the texture a row colours (0-1). It counts the parts of the texture no triangle uses, too.</summary>
        public double Share( int row ) => row >= 0 && row < Rows ? Shares[row] : 0;

        /// <summary>How much of a row there is at each pixel (0-255), at most 1024 across.</summary>
        public (int Width, int Height, byte[] Amounts) Amounts( int row ) {
            var step = 1;
            while( Width / step > 1024 || Height / step > 1024 ) step *= 2;
            int w = Math.Max( 1, Width / step ), h = Math.Max( 1, Height / step );
            var amounts = new byte[w * h];
            for( var y = 0; y < h; y++ ) for( var x = 0; x < w; x++ ) {
                var i = y * step * Width + x * step;
                amounts[y * w + x] = ( byte )( ( First[i] == row ? 255 - Mix[i] : 0 ) + ( Second[i] == row ? Mix[i] : 0 ) );
            }
            return (w, h, amounts);
        }

        /// <summary>A row's colour at a pixel, mixed from its two rows.</summary>
        public Vector3 Colour( Vector3[] table, int x, int y ) {
            var (first, second, mix) = At( x, y );
            return Vector3.Lerp( table[first], table[second], mix );
        }
    }

    /// <summary>What the preview marks: a row of a material's colour table, or all of some materials.</summary>
    public sealed record MaterialMark( IReadOnlyList<string> Materials, RowMap Map = null, int Row = -1 );

    /// <summary>The dyes the preview wears, one for each of a piece's two dye slots (0: none).</summary>
    public static class PreviewDyes {
        public static readonly int[] Stains = [0, 0];
        public static bool Any => Stains.Any( s => s > 0 );

        /// <summary>The diffuse colour a dye gives rows with a template, as the colour table keeps it; null when it leaves them alone.</summary>
        public static Func<bool, int, int, Vector3?> Colour = ( old, template, stain ) =>
            ( old ? Plugin.MtrlManager?.StmFileLegacy?.GetDye( template, stain ) : Plugin.MtrlManager?.StmFile?.GetDye( template, stain ) )?.Diffuse;

        /// <summary>The colour table as it is dyed.</summary>
        /// <param name="dyes">Where the dye table begins in the file.</param>
        public static void Apply( byte[] data, int dyes, Vector3[] table ) {
            var old = table.Length == 16;
            for( var r = 0; r < table.Length; r++ ) {
                int template, slot = 0;
                bool diffuse;
                if( old ) {
                    var value = BitConverter.ToUInt16( data, dyes + r * 2 );
                    (diffuse, template) = (( value & 1 ) != 0, value >> 5);
                }
                else {
                    var value = BitConverter.ToUInt32( data, dyes + r * 4 );
                    (diffuse, template, slot) = (( value & 1 ) != 0, ( int )( value >> 16 & 0x7FF ), ( int )( value >> 27 & 3 ));
                }
                if( !diffuse || slot >= Stains.Length || Stains[slot] <= 0 ) continue;
                if( Colour( old, template, Stains[slot] ) is { } colour ) table[r] = colour;
            }
        }
    }

    public static partial class MdlMaterials {
        private static readonly Regex Normal = new( @"_(n|norm)(_[^/]*)?\.tex$", RegexOptions.IgnoreCase );
        private static readonly Dictionary<string, RowMap> Maps = [];

        /// <summary>The texture that picks a material's colour table rows; null when it has none.</summary>
        private static (string Path, bool Old)? RowTexture( List<string> textures, int rows ) =>
            textures.FirstOrDefault( t => t.EndsWith( "_id.tex", StringComparison.OrdinalIgnoreCase ) ) is { } id ? (id, false)
            : rows == 16 && textures.FirstOrDefault( t => Normal.IsMatch( t ) && Exists( t ) ) is { } normal ? (normal, true) : null;

        /// <summary>Which rows a material uses where, or null when it does not say: no colour table, or neither an id texture nor an old normal map.</summary>
        public static RowMap RowsOf( byte[] data ) {
            try { return TableOf( data ) is { } table && RowTexture( Textures( data ), table.Length ) is { } from ? RowsOf( from.Path, from.Old, table.Length ) : null; }
            catch( Exception e ) { Dalamud.Error( e, "Could not read which colour rows a material uses" ); return null; }
        }

        private static RowMap RowsOf( string path, bool old, int rows ) {
            var key = $"{Stamp( path )}|{old}|{rows}";
            if( Maps.TryGetValue( key, out var known ) ) return known;
            if( Maps.Count >= 8 ) Maps.Clear(); // up to 12 MB each
            RowMap map = null;
            if( Load( path ) is { } texture && !( old && WithoutAlpha( texture ) ) )
                map = old ? RowMap.FromAlpha( texture.Header.Width, texture.Header.Height, texture.ImageData, rows ) : RowMap.FromId( texture.Header.Width, texture.Header.Height, texture.ImageData, rows );
            return Maps[key] = map;
        }

        private static bool WithoutAlpha( Formats.TextureFormat.TextureDataFile texture ) => texture.Header.Format == Formats.TextureFormat.TextureFormat.BC5;

        /// <summary>A game path and the file standing in for it, for telling when either changed.</summary>
        private static string Stamp( string path ) =>
            path != null && ( Core.EffectMod.Resolve( path ) ?? Core.GameOverlay.Resolve( path ) ) is { } local && File.Exists( local ) ? $"{path}:{local}:{new FileInfo( local ).Length}:{File.GetLastWriteTimeUtc( local ).Ticks}" : path;

        /// <summary>The colour table with the preview's dyes on it.</summary>
        private static Vector3[] DyedTable( byte[] data ) {
            var table = TableOf( data );
            if( table == null || !PreviewDyes.Any ) return table;
            using var reader = new BinaryReader( new MemoryStream( data ) );
            reader.BaseStream.Position = 6;
            int dataSetSize = reader.ReadUInt16(), stringsSize = reader.ReadUInt16();
            reader.ReadUInt16();
            int entries = reader.ReadByte() + reader.ReadByte() + reader.ReadByte(), additional = reader.ReadByte();
            var after = 16 + entries * 4 + stringsSize;
            var (colours, dyes) = table.Length == 32 ? (32 * 64, 32 * 4) : (16 * 32, 16 * 2);
            if( additional > 0 && ( data[after] & 0x8 ) != 0 && dataSetSize >= colours + dyes ) PreviewDyes.Apply( data, after + additional + colours, table );
            return table;
        }

        /// <summary>Which of a model's materials are the one at a path: those of its name, else the variants (_b, _c …) that borrow it.</summary>
        public static List<string> Named( IEnumerable<string> materials, string path ) {
            var name = Path.GetFileName( ( path ?? "" ).Replace( '\\', '/' ) );
            var all = materials.Where( m => !string.IsNullOrEmpty( m ) ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
            bool Is( string material, string wanted ) => Path.GetFileName( material ).Equals( wanted, StringComparison.OrdinalIgnoreCase );
            var same = all.Where( m => Is( m, name ) ).ToList();
            return same.Count > 0 || !name.EndsWith( "_a.mtrl", StringComparison.OrdinalIgnoreCase ) ? same
                : [.. all.Where( m => Regex.IsMatch( m, @"_[b-z]\.mtrl$", RegexOptions.IgnoreCase ) && Is( m[..^6] + "a.mtrl", name ) )];
        }

        /// <summary>Where a model's material is found, and what is in it; null when it is nowhere.</summary>
        public static (string Path, byte[] Data)? Find( string material, string model ) {
            if( string.IsNullOrEmpty( material ) ) return null;
            foreach( var path in Candidates( material, model ) ) if( Read( path ) is { } data ) return (path, data);
            return null;
        }

        /// <summary>
        /// Skin and eyes in the colours chosen for the preview. Skin takes its colour where its normal map is blue, eyes theirs where
        /// their mask is. Null when no colour is chosen, or for other materials.
        /// </summary>
        private static string Tinted( byte[] data, List<string> textures ) {
            var (colour, by) = Shader( data ).ToLowerInvariant() switch {
                "skin.shpk" => (CharacterLook.Skin, Normal),
                "iris.shpk" => (CharacterLook.Eyes, new Regex( @"_(m|mask|s)\.tex$", RegexOptions.IgnoreCase )),
                _ => default,
            };
            if( colour is not { } tint || Colour( textures ) is not { } basePath || textures.FirstOrDefault( t => by.IsMatch( t ) && Exists( t ) ) is not { } amountPath ) return null;
            var (made, local) = Baked( $"tint1|{Stamp( basePath )}|{Stamp( amountPath )}|{tint.X:0.0000}|{tint.Y:0.0000}|{tint.Z:0.0000}" );
            if( !File.Exists( local ) ) {
                if( Load( basePath ) is not { } picture || Load( amountPath ) is not { } amount ) return null;
                var step = 1;
                while( picture.Header.Width / step > 1024 || picture.Header.Height / step > 1024 ) step *= 2;
                int width = picture.Header.Width, w = width / step, h = picture.Header.Height / step, aw = amount.Header.Width, ah = amount.Header.Height;
                var (pixels, amounts, bgra) = (picture.ImageData, amount.ImageData, new byte[w * h * 4]);
                for( var y = 0; y < h; y++ ) for( var x = 0; x < w; x++ ) {
                    var (from, to) = (( y * step * width + x * step ) * 4, ( y * w + x ) * 4);
                    var much = amounts[( y * ah / h * aw + x * aw / w ) * 4 + 2] / 255f;
                    var by3 = Vector3.Lerp( Vector3.One, tint * tint, much );
                    (bgra[to], bgra[to + 1], bgra[to + 2], bgra[to + 3]) = (Gamma( Linear( pixels[from + 2] ) * by3.Z ), Gamma( Linear( pixels[from + 1] ) * by3.Y ), Gamma( Linear( pixels[from] ) * by3.X ), pixels[from + 3]);
                }
                WriteBaked( local, w, h, bgra );
            }
            Core.GameOverlay.AddMade( made, local );
            return made;
        }

        private static (string GamePath, string Local) Baked( string key ) => Baked( System.Text.Encoding.UTF8.GetBytes( key ) );
        private static (string GamePath, string Local) Baked( byte[] key ) {
            var hash = Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( key ) )[..20];
            return ($"vfxstudio/baked/{hash}.tex", Path.Combine( Core.StudioPaths.BakedCacheDir, hash + ".tex" ));
        }

        private static void WriteBaked( string local, int width, int height, byte[] bgra ) {
            Directory.CreateDirectory( Path.GetDirectoryName( local )! );
            File.WriteAllBytes( local, PlainTex( width, height, bgra ) );
        }
    }
}
