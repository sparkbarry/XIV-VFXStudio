using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A mod installed in Penumbra's folder, edited in place: its options and the files each one replaces, files written
    /// into an option (a new one if asked), taken out or replaced, unused files cleaned away, and what is wrong with it.
    /// Every change keeps a backup first, outside the mod, and any backup can be put back.
    /// </summary>
    public static class ModFolder {
        /// <summary>An option of the mod. Group is "" for the files that are always on.</summary>
        public sealed record Option( string Group, string Name, string Type, string Json, int Index ) {
            public bool IsDefault => Group.Length == 0;
            public string Label => IsDefault ? Gui.T( "默认¦Default" ) : $"{Group} / {Name}";
            public bool Writable => IsDefault || Type is "Single" or "Multi";
        }

        /// <summary>One file an option replaces: the game path and where the file is in the mod.</summary>
        public sealed record Entry( Option Option, string GamePath, string Relative );

        public sealed class Layout {
            public string Folder = "", Name = "";
            public List<Option> Options = [];
            public List<Entry> Entries = [];
            /// <summary>Files in the mod's folder that no option uses.</summary>
            public List<string> Unused = [];
            /// <summary>Files the options name that are not there.</summary>
            public List<Entry> Missing = [];
            public IEnumerable<Entry> In( Option option ) => Entries.Where( e => e.Option == option );
        }

        // ===== Reading =====

        private static JObject Load( string path ) => JObject.Parse( File.ReadAllText( path ).TrimStart( '﻿' ) );
        private static void Save( string path, JToken json ) => File.WriteAllText( path, json.ToString( Formatting.Indented ), new UTF8Encoding( false ) );
        private static string Clean( string relative ) => relative.Replace( '\\', '/' ).TrimStart( '/' );
        private static string Game( string path ) => path.Trim().Replace( '\\', '/' ).ToLowerInvariant();

        /// <summary>Where the always-on files are kept: default_mod.json, or meta.json's DefaultData in newer mods.</summary>
        private static (string File, Func<JObject, JObject> Part) DefaultPlace( string folder ) {
            var meta = Path.Combine( folder, "meta.json" );
            if( !File.Exists( Path.Combine( folder, "default_mod.json" ) ) && File.Exists( meta ) && Load( meta )["DefaultData"] is JObject )
                return (meta, json => ( JObject )json["DefaultData"]);
            return (Path.Combine( folder, "default_mod.json" ), json => json);
        }

        public static Layout Read( string folder ) {
            if( !Directory.Exists( folder ) ) throw new DirectoryNotFoundException( $"找不到模组文件夹 / no such mod folder: {folder}" );
            var layout = new Layout { Folder = folder, Name = Path.GetFileName( folder.TrimEnd( '\\', '/' ) ) };
            var meta = Path.Combine( folder, "meta.json" );
            if( File.Exists( meta ) && Load( meta )["Name"]?.ToString() is { Length: > 0 } name ) layout.Name = name;

            var (defaults, part) = DefaultPlace( folder );
            var always = new Option( "", "Default", "Default", Path.GetFileName( defaults ), 0 );
            layout.Options.Add( always );
            if( File.Exists( defaults ) ) Add( layout, always, part( Load( defaults ) )["Files"] );

            foreach( var file in GroupFiles( folder ) ) {
                JObject group;
                try { group = Load( file ); }
                catch( Exception ) { continue; }
                var type = group["Type"]?.ToString() ?? "Single";
                if( group["Options"] is not JArray options ) continue;
                for( var i = 0; i < options.Count; i++ ) {
                    var option = new Option( group["Name"]?.ToString() ?? Path.GetFileNameWithoutExtension( file ), options[i]["Name"]?.ToString() ?? $"#{i}", type, Path.GetFileName( file ), i );
                    layout.Options.Add( option );
                    Add( layout, option, options[i]["Files"] );
                }
            }

            var used = layout.Entries.Select( e => e.Relative ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            layout.Missing = [.. layout.Entries.Where( e => !File.Exists( Path.Combine( folder, e.Relative ) ) )];
            layout.Unused = [.. Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories )
                .Select( f => Clean( Path.GetRelativePath( folder, f ) ) )
                .Where( f => f.Contains( '/' ) && !used.Contains( f ) && !f.StartsWith( "images/", StringComparison.OrdinalIgnoreCase ) ) // loose files at the top are the mod's own (meta, readme)
                .Order( StringComparer.OrdinalIgnoreCase )];
            return layout;
        }

        private static IEnumerable<string> GroupFiles( string folder ) => Directory.GetFiles( folder, "group_*.json" ).Order( StringComparer.OrdinalIgnoreCase );

        private static void Add( Layout layout, Option option, JToken files ) {
            if( files is not JObject map ) return;
            foreach( var (gamePath, file) in map ) if( file != null ) layout.Entries.Add( new( option, Game( gamePath ), Clean( file.ToString() ) ) );
        }

        // ===== Backups =====

        /// <summary>Where backups go; outside the mods, so Penumbra never sees them.</summary>
        public static string BackupRoot = StudioPaths.ModBackupsDir;
        private const int KeepBackups = 40;

        public sealed record Backup( string Folder, string Mod, DateTime Time, string Reason, int Files );

        /// <summary>Keeps the mod's lists and the files about to change; files that do not exist yet are noted, to be removed when it is put back.</summary>
        private static string Keep( string folder, string reason, IEnumerable<string> touched ) {
            var name = Path.GetFileName( folder.TrimEnd( '\\', '/' ) );
            var target = Path.Combine( BackupRoot, Safe( name ), DateTime.Now.ToString( "yyyyMMdd-HHmmss-fff" ) );
            Directory.CreateDirectory( target );
            var saved = new List<string>();
            var created = new List<string>();
            foreach( var relative in Directory.GetFiles( folder, "*.json" ).Select( Path.GetFileName ).Concat( touched.Select( Clean ) ).Distinct( StringComparer.OrdinalIgnoreCase ) ) {
                var source = Inside( folder, relative ); // before anything is changed
                if( !File.Exists( source ) ) { created.Add( relative ); continue; }
                var copy = Path.Combine( target, "files", relative );
                Directory.CreateDirectory( Path.GetDirectoryName( copy )! );
                File.Copy( source, copy, true );
                saved.Add( relative );
            }
            Save( Path.Combine( target, "backup.json" ), new JObject {
                ["Mod"] = folder, ["Time"] = DateTime.Now, ["Reason"] = reason, ["Saved"] = new JArray( saved ), ["Created"] = new JArray( created ),
            } );
            // Only so many are kept
            foreach( var old in Directory.GetDirectories( Path.GetDirectoryName( target )! ).Order().SkipLast( KeepBackups ) ) Directory.Delete( old, true );
            return target;
        }

        private static string Safe( string name ) => string.Concat( name.Select( c => Path.GetInvalidFileNameChars().Contains( c ) ? '_' : c ) );

        public static List<Backup> Backups( string folder ) {
            var place = Path.Combine( BackupRoot, Safe( Path.GetFileName( folder.TrimEnd( '\\', '/' ) ) ) );
            if( !Directory.Exists( place ) ) return [];
            var list = new List<Backup>();
            foreach( var dir in Directory.GetDirectories( place ).OrderDescending() ) {
                try {
                    var json = Load( Path.Combine( dir, "backup.json" ) );
                    list.Add( new( dir, json["Mod"]?.ToString() ?? folder, ( DateTime? )json["Time"] ?? Directory.GetCreationTime( dir ), json["Reason"]?.ToString() ?? "", ( json["Saved"] as JArray )?.Count ?? 0 ) );
                }
                catch( Exception ) { }
            }
            return list;
        }

        /// <summary>Puts the mod back as it was before a change (keeping how it is now as a backup of its own).</summary>
        public static void Restore( Backup backup ) {
            var json = Load( Path.Combine( backup.Folder, "backup.json" ) );
            var folder = backup.Mod;
            var saved = ( json["Saved"] as JArray )?.Select( s => s.ToString() ).ToList() ?? [];
            var created = ( json["Created"] as JArray )?.Select( s => s.ToString() ).ToList() ?? [];
            // A backup from before the mod was made anew would mix two versions of it
            if( SlotFxMod.Of( folder ) is { } slot && ( created.Count > 0 || saved.Any( s => !slot.Editable( s ) && !Same( Path.Combine( backup.Folder, "files", s ), Inside( folder, s ) ) ) ) ) throw slot.Fixed();
            Keep( folder, $"还原 {backup.Time:MM-dd HH:mm:ss} 之前¦Before restoring {backup.Time:MM-dd HH:mm:ss}", saved.Concat( created ) );
            foreach( var relative in created ) {
                var file = Inside( folder, relative );
                if( File.Exists( file ) ) File.Delete( file );
            }
            foreach( var relative in saved ) {
                var file = Inside( folder, relative );
                Directory.CreateDirectory( Path.GetDirectoryName( file )! );
                File.Copy( Path.Combine( backup.Folder, "files", relative ), file, true );
            }
            PenumbraLibrary.TellPenumbra( folder );
        }

        private static bool Same( string a, string b ) => File.Exists( a ) && File.Exists( b ) && File.ReadAllBytes( a ).AsSpan().SequenceEqual( File.ReadAllBytes( b ) );

        /// <summary>A path inside the mod's folder; never outside it, whatever a list says.</summary>
        private static string Inside( string folder, string relative ) {
            var root = Path.GetFullPath( folder ).TrimEnd( '\\', '/' ) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath( Path.Combine( root, Clean( relative ) ) );
            return full.StartsWith( root, StringComparison.OrdinalIgnoreCase ) ? full : throw new ArgumentException( $"路径在模组外 / outside the mod: {relative}" );
        }

        // ===== Writing =====

        /// <summary>
        /// Where a file of an option goes: a folder per option. When another option (or another game path) already uses that file,
        /// because the names differ only in signs ("Big +", "Big -") or Penumbra merged equal files, a numbered folder instead,
        /// so that writing into one option never changes another.
        /// </summary>
        private static string Place( Layout layout, string group, string option, string gamePath ) {
            bool Own( Entry e ) => e.GamePath == gamePath && Is( e.Option, group, option );
            var others = layout.Entries.Where( e => !Own( e ) ).Select( e => e.Relative ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            for( var n = 1; ; n++ ) {
                var number = n == 1 ? "" : $"_{n}";
                var place = group.Length == 0 ? $"files{number}/{gamePath}" : $"options/{Slug( group )}/{Slug( option )}{number}/{gamePath}";
                if( !others.Contains( place ) ) return place;
            }
        }

        private static bool Is( Option have, string group, string option ) => group.Length == 0 ? have.IsDefault
            : string.Equals( have.Group.Trim(), group, StringComparison.OrdinalIgnoreCase ) && string.Equals( have.Name.Trim(), option, StringComparison.OrdinalIgnoreCase );

        private static string Slug( string name ) {
            var slug = new string( [.. name.Trim().Select( c => char.IsLetterOrDigit( c ) ? char.ToLowerInvariant( c ) : '_' )] ).Trim( '_' );
            return slug.Length == 0 ? "option" : slug;
        }

        /// <summary>
        /// Writes files into an option: the always-on files (group ""), an option a group has, or a new option (and group).
        /// A file the option had for the same game path is replaced. Returns the backup made first.
        /// </summary>
        /// <param name="newGroupType">For a group that does not exist yet: Single (one option at a time) or Multi.</param>
        public static string Write( string folder, string group, string option, IEnumerable<(string GamePath, byte[] Data)> files, string newGroupType = "Single" ) {
            var items = files.Select( f => (Path: Game( f.GamePath ), f.Data) ).Where( f => f.Path.Length > 0 ).GroupBy( f => f.Path ).Select( g => g.Last() ).ToList();
            if( items.Count == 0 ) throw new ArgumentException( "没有要写入的文件 / nothing to write" );
            group = group.Trim();
            option = option.Trim();
            if( group.Length > 0 && option.Length == 0 ) throw new ArgumentException( "选项名不能为空 / the option needs a name" );
            var layout = Read( folder );
            var places = items.Select( i => Place( layout, group, option, i.Path ) ).ToList();
            // The files the option had for those paths go once nothing uses them: they are kept too
            var paths = items.Select( i => i.Path ).ToHashSet();
            var replaced = layout.Entries.Where( e => paths.Contains( e.GamePath ) && Is( e.Option, group, option ) )
                .Select( e => e.Relative ).ToList();
            if( items.Any( i => SlotFx.Is( i.Path ) ) && SlotFxMod.Of( folder ) == null ) throw new ArgumentException( Gui.T( "SlotFX 的容器文件不能写进别的模组¦SlotFX's own files are not written into another mod" ) );
            if( SlotFxMod.Of( folder ) is { } slot ) return WriteEffects( layout, slot, group, option, items );
            var backup = Keep( folder, $"写入 {items.Count} 个文件到 {( group.Length == 0 ? "默认" : $"{group} / {option}" )}¦{items.Count} files into {( group.Length == 0 ? "Default" : $"{group} / {option}" )}", places.Concat( replaced ) );

            JObject list;
            Action save;
            if( group.Length == 0 ) {
                var (file, part) = DefaultPlace( folder );
                var json = File.Exists( file ) ? Load( file ) : new JObject { ["Version"] = 0, ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray() };
                var owner = part( json );
                if( owner["Files"] is not JObject map ) owner["Files"] = map = [];
                list = map;
                save = () => Save( file, json );
            }
            else {
                var (file, json) = GroupFile( folder, group, newGroupType );
                var type = json["Type"]?.ToString() ?? "Single";
                if( type is not ("Single" or "Multi") ) throw new ArgumentException( $"{group} 是特殊分组（{type}），不能加文件 / cannot add files to a {type} group" );
                if( json["Options"] is not JArray options ) json["Options"] = options = [];
                var known = options.OfType<JObject>().FirstOrDefault( o => string.Equals( o["Name"]?.ToString()?.Trim(), option, StringComparison.OrdinalIgnoreCase ) );
                if( known == null ) {
                    if( type == "Multi" && options.Count >= 32 ) throw new ArgumentException( $"{group}: 选项太多 / too many options" );
                    known = new JObject { ["Name"] = option, ["Description"] = "", ["Priority"] = 0, ["Files"] = new JObject(), ["FileSwaps"] = new JObject(), ["Manipulations"] = new JArray() };
                    options.Add( known );
                    if( type == "Multi" ) json["DefaultSettings"] = ( ( ulong? )json["DefaultSettings"] ?? 0 ) | 1ul << ( options.Count - 1 );
                }
                if( known["Files"] is not JObject map ) known["Files"] = map = [];
                list = map;
                save = () => Save( file, json );
            }

            for( var i = 0; i < items.Count; i++ ) {
                var target = Inside( folder, places[i] );
                Directory.CreateDirectory( Path.GetDirectoryName( target )! );
                File.WriteAllBytes( target, items[i].Data );
                foreach( var old in list.Properties().Where( p => Game( p.Name ) == items[i].Path ).ToList() ) old.Remove();
                list[items[i].Path] = places[i].Replace( '/', '\\' );
            }
            save();
            DropUnused( folder, replaced ); // what the replaced lines pointed at, once nothing does
            PenumbraLibrary.TellPenumbra( folder );
            return backup;
        }

        /// <summary>Into a SlotFX mod: the contents of effects that may be edited, where they are. Its lists and every other file stay untouched.</summary>
        private static string WriteEffects( Layout layout, SlotFxMod slot, string group, string option, List<(string Path, byte[] Data)> items ) {
            var places = new List<string>();
            foreach( var (path, data) in items ) {
                if( layout.Entries.FirstOrDefault( e => e.GamePath == path && Is( e.Option, group, option ) ) is not { } entry ) throw slot.Fixed();
                slot.Demand( entry.Relative );
                if( layout.Entries.Any( e => e != entry && e.Relative.Equals( entry.Relative, StringComparison.OrdinalIgnoreCase ) ) )
                    throw new ArgumentException( $"{slot.About}：{path}: {Gui.T( "几个选项共用这个文件，改了会一起变。请改用“导出模组”更新副本¦several options share this file and would all change. Export an updated copy of the mod instead" )}" );
                SlotFxMod.DemandEffect( path, data );
                places.Add( entry.Relative );
            }
            var backup = Keep( layout.Folder, $"替换 {items.Count} 个特效¦{items.Count} effects replaced", places );
            for( var i = 0; i < items.Count; i++ ) File.WriteAllBytes( Inside( layout.Folder, places[i] ), items[i].Data );
            PenumbraLibrary.TellPenumbra( layout.Folder );
            return backup;
        }

        /// <summary>The group's file, made when there is none.</summary>
        private static (string File, JObject Json) GroupFile( string folder, string group, string type ) {
            foreach( var file in GroupFiles( folder ) ) {
                var json = Load( file );
                if( string.Equals( json["Name"]?.ToString()?.Trim(), group, StringComparison.OrdinalIgnoreCase ) ) return (file, json);
            }
            var number = GroupFiles( folder ).Count() + 1;
            var made = Path.Combine( folder, $"group_{number:000}_{Slug( group )}.json" );
            var priority = GroupFiles( folder ).Select( f => ( int? )Load( f )["Priority"] ?? 0 ).DefaultIfEmpty( 0 ).Max() + 1;
            var single = type != "Multi";
            return (made, new JObject {
                ["Version"] = 0, ["Name"] = group, ["Description"] = "", ["Image"] = "", ["Page"] = 0, ["Priority"] = priority, ["Type"] = single ? "Single" : "Multi",
                ["DefaultSettings"] = 0, ["Options"] = new JArray(),
            });
        }

        /// <summary>Takes a file out of an option (the file itself goes once no option uses it).</summary>
        public static string Remove( string folder, Entry entry ) {
            if( SlotFxMod.Of( folder ) is { } slot ) throw slot.Fixed();
            var backup = Keep( folder, $"移除 {entry.GamePath}（{entry.Option.Label}）¦Removed {entry.GamePath} ({entry.Option.Label})", [entry.Relative] );
            Edit( folder, entry.Option, list => {
                foreach( var line in list.Properties().Where( p => Game( p.Name ) == entry.GamePath ).ToList() ) line.Remove();
            } );
            DropUnused( folder, [entry.Relative] );
            PenumbraLibrary.TellPenumbra( folder );
            return backup;
        }

        /// <summary>Puts other contents into a file of an option (a model or texture made elsewhere, dropped on it).</summary>
        public static string Replace( string folder, Entry entry, byte[] data ) => Write( folder, entry.Option.Group, entry.Option.IsDefault ? "" : entry.Option.Name, [(entry.GamePath, data)] );

        private static void Edit( string folder, Option option, Action<JObject> change ) {
            var file = Path.Combine( folder, option.Json );
            var json = Load( file );
            JObject owner = option.IsDefault ? ( file.EndsWith( "meta.json", StringComparison.OrdinalIgnoreCase ) ? ( JObject )json["DefaultData"] : json )
                : ( JObject )( ( JArray )json["Options"] )[option.Index];
            if( owner["Files"] is not JObject list ) owner["Files"] = list = [];
            change( list );
            Save( file, json );
        }

        /// <summary>Deletes those of the files that no option names any more (they are in the backup just made).</summary>
        private static void DropUnused( string folder, IEnumerable<string> candidates ) {
            var used = Read( folder ).Entries.Select( e => e.Relative ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            foreach( var relative in candidates.Select( Clean ).Distinct( StringComparer.OrdinalIgnoreCase ) ) {
                if( used.Contains( relative ) ) continue;
                var file = Inside( folder, relative );
                if( File.Exists( file ) ) File.Delete( file );
            }
        }

        // ===== Checks =====

        /// <summary>What is wrong with the mod: missing files, files no option uses, and each file's own problems.</summary>
        public static List<ModChecks.Issue> Check( Layout layout ) {
            var issues = new List<ModChecks.Issue>();
            foreach( var entry in layout.Missing ) issues.Add( new( true, entry.GamePath, Gui.T( $"{entry.Option.Label} 列出了 {entry.Relative}，但文件不在¦{entry.Option.Label} lists {entry.Relative}, which is not there" ) ) );
            var slot = SlotFxMod.Of( layout.Folder );
            foreach( var file in layout.Unused ) issues.Add( new( false, file, slot != null ? slot.Why( file ) : Gui.T( "没有选项用到这个文件，可以清理掉¦No option uses this file; it can be cleaned away" ) ) );
            var known = layout.Entries.Select( e => e.GamePath ).ToHashSet();
            foreach( var entry in layout.Entries.Except( layout.Missing ).DistinctBy( e => e.Relative ) ) {
                if( FormatRegistry.Get( entry.GamePath ) == null || slot?.Editable( entry.Relative ) == false ) continue;
                try { issues.AddRange( ModChecks.Check( entry.GamePath, File.ReadAllBytes( Path.Combine( layout.Folder, entry.Relative ) ), p => known.Contains( p ) || Dalamud.GameFileExists( p ) ) ); }
                catch( Exception e ) { issues.Add( new( true, entry.GamePath, e.Message ) ); }
            }
            return issues;
        }

        /// <summary>Deletes the files no option uses, after a backup. Returns how many.</summary>
        public static int CleanUp( string folder ) {
            var unused = Read( folder ).Unused;
            if( unused.Count == 0 ) return 0;
            if( SlotFxMod.Of( folder ) is { } slot ) throw slot.Fixed(); // it may need files no option names
            Keep( folder, $"清理 {unused.Count} 个没用到的文件¦Cleaned {unused.Count} unused files", unused );
            foreach( var relative in unused ) File.Delete( Inside( folder, relative ) );
            foreach( var dir in Directory.GetDirectories( folder, "*", SearchOption.AllDirectories ).OrderByDescending( d => d.Length ) )
                if( !Directory.EnumerateFileSystemEntries( dir ).Any() ) Directory.Delete( dir );
            PenumbraLibrary.TellPenumbra( folder );
            return unused.Count;
        }
    }
}
