using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Penumbra's mod folder on this computer, found through the Dalamud config: the mods in it with the folders
    /// Penumbra sorts them into, and making new ones there.
    /// </summary>
    public static class PenumbraLibrary {
        public sealed record Mod( string Folder, string Name, string Author, string Version, string Description, string Sort, DateTime Changed );

        /// <summary>Penumbra's mod folder, or "" when it is not set up.</summary>
        public static string Root => Override is { Length: > 0 } o ? o : Plugin.PenumbraIpc?.GetModDirectory() ?? "";
        public static string Override = "";

        /// <summary>Penumbra's own config folder beside its .json (sort_order.json lives there).</summary>
        private static string ConfigFolder() {
            var appData = Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData );
            foreach( var launcher in new[] { "XIVLauncherCN", "XIVLauncher" } ) {
                var path = Path.Combine( appData, launcher, "pluginConfigs", "Penumbra" );
                if( Directory.Exists( path ) ) return path;
            }
            return null;
        }

        public static List<Mod> List() {
            var root = Root;
            if( root.Length == 0 || !Directory.Exists( root ) ) return [];
            var sort = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
            var folders = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
            try {
                if( ConfigFolder() is { } config ) {
                    if( File.Exists( Path.Combine( config, "sort_order.json" ) ) && JObject.Parse( File.ReadAllText( Path.Combine( config, "sort_order.json" ) ) )["Data"] is JObject data )
                        foreach( var (key, value) in data ) sort[key] = value?.ToString() ?? "";
                    else if( File.Exists( Path.Combine( config, "mod_data.db" ) ) ) folders = FoldersOf( Path.Combine( config, "mod_data.db" ) );
                }
            }
            catch( Exception e ) { Dalamud.Error( e, "Penumbra sort order" ); }
            var mods = new List<Mod>();
            foreach( var folder in Directory.GetDirectories( root ) ) {
                var name = Path.GetFileName( folder );
                var meta = Path.Combine( folder, "meta.json" );
                if( !File.Exists( meta ) ) continue;
                try {
                    var json = JObject.Parse( File.ReadAllText( meta ) );
                    var title = json["Name"]?.ToString() is { Length: > 0 } n ? n : name;
                    var place = sort.GetValueOrDefault( name ) ?? ( folders.GetValueOrDefault( name ) is { Length: > 0 } f ? $"{f}/{title}" : title );
                    mods.Add( new( folder, title, json["Author"]?.ToString() ?? "", json["Version"]?.ToString() ?? "", json["Description"]?.ToString() ?? "",
                        place, File.GetLastWriteTime( meta ) ) );
                }
                catch { mods.Add( new( folder, name, "", "", "", sort.GetValueOrDefault( name, name ), DateTime.MinValue ) ); }
            }
            return [.. mods.OrderBy( m => m.Sort, StringComparer.CurrentCultureIgnoreCase )];
        }

        /// <summary>
        /// Newer Penumbra keeps each mod's folder in a LiteDB file: documents of _id (the mod's directory) and Folder.
        /// Read without a database library by walking the BSON strings; Penumbra may have it open, so it is shared.
        /// </summary>
        private static Dictionary<string, string> FoldersOf( string path ) {
            var result = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
            byte[] data;
            using( var stream = new FileStream( path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete ) ) {
                data = new byte[stream.Length];
                stream.ReadExactly( data );
            }
            static string StringAt( byte[] data, int at, out int end ) {
                end = at;
                if( at + 4 > data.Length ) return null;
                var length = BitConverter.ToInt32( data, at );
                if( length < 1 || length > 1024 || at + 4 + length > data.Length || data[at + 3 + length] != 0 ) return null;
                end = at + 4 + length;
                return Encoding.UTF8.GetString( data, at + 4, length - 1 );
            }
            byte[] id = [2, .. "_id"u8.ToArray(), 0];
            byte[] folder = [2, .. "Folder"u8.ToArray(), 0];
            string current = null;
            for( var i = 0; i < data.Length - 8; i++ ) {
                if( data.AsSpan( i ).StartsWith( id ) ) {
                    current = StringAt( data, i + id.Length, out var end );
                    if( current != null ) i = end - 1;
                }
                else if( current != null && data.AsSpan( i ).StartsWith( folder ) ) {
                    if( StringAt( data, i + folder.Length, out var end ) is { } place ) { result[current] = place; i = end - 1; }
                    current = null;
                }
            }
            return result;
        }

        private static string FolderName( string name ) {
            var clean = string.Concat( name.Trim().Select( c => Path.GetInvalidFileNameChars().Contains( c ) ? '_' : c ) ).TrimEnd( '.', ' ' );
            if( clean.Length == 0 ) clean = "New Mod";
            var path = Path.Combine( Root, clean );
            for( var i = 2; Directory.Exists( path ); i++ ) path = Path.Combine( Root, $"{clean} ({i})" );
            return path;
        }

        private static void WriteJson( string path, JToken json ) => File.WriteAllText( path, json.ToString( Formatting.Indented ), new UTF8Encoding( false ) );

        /// <summary>An empty mod in Penumbra's folder; Penumbra picks it up after "Reload mods" or a restart.</summary>
        public static string Create( string name, string author, string description ) {
            if( !Directory.Exists( Root ) ) throw new DirectoryNotFoundException( "没有找到 Penumbra 模组目录 / Penumbra's mod folder was not found" );
            var folder = FolderName( name );
            Directory.CreateDirectory( folder );
            WriteJson( Path.Combine( folder, "meta.json" ), new JObject {
                ["FileVersion"] = 3, ["Name"] = name.Trim().Length > 0 ? name.Trim() : Path.GetFileName( folder ), ["Author"] = author, ["Description"] = description,
                ["Version"] = "1.0.0", ["Website"] = "", ["ModTags"] = new JArray(),
            } );
            WriteJson( Path.Combine( folder, "default_mod.json" ), new JObject {
                ["Version"] = 0, ["Files"] = new JObject(), ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray(),
            } );
            return folder;
        }

        /// <summary>Unpacks a .pmp into Penumbra's folder, as Penumbra's own import does.</summary>
        public static string Install( string pmp ) {
            if( !Directory.Exists( Root ) ) throw new DirectoryNotFoundException( "没有找到 Penumbra 模组目录 / Penumbra's mod folder was not found" );
            using var zip = ZipFile.OpenRead( pmp );
            var name = Path.GetFileNameWithoutExtension( pmp );
            if( zip.GetEntry( "meta.json" ) is { } meta ) {
                using var reader = new StreamReader( meta.Open() );
                try { name = JObject.Parse( reader.ReadToEnd() )["Name"]?.ToString() is { Length: > 0 } n ? n : name; } catch { }
            }
            var folder = FolderName( name );
            var full = Path.GetFullPath( folder ) + Path.DirectorySeparatorChar;
            foreach( var entry in zip.Entries ) {
                if( entry.FullName.EndsWith( '/' ) ) continue;
                var target = Path.GetFullPath( Path.Combine( folder, entry.FullName.Replace( '\\', '/' ) ) );
                if( !target.StartsWith( full, StringComparison.OrdinalIgnoreCase ) ) continue; // no paths out of the folder
                Directory.CreateDirectory( Path.GetDirectoryName( target )! );
                entry.ExtractToFile( target, true );
            }
            return folder;
        }

        private static string InstalledPath => Path.Combine( ModPack.Folder, "installed.json" );

        private static JObject Installed() {
            try { return File.Exists( InstalledPath ) ? JObject.Parse( File.ReadAllText( InstalledPath ) ) : []; }
            catch( Exception ) { return []; }
        }

        /// <summary>The folder a pack was installed in from here, while it is still there.</summary>
        public static string FolderOf( string packId ) => Installed()[packId]?["Folder"]?.ToString() is { Length: > 0 } folder && Directory.Exists( folder )
            && string.Equals( Path.GetDirectoryName( folder ), Path.GetFullPath( Root.Length > 0 ? Root : "." ).TrimEnd( '\\', '/' ), StringComparison.OrdinalIgnoreCase ) ? folder : "";

        /// <summary>
        /// Installs a pack, or brings the folder it was installed in before up to date. Only files written from here are
        /// replaced or removed; anything else in the folder stays.
        /// </summary>
        public static (string Folder, bool Updated) InstallPack( string packId, string pmp ) {
            var known = FolderOf( packId );
            var folder = known;
            if( known.Length == 0 ) folder = Install( pmp );
            using var zip = ZipFile.OpenRead( pmp );
            var full = Path.GetFullPath( folder ) + Path.DirectorySeparatorChar;
            var written = zip.Entries.Where( e => !e.FullName.EndsWith( '/' ) ).Select( e => (Entry: e, Target: Path.GetFullPath( Path.Combine( folder, e.FullName.Replace( '\\', '/' ) ) )) ).Where( e => e.Target.StartsWith( full, StringComparison.OrdinalIgnoreCase ) ).ToList();
            var all = Installed();
            if( known.Length > 0 ) {
                var before = ( all[packId]["Files"] as JArray ?? [] ).Select( f => f.ToString() ).ToList();
                var groups = ( all[packId]["Groups"] as JArray ?? [] ).Select( g => g.ToString() ).ToHashSet();
                foreach( var (entry, target) in written ) {
                    Directory.CreateDirectory( Path.GetDirectoryName( target )! );
                    entry.ExtractToFile( target, true );
                }
                var now = written.Select( w => w.Target ).ToHashSet( StringComparer.OrdinalIgnoreCase );
                foreach( var old in before.Select( f => Path.GetFullPath( Path.Combine( folder, f ) ) ).Where( f => f.StartsWith( full, StringComparison.OrdinalIgnoreCase ) && !now.Contains( f ) ) ) File.Delete( old );
                // Penumbra gives the group files names of its own: the ones for our groups would show them twice
                foreach( var file in Directory.GetFiles( folder, "group_*.json" ).Where( f => !now.Contains( Path.GetFullPath( f ) ) ) ) {
                    string name = null;
                    try { name = JObject.Parse( File.ReadAllText( file ) )["Name"]?.ToString(); } catch( Exception ) { }
                    if( name != null && groups.Contains( name ) ) File.Delete( file );
                }
            }
            var names = written.Where( w => Path.GetFileName( w.Target ).StartsWith( "group_", StringComparison.OrdinalIgnoreCase ) && Path.GetDirectoryName( w.Target ) == full.TrimEnd( Path.DirectorySeparatorChar ) ).Select( w => JObject.Parse( File.ReadAllText( w.Target ) )["Name"]?.ToString() ).OfType<string>();
            all[packId] = new JObject { ["Folder"] = Path.GetFullPath( folder ), ["Files"] = new JArray( written.Select( w => w.Target[full.Length..] ) ), ["Groups"] = new JArray( names ) };
            WriteJson( InstalledPath, all );
            return (folder, known.Length > 0);
        }

        /// <summary>
        /// Asks a running Penumbra to load (or reload) a mod folder, through its HTTP API (on by default, localhost:42069):
        /// a new folder is added, a changed one read again. False when Penumbra is not running or its HTTP API is off.
        /// Never for a folder chosen by hand (Override), which Penumbra does not know.
        /// </summary>
        public static bool TellPenumbra( string folder ) {
            if( Override.Length > 0 || string.IsNullOrEmpty( folder ) ) return false;
            try {
                using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds( 2 ) };
                var body = new JObject { ["Path"] = Path.GetFileName( folder.TrimEnd( '\\', '/' ) ), ["Name"] = "" }.ToString( Formatting.None );
                using var content = new System.Net.Http.StringContent( body, Encoding.UTF8, "application/json" );
                return client.PostAsync( "http://localhost:42069/api/reloadmod", content ).GetAwaiter().GetResult().IsSuccessStatusCode;
            }
            catch( Exception ) { return false; }
        }

        /// <summary>Puts files into the default option of a mod folder, replacing what it had for those game paths.</summary>
        public static int AddFiles( string folder, IEnumerable<(string GamePath, byte[] Data)> files ) {
            if( SlotFxMod.Of( folder ) is { } slot ) throw slot.Fixed();
            var path = Path.Combine( folder, "default_mod.json" );
            var metaPath = Path.Combine( folder, "meta.json" );
            JObject owner, defaults;
            // Newer mods keep the default option in meta.json
            var meta = File.Exists( metaPath ) ? JObject.Parse( File.ReadAllText( metaPath ) ) : null;
            if( !File.Exists( path ) && meta?["DefaultData"] is JObject inMeta ) (owner, defaults) = (meta, inMeta);
            else {
                defaults = File.Exists( path ) ? JObject.Parse( File.ReadAllText( path ) ) : new JObject { ["Version"] = 0, ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray() };
                owner = defaults;
            }
            if( defaults["Files"] is not JObject list ) defaults["Files"] = list = new JObject();
            var count = 0;
            foreach( var (gamePath, data) in files ) {
                var game = gamePath.Trim().Replace( '\\', '/' ).ToLowerInvariant();
                if( game.Length == 0 ) continue;
                var relative = "files/" + game;
                var target = Path.Combine( folder, relative );
                Directory.CreateDirectory( Path.GetDirectoryName( target )! );
                File.WriteAllBytes( target, data );
                list[game] = relative.Replace( '/', '\\' );
                count++;
            }
            WriteJson( owner == meta ? metaPath : path, owner );
            return count;
        }
    }
}
