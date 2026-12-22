using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Finds the colour texture of a model's material: where the .mtrl is (a model names character materials by file name
    /// only), and which of its textures holds the colour.
    /// </summary>
    public static partial class MdlMaterials {
        private static readonly Dictionary<string, string> Known = new( StringComparer.OrdinalIgnoreCase );
        private static readonly Regex Name = new( @"^mt_([cdmw])(\d{4})([abefhtwzd])(\d{4})", RegexOptions.IgnoreCase );
        /// <summary>Live bytes of a .mtrl currently open in the material editor, so edits show immediately on 3D models.</summary>
        public static Func<string, byte[]> OpenMtrl;

        /// <summary>Infers the matching .mdl game path for a character/equipment/weapon .mtrl path, or null when none exists.</summary>
        public static string ModelForMaterial( string mtrlPath ) {
            if( string.IsNullOrEmpty( mtrlPath ) ) return null;
            var norm = mtrlPath.Replace( '\\', '/' ).TrimStart( '/' );
            var file = Path.GetFileName( norm );
            if( !file.EndsWith( ".mtrl", StringComparison.OrdinalIgnoreCase ) ) return null;
            var stem = file.StartsWith( "mt_", StringComparison.OrdinalIgnoreCase ) ? file[3..^5] : file[..^5];
            // Strip material variant suffix (_a, _b, _c, ...)
            var noVar = Regex.Replace( stem, @"_[a-z]$", "", RegexOptions.IgnoreCase );
            var candidates = new List<string>();
            var matIdx = norm.IndexOf( "/material/", StringComparison.OrdinalIgnoreCase );
            if( matIdx > 0 ) {
                var root = norm[..matIdx];
                candidates.Add( $"{root}/model/{noVar}.mdl" );
                var noPart = Regex.Replace( noVar, @"_[a-z]{3}$", "", RegexOptions.IgnoreCase );
                if( noPart != noVar ) candidates.Add( $"{root}/model/{noPart}.mdl" );
            }
            var m = Name.Match( file );
            if( m.Success ) {
                var (kind, id, part, number) = (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value, m.Groups[3].Value.ToLowerInvariant(), m.Groups[4].Value);
                if( kind == "c" && part == "e" ) candidates.Add( $"chara/equipment/e{number}/model/{noVar}.mdl" );
                else if( kind == "c" && part == "a" ) candidates.Add( $"chara/accessory/a{number}/model/{noVar}.mdl" );
                else if( kind == "w" ) candidates.Add( $"chara/weapon/w{id}/obj/body/b{number}/model/{noVar}.mdl" );
            }
            foreach( var c in candidates.Distinct( StringComparer.OrdinalIgnoreCase ) ) {
                if( Core.EffectMod.Resolve( c ) != null || Core.GameOverlay.Resolve( c ) != null || Dalamud.GameFileExists( c ) ) return c;
            }
            return null;
        }

        /// <summary>The colour texture's game path, or null.</summary>
        /// <param name="material">As the model names it.</param>
        /// <param name="model">Where the model came from: a file on disk or a game path.</param>
        public static string Texture( string material, string model ) {
            if( string.IsNullOrEmpty( material ) ) return null;
            var key = material + "|" + Path.GetDirectoryName( model );
            if( Known.TryGetValue( key, out var known ) ) return known;
            string found = null;
            try {
                foreach( var path in Candidates( material, model ) ) {
                    if( Read( path ) is not { } data ) continue;
                    var textures = Textures( data );
                    if( Opacity( data ).Veil && OwnPackage( data ) != null ) { found = "shader:" + path; break; }
                    if( Special( data, textures ) is { } paint ) { found = paint; break; }
                    if( Tinted( data, textures ) is { } tinted ) { found = tinted; break; }
                    // Dawntrail materials colour their texture (or nothing) by the table rows the id texture picks
                    found = BakeFromTable( data, textures, Colour( textures ) ) ?? Colour( textures ) ?? Flat( data );
                    found = Sheer( data, textures, found ) ?? found;
                    break;
                }
            }
            catch( Exception e ) { Dalamud.Error( e, $"Could not read material {material}" ); }
            return Known[key] = found;
        }

        /// <summary>
        /// Where a material may be. A model often names a variant of it (_b, _e) that only the game's variant table points elsewhere
        /// for; the first one (_a) has the textures.
        /// </summary>
        private static List<string> Candidates( string material, string model ) {
            var places = Places( material, model ).ToList();
            if( Regex.IsMatch( material, @"_[b-z]\.mtrl$", RegexOptions.IgnoreCase ) ) places.AddRange( Places( material[..^6] + "a.mtrl", model ) );
            return places;
        }

        /// <summary>For looking into a material: where it was found, its shader and its textures.</summary>
        public static string Describe( string material, string model ) {
            var places = Places( material, model ).ToList();
            foreach( var path in places ) if( Read( path ) is { } data ) return $"{path} [{Shader( data )}] {string.Join( " ", Textures( data ).Select( t => t + ( Load( t ) == null ? "(!)" : "" ) ) )}";
            return "not found: " + string.Join( " ", places );
        }

        /// <summary>Materials whose picture is only a shape, or that lie over another: hair, brows, beards and marks, shadows, glass.</summary>
        private static string Special( byte[] data, List<string> textures ) {
            var shape = textures.FirstOrDefault( t => Regex.IsMatch( t, @"_(n|norm)(_[^/]*)?\.tex$", RegexOptions.IgnoreCase ) && Exists( t ) );
            return Shader( data ).ToLowerInvariant() switch {
                "hair.shpk" when shape != null => "hair:" + shape,
                "charactertattoo.shpk" => shape != null ? "tattoo:" + shape : PartPaint.None,
                "characterocclusion.shpk" => textures.FirstOrDefault( Exists ) is { } shadow ? "shade:" + shadow : PartPaint.None,
                "characterreflection.shpk" => PartPaint.None, // only a gleam on the eye
                "characterglass.shpk" => "glass:" + ( BakeFromTable( data, textures, Colour( textures ) ) ?? Colour( textures ) ?? Flat( data ) ?? "#ffffff" ),
                _ => null,
            };
        }

        /// <summary>
        /// Gear keeps how solid it is in its normal map's blue. When some of it is see-through: the colour with that as its alpha,
        /// as "veil:" (the material blends, like gauze) or "cut:" (it only has holes, like lace). Null when all of it is solid.
        /// </summary>
        private static string Sheer( byte[] data, List<string> textures, string colour ) {
            if( colour == null || !Shader( data ).StartsWith( "character", StringComparison.OrdinalIgnoreCase ) ) return null;
            if( textures.FirstOrDefault( t => Regex.IsMatch( t, @"_(n|norm)(_[^/]*)?\.tex$", RegexOptions.IgnoreCase ) && Exists( t ) ) is not { } normal ) return null;
            var (veil, threshold) = Opacity( data );
            var hash = Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( Encoding.UTF8.GetBytes( $"sheer1|{Stamp( normal )}|{Stamp( colour )}|{veil}|{threshold}" ) ) )[..20];
            var folder = Core.StudioPaths.BakedCacheDir;
            var (local, solid, gamePath) = (Path.Combine( folder, hash + ".tex" ), Path.Combine( folder, hash + ".solid" ), $"vfxstudio/baked/{hash}.tex");
            if( File.Exists( solid ) ) return null;
            if( !File.Exists( local ) ) {
                if( Load( normal ) is not { } map ) return null;
                Directory.CreateDirectory( folder );
                int mapW = map.Header.Width, mapH = map.Header.Height, open = 0;
                var opacity = map.ImageData; // R G B A
                for( var i = 2; i < mapW * mapH * 4; i += 4 ) if( opacity[i] < 128 ) open++;
                if( open * 1000L < mapW * ( long )mapH ) { File.WriteAllBytes( solid, [] ); return null; }
                var flat = FlatColour( colour );
                var under = flat == null ? Load( colour ) : null;
                if( flat == null && under == null ) return null;
                int w = mapW, h = mapH, underW = under?.Header.Width ?? 1, underH = under?.Header.Height ?? 1;
                while( w > 2048 || h > 2048 ) (w, h) = (w / 2, h / 2);
                var pixels = under?.ImageData;
                var bgra = new byte[w * h * 4];
                for( var y = 0; y < h; y++ )
                    for( var x = 0; x < w; x++ ) {
                        var o = ( y * w + x ) * 4;
                        if( flat is { } f ) (bgra[o], bgra[o + 1], bgra[o + 2]) = (( byte )( f.Z * 255 ), ( byte )( f.Y * 255 ), ( byte )( f.X * 255 ));
                        else { var at = ( y * underH / h * underW + x * underW / w ) * 4; (bgra[o], bgra[o + 1], bgra[o + 2]) = (pixels[at + 2], pixels[at + 1], pixels[at]); }
                        var value = opacity[( y * mapH / h * mapW + x * mapW / w ) * 4 + 2];
                        bgra[o + 3] = veil ? value : value >= threshold * 255 ? ( byte )255 : ( byte )0;
                    }
                File.WriteAllBytes( local, PlainTex( w, h, bgra ) );
            }
            Core.GameOverlay.AddMade( gamePath, local );
            return ( veil ? "veil:" : "cut:" ) + gamePath;
        }

        /// <summary>Whether a material blends with what is behind it, and below which opacity nothing of it is drawn.</summary>
        private static (bool Veil, float Threshold) Opacity( byte[] data ) {
            try {
                using var reader = new BinaryReader( new MemoryStream( data ) );
                reader.BaseStream.Position = 6;
                int dataSetSize = reader.ReadUInt16(), stringsSize = reader.ReadUInt16();
                reader.ReadUInt16();
                int entries = reader.ReadByte() + reader.ReadByte() + reader.ReadByte(), additional = reader.ReadByte();
                reader.BaseStream.Position += entries * 4 + stringsSize + additional + dataSetSize;
                reader.ReadUInt16();
                int keys = reader.ReadUInt16(), constants = reader.ReadUInt16(), samplers = reader.ReadUInt16();
                var veil = ( reader.ReadUInt32() & 0x10 ) != 0;
                reader.BaseStream.Position += keys * 8;
                var values = reader.BaseStream.Position + constants * 8 + samplers * 12;
                for( var i = 0; i < constants; i++ ) {
                    var (id, offset) = (reader.ReadUInt32(), reader.ReadUInt16());
                    reader.ReadUInt16();
                    if( id != 0x29AC0223 ) continue; // the alpha threshold
                    reader.BaseStream.Position = values + offset;
                    return (veil, Math.Clamp( reader.ReadSingle(), 0.02f, 1 ));
                }
                return (veil, 0.5f);
            }
            catch( EndOfStreamException ) { return (false, 0.5f); }
        }

        private static bool Exists( string path ) => Core.EffectMod.Resolve( path ) != null || Core.GameOverlay.Resolve( path ) != null || Dalamud.GameFileExists( path );

        /// <summary>The shader package a material names.</summary>
        public static string Shader( byte[] data ) {
            using var reader = new BinaryReader( new MemoryStream( data ) );
            reader.BaseStream.Position = 8;
            int stringsSize = reader.ReadUInt16(), shader = reader.ReadUInt16(), sets = reader.ReadByte() + reader.ReadByte() + reader.ReadByte();
            reader.ReadByte();
            reader.BaseStream.Position += sets * 4;
            var strings = reader.ReadBytes( stringsSize );
            if( shader >= strings.Length ) return "";
            var end = Array.IndexOf( strings, ( byte )0, shader );
            return Encoding.UTF8.GetString( strings, shader, ( end < 0 ? strings.Length : end ) - shader );
        }

        /// <summary>Which of its looks a thing is shown in (its folder in the game, the material number); otherwise the first.</summary>
        public static readonly Dictionary<string, int> Looks = new( StringComparer.OrdinalIgnoreCase );

        /// <summary>Where the material may be.</summary>
        private static IEnumerable<string> Places( string material, string model ) {
            var file = material.TrimStart( '/' );
            if( file.Contains( '/' ) ) { yield return file; yield break; } // a full game path (scenery)
            // First check the currently loaded mod for any matching .mtrl (handles custom variants like v0002 or option-scoped materials).
            if( Core.EffectMod.Current is { } mod ) {
                var modelNorm = ( model ?? "" ).Replace( '\\', '/' );
                var modelRoot = modelNorm.Contains( "/model/" ) ? modelNorm[..modelNorm.IndexOf( "/model/", StringComparison.OrdinalIgnoreCase )] : "";
                var suffix = "/" + file;
                var modMatches = mod.Entries
                    .Where( e => e.GamePath.EndsWith( suffix, StringComparison.OrdinalIgnoreCase ) || e.GamePath.Equals( file, StringComparison.OrdinalIgnoreCase ) )
                    .OrderByDescending( e => modelRoot.Length > 0 && e.GamePath.StartsWith( modelRoot, StringComparison.OrdinalIgnoreCase ) )
                    .ThenByDescending( e => e.Default )
                    .Select( e => e.GamePath )
                    .Distinct( StringComparer.OrdinalIgnoreCase );
                foreach( var mp in modMatches ) yield return mp;
            }
            // A character file holds just the materials its character wears, in whichever look's folder that is
            var ending = "/" + file;
            foreach( var path in Core.GameOverlay.GamePaths.Where( p => p.EndsWith( ending, StringComparison.OrdinalIgnoreCase ) ).OrderBy( p => p, StringComparer.Ordinal ) ) yield return path;
            // Beside a model on disk, or in a "material" folder next to it
            if( File.Exists( model ) ) {
                var dir = Path.GetDirectoryName( model ) ?? "";
                yield return Path.Combine( dir, file );
                yield return Path.Combine( dir, "material", file );
                yield return Path.Combine( Path.GetDirectoryName( dir ) ?? "", "material", file );
                yield return Path.Combine( Path.GetDirectoryName( dir ) ?? "", "material", "v0001", file );
            }
            else if( model.Contains( '/' ) ) {
                var dir = model[..model.LastIndexOf( '/' )];
                var up = dir.EndsWith( "/model" ) ? dir[..^6] : dir;
                if( Looks.TryGetValue( up, out var look ) ) yield return $"{up}/material/v{look:0000}/{file}";
                yield return $"{up}/material/v0001/{file}";
                yield return $"{up}/material/{file}";
            }
            var m = Name.Match( file );
            if( !m.Success ) yield break;
            var (kind, id, part, number) = (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value, m.Groups[3].Value.ToLowerInvariant(), m.Groups[4].Value);
            switch( kind ) {
                case "c" when part == "e":
                    yield return $"chara/equipment/e{number}/material/v0001/{file}";
                    break;
                case "c" when part == "a":
                    yield return $"chara/accessory/a{number}/material/v0001/{file}";
                    break;
                case "c": {
                    var folder = part switch { "b" => "body", "f" => "face", "h" => "hair", "t" => "tail", "z" => "zear", _ => "body" };
                    yield return $"chara/human/c{id}/obj/{folder}/{part}{number}/material/v0001/{file}";
                    yield return $"chara/human/c{id}/obj/{folder}/{part}{number}/material/{file}";
                    break;
                }
                case "w":
                    yield return $"chara/weapon/w{id}/obj/body/b{number}/material/v0001/{file}";
                    break;
                case "m":
                    yield return $"chara/monster/m{id}/obj/body/b{number}/material/v0001/{file}";
                    break;
                case "d":
                    yield return $"chara/demihuman/d{id}/obj/equipment/e{number}/material/v0001/{file}";
                    break;
            }
        }

        public static void Forget() { Known.Clear(); Version++; }
        /// <summary>Goes up whenever materials may have changed.</summary>
        public static int Version { get; private set; }

        /// <summary>The shader package a material brings along because the game has none of that name; null for the game's. Only blended materials are drawn by it: solid ones are finished by the game's lighting, which is not here.</summary>
        private static byte[] OwnPackage( byte[] data ) {
            var path = "shader/sm5/shpk/" + Shader( data ).ToLowerInvariant();
            return !path.EndsWith( ".shpk" ) || Dalamud.DataManager == null || Dalamud.GameFileExists( path ) ? null : Read( path );
        }

        /// <summary>A material with a shader package of its own, and that package.</summary>
        public static (byte[] Material, byte[] Package) WithPackage( string path ) => Read( path ) is { } data && OwnPackage( data ) is { } package ? (data, package) : default;

        private static byte[] Read( string path ) {
            if( OpenMtrl?.Invoke( path ) is { } live ) return live;
            if( File.Exists( path ) ) return File.ReadAllBytes( path );
            if( Core.EffectMod.Resolve( path ) is { } modLocal ) return File.ReadAllBytes( modLocal );
            if( Core.GameOverlay.Resolve( path ) is { } local ) return File.ReadAllBytes( local );
            if( path.Contains( ':' ) || !Dalamud.GameFileExists( path ) ) return null;
            return Dalamud.DataManager.GetFile( path )?.Data;
        }

        /// <summary>The texture paths in a .mtrl file.</summary>
        public static List<string> Textures( byte[] data ) {
            using var reader = new BinaryReader( new MemoryStream( data ) );
            reader.ReadUInt32(); // version
            reader.ReadUInt16(); // file size
            reader.ReadUInt16(); // data set size
            var stringsSize = reader.ReadUInt16();
            reader.ReadUInt16(); // shader package name
            int textures = reader.ReadByte(), uvSets = reader.ReadByte(), colorSets = reader.ReadByte();
            reader.ReadByte(); // additional data size
            var offsets = new List<int>();
            for( var i = 0; i < textures; i++ ) { offsets.Add( reader.ReadUInt16() ); reader.ReadUInt16(); }
            reader.BaseStream.Position += ( uvSets + colorSets ) * 4;
            var strings = reader.ReadBytes( stringsSize );
            return [.. offsets.Where( o => o < strings.Length ).Select( o => {
                var end = Array.IndexOf( strings, ( byte )0, o );
                return Encoding.UTF8.GetString( strings, o, ( end < 0 ? strings.Length : end ) - o );
            } )];
        }

        /// <summary>
        /// A material whose colour is not in a texture, as "#rrggbb": hair takes the character's hair colour (a dark brown here),
        /// gear that does not say which rows of its colour table it uses, the first of them.
        /// </summary>
        public static string Flat( byte[] data ) {
            try {
                using var reader = new BinaryReader( new MemoryStream( data ) );
                reader.ReadUInt32();
                reader.ReadUInt16();
                int dataSetSize = reader.ReadUInt16(), stringsSize = reader.ReadUInt16(), shaderName = reader.ReadUInt16();
                int textures = reader.ReadByte(), uvSets = reader.ReadByte(), colorSets = reader.ReadByte(), additional = reader.ReadByte();
                reader.BaseStream.Position += ( textures + uvSets + colorSets ) * 4;
                var strings = reader.ReadBytes( stringsSize );
                var end = Array.IndexOf( strings, ( byte )0, Math.Min( shaderName, strings.Length ) );
                var shader = shaderName < strings.Length ? Encoding.UTF8.GetString( strings, shaderName, ( end < 0 ? strings.Length : end ) - shaderName ) : "";
                if( shader.StartsWith( "hair", StringComparison.OrdinalIgnoreCase ) ) return "#4a3628";
                if( shader.StartsWith( "iris", StringComparison.OrdinalIgnoreCase ) ) return "#3a5a7a";
                reader.BaseStream.Position += additional;
                if( dataSetSize < 32 ) return null;
                if( PreviewDyes.Any && DyedTable( data ) is { } dyed ) return $"#{Gamma( dyed[0].X ):x2}{Gamma( dyed[0].Y ):x2}{Gamma( dyed[0].Z ):x2}";
                // Row 0 begins with its diffuse colour as three halves, kept squared (linear)
                var r = ( float )BitConverter.ToHalf( reader.ReadBytes( 2 ) );
                var g = ( float )BitConverter.ToHalf( reader.ReadBytes( 2 ) );
                var b = ( float )BitConverter.ToHalf( reader.ReadBytes( 2 ) );
                static int Byte( float v ) => ( int )Math.Round( Math.Clamp( MathF.Sqrt( Math.Max( v, 0 ) ), 0, 1 ) * 255 );
                return $"#{Byte( r ):x2}{Byte( g ):x2}{Byte( b ):x2}";
            }
            catch { return null; }
        }

        /// <summary>
        /// A colour texture for a material that keeps its colours in its colour table: gear, and the scrolling "characterscroll"
        /// shader. Each place has the colour of the rows it uses (<see cref="RowMap"/>), dyed, times the colour texture. Written once
        /// as a plain .tex in the cache and served under a made-up game path; null when the material has no table or does not say
        /// which rows it uses.
        /// </summary>
        public static string BakeFromTable( byte[] data, List<string> textures, string basePath = null ) {
            try {
                if( DyedTable( data ) is not { } table || RowTexture( textures, table.Length ) is not { } from ) return null;
                var colours = string.Join( ",", table.Select( c => $"{BitConverter.SingleToInt32Bits( c.X ):x}{BitConverter.SingleToInt32Bits( c.Y ):x8}{BitConverter.SingleToInt32Bits( c.Z ):x8}" ) );
                var (gamePath, local) = Baked( $"rows4|{Stamp( from.Path )}|{from.Old}|{Stamp( basePath )}|{colours}" );
                if( !File.Exists( local ) ) {
                    if( RowsOf( from.Path, from.Old, table.Length ) is not { } rows ) return null;
                    var under = basePath != null ? Load( basePath ) : null;
                    // The picture's size: the colour texture's when there is one (the rows are read at the same place)
                    var (width, height) = under != null ? (under.Header.Width, under.Header.Height) : (rows.Width, rows.Height);
                    var step = 1;
                    while( width / step > 1024 || height / step > 1024 ) step *= 2;
                    var basePixels = under?.ImageData; // R G B A
                    int w = width / step, h = height / step;
                    var bgra = new byte[w * h * 4];
                    for( var y = 0; y < h; y++ )
                        for( var x = 0; x < w; x++ ) {
                            var colour = rows.Colour( table, Math.Min( rows.Width - 1, x * rows.Width / w ), Math.Min( rows.Height - 1, y * rows.Height / h ) );
                            byte alpha = 255;
                            if( basePixels != null ) {
                                // The texture (kept as sRGB) times the row's colour (linear)
                                var b = ( y * step * width + x * step ) * 4;
                                colour *= new System.Numerics.Vector3( Linear( basePixels[b] ), Linear( basePixels[b + 1] ), Linear( basePixels[b + 2] ) );
                                alpha = basePixels[b + 3];
                            }
                            var o = ( y * w + x ) * 4;
                            (bgra[o], bgra[o + 1], bgra[o + 2], bgra[o + 3]) = (Gamma( colour.Z ), Gamma( colour.Y ), Gamma( colour.X ), alpha);
                        }
                    WriteBaked( local, w, h, bgra );
                }
                Core.GameOverlay.AddMade( gamePath, local );
                return gamePath;
            }
            catch( Exception e ) {
                Dalamud.Error( e, "Could not bake a material's colour table" );
                return null;
            }
        }

        private static float Linear( byte value ) => value / 255f * ( value / 255f );

        private static Formats.TextureFormat.TextureDataFile Load( string gamePath ) {
            var local = Core.EffectMod.Resolve( gamePath ) ?? Core.GameOverlay.Resolve( gamePath );
            var file = local != null ? Formats.TextureFormat.TextureDataFile.LoadFromLocal( local )
                : Dalamud.GameFileExists( gamePath ) ? Dalamud.DataManager.GetFile<Formats.TextureFormat.TextureDataFile>( gamePath ) : null;
            return file is { ValidFormat: true } ? file : null;
        }

        private static byte Gamma( float linear ) => ( byte )Math.Round( Math.Clamp( MathF.Sqrt( Math.Max( linear, 0 ) ), 0, 1 ) * 255 );

        /// <summary>The diffuse colour of each colour table row (linear), or null without one.</summary>
        public static System.Numerics.Vector3[] TableOf( byte[] data ) {
            using var reader = new BinaryReader( new MemoryStream( data ) );
            reader.ReadUInt32();
            reader.ReadUInt16();
            int dataSetSize = reader.ReadUInt16(), stringsSize = reader.ReadUInt16();
            reader.ReadUInt16();
            int textures = reader.ReadByte(), uvSets = reader.ReadByte(), colorSets = reader.ReadByte(), additional = reader.ReadByte();
            if( colorSets == 0 || dataSetSize < 512 ) return null;
            reader.BaseStream.Position += ( textures + uvSets + colorSets ) * 4 + stringsSize + additional;
            // Dawntrail tables: 32 rows of 32 halves; older ones: 16 rows of 16
            var (rows, rowBytes) = dataSetSize >= 2048 ? (32, 64) : (16, 32);
            var start = reader.BaseStream.Position;
            var result = new System.Numerics.Vector3[rows];
            for( var r = 0; r < rows; r++ ) {
                reader.BaseStream.Position = start + r * rowBytes;
                result[r] = new( ( float )BitConverter.ToHalf( reader.ReadBytes( 2 ) ), ( float )BitConverter.ToHalf( reader.ReadBytes( 2 ) ), ( float )BitConverter.ToHalf( reader.ReadBytes( 2 ) ) );
            }
            return result;
        }

        /// <summary>An uncompressed 2D .tex (A8R8G8B8, one mip) from B G R A pixels.</summary>
        public static byte[] PlainTex( int width, int height, byte[] bgra ) {
            using var stream = new MemoryStream();
            using var w = new BinaryWriter( stream );
            w.Write( 0x00800000u ); // a 2D texture
            w.Write( 0x1450u );     // A8R8G8B8
            w.Write( ( ushort )width ); w.Write( ( ushort )height ); w.Write( ( ushort )1 );
            w.Write( ( byte )1 ); w.Write( ( byte )0 );
            w.Write( 0u ); w.Write( 0u ); w.Write( 0u ); // lods
            w.Write( 80u ); for( var i = 1; i < 13; i++ ) w.Write( 0u );
            w.Write( bgra );
            return stream.ToArray();
        }

        /// <summary>A flat colour Flat gave, or null for a texture path.</summary>
        public static System.Numerics.Vector3? FlatColour( string texture ) =>
            texture is { Length: 7 } && texture[0] == '#' && int.TryParse( texture[1..], System.Globalization.NumberStyles.HexNumber, null, out var rgb )
                ? new( ( rgb >> 16 & 255 ) / 255f, ( rgb >> 8 & 255 ) / 255f, ( rgb & 255 ) / 255f ) : null;

        private static readonly string[] Colours = ["_base.tex", "_d.tex", "_diff.tex", "_dif.tex", "_col.tex", "_a.tex"];
        private static readonly string[] NotColour = ["_n.tex", "_norm.tex", "_s.tex", "_m.tex", "_mask.tex", "_id.tex", "_ms.tex", "_e.tex", "dummy", "_mul.tex", "_o.tex"];

        /// <summary>The texture that holds the colour, by how the game names them.</summary>
        public static string Colour( List<string> textures ) {
            foreach( var ending in Colours ) if( textures.FirstOrDefault( t => t.EndsWith( ending, StringComparison.OrdinalIgnoreCase ) ) is { } found ) return found;
            return textures.FirstOrDefault( t => !NotColour.Any( n => t.Contains( n, StringComparison.OrdinalIgnoreCase ) ) );
        }
    }
}
