using Lumina.Data.Files;
using OtterTex;
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using VfxEditor.Formats.TextureFormat;

namespace VfxEditor.Standalone.Core {
    /// <summary>Turns pictures into the game's .tex and back: in the format of the texture they stand in for, with smaller copies for far away.</summary>
    public static class TexImport {
        public const string Patterns = "*.png;*.dds;*.tex;*.atex;*.tga;*.bmp;*.jpg;*.jpeg;*.tif;*.tiff";
        public static bool Is( string path ) => Patterns.Split( ';' ).Contains( "*" + Path.GetExtension( path ).ToLowerInvariant() );
        public static bool IsGame( string path ) => Path.GetExtension( path ).ToLowerInvariant() is ".tex" or ".atex";

        private static ScratchImage Load( string file ) => Load( file, File.ReadAllBytes( file ) );
        private static ScratchImage Load( string file, byte[] data ) {
            var extension = Path.GetExtension( file ).ToLowerInvariant();
            try {
                return extension switch {
                    ".tex" or ".atex" => TexFileParser.Parse( new MemoryStream( data ) ),
                    ".dds" => ScratchImage.LoadDDS( data, DDSParseFlags.None ),
                    ".tga" => ScratchImage.LoadTGA( data, TGAParseFlags.None ),
                    // The numbers in the file as they are: the game's textures say nothing of colour spaces
                    _ => ScratchImage.LoadWIC( data, WICParseFlags.IgnoreSRGB ),
                };
            }
            catch( Exception e ) { throw new ArgumentException( $"读不了 {Path.GetFileName( file )}：不是能用的图片¦{Path.GetFileName( file )} is not a usable picture", e ); }
        }

        /// <summary>The file as a .tex. A .tex, and a .dds the game can read, keep their format; other pictures take that of <paramref name="like"/>, the texture they replace.</summary>
        public static byte[] Convert( string file, string gamePath, byte[] like ) {
            using var image = Load( file );
            if( IsGame( file ) ) return File.ReadAllBytes( file );
            var meta = image.Meta;
            if( meta.Dimension != TexDimension.Tex2D || meta.ArraySize > 1 ) throw new ArgumentException( $"{Path.GetFileName( file )} 不是一张平面图片¦{Path.GetFileName( file )} is not one flat picture" );
            if( Path.GetExtension( file ).Equals( ".dds", StringComparison.OrdinalIgnoreCase ) && meta.Format.IsCompressed() && meta.Format.ToTexFormat() != TexFile.TextureFormat.Unknown ) return Write( image );

            var format = FormatOf( like ) ?? ( gamePath.EndsWith( "_id.tex" ) || gamePath.StartsWith( "ui/" ) ? DXGIFormat.B8G8R8A8UNorm : DXGIFormat.BC7UNorm );
            // What cannot be written that way: kept whole
            if( format is not ( DXGIFormat.BC1UNorm or DXGIFormat.BC3UNorm or DXGIFormat.BC4UNorm or DXGIFormat.BC5UNorm or DXGIFormat.BC7UNorm ) || meta.Width % 4 != 0 || meta.Height % 4 != 0 ) format = DXGIFormat.B8G8R8A8UNorm;
            Check( image.GetRGBA( out var plain ), file );
            using var rgba = plain;
            // No room for see-through parts; and one made larger is made for its detail, which that would blur
            if( format == DXGIFormat.BC1UNorm && ( meta.Width * meta.Height > BitConverter.ToUInt16( like, 8 ) * BitConverter.ToUInt16( like, 10 ) || !Opaque( rgba ) ) ) format = DXGIFormat.BC7UNorm;
            var levels = gamePath.StartsWith( "ui/" ) ? 1 : Math.Min( 13, 1 + BitOperations.Log2( ( uint )Math.Max( meta.Width, meta.Height ) ) );
            // First picture only, however many the file had; alpha means other things than opacity here, so it is made smaller by itself
            Check( ScratchImage.FromRGBA( rgba.Images[0].Span[..( meta.Width * meta.Height * 4 )], meta.Width, meta.Height, out var flat ), file );
            using var first = flat;
            var full = first;
            if( levels > 1 ) Check( first.GenerateMipMaps( out full, levels, FilterFlags.SeparateAlpha ), file );
            using var all = full;
            if( format == DXGIFormat.B8G8R8A8UNorm ) Check( all.Convert( out plain, format, 0.5f, FilterFlags.Default ), file );
            else Check( all.Compress( out plain, format, CompressFlags.BC7Quick | CompressFlags.Parallel, 0.5f ), file );
            using var done = plain;
            return Write( done );
        }

        private static void Check( ErrorCode code, string file ) {
            if( code != ErrorCode.Ok ) throw new ArgumentException( $"{Path.GetFileName( file )} 转换失败（{code}）¦{Path.GetFileName( file )} could not be converted ({code})" );
        }

        private static bool Opaque( ScratchImage rgba ) {
            var pixels = rgba.Images[0].Span;
            for( var i = 3; i < pixels.Length; i += 4 ) if( pixels[i] != 255 ) return false;
            return true;
        }

        private static unsafe byte[] Write( ScratchImage image ) {
            var header = image.ToTexHeader();
            for( var i = 0; i < 3; i++ ) header.LodOffset[i] = ( uint )Math.Min( i, header.MipCount - 1 );
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter( stream );
            header.Write( writer );
            writer.Write( image.Pixels );
            return stream.ToArray();
        }

        private static DXGIFormat? FormatOf( byte[] tex ) => tex is { Length: >= 80 } ? ( ( TexFile.TextureFormat )BitConverter.ToUInt32( tex, 4 ) ).ToDXGI() is var f and not DXGIFormat.Unknown ? f : null : null;

        /// <summary>"1024×1024 BC7", or "" for something else.</summary>
        public static string About( byte[] tex ) => tex is { Length: >= 80 } ? $"{BitConverter.ToUInt16( tex, 8 )}×{BitConverter.ToUInt16( tex, 10 )} {FormatOf( tex )?.ToString().Replace( "UNorm", "" ).Replace( "B8G8R8A8", "RGBA" )}" : "";

        /// <summary>The picture in a .tex, no larger than asked if it has a smaller copy.</summary>
        public static (int Width, int Height, byte[] Rgba) Picture( byte[] tex, int most = int.MaxValue ) {
            using var image = TexFileParser.Parse( new MemoryStream( tex ) );
            Check( image.GetRGBA( out var plain ), "tex" );
            using var rgba = plain;
            var level = 0;
            while( level + 1 < rgba.Meta.MipLevels && Math.Max( rgba.Meta.Width >> level, rgba.Meta.Height >> level ) > most ) level++;
            var one = rgba.GetImage( level, 0, 0 );
            return (one.Width, one.Height, one.Span[..( one.Width * one.Height * 4 )].ToArray());
        }

        /// <summary>A picture of any kind it can read, made smaller by leaving pixels out: enough to tell which it is.</summary>
        public static (int Width, int Height, byte[] Rgba) Glance( string name, byte[] data, int most ) {
            using var image = Load( name, data );
            Check( image.GetRGBA( out var plain ), name );
            using var rgba = plain;
            var one = rgba.GetImage( 0, 0, 0 );
            var step = Math.Max( 1, ( Math.Max( one.Width, one.Height ) + most - 1 ) / most );
            int wide = Math.Max( 1, one.Width / step ), high = Math.Max( 1, one.Height / step );
            var small = new byte[wide * high * 4];
            for( var y = 0; y < high; y++ ) for( var x = 0; x < wide; x++ ) one.Span.Slice( ( y * step * one.Width + x * step ) * 4, 4 ).CopyTo( small.AsSpan( ( y * wide + x ) * 4 ) );
            return (wide, high, small);
        }

        public static void SavePng( string gamePath, byte[] tex, string to ) => TextureDataFile.LoadFromLocal( SkillReplace.Store( gamePath, tex ) ).SaveAsPng( to );

        /// <summary>Whether a picture shows exactly what the texture has, as one that was taken out and not touched does.</summary>
        public static bool Same( string file, byte[] tex ) {
            if( tex == null ) return false;
            if( IsGame( file ) ) return File.ReadAllBytes( file ).AsSpan().SequenceEqual( tex );
            using var image = Load( file );
            if( image.Meta.Width != BitConverter.ToUInt16( tex, 8 ) || image.Meta.Height != BitConverter.ToUInt16( tex, 10 ) || image.GetRGBA( out var plain ) != ErrorCode.Ok ) return false;
            using var rgba = plain;
            var there = Picture( tex ).Rgba;
            return rgba.Images[0].Span[..there.Length].SequenceEqual( there );
        }
    }
}
