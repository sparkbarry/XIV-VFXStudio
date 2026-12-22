using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Writes Penumbra mods (.pmp): a new one from edited files, or a copy of the open mod with those files replaced and
    /// everything else (options, metadata) kept. Nothing is written unless every file passes <see cref="ModChecks"/>, and the
    /// result is read back and compared before it takes its final name.
    /// </summary>
    public static class ModExport {
        /// <summary>An edited file: the game path it replaces, and the mod file it came from when it came from one.</summary>
        /// <param name="Option">"group/option" the user can switch in Penumbra; empty for what is always on.</param>
        public sealed record Item( string GamePath, byte[] Data, ModPackage.Entry Entry = null, string Option = "" );

        public sealed record Info( string Name, string Author = "", string Version = "", string Description = "" );

        public sealed class Result {
            public string Output;
            public List<ModChecks.Issue> Issues = [];
            public List<string> Files = [];     // game paths written
            public List<string> Included = [];  // files of the open mod taken along because the others need them
            public List<string> Settings = [];  // changes to the game's tables that go along
            public bool Ok => Issues.All( i => !i.Error );
        }

        private static bool InGame( string path ) => Dalamud.GameFileExists( path );

        /// <summary>Files of the open mod that the items use and the game does not have, followed through effects and timelines.</summary>
        private static List<Item> Dependencies( List<Item> items ) {
            var known = items.Select( i => i.GamePath ).ToHashSet();
            var result = new List<Item>();
            var queue = new Queue<Item>( items );
            while( queue.Count > 0 ) {
                var item = queue.Dequeue();
                if( FormatRegistry.Get( item.GamePath ) == null ) continue;
                List<string> references;
                try {
                    var file = FormatRegistry.Parse( item.Data, item.GamePath, verify: false );
                    references = [.. ModChecks.References( file )];
                    file.Dispose();
                }
                catch( Exception ) { continue; } // the checks report it
                // A skill's timeline needs its animations, which go by the same name for every race.
                if( SkillTimeline.IsSkill( item.GamePath ) && EffectMod.Current != null )
                    references.AddRange( EffectMod.Current.Entries.Select( e => e.GamePath ).Where( p => p.EndsWith( $"/{item.GamePath[13..^4]}.pap" ) ).Distinct() );
                foreach( var path in references ) {
                    if( InGame( path ) && !path.EndsWith( ".pap" ) || EffectMod.Current?.Find( path ) is not { } entry || !known.Add( path ) ) continue;
                    var found = new Item( path, EffectMod.Current.Read( entry ) );
                    result.Add( found );
                    queue.Enqueue( found );
                }
            }
            return result;
        }

        /// <summary>The files with everything they need from the open mod, checked as for an export.</summary>
        public static (List<Item> Files, List<ModChecks.Issue> Issues) Collect( IEnumerable<Item> files ) {
            var items = files.Select( f => f with { GamePath = f.GamePath.Trim().Replace( '\\', '/' ).ToLowerInvariant() } ).ToList();
            if( items.Count == 0 ) throw new ArgumentException( "没有改动可以推送 / nothing to send" );
            var all = items.Concat( Dependencies( items ) ).ToList();
            var known = all.Select( i => i.GamePath ).ToHashSet();
            return (all, [.. SlotFxMod.Issues( items ), .. all.SelectMany( i => ModChecks.Check( i.GamePath, i.Data, p => known.Contains( p ) || InGame( p ) ) )]);
        }

        /// <summary>Checks the files, and unless only checking, writes the mod.</summary>
        /// <param name="intoOpenMod">Write a copy of the open mod with the files replaced, instead of a new mod.</param>
        public static Result Export( string output, Info info, IEnumerable<Item> files, bool intoOpenMod, bool overwrite = false, bool checkOnly = false ) {
            var items = files.Select( f => f with { GamePath = f.GamePath.Trim().Replace( '\\', '/' ).ToLowerInvariant(), Option = ( f.Option ?? "" ).Trim(), Entry = string.IsNullOrWhiteSpace( f.Option ) ? f.Entry : null } ).ToList(); // an option is a version of its own
            if( items.Count == 0 ) throw new ArgumentException( "没有要导出的文件 / nothing to export" );
            foreach( var twice in items.GroupBy( i => (i.GamePath, i.Option) ).Where( g => g.Count() > 1 && !( intoOpenMod && g.All( i => i.Entry != null ) ) ) ) throw new ArgumentException( $"两个文件都要替换 {twice.Key} / two files for one path" );
            foreach( var item in items.Where( i => i.Option.Length > 0 && Parts( i.Option ) == null ) )
                throw new ArgumentException( $"分组要写成 组名/选项名；名字里带斜杠时写成 组名 / 选项名 / expected group/option: {item.Option}" );
            var source = intoOpenMod ? EffectMod.Current ?? throw new ArgumentException( "没有打开的模组 / no mod is open" ) : null;

            var result = new Result();
            var slot = source?.Slot;
            if( slot == null ) result.Issues.AddRange( SlotFxMod.Issues( items ) );
            else for( var i = 0; i < items.Count; i++ ) {
                (items[i], var issue) = slot.Place( source, items[i] );
                if( issue != null ) result.Issues.Add( issue );
            }
            var extra = intoOpenMod ? [] : Dependencies( items );
            result.Included = [.. extra.Select( i => i.GamePath )];
            var all = items.Concat( extra ).ToList();
            var known = all.Select( i => i.GamePath ).ToHashSet();
            foreach( var item in all ) result.Issues.AddRange( ModChecks.Check( item.GamePath, item.Data, p => known.Contains( p ) || InGame( p ) || source?.Find( p ) != null ) );
            result.Files = [.. all.Select( i => i.GamePath )];
            // A copy of a mod has its own already; only what is new to it needs them.
            var settings = GearSettings.For( result.Files.Where( f => source == null || source.Find( f ) == null ), source ?? EffectMod.Current, result.Issues );
            result.Settings = [.. settings.Select( GearSettings.Describe )];
            if( !result.Ok || checkOnly ) return result;

            var full = Path.GetFullPath( output );
            if( !full.EndsWith( ".pmp", StringComparison.OrdinalIgnoreCase ) ) full += ".pmp";
            if( EffectMod.Current != null && string.Equals( full, Path.GetFullPath( EffectMod.Current.Source ), StringComparison.OrdinalIgnoreCase ) )
                throw new ArgumentException( "不能覆盖正在打开的原模组，请换个文件名 / refusing to overwrite the mod that is open" );
            if( File.Exists( full ) && !overwrite ) throw new ArgumentException( $"{full} 已存在 / exists" );
            Directory.CreateDirectory( Path.GetDirectoryName( full )! );
            var temp = full + ".tmp";
            try {
                // Option folders of the open mod stay as they are.
                var first = 1 + ( source?.Entries.Select( e => e.FilePath.Split( '/' ) is ["options", var n, ..] && int.TryParse( n, out var i ) ? i : 0 ).DefaultIfEmpty( 0 ).Max() ?? 0 );
                if( source != null ) WriteCopy( temp, source, info, items, first, settings );
                else WriteNew( temp, info, all, first, settings );
                Verify( temp, all, source == null, first );
                slot?.DemandSame( temp, items.Select( i => i.Entry.FilePath ) );
                SlotFxMod.BeforeReplace( full, temp );
                File.Move( temp, full, overwrite );
            }
            finally { File.Delete( temp ); }
            result.Output = full;
            ModWatch.Record( full, result.Files );
            return result;
        }

        private static void Write( ZipArchive zip, string name, byte[] data ) {
            using var stream = zip.CreateEntry( name, CompressionLevel.Optimal ).Open();
            stream.Write( data );
        }

        private static void Write( ZipArchive zip, string name, JToken json ) => Write( zip, name, new UTF8Encoding( false ).GetBytes( json.ToString( Formatting.Indented ) ) );

        // Where new files go inside the archive. Penumbra's lists use backslashes.
        private static string Packed( string gamePath ) => "files/" + gamePath;

        // Versions of one file sit in a folder per option.
        private static string Packed( Item item, List<Item> all, int first ) => item.Option.Length == 0 ? Packed( item.GamePath )
            : $"options/{all.Select( i => i.Option ).Where( o => o.Length > 0 ).Distinct().ToList().IndexOf( item.Option ) + first}/{item.GamePath}";

        private static JObject Files( IEnumerable<Item> items, List<Item> all, int first ) => new( items.Select( i => new JProperty( i.GamePath, Packed( i, all, first ).Replace( '/', '\\' ) ) ) );

        private static void WriteNew( string path, Info info, List<Item> items, int first, List<JObject> settings ) {
            using var zip = ZipFile.Open( path, ZipArchiveMode.Create );
            Write( zip, "meta.json", new JObject {
                ["FileVersion"] = 3, ["Name"] = info.Name, ["Author"] = info.Author, ["Description"] = info.Description, ["Version"] = string.IsNullOrWhiteSpace( info.Version ) ? "1.0.0" : info.Version, ["Website"] = "", ["ModTags"] = new JArray(),
            } );
            Write( zip, "default_mod.json", new JObject {
                ["Version"] = 0, ["Files"] = Files( items.Where( i => i.Option.Length == 0 ), items, first ), ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray( settings ),
            } );
            var number = 0;
            foreach( var group in Groups( items ) ) Write( zip, GroupFile( ++number, group.Key ), NewGroup( group, items, first, number, false ) );
            foreach( var item in items ) Write( zip, Packed( item, items, first ), item.Data );
        }

        /// <summary>"group/option", or "group / option" when the names have slashes themselves.</summary>
        public static (string Group, string Name)? Parts( string option ) {
            var at = option.IndexOf( " / ", StringComparison.Ordinal ) is var spaced and >= 0 ? spaced + 1 : option.Count( c => c == '/' ) == 1 ? option.IndexOf( '/' ) : -1;
            if( at < 0 ) return null;
            string group = option[..at].Trim(), name = option[( at + 1 )..].Trim();
            return group.Length > 0 && name.Length > 0 ? (group, name) : null;
        }

        private static IEnumerable<IGrouping<string, Item>> Groups( IEnumerable<Item> items ) => items.Where( i => i.Option.Length > 0 ).GroupBy( i => Parts( i.Option ).Value.Group );

        private static string GroupFile( int number, string name ) => $"group_{number:000}_{new string( [.. name.ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '_' )] )}.json";

        private static JObject NewOption( string name, JObject files ) => new() {
            ["Name"] = name, ["Description"] = "", ["Priority"] = 0, ["Files"] = files, ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray(),
        };

        /// <param name="orNone">Begin with an option that leaves things as they are.</param>
        private static JObject NewGroup( IGrouping<string, Item> group, List<Item> items, int first, int priority, bool orNone ) {
            var options = group.GroupBy( i => Parts( i.Option ).Value.Name ).ToList();
            // Options that replace the same file exclude each other; others can all be on.
            var single = group.GroupBy( i => i.GamePath ).Any( g => g.Count() > 1 );
            var list = new JArray( options.Select( o => NewOption( o.Key, Files( o, items, first ) ) ) );
            if( single && orNone ) list.Insert( 0, NewOption( "原来的 Original", [] ) );
            return new JObject {
                ["Version"] = 0, ["Name"] = group.Key, ["Description"] = "", ["Image"] = "", ["Page"] = 0, ["Priority"] = priority, ["Type"] = single ? "Single" : "Multi",
                ["DefaultSettings"] = single ? orNone ? 1 : 0 : ( 1L << Math.Min( options.Count, 32 ) ) - 1,
                ["Options"] = list,
            };
        }

        /// <summary>Puts files in an option of a group the mod already has, adding the option if it is new.</summary>
        private static void Extend( JObject group, IGrouping<string, Item> added, List<Item> items, int first ) {
            var type = group["Type"]?.ToString() ?? "Single";
            if( type is not ("Single" or "Multi") || group["Options"] is not JArray options ) throw new ArgumentException( $"模组里的 {added.Key} 是特殊分组，不能加文件，请换个组名 / cannot add files to this kind of group" );
            foreach( var option in added.GroupBy( i => Parts( i.Option ).Value.Name ) ) {
                var files = Files( option, items, first );
                if( options.OfType<JObject>().FirstOrDefault( o => o["Name"]?.ToString().Trim() == option.Key ) is not { } known ) {
                    if( type == "Multi" && options.Count >= 32 ) throw new ArgumentException( $"{added.Key}: 选项太多 / too many options" );
                    if( type == "Multi" ) group["DefaultSettings"] = ( ( ulong? )group["DefaultSettings"] ?? 0 ) | 1ul << options.Count;
                    options.Add( NewOption( option.Key, files ) );
                    continue;
                }
                if( known["Files"] is not JObject list ) known["Files"] = list = [];
                foreach( var file in files.Properties() ) {
                    foreach( var old in list.Properties().Where( f => f.Name.Replace( '\\', '/' ).Equals( file.Name, StringComparison.OrdinalIgnoreCase ) ).ToList() ) old.Remove();
                    list[file.Name] = file.Value;
                }
            }
        }

        private static void WriteCopy( string path, ModPackage source, Info info, List<Item> items, int first, List<JObject> settings ) {
            if( source.IsArchive ) File.Copy( source.Source, path, true );
            else ZipFile.CreateFromDirectory( source.Source, path );
            using var zip = ZipFile.Open( path, ZipArchiveMode.Update );
            ZipArchiveEntry Find( string name ) => zip.Entries.FirstOrDefault( e => e.FullName.Replace( '\\', '/' ).Equals( name.Replace( '\\', '/' ), StringComparison.OrdinalIgnoreCase ) );
            void Replace( string name, byte[] data ) {
                var old = Find( name );
                using var stream = ( old ?? zip.CreateEntry( name, CompressionLevel.Optimal ) ).Open();
                stream.SetLength( 0 );
                stream.Write( data );
            }
            JObject Json( string name ) {
                if( Find( name ) is not { } entry ) return null;
                using var reader = new JsonTextReader( new StreamReader( entry.Open(), Encoding.UTF8 ) ) { DateParseHandling = DateParseHandling.None };
                return JObject.Load( reader );
            }

            var added = new List<Item>();
            foreach( var item in items ) {
                // An edited file of the mod goes back where it came from; anything else gets a file of its own, since packed
                // files are often shared by several paths.
                if( item.Option.Length > 0 ) Replace( Packed( item, items, first ), item.Data );
                else if( item.Entry != null ) Replace( item.Entry.FilePath, item.Data );
                else {
                    Replace( Packed( item.GamePath ), item.Data );
                    added.Add( item );
                }
            }
            var meta = Json( "meta.json" );
            foreach( var name in zip.Entries.Select( e => e.FullName ).Where( n => !n.Contains( '/' ) && n.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) && n != "meta.json" ).ToList() )
                if( added.Count > 0 && Json( name ) is { } json && Remap( json, added ) ) Replace( name, new UTF8Encoding( false ).GetBytes( json.ToString( Formatting.Indented ) ) );
            if( meta != null ) Remap( meta, added );
            added.RemoveAll( i => source.Find( i.GamePath ) != null );
            if( meta != null ) {
                if( !string.IsNullOrWhiteSpace( info.Name ) ) meta["Name"] = info.Name;
                if( !string.IsNullOrWhiteSpace( info.Version ) ) meta["Version"] = info.Version;
                // A copy that keeps the original's identifier would be taken for the same mod.
                if( meta["Identifier"] != null ) meta["Identifier"] = Guid.NewGuid().ToString();
            }
            if( added.Count > 0 ) {
                // Newer mods keep their default files in meta.json.
                var inMeta = meta?["DefaultData"] is JObject;
                var defaults = inMeta ? ( JObject )meta["DefaultData"] : Json( "default_mod.json" ) ?? new JObject { ["Version"] = 0 };
                if( defaults["Files"] is not JObject list ) defaults["Files"] = list = new JObject();
                foreach( var item in added ) list[item.GamePath] = Packed( item.GamePath ).Replace( '/', '\\' );
                if( settings.Count > 0 ) defaults["Manipulations"] = new JArray( ( defaults["Manipulations"] as JArray ?? [] ).Concat( settings ) );
                if( !inMeta ) Replace( "default_mod.json", new UTF8Encoding( false ).GetBytes( defaults.ToString( Formatting.Indented ) ) );
            }
            // Groups are files of their own, or in meta.json in newer mods.
            var text = new UTF8Encoding( false );
            var files = zip.Entries.Select( e => e.FullName ).Where( n => !n.Contains( '/' ) && n.StartsWith( "group_", StringComparison.OrdinalIgnoreCase ) && n.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) ).ToList();
            var groups = files.Select( n => (File: n, Group: Json( n )) ).Concat( ( meta?["Groups"] as JArray ?? [] ).OfType<JObject>().Select( g => (File: ( string )null, Group: g) ) ).ToList();
            foreach( var group in Groups( items ) ) {
                var (file, known) = groups.FirstOrDefault( g => g.Group["Name"]?.ToString().Trim() == group.Key );
                if( known != null ) Extend( known, group, items, first );
                else {
                    // Above the others, so that it wins where they replace the same file.
                    known = NewGroup( group, items, first, 1 + groups.Select( g => ( int? )g.Group["Priority"] ?? 0 ).DefaultIfEmpty( 0 ).Max(), group.Any( i => source.Find( i.GamePath ) != null ) );
                    if( meta?["Groups"] is JArray inside ) inside.Add( known );
                    else file = GroupFile( 1 + files.Select( n => int.TryParse( n.Split( '_' ).ElementAtOrDefault( 1 ), out var i ) ? i : 0 ).DefaultIfEmpty( 0 ).Max(), group.Key );
                    if( file != null ) files.Add( file );
                    groups.Add( (file, known) );
                }
                if( file != null ) Replace( file, text.GetBytes( known.ToString( Formatting.Indented ) ) );
            }
            if( meta != null ) Replace( "meta.json", new UTF8Encoding( false ).GetBytes( meta.ToString( Formatting.Indented ) ) );
        }

        /// <summary>Points every option that already replaces one of the paths at its new file.</summary>
        private static bool Remap( JObject json, List<Item> items ) {
            var changed = false;
            foreach( var entry in json.Descendants().OfType<JProperty>().Where( p => p.Parent?.Parent is JProperty { Name: "Files" } ).ToList() ) {
                if( items.FirstOrDefault( i => i.GamePath == entry.Name.Replace( '\\', '/' ).ToLowerInvariant() ) is not { } item ) continue;
                entry.Value = Packed( item.GamePath ).Replace( '/', '\\' );
                changed = true;
            }
            return changed;
        }

        /// <summary>Opens the written mod the way Penumbra would and compares every file.</summary>
        private static void Verify( string path, List<Item> items, bool fresh, int first ) {
            using var mod = ModPackage.Open( path );
            foreach( var item in items ) {
                var entry = fresh || item.Option.Length > 0 ? mod.Entries.FirstOrDefault( e => e.GamePath == item.GamePath && e.FilePath.Replace( '\\', '/' ) == Packed( item, items, first ) )
                    : item.Entry != null ? mod.Entries.FirstOrDefault( e => e.FilePath == item.Entry.FilePath ) : mod.Find( item.GamePath );
                if( entry == null || !mod.Read( entry ).AsSpan().SequenceEqual( item.Data ) ) throw new InvalidDataException( $"写出的模组里 {item.GamePath} 读回来不一致 / does not read back from the written mod" );
            }
        }
    }
}
