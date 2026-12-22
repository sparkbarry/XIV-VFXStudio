using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// What the user keeps to use again ("My presets"): effects, materials. Each is a folder of its own under data/presets that holds a
    /// preset.json, the main file, whatever else it needs, and a thumbnail. This knows nothing about what is inside; each kind has a
    /// class that makes and applies its presets (EffectPresets for effects).
    /// </summary>
    public static class PresetLibrary {
        public const string Format = "vfxstudio-preset", PackFormat = "vfxstudio-presets", Extension = ".vfxpreset";
        public const int Version = 1;
        private const string About = "preset.json", Picture = "thumbnail.png", PackAbout = "pack.json";
        private const long LargestFile = 256L << 20, LargestPack = 1L << 30;
        private const int MostPresets = 2000, MostFiles = 1000, LongestText = 100, LongestDescription = 4000;

        /// <summary>Counts what was added, changed or removed, so that a list on screen knows to read again.</summary>
        public static int Changes { get; private set; }

        /// <summary>A file kept with a preset: its name in the folder, the game path it is put at when the preset is used, and where it came from.</summary>
        public sealed record Bundled( string File, string Path, string Original );

        public sealed class Preset {
            public string Id { get; internal init; }
            /// <summary>"effect", "material" …</summary>
            public string Kind { get; internal init; }
            public string Name { get; internal set; }
            public string Category { get; internal set; } = "";
            public string Description { get; internal set; } = "";
            public string Author { get; internal set; } = "";
            public DateTime Created { get; internal init; }
            public DateTime Modified { get; internal set; }
            /// <summary>The name of the file the preset is about.</summary>
            public string Main { get; internal init; }
            public IReadOnlyList<Bundled> Files { get; internal init; } = [];
            /// <summary>What the kind keeps for itself.</summary>
            public JsonObject Info { get; internal init; } = [];

            public string Folder => Path.Combine( Root, Id );
            /// <summary>Path of its picture, or null.</summary>
            public string Thumbnail => Path.Combine( Folder, Picture ) is var path && File.Exists( path ) ? path : null;
            public byte[] Read( string file ) => File.ReadAllBytes( Path.Combine( Folder, Simple( file ) ) );
            public byte[] ReadMain() => Read( Main );

            public JsonObject ToJson() => new() {
                ["format"] = Format, ["version"] = Version, ["id"] = Id, ["kind"] = Kind, ["name"] = Name, ["category"] = Category, ["description"] = Description, ["author"] = Author,
                ["created"] = Created.ToString( "O" ), ["modified"] = Modified.ToString( "O" ), ["main"] = Main,
                ["files"] = new JsonArray( [.. Files.Select( f => ( JsonNode )new JsonObject { ["file"] = f.File, ["path"] = f.Path, ["original"] = f.Original } )] ),
                ["info"] = Info.DeepClone(),
            };
        }

        private static readonly JsonSerializerOptions Text = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>Next to the settings that updates leave alone; never part of the cache.</summary>
        public static string Root => Path.Combine( StudioPaths.LocalRoot, "presets" );

        // ===== Finding =====

        /// <summary>Every preset, or those of one kind, by category and name. A folder that cannot be read is left out and logged.</summary>
        public static List<Preset> List( string kind = null ) {
            var found = new List<Preset>();
            if( !Directory.Exists( Root ) ) return found;
            foreach( var folder in Directory.GetDirectories( Root ) ) {
                if( !IsId( Path.GetFileName( folder ) ) ) continue; // half-written ones have another name
                try {
                    var preset = Parse( File.ReadAllText( Path.Combine( folder, About ) ), Path.GetFileName( folder ) );
                    if( kind == null || preset.Kind == kind ) found.Add( preset );
                }
                catch( Exception e ) { Dalamud.Log( $"Preset {Path.GetFileName( folder )} cannot be read: {e.Message}" ); }
            }
            return [.. found.OrderBy( p => p.Category, StringComparer.CurrentCultureIgnoreCase ).ThenBy( p => p.Name, StringComparer.CurrentCultureIgnoreCase ).ThenBy( p => p.Id, StringComparer.Ordinal )];
        }

        /// <summary>By id or name.</summary>
        public static Preset Find( string text, string kind = null ) {
            text = text?.Trim() ?? "";
            var all = List( kind );
            if( all.FirstOrDefault( p => p.Id == text.ToLowerInvariant() ) is { } exact ) return exact;
            var named = all.Where( p => string.Equals( p.Name, text, StringComparison.OrdinalIgnoreCase ) ).ToList();
            return named.Count switch {
                1 => named[0],
                0 => throw new ArgumentException( $"没有这个预设 / no such preset: {text}" ),
                _ => throw new ArgumentException( $"有几个预设叫这个名字，请用编号 / several presets have this name, use an id: {string.Join( ", ", named.Select( p => p.Id ) )}" ),
            };
        }

        // ===== Changing =====

        /// <param name="files">Data by the file's entry.</param>
        /// <returns>The preset as kept; a name that is taken gets a number.</returns>
        public static Preset Add( string kind, string name, string category, string description, string mainName, byte[] main, IEnumerable<(Bundled File, byte[] Data)> files = null, JsonObject info = null, byte[] thumbnail = null, string author = "" ) {
            var now = DateTime.UtcNow;
            var bundled = ( files ?? [] ).ToList();
            var preset = new Preset {
                Id = Guid.NewGuid().ToString( "N" ), Kind = kind, Name = Unique( Line( name, "名称 / name", true ), kind ), Category = Line( category, "分类 / category" ), Description = Long( description ),
                Author = Line( author, "作者 / author" ), Created = now, Modified = now, Main = Simple( mainName ), Files = [.. bundled.Select( f => f.File )], Info = info ?? [],
            };
            Check( preset );
            Keep( preset, bundled.Select( f => (f.File.File, f.Data) ).Append( (preset.Main, main) ), thumbnail );
            return preset;
        }

        /// <summary>Renames, sorts into a category or describes; null leaves something as it is.</summary>
        public static Preset Update( Preset preset, string name = null, string category = null, string description = null, string author = null ) {
            if( name != null && Line( name, "名称 / name", true ) is var called && called != preset.Name ) preset.Name = Unique( called, preset.Kind, preset.Id );
            if( category != null ) preset.Category = Line( category, "分类 / category" );
            if( description != null ) preset.Description = Long( description );
            if( author != null ) preset.Author = Line( author, "作者 / author" );
            preset.Modified = DateTime.UtcNow;
            Replace( Path.Combine( preset.Folder, About ), Encoding.UTF8.GetBytes( preset.ToJson().ToJsonString( Text ) ) );
            Changes++;
            return preset;
        }

        /// <summary>Null takes the picture away.</summary>
        public static void SetThumbnail( Preset preset, byte[] png ) {
            if( png == null ) File.Delete( Path.Combine( preset.Folder, Picture ) );
            else Replace( Path.Combine( preset.Folder, Picture ), Png( png ) );
            Changes++;
        }

        public static void Delete( Preset preset ) {
            // Out of the list first: a folder with a locked file in it is then not half a preset
            var going = Path.Combine( Root, $".old-{preset.Id}" );
            Directory.Move( preset.Folder, going );
            Changes++;
            Directory.Delete( going, true );
        }

        // ===== Sharing =====

        /// <summary>Writes presets of any kind into one file for somebody else.</summary>
        public static void Export( IReadOnlyCollection<Preset> presets, string path ) {
            if( presets.Count == 0 ) throw new ArgumentException( "没有选中预设 / no presets chosen" );
            using var stream = new MemoryStream();
            using( var zip = new ZipArchive( stream, ZipArchiveMode.Create, true ) ) {
                void Entry( string name, byte[] data ) {
                    using var to = zip.CreateEntry( name, CompressionLevel.Optimal ).Open();
                    to.Write( data );
                }
                Entry( PackAbout, Encoding.UTF8.GetBytes( new JsonObject {
                    ["format"] = PackFormat, ["version"] = Version, ["presets"] = new JsonArray( [.. presets.Select( p => ( JsonNode )new JsonObject { ["id"] = p.Id, ["kind"] = p.Kind, ["name"] = p.Name } )] ),
                }.ToJsonString( Text ) ) );
                foreach( var preset in presets.DistinctBy( p => p.Id ) ) {
                    Entry( $"{preset.Id}/{About}", Encoding.UTF8.GetBytes( preset.ToJson().ToJsonString( Text ) ) );
                    foreach( var file in preset.Files.Select( f => f.File ).Append( preset.Main ).Distinct() ) Entry( $"{preset.Id}/{file}", preset.Read( file ) );
                    if( preset.Thumbnail != null ) Entry( $"{preset.Id}/{Picture}", File.ReadAllBytes( preset.Thumbnail ) );
                }
            }
            Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( path ) )! );
            Replace( path, stream.ToArray() );
        }

        /// <summary>
        /// Takes in presets from a file somebody made. Everything is read and checked before the first is kept. One that is here already is
        /// skipped; one that was changed since comes in beside the one here.
        /// </summary>
        public static (List<Preset> Added, List<Preset> Skipped) Import( string path ) {
            if( !File.Exists( path ) ) throw new FileNotFoundException( $"找不到文件 / no such file: {path}" );
            var read = new List<(Preset Preset, List<(string Name, byte[] Data)> Files, byte[] Thumbnail)>();
            try {
                using var zip = ZipFile.OpenRead( path );
                long left = LargestPack;
                byte[] Entry( string name, bool needed = true ) {
                    if( zip.GetEntry( name ) is not { } entry ) return needed ? throw new ArgumentException( $"预设文件不完整，缺少 / incomplete, missing: {name}" ) : null;
                    // The length a zip states can be wrong, so what comes out is counted
                    using var from = entry.Open();
                    using var to = new MemoryStream();
                    var buffer = new byte[81920];
                    for( int n; ( n = from.Read( buffer ) ) > 0; ) {
                        left -= n;
                        if( left < 0 || to.Length + n > LargestFile ) throw new ArgumentException( "预设文件太大 / too large" );
                        to.Write( buffer, 0, n );
                    }
                    return to.ToArray();
                }
                var pack = Object( Entry( PackAbout ) );
                if( pack["format"]?.ToString() != PackFormat ) throw new ArgumentException( "这不是预设文件 / not a preset file" );
                CheckVersion( pack );
                var listed = pack["presets"] as JsonArray ?? [];
                if( listed.Count is 0 or > MostPresets ) throw new ArgumentException( "这不是预设文件 / not a preset file" );
                foreach( var id in listed.Select( p => p?["id"]?.ToString() ?? "" ).Distinct() ) {
                    if( !IsId( id ) ) throw new ArgumentException( $"预设编号不对 / bad preset id: {id}" );
                    var preset = Parse( Encoding.UTF8.GetString( Entry( $"{id}/{About}" ) ), id );
                    read.Add( (preset, [.. preset.Files.Select( f => f.File ).Append( preset.Main ).Distinct().Select( f => (f, Entry( $"{id}/{f}" )) )], Entry( $"{id}/{Picture}", false )) );
                }
            }
            catch( Exception e ) when( e is InvalidDataException or JsonException or InvalidOperationException or FormatException ) { throw new ArgumentException( $"这不是预设文件，或者已损坏 / not a preset file, or damaged: {e.Message}" ); }

            var (added, skipped) = (new List<Preset>(), new List<Preset>());
            var here = List().ToDictionary( p => p.Id );
            foreach( var (preset, files, thumbnail) in read ) {
                if( here.TryGetValue( preset.Id, out var known ) && known.Modified == preset.Modified ) { skipped.Add( known ); continue; }
                // The same one came in before, beside a changed one of that id
                if( known != null && here.Values.FirstOrDefault( p => p.Kind == preset.Kind && p.Created == preset.Created && p.Modified == preset.Modified ) is { } again ) { skipped.Add( again ); continue; }
                var kept = new Preset {
                    Id = known == null ? preset.Id : Guid.NewGuid().ToString( "N" ), Kind = preset.Kind, Name = Unique( preset.Name, preset.Kind ), Category = preset.Category, Description = preset.Description, Author = preset.Author,
                    Created = preset.Created, Modified = preset.Modified, Main = preset.Main, Files = preset.Files, Info = ( JsonObject )preset.Info.DeepClone(),
                };
                Keep( kept, files, thumbnail );
                added.Add( kept );
            }
            return (added, skipped);
        }

        // ===== Reading and writing =====

        /// <summary>Writes a whole folder under another name and then gives it its own, so there is never half a preset.</summary>
        private static void Keep( Preset preset, IEnumerable<(string Name, byte[] Data)> files, byte[] thumbnail ) {
            var folder = Path.Combine( Root, $".new-{preset.Id}" );
            Directory.CreateDirectory( folder );
            try {
                foreach( var (name, data) in files ) File.WriteAllBytes( Path.Combine( folder, Simple( name ) ), data );
                if( thumbnail != null ) File.WriteAllBytes( Path.Combine( folder, Picture ), Png( thumbnail ) );
                File.WriteAllBytes( Path.Combine( folder, About ), Encoding.UTF8.GetBytes( preset.ToJson().ToJsonString( Text ) ) );
                Directory.Move( folder, preset.Folder );
                Changes++;
            }
            catch {
                if( Directory.Exists( folder ) ) Directory.Delete( folder, true );
                throw;
            }
        }

        private static void Replace( string path, byte[] data ) {
            File.WriteAllBytes( path + ".tmp", data );
            File.Move( path + ".tmp", path, true );
        }

        private static JsonObject Object( byte[] data ) => JsonNode.Parse( Encoding.UTF8.GetString( data ).TrimStart( '\uFEFF' ) ) as JsonObject ?? throw new ArgumentException( "这不是预设文件 / not a preset file" );

        private static void CheckVersion( JsonObject json ) {
            var version = json["version"]?.GetValue<int>() ?? 0;
            if( version < 1 ) throw new ArgumentException( $"不认识的预设版本 / unknown preset version: {version}" );
            if( version > Version ) throw new NotSupportedException( "这个预设是更新版本的软件做的，请先更新 / this preset needs a newer version of XIV-VFXStudio" );
        }

        private static Preset Parse( string text, string id ) {
            var json = Object( Encoding.UTF8.GetBytes( text ) );
            if( json["format"]?.ToString() != Format ) throw new ArgumentException( "这不是预设 / not a preset" );
            CheckVersion( json );
            static DateTime Time( JsonNode value ) => DateTime.TryParse( value?.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time ) ? time.ToUniversalTime() : DateTime.UnixEpoch;
            var preset = new Preset {
                Id = id, Kind = json["kind"]?.ToString(), Name = Line( json["name"]?.ToString(), "名称 / name", true ), Category = Line( json["category"]?.ToString(), "分类 / category" ), Description = Long( json["description"]?.ToString() ),
                Author = Line( json["author"]?.ToString(), "作者 / author" ), Created = Time( json["created"] ), Modified = Time( json["modified"] ), Main = Simple( json["main"]?.ToString() ),
                Files = [.. ( json["files"] as JsonArray ?? [] ).OfType<JsonObject>().Select( f => new Bundled( f["file"]?.ToString(), f["path"]?.ToString(), f["original"]?.ToString() ) )],
                Info = json["info"]?.DeepClone() as JsonObject ?? [],
            };
            Check( preset );
            return preset;
        }

        private static void Check( Preset preset ) {
            if( !Regex.IsMatch( preset.Kind ?? "", "^[a-z]{1,30}$" ) ) throw new ArgumentException( $"不认识的预设种类 / bad preset kind: {preset.Kind}" );
            if( preset.Files.Count > MostFiles ) throw new ArgumentException( "预设里的文件太多 / too many files" );
            foreach( var file in preset.Files ) Simple( file.File );
            var names = preset.Files.Select( f => f.File ).Append( preset.Main ).ToList();
            if( names.Distinct( StringComparer.OrdinalIgnoreCase ).Count() != names.Count ) throw new ArgumentException( "预设里有重名的文件 / files with the same name" );
        }

        private static bool IsId( string text ) => Regex.IsMatch( text ?? "", "^[0-9a-f]{32}$" );

        /// <summary>A plain file name that cannot lead out of the folder or take the place of the library's own files.</summary>
        private static string Simple( string name ) => Regex.IsMatch( name ?? "", @"^[A-Za-z0-9_][A-Za-z0-9_\-.]{0,119}(?<!\.)$" ) && !name.Contains( ".." ) && name.ToLowerInvariant() is not ( About or Picture )
            && !Regex.IsMatch( name, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase ) ? name : throw new ArgumentException( $"预设里的文件名不对 / bad file name in a preset: {name}" );

        private static string Line( string text, string what, bool needed = false ) {
            text = ( text ?? "" ).Trim();
            if( needed && text.Length == 0 ) throw new ArgumentException( $"需要{what}" );
            return text.Length <= LongestText && !text.Any( char.IsControl ) ? text : throw new ArgumentException( $"{what}：最多 {LongestText} 个字，只能一行 / at most {LongestText} characters on one line" );
        }

        private static string Long( string text ) => ( text ?? "" ).Trim() is var t && t.Length <= LongestDescription ? t : throw new ArgumentException( $"说明太长，最多 {LongestDescription} 个字 / description too long" );

        private static byte[] Png( byte[] data ) => data.AsSpan().StartsWith( new byte[] { 0x89, 0x50, 0x4E, 0x47 } ) ? data : throw new ArgumentException( "预览图应是 PNG / the thumbnail must be a PNG" );

        private static string Unique( string name, string kind, string except = null ) {
            var taken = List( kind ).Where( p => p.Id != except ).Select( p => p.Name ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            if( !taken.Contains( name ) ) return name;
            for( var n = 2; ; n++ ) if( $"{name[..Math.Min( name.Length, LongestText - 6 )]} {n}" is var next && !taken.Contains( next ) ) return next;
        }
    }
}
