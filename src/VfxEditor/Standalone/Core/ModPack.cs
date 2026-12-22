using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A Penumbra mod being put together: what is always on, and groups of options to choose from. It starts empty or from
    /// other mods, and is written as a new .pmp. Files are kept by their contents in <see cref="Store"/>, so the lists are small:
    /// every step back is a copy of them, and the pack is still there after a restart. Mods that were read are never changed.
    /// </summary>
    public sealed class ModPack {
        /// <summary>A file and the game path it takes the place of.</summary>
        public sealed class PackFile {
            public string GamePath = "";
            /// <summary>Its name in the store.</summary>
            public string Stored = "";
            /// <summary>The file it was made from; stays on this computer.</summary>
            public string From = "";
            /// <summary>Taken from a finished mod, which has the table settings it needs.</summary>
            public bool FromMod;
            /// <summary>Came with a finished SlotFX effect, whose files check each other.</summary>
            public bool Slot;
            /// <summary>Stays as it is, together with the rest of that effect.</summary>
            public bool Whole => Slot && FromMod;
        }

        public sealed class Option {
            public string Id = NewId(), Name = "", Description = "", Image = "";
            public int Priority;
            /// <summary>Chosen when the mod is first installed.</summary>
            public bool On;
            public List<PackFile> Files = [];
            public JObject Swaps = [];
            public JArray Settings = [];
            /// <summary>What else the mod it came from says about it.</summary>
            public JObject Rest = [];
        }

        public sealed class Group {
            public string Id = NewId(), Name = "", Description = "", Image = "", Type = "Single";
            public int Priority, Page;
            public List<Option> Options = [];
            public JObject Rest = [];
            /// <summary>A kind this does not edit (combinations, IMC variants), kept as it came. Its files point into the store.</summary>
            public JObject Kept;
            public bool Multi => Type == "Multi";
        }

        /// <summary>A file no option names, that has to stay where it was in the mod.</summary>
        public sealed record Extra( string Path, string Stored );

        /// <summary>The same through every change, so that installing again updates the mod instead of adding another.</summary>
        public string Id = NewId();
        public string Name = "", Author = "", Version = "1.0.0", Website = "", Description = "", Image = "";
        public List<string> Tags = [];
        public JObject Rest = [];
        public Option Always = new() { Id = "always", On = true };
        public List<Group> Groups = [];
        public List<Extra> Extras = [];

        public const int MostOptions = 32;
        private static string NewId() => Guid.NewGuid().ToString( "N" )[..12];

        public IEnumerable<(Group Group, Option Option)> Options => Groups.Where( g => g.Kept == null ).SelectMany( g => g.Options.Select( o => (g, o) ) ).Prepend( (null, Always) );
        public Option Find( string id ) => Options.FirstOrDefault( o => o.Option.Id == id ).Option;
        public Group FindGroup( string id ) => Groups.Find( g => g.Id == id );
        public Group GroupOf( Option option ) => Groups.Find( g => g.Options.Contains( option ) );
        public string Label( Option option ) => option == Always ? Gui.T( "总是启用¦Always on" ) : $"{GroupOf( option )?.Name} / {option.Name}";
        public bool Empty => Groups.Count == 0 && Always.Files.Count == 0 && Always.Settings.Count == 0 && Always.Swaps.Count == 0;

        // ===== The store =====

        public static string Folder => StudioPaths.Ensure( Path.Combine( StudioPaths.LocalRoot, "pack" ) );
        private static string Store => StudioPaths.Ensure( Path.Combine( Folder, "files" ) );
        private static string DraftPath => Path.Combine( Folder, "pack.json" );

        public static string PathOf( string stored ) => Path.Combine( Store, Path.GetFileName( stored ) );
        public static byte[] Read( string stored ) => File.ReadAllBytes( PathOf( stored ) );
        public static long Size( string stored ) => new FileInfo( PathOf( stored ) ) is { Exists: true } file ? file.Length : -1;

        public static string Keep( byte[] data, string name ) {
            var extension = new string( [.. Path.GetExtension( name ).ToLowerInvariant().Where( c => c == '.' || char.IsAsciiLetterOrDigit( c ) )] );
            var stored = Hash( data ) + extension;
            var path = PathOf( stored );
            if( File.Exists( path ) ) {
                File.SetLastWriteTimeUtc( path, DateTime.UtcNow );
                return stored;
            }
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes( temp, data );
            File.Move( temp, path, true );
            return stored;
        }

        /// <summary>Whether a stored file holds these contents, by the hash in its name.</summary>
        public static bool Holds( string stored, string hash ) => stored.StartsWith( hash, StringComparison.Ordinal );

        public static string Hash( byte[] data ) => Convert.ToHexString( SHA256.HashData( data ) )[..40].ToLowerInvariant();

        /// <summary>A copy under its own name, to open in an editor.</summary>
        public static string Copy( PackFile file ) {
            var folder = StudioPaths.Ensure( Path.Combine( Folder, "open", Path.GetFileNameWithoutExtension( file.Stored )[..12] ) );
            var path = Path.Combine( folder, Path.GetFileName( file.GamePath ) is { Length: > 0 } name && name.IndexOfAny( Path.GetInvalidFileNameChars() ) < 0 ? name : file.Stored );
            File.Copy( PathOf( file.Stored ), path, true );
            return path;
        }

        // ===== The draft =====

        public JObject ToJson() {
            static JObject Of( Option o ) => new() {
                ["Id"] = o.Id, ["Name"] = o.Name, ["Description"] = o.Description, ["Image"] = o.Image, ["Priority"] = o.Priority, ["On"] = o.On, ["Swaps"] = o.Swaps.DeepClone(), ["Settings"] = o.Settings.DeepClone(), ["Rest"] = o.Rest.DeepClone(),
                ["Files"] = new JArray( o.Files.Select( f => new JObject { ["GamePath"] = f.GamePath, ["Stored"] = f.Stored, ["FromMod"] = f.FromMod, ["Slot"] = f.Slot, ["From"] = f.From } ) ),
            };
            return new JObject {
                ["Id"] = Id, ["Name"] = Name, ["Author"] = Author, ["Version"] = Version, ["Website"] = Website, ["Description"] = Description, ["Image"] = Image, ["Tags"] = new JArray( Tags ), ["Rest"] = Rest.DeepClone(), ["Always"] = Of( Always ),
                ["Extras"] = new JArray( Extras.Select( e => new JObject { ["Path"] = e.Path, ["Stored"] = e.Stored } ) ),
                ["Groups"] = new JArray( Groups.Select( g => new JObject {
                    ["Id"] = g.Id, ["Name"] = g.Name, ["Description"] = g.Description, ["Image"] = g.Image, ["Type"] = g.Type, ["Priority"] = g.Priority, ["Page"] = g.Page, ["Rest"] = g.Rest.DeepClone(), ["Kept"] = g.Kept?.DeepClone(),
                    ["Options"] = new JArray( g.Options.Select( Of ) ),
                } ) ),
            };
        }

        public static ModPack FromJson( JObject json ) {
            static string Text( JToken t, string key ) => t[key]?.ToString() ?? "";
            static JObject Object( JToken t, string key ) => t[key] is JObject o ? ( JObject )o.DeepClone() : [];
            static Option Of( JToken o ) => new() {
                Id = Text( o, "Id" ), Name = Text( o, "Name" ), Description = Text( o, "Description" ), Image = Text( o, "Image" ), Priority = ( int? )o["Priority"] ?? 0, On = ( bool? )o["On"] ?? false, Swaps = Object( o, "Swaps" ), Settings = o["Settings"] is JArray s ? ( JArray )s.DeepClone() : [], Rest = Object( o, "Rest" ),
                Files = [.. ( o["Files"] as JArray ?? [] ).Select( f => new PackFile { GamePath = Text( f, "GamePath" ), Stored = Text( f, "Stored" ), From = Text( f, "From" ), FromMod = ( bool? )f["FromMod"] ?? false, Slot = ( bool? )f["Slot"] ?? SlotFx.Is( Text( f, "GamePath" ) ) } )],
            };
            return new() {
                Id = Text( json, "Id" ) is { Length: > 0 } id ? id : NewId(), Name = Text( json, "Name" ), Author = Text( json, "Author" ), Version = Text( json, "Version" ), Website = Text( json, "Website" ), Description = Text( json, "Description" ), Image = Text( json, "Image" ),
                Tags = [.. ( json["Tags"] as JArray ?? [] ).Select( t => t.ToString() )], Rest = Object( json, "Rest" ), Always = json["Always"] is JObject always ? Of( always ) : new() { Id = "always", On = true },
                Extras = [.. ( json["Extras"] as JArray ?? [] ).Select( e => new Extra( Text( e, "Path" ), Text( e, "Stored" ) ) )],
                Groups = [.. ( json["Groups"] as JArray ?? [] ).Select( g => new Group {
                    Id = Text( g, "Id" ), Name = Text( g, "Name" ), Description = Text( g, "Description" ), Image = Text( g, "Image" ), Type = Text( g, "Type" ), Priority = ( int? )g["Priority"] ?? 0, Page = ( int? )g["Page"] ?? 0, Rest = Object( g, "Rest" ), Kept = g["Kept"] as JObject,
                    Options = [.. ( g["Options"] as JArray ?? [] ).Select( Of )],
                } )],
            };
        }

        public ModPack Clone() => FromJson( ToJson() );

        public void SaveDraft() {
            var temp = DraftPath + ".tmp";
            File.WriteAllText( temp, ToJson().ToString( Formatting.None ), new UTF8Encoding( false ) );
            File.Move( temp, DraftPath, true );
        }

        /// <summary>The pack as it was left; files that nothing has used for some days go.</summary>
        public static ModPack LoadDraft() {
            ModPack pack = new();
            try { if( File.Exists( DraftPath ) ) pack = FromJson( Parse( File.ReadAllBytes( DraftPath ) ) ); }
            catch( Exception e ) {
                Dalamud.Error( e, "Mod pack draft" );
                File.Copy( DraftPath, DraftPath + ".bad", true );
                return pack; // its files stay
            }
            var used = pack.AllStored().ToHashSet( StringComparer.OrdinalIgnoreCase );
            foreach( var file in Directory.GetFiles( Store ) ) if( !used.Contains( Path.GetFileName( file ) ) && File.GetLastWriteTimeUtc( file ) < DateTime.UtcNow.AddDays( -3 ) ) try { File.Delete( file ); } catch( IOException ) { }
            return pack;
        }

        private IEnumerable<string> AllStored() => Options.SelectMany( o => o.Option.Files.Select( f => f.Stored ).Append( o.Option.Image ) ).Concat( Groups.Select( g => g.Image ) ).Append( Image ).Concat( Extras.Select( e => e.Stored ) )
            .Concat( Groups.Where( g => g.Kept != null ).SelectMany( g => KeptFiles( g.Kept ).Select( f => f.Value.ToString() ) ) ).Where( s => s.Length > 0 );

        // ===== Reading a mod =====

        private static JObject Parse( byte[] data ) {
            using var reader = new JsonTextReader( new StreamReader( new MemoryStream( data ), Encoding.UTF8 ) ) { DateParseHandling = DateParseHandling.None };
            return JObject.Load( reader );
        }

        public static string Clean( string path ) => ( path ?? "" ).Trim().Replace( '\\', '/' ).TrimStart( '/' );
        public static string Game( string path ) => Clean( path ).ToLowerInvariant();

        private static IEnumerable<JProperty> KeptFiles( JObject kept ) => kept.Descendants().OfType<JProperty>().Where( p => p.Parent?.Parent is JProperty { Name: "Files" } && p.Value.Type == JTokenType.String );

        /// <summary>The game paths a kept group replaces.</summary>
        public static IEnumerable<string> PathsOf( Group group ) => group.Kept == null ? group.Options.SelectMany( o => o.Files.Select( f => f.GamePath ) ) : KeptFiles( group.Kept ).Select( p => Game( p.Name ) ).Distinct();

        /// <summary>Reads a .pmp or a mod folder with all its options. Notes say what was left behind.</summary>
        public static ModPack Open( string path, List<string> notes ) {
            ZipArchive zip = null;
            try {
                Dictionary<string, Func<byte[]>> files = new( StringComparer.OrdinalIgnoreCase );
                if( Directory.Exists( path ) ) foreach( var file in Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories ) ) files[Clean( Path.GetRelativePath( path, file ) )] = () => File.ReadAllBytes( file );
                else {
                    zip = ZipFile.OpenRead( path );
                    foreach( var entry in zip.Entries.Where( e => !e.FullName.EndsWith( '/' ) ) ) files[Clean( entry.FullName )] = () => {
                        using var stream = entry.Open();
                        using var data = new MemoryStream();
                        stream.CopyTo( data );
                        return data.ToArray();
                    };
                }
                return Open( files, notes, path );
            }
            finally { zip?.Dispose(); }
        }

        private static ModPack Open( Dictionary<string, Func<byte[]>> files, List<string> notes, string path ) {
            var pack = new ModPack();
            var finished = SlotFxMod.Of( path );
            var manifests = files.Keys.Where( f => !f.Contains( '/' ) && f.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) && ( f.Equals( "meta.json", StringComparison.OrdinalIgnoreCase ) || f.Equals( "default_mod.json", StringComparison.OrdinalIgnoreCase ) || f.StartsWith( "group_", StringComparison.OrdinalIgnoreCase ) ) ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            if( manifests.Count == 0 ) throw new InvalidDataException( Gui.T( "这不是 Penumbra 模组：里面没有 meta.json 或 default_mod.json¦Not a Penumbra mod: no meta.json or default_mod.json in it" ) );
            var known = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
            var missing = 0;
            string Take( string relative ) {
                relative = Clean( relative );
                if( known.TryGetValue( relative, out var stored ) ) return stored;
                if( !files.TryGetValue( relative, out var read ) ) return null;
                return known[relative] = Keep( read(), relative );
            }
            string Picture( JToken owner ) => owner["Image"]?.ToString() is { Length: > 0 } image && !image.Contains( "://" ) ? Take( image ) ?? "" : "";
            static JObject Without( JObject json, params string[] keys ) {
                json = ( JObject )json.DeepClone();
                foreach( var key in keys ) json.Remove( key );
                return json;
            }
            Option Of( JObject json, bool on ) {
                var option = new Option { Name = json["Name"]?.ToString() ?? "", Description = json["Description"]?.ToString() ?? "", Image = Picture( json ), Priority = ( int? )json["Priority"] ?? 0, On = on, Swaps = json["FileSwaps"] is JObject swaps ? ( JObject )swaps.DeepClone() : [], Settings = json["Manipulations"] is JArray settings ? ( JArray )settings.DeepClone() : [], Rest = Without( json, "Name", "Description", "Image", "Priority", "Files", "FileSwaps", "Manipulations" ) };
                foreach( var (game, file) in json["Files"] as JObject ?? [] ) {
                    if( file == null ) continue;
                    if( Take( file.ToString() ) is { } stored ) option.Files.Add( new() { GamePath = Game( game ), Stored = stored, FromMod = true, Slot = finished?.Tied( file.ToString() ) == true } );
                    else missing++;
                }
                return option;
            }
            void Add( JObject json ) {
                var type = json["Type"]?.ToString() ?? "Single";
                var group = new Group { Name = json["Name"]?.ToString() ?? "", Description = json["Description"]?.ToString() ?? "", Image = Picture( json ), Type = type, Priority = ( int? )json["Priority"] ?? 0, Page = ( int? )json["Page"] ?? 0 };
                if( type is not ("Single" or "Multi") ) {
                    group.Kept = ( JObject )json.DeepClone();
                    foreach( var file in KeptFiles( group.Kept ).ToList() ) {
                        if( Take( file.Value.ToString() ) is { } stored ) file.Value = stored;
                        else { missing++; file.Remove(); }
                    }
                }
                else {
                    var chosen = ( ulong? )json["DefaultSettings"] ?? 0;
                    group.Rest = Without( json, "Name", "Description", "Image", "Type", "Priority", "Page", "Options", "DefaultSettings" );
                    if( ( int? )group.Rest["Version"] == 0 ) group.Rest.Remove( "Version" );
                    foreach( var (option, i) in ( json["Options"] as JArray ?? [] ).OfType<JObject>().Select( ( o, i ) => (o, i) ) ) group.Options.Add( Of( option, group.Multi ? i < 64 && ( chosen & 1ul << i ) != 0 : chosen == ( ulong )i ) );
                }
                pack.Groups.Add( group );
            }

            var meta = files.TryGetValue( "meta.json", out var about ) ? Parse( about() ) : [];
            pack.Name = meta["Name"]?.ToString() ?? Path.GetFileNameWithoutExtension( path );
            pack.Author = meta["Author"]?.ToString() ?? "";
            pack.Version = meta["Version"]?.ToString() ?? "";
            pack.Website = meta["Website"]?.ToString() ?? "";
            pack.Description = meta["Description"]?.ToString() ?? "";
            pack.Image = Picture( meta );
            pack.Tags = [.. ( meta["ModTags"] as JArray ?? [] ).Select( t => t.ToString() )];
            pack.Rest = Without( meta, "Name", "Author", "Version", "Website", "Description", "Image", "ModTags", "FileVersion", "DefaultData", "Groups", "Identifier" );
            foreach( var always in new[] { meta["DefaultData"] as JObject, files.TryGetValue( "default_mod.json", out var defaults ) ? Parse( defaults() ) : null }.OfType<JObject>() ) {
                var read = Of( always, true );
                read.Id = "always";
                if( ( int? )read.Rest["Version"] == 0 ) read.Rest.Remove( "Version" ); // written again
                (read.Name, read.Description) = ("", "");
                if( pack.Always.Files.Count == 0 && pack.Always.Settings.Count == 0 && pack.Always.Swaps.Count == 0 ) pack.Always = read;
                else pack.Always.Files.AddRange( read.Files.Where( f => pack.Always.Files.All( k => k.GamePath != f.GamePath ) ) );
            }
            foreach( var group in ( meta["Groups"] as JArray ?? [] ).OfType<JObject>() ) Add( group );
            foreach( var name in manifests.Where( n => n.StartsWith( "group_", StringComparison.OrdinalIgnoreCase ) ).Order( StringComparer.OrdinalIgnoreCase ) ) Add( Parse( files[name]() ) );

            // What no option names: a SlotFX mod may need it; in any other only the files at the top (a readme) and pictures stay
            var slot = SlotFx.In( pack ) || files.Keys.Any( SlotFx.Is );
            var dropped = 0;
            foreach( var name in files.Keys.Where( f => !manifests.Contains( f ) && !known.ContainsKey( f ) ) ) {
                if( slot || !name.Contains( '/' ) || name.StartsWith( "images/", StringComparison.OrdinalIgnoreCase ) ) pack.Extras.Add( new( name, Keep( files[name](), name ) ) );
                else dropped++;
            }
            if( missing > 0 ) notes.Add( Gui.T( $"{missing} 个文件在清单里但包里没有，已跳过¦{missing} listed files are not in the mod and were skipped" ) );
            if( dropped > 0 ) notes.Add( Gui.T( $"{dropped} 个没有选项使用的文件没有带进来¦{dropped} files no option uses were left out" ) );
            return pack;
        }

        // ===== Putting mods together =====

        /// <summary>A name the others do not have yet: "Colour", "Colour 2".</summary>
        public static string Free( string name, IEnumerable<string> taken ) {
            var used = taken.ToHashSet( StringComparer.OrdinalIgnoreCase );
            if( !used.Contains( name ) ) return name;
            for( var n = 2; ; n++ ) if( !used.Contains( $"{name} {n}" ) ) return $"{name} {n}";
        }

        /// <summary>Everything of another mod beside what is here. Returns how many files that are always on were replaced.</summary>
        public int Add( ModPack other ) {
            var replaced = Put( Always, other.Always );
            foreach( var group in other.Groups ) {
                group.Name = Free( group.Name, Groups.Select( g => g.Name ) );
                if( group.Kept != null ) group.Kept["Name"] = group.Name;
                Groups.Add( group );
            }
            Join( other );
            return replaced;
        }

        private static int Put( Option to, Option from ) {
            var paths = from.Files.Select( f => f.GamePath ).ToHashSet();
            var replaced = to.Files.RemoveAll( f => paths.Contains( f.GamePath ) );
            to.Files.AddRange( from.Files );
            foreach( var swap in from.Swaps.Properties() ) to.Swaps[swap.Name] = swap.Value.DeepClone();
            foreach( var setting in from.Settings.OfType<JObject>() ) Set( to.Settings, setting );
            return replaced;
        }

        // Of two settings for the same thing the later one counts
        public static void Set( JArray settings, JObject setting ) {
            foreach( var old in settings.Where( s => JToken.DeepEquals( Target( s ), Target( setting ) ) ).ToList() ) old.Remove();
            settings.Add( setting.DeepClone() );
        }

        /// <summary>What a setting is about, without the value it gives it.</summary>
        private static JToken Target( JToken setting ) {
            var target = setting.DeepClone();
            if( target["Manipulation"] is JObject what ) foreach( var value in new[] { "Entry", "Value" } ) what.Remove( value );
            return target;
        }

        private void Join( ModPack other ) {
            foreach( var extra in other.Extras ) if( Extras.All( e => !e.Path.Equals( extra.Path, StringComparison.OrdinalIgnoreCase ) ) ) Extras.Add( extra );
            Tags = [.. Tags.Concat( other.Tags ).Distinct( StringComparer.OrdinalIgnoreCase )];
            foreach( var rest in other.Rest.Properties() ) if( Rest[rest.Name] == null ) Rest[rest.Name] = rest.Value.DeepClone();
            if( Name.Length == 0 ) (Name, Author, Version, Website, Description, Image) = (other.Name, other.Author, other.Version, other.Website, other.Description, other.Image);
        }

        /// <summary>Another mod as one option, the way it looks when it is first installed.</summary>
        /// <param name="left">Groups that cannot become part of an option.</param>
        public Option AddAsOption( ModPack other, Group group, string name, out List<string> left ) {
            var option = new Option { Name = Free( name, group.Options.Select( o => o.Name ) ), Description = other.Description, Image = other.Image };
            Put( option, other.Always );
            foreach( var from in other.Groups.Where( g => g.Kept == null ).OrderBy( g => g.Priority ) ) foreach( var on in ( from.Multi ? from.Options.Where( o => o.On ).OrderBy( o => o.Priority ) : from.Options.Where( o => o == Chosen( from ) ) ) ) Put( option, on );
            left = [.. other.Groups.Where( g => g.Kept != null ).Select( g => g.Name )];
            group.Options.Add( option );
            if( !group.Multi && group.Options.Count == 1 ) option.On = true;
            var name1 = Name;
            Join( other );
            Name = name1; // the pack keeps its own name; this is only one of its options
            return option;
        }

        /// <summary>The option a single choice starts with.</summary>
        public static Option Chosen( Group group ) => group.Options.Find( o => o.On ) ?? group.Options.FirstOrDefault();

        public Group AddGroup( string name, bool multi ) {
            var group = new Group { Name = Free( name, Groups.Select( g => g.Name ) ), Type = multi ? "Multi" : "Single", Priority = Groups.Select( g => g.Priority ).DefaultIfEmpty( 0 ).Max() + 1 };
            Groups.Add( group );
            return group;
        }

        public static Option AddOption( Group group, string name ) {
            var option = new Option { Name = Free( name, group.Options.Select( o => o.Name ) ), On = group.Multi || group.Options.Count == 0 };
            group.Options.Add( option );
            return option;
        }

        public static void SetFile( Option option, string gamePath, byte[] data ) {
            var path = Game( gamePath );
            var stored = Keep( data, path );
            if( option.Files.Find( f => f.GamePath == path ) is { } known ) (known.Stored, known.FromMod) = (stored, false);
            else option.Files.Add( new() { GamePath = path, Stored = stored } );
        }

        // ===== Checks =====

        private static readonly string[] Roots = ["chara", "vfx", "bg", "bgcommon", "cut", "common", "ui", "sound", "music", "shader", "exd", "game_script"];

        /// <summary>A problem, and the option (or group) it is in.</summary>
        public sealed record Problem( bool Error, string Where, string Message, string Path = "" );

        /// <summary>What is wrong with the pack itself. Quick enough to ask after every change.</summary>
        public List<Problem> Check() {
            var found = new List<Problem>();
            void Bad( string where, string text, string path = "" ) => found.Add( new( true, where, Gui.T( text ), path ) );
            void Note( string where, string text, string path = "" ) => found.Add( new( false, where, Gui.T( text ), path ) );
            if( string.IsNullOrWhiteSpace( Name ) ) Bad( "", "模组还没有名称¦The mod has no name" );
            foreach( var twice in Groups.GroupBy( g => g.Name.Trim(), StringComparer.OrdinalIgnoreCase ).Where( g => g.Count() > 1 && g.Key.Length > 0 ) ) Bad( twice.Last().Id, $"有 {twice.Count()} 个组都叫“{twice.Key}”，Penumbra 只认得其中一个¦{twice.Count()} groups are called \"{twice.Key}\"; Penumbra takes only one" );
            foreach( var group in Groups ) {
                if( string.IsNullOrWhiteSpace( group.Name ) ) Bad( group.Id, "选项组没有名称¦The group has no name" );
                if( group.Kept != null ) continue;
                if( group.Options.Count == 0 ) Bad( group.Id, $"“{group.Name}”里没有选项¦\"{group.Name}\" has no options" );
                if( group.Multi && group.Options.Count > MostOptions ) Bad( group.Id, $"多选组最多 {MostOptions} 个选项，现在有 {group.Options.Count} 个¦A multiple choice takes at most {MostOptions} options; this has {group.Options.Count}" );
                foreach( var twice in group.Options.GroupBy( o => o.Name.Trim(), StringComparer.OrdinalIgnoreCase ).Where( g => g.Count() > 1 && g.Key.Length > 0 ) ) Bad( twice.Last().Id, $"“{group.Name}”里有 {twice.Count()} 个选项都叫“{twice.Key}”¦\"{group.Name}\" has {twice.Count()} options called \"{twice.Key}\"" );
                if( !group.Multi ) continue;
                foreach( var both in group.Options.SelectMany( o => o.Files.Select( f => (o, f.GamePath) ) ).GroupBy( f => (f.GamePath, f.o.Priority) ).Where( g => g.Count() > 1 ) )
                    Note( both.Last().o.Id, $"多选组“{group.Name}”里 {string.Join( "、", both.Select( b => b.o.Name ) )} 替换同一个文件，同时打开时只有一个生效。改成单选，或给它们不同的优先级¦{string.Join( ", ", both.Select( b => b.o.Name ) )} replace the same file; with both on only one counts. Make it a single choice, or give them different priorities", both.Key.GamePath );
            }
            foreach( var (group, option) in Options ) {
                if( group != null && string.IsNullOrWhiteSpace( option.Name ) ) Bad( option.Id, $"“{group.Name}”里有选项没有名称¦An option of \"{group.Name}\" has no name" );
                foreach( var twice in option.Files.GroupBy( f => f.GamePath ).Where( g => g.Count() > 1 && g.Key.Length > 0 ) ) Bad( option.Id, "这个游戏路径在同一个选项里出现了两次¦This game path is in the option twice", twice.Key );
                var blank = false;
                foreach( var file in option.Files ) {
                    if( file.GamePath.Length == 0 ) { if( !blank ) Bad( option.Id, $"有 {option.Files.Count( f => f.GamePath.Length == 0 )} 个文件还没填要替换的游戏路径¦{option.Files.Count( f => f.GamePath.Length == 0 )} files have no game path to replace yet" ); blank = true; }
                    else if( !file.GamePath.Contains( '/' ) || file.GamePath.Split( '/' ).Any( p => p.Length == 0 || p is "." or ".." || p.IndexOfAny( Path.GetInvalidFileNameChars() ) >= 0 ) ) Bad( option.Id, "这不是有效的游戏路径，应类似 vfx/common/eff/xxx.avfx¦Not a game path; it looks like vfx/common/eff/xxx.avfx", file.GamePath );
                    else if( !Roots.Contains( file.GamePath.Split( '/' )[0] ) ) Note( option.Id, "游戏里没有这个顶层文件夹，路径可能写错了¦The game has no such top folder; the path may be wrong", file.GamePath );
                    if( TexImport.IsGame( file.GamePath ) && TexImport.Is( file.Stored ) && !TexImport.IsGame( file.Stored ) ) Bad( option.Id, "这还是普通图片，没有转成 .tex，请重新选一次文件¦Still a plain picture, not made a .tex; choose the file again", file.GamePath );
                    if( Size( file.Stored ) < 0 ) Bad( option.Id, "文件的内容找不到了，请重新加入¦The file's contents are gone; add it again", file.GamePath );
                }
            }
            if( Empty ) Bad( "", "还没有加入任何文件¦Nothing has been added yet" );
            return found;
        }

        /// <summary>Checks the contents of every file, one at a step, so that a large mod does not hold up the window. Also adds what gear effects need.</summary>
        public IEnumerable<(float Done, List<Problem> Found)> CheckFiles() {
            var known = Options.SelectMany( o => o.Option.Files.Select( f => f.GamePath ) ).Concat( Groups.Where( g => g.Kept != null ).SelectMany( PathsOf ) ).ToHashSet();
            var files = Options.SelectMany( o => o.Option.Files.Select( f => (o.Option, File: f) ) ).DistinctBy( f => (f.File.GamePath, f.File.Stored) ).ToList();
            for( var i = 0; i < files.Count; i++ ) {
                var (option, file) = files[i];
                List<Problem> found = [];
                if( ( file.Slot || SlotFx.Is( file.GamePath ) ) && !file.FromMod ) found = [new( true, option.Id, "SlotFX 成品的文件被换过或是单独加入的，可能已经不能用。请把整个成品 .pmp 重新加进来¦This file of a finished SlotFX effect was replaced or added by itself and may not work. Add the whole finished .pmp again", file.GamePath )];
                else if( !SlotFx.Is( file.GamePath ) && FormatRegistry.Get( file.GamePath ) != null ) {
                    try { found = [.. ModChecks.Check( file.GamePath, Read( file.Stored ), p => known.Contains( p ) || Dalamud.GameFileExists( p ) )
                        // Packed byte for byte: one that another tool wrote and this one would write otherwise is only worth a word, if it was added by hand
                        .Where( p => !file.FromMod || !p.Message.Contains( "read-back" ) ).Select( p => p.Message.Contains( "read-back" )
                            ? new Problem( false, option.Id, "本工具不能一字不差地写回它，会按原样打包。别的软件做的文件常有这种情况，一般能用¦This tool would write it differently, so it is packed as it is. Common for files other tools made, and usually fine", file.GamePath )
                            : new Problem( p.Error && !file.FromMod, option.Id, p.Message, p.Path ) )]; }
                    catch( Exception e ) { found = [new( !file.FromMod, option.Id, e.Message, file.GamePath )]; }
                }
                yield return (( i + 1f ) / files.Count, found);
            }
            foreach( var (_, option) in Options.ToList() ) {
                var issues = new List<ModChecks.Issue>();
                var there = option.Settings.Select( s => Target( s ).ToString( Formatting.None ) ).ToHashSet();
                foreach( var setting in GearSettings.For( option.Files.Where( f => !f.FromMod && !GearSettings.Shown( f.GamePath, option.Settings ) ).Select( f => f.GamePath ), null, issues ) ) if( there.Add( Target( setting ).ToString( Formatting.None ) ) ) option.Settings.Add( setting );
                if( issues.Count > 0 ) yield return (1, [.. issues.Select( i => new Problem( i.Error, option.Id, i.Message, i.Path ) )]);
            }
        }

        // ===== Writing =====

        private static string Slug( string name ) {
            var slug = new string( [.. name.Trim().Select( c => char.IsLetterOrDigit( c ) ? char.ToLowerInvariant( c ) : '_' )] ).Trim( '_' );
            return slug.Length > 24 ? slug[..24].TrimEnd( '_' ) : slug;
        }

        /// <summary>Writes the .pmp, reads it back and compares every option before it takes its name.</summary>
        public void Write( string output, Action<float> progress = null ) {
            var temp = $"{output}.{Guid.NewGuid():N}.tmp";
            Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( output ) )! );
            try {
                using( var zip = ZipFile.Open( temp, ZipArchiveMode.Create ) ) WriteTo( zip, progress );
                Compare( temp );
                SlotFxMod.BeforeReplace( output, temp );
                File.Move( temp, output, true );
            }
            finally { File.Delete( temp ); }
        }

        private void WriteTo( ZipArchive zip, Action<float> progress ) {
            var places = new Dictionary<string, string>(); // stored → where it is in the mod: equal files are there once
            var taken = Extras.Select( e => e.Path ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            var total = AllStored().Distinct().Count();
            void Data( string name, byte[] data ) {
                using var stream = zip.CreateEntry( name, CompressionLevel.Optimal ).Open();
                stream.Write( data );
            }
            void Json( string name, JObject json ) => Data( name, new UTF8Encoding( false ).GetBytes( json.ToString( Formatting.Indented ) ) );
            string Place( string stored, string wanted ) {
                if( places.TryGetValue( stored, out var place ) ) return place;
                for( var n = 2; !taken.Add( place ??= wanted ); n++ ) place = $"{Path.ChangeExtension( wanted, null )}_{n}{Path.GetExtension( wanted )}";
                Data( place, Read( stored ) );
                places[stored] = place;
                progress?.Invoke( places.Count / ( float )Math.Max( 1, total ) );
                return place;
            }
            string Picture( string stored ) => stored.Length == 0 ? "" : Place( stored, $"images/{stored}" ).Replace( '/', '\\' );
            JObject Of( Option option, string folder ) {
                var json = ( JObject )option.Rest.DeepClone();
                if( option != Always ) (json["Name"], json["Description"], json["Priority"], json["Image"]) = (option.Name.Trim(), option.Description, option.Priority, Picture( option.Image ));
                json["Files"] = new JObject( option.Files.Select( f => new JProperty( f.GamePath, Place( f.Stored, $"{folder}/{f.GamePath}" ).Replace( '/', '\\' ) ) ) );
                json["FileSwaps"] = option.Swaps.DeepClone();
                json["Manipulations"] = option.Settings.DeepClone();
                return json;
            }

            foreach( var extra in Extras ) Data( extra.Path, Read( extra.Stored ) );
            var meta = ( JObject )Rest.DeepClone();
            (meta["FileVersion"], meta["Name"], meta["Author"], meta["Description"], meta["Version"], meta["Website"], meta["Image"]) = (3, Name.Trim(), Author, Description, string.IsNullOrWhiteSpace( Version ) ? "1.0.0" : Version.Trim(), Website, Picture( Image ));
            meta["ModTags"] = new JArray( Tags );
            Json( "meta.json", meta );
            var always = Of( Always, "files" );
            always["Version"] ??= 0;
            Json( "default_mod.json", always );
            for( var i = 0; i < Groups.Count; i++ ) {
                var group = Groups[i];
                JObject json;
                if( group.Kept != null ) {
                    json = ( JObject )group.Kept.DeepClone();
                    foreach( var file in KeptFiles( json ).ToList() ) file.Value = Place( file.Value.ToString(), $"options/{i + 1}_{Slug( group.Name )}/{Game( file.Name )}" ).Replace( '/', '\\' );
                    json["Name"] = group.Name.Trim();
                    if( group.Priority != ( ( int? )json["Priority"] ?? 0 ) ) json["Priority"] = group.Priority;
                    if( group.Page != ( ( int? )json["Page"] ?? 0 ) ) json["Page"] = group.Page;
                }
                else {
                    json = ( JObject )group.Rest.DeepClone();
                    json["Version"] ??= 0;
                    (json["Name"], json["Description"], json["Image"], json["Page"], json["Priority"], json["Type"]) = (group.Name.Trim(), group.Description, Picture( group.Image ), group.Page, group.Priority, group.Type);
                    json["DefaultSettings"] = group.Multi ? group.Options.Select( ( o, n ) => o.On && n < 64 ? 1ul << n : 0 ).Aggregate( 0ul, ( a, b ) => a | b ) : ( ulong )Math.Max( 0, group.Options.IndexOf( Chosen( group ) ) );
                    json["Options"] = new JArray( group.Options.Select( ( o, n ) => Of( o, $"options/{i + 1}_{Slug( group.Name )}/{n + 1}_{Slug( o.Name )}" ) ) );
                }
                Json( $"group_{i + 1:000}_{Slug( group.Name )}.json", json );
            }
        }

        private void Compare( string path ) {
            using var mod = ModPackage.Open( path );
            var known = mod.Entries.ToLookup( e => (e.Option, e.GamePath) );
            var read = new Dictionary<string, string>();
            foreach( var (group, option) in Options ) foreach( var file in option.Files ) {
                var where = group == null ? "default" : $"{group.Name.Trim()} / {option.Name.Trim()}";
                var entry = known[(where, file.GamePath)].FirstOrDefault();
                if( entry == null || ( read.TryGetValue( entry.FilePath, out var hash ) ? hash : read[entry.FilePath] = Hash( mod.Read( entry ) ) ) != Path.GetFileNameWithoutExtension( file.Stored ) )
                    throw new InvalidDataException( Gui.T( $"写出的模组里 {where} 的 {file.GamePath} 读回来不一致¦{file.GamePath} of {where} does not read back from the written mod" ) );
            }
        }
    }
}
