using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using VfxEditor.Utils;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A finished SlotFX mod, looked at from outside: which of its files are SlotFX's own (never written here) and which are plain
    /// effects that can be edited. Its format is not published and changes, so nothing is read out of it: a file can be edited only
    /// when everything speaks for it, and whatever is not understood is read-only. All ways of writing into a mod ask here first.
    /// </summary>
    public sealed class SlotFxMod {
        public string Source { get; private init; }
        /// <summary>False when only a mention of SlotFX was found; it is protected all the same.</summary>
        public bool Sure { get; private set; }

        /// <summary>Every file of the mod, as its lists name it, with why it is read-only; null for an effect that can be edited.</summary>
        public IReadOnlyDictionary<string, string> Files => files;
        private readonly Dictionary<string, string> files = new( StringComparer.OrdinalIgnoreCase );
        private readonly HashSet<string> Lists = new( StringComparer.OrdinalIgnoreCase );

        public int EditableCount => files.Values.Count( w => w == null );
        public bool Editable( string file ) => files.TryGetValue( Clean( file ), out var why ) && why == null;
        /// <summary>Whether a file is SlotFX's own or tied to it, so that it only works unchanged and with the rest.</summary>
        public bool Tied( string file ) => files.TryGetValue( Clean( file ), out var why ) && why is Container or Mentions or Bound;
        /// <summary>Why a file is read-only, in the user's language; empty for one that can be edited.</summary>
        public string Why( string file ) => files.TryGetValue( Clean( file ), out var why ) ? why == null ? "" : Gui.T( why ) : Gui.T( Unlisted );

        private const string Container = "SlotFX 的容器文件，只读¦SlotFX's own container file, read-only";
        private const string Unlisted = "没有选项列出它，可能是 SlotFX 要用的，只读¦No option lists it and SlotFX may need it, read-only";
        private const string NotEffect = "SlotFX 模组里只有特效能改，这个文件只读¦Only effects can be edited in a SlotFX mod; this file is read-only";
        private const string Mentions = "特效里提到了 SlotFX，可能是容器的一部分，只读¦The effect mentions SlotFX and may be part of the container, read-only";
        private const string Bound = "SlotFX 的容器里记着这个特效，改了可能对不上，只读¦SlotFX's container refers to this effect, and a change might not match it, read-only";
        private const string Unread = "本工具不能一字不差地读写这个特效，只读¦This effect cannot be read and written back exactly, read-only";
        private const string Broken = "模组的清单读不懂，全部只读¦The mod's lists cannot be read, so everything is read-only";

        public string About => Gui.T( Sure ? "SlotFX 模组¦SlotFX mod" : "可能是 SlotFX 模组¦Possibly a SlotFX mod" );
        public string Advice => Gui.T( "要改 SlotFX 自己的效果，请在“打包与 SlotFX”里改它的工程，再用 SlotFX Studio 重新生成¦To change SlotFX's own effects, edit the project under Pack & SlotFX and make the mod again with SlotFX Studio" );

        // ===== Recognising =====

        private static string Clean( string path ) => path.Replace( '\\', '/' ).TrimStart( '/' );
        private static bool IsList( string name ) => !name.Contains( '/' ) && name.EndsWith( ".json", StringComparison.OrdinalIgnoreCase );

        private static readonly byte[][] Names = [.. new[] { "slotfx", "SlotFX", "SlotFx", "SLOTFX", "Slotfx", "slotFX", "slotFx" }.SelectMany( n => new[] { Encoding.ASCII.GetBytes( n ), Encoding.Unicode.GetBytes( n ) } )];
        private static bool Mentioned( byte[] data ) => Names.Any( n => data.AsSpan().IndexOf( n ) >= 0 );

        /// <summary>What a mod folder or .pmp has to say about SlotFX; null when it is an ordinary mod, or no mod at all.</summary>
        public static SlotFxMod Of( string path ) {
            if( Directory.Exists( path ) ) return Look( path, Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories )
                .Select( f => (Clean( Path.GetRelativePath( path, f ) ), ( Func<byte[]> )( () => File.ReadAllBytes( f ) )) ) );
            if( !File.Exists( path ) ) return null;
            try {
                using var zip = ZipFile.OpenRead( path );
                return Look( path, zip.Entries.Where( e => !e.FullName.EndsWith( '/' ) && !e.FullName.EndsWith( '\\' ) ).Select( e => (Clean( e.FullName ), ( Func<byte[]> )( () => Bytes( e ) )) ) );
            }
            catch( InvalidDataException ) { return null; } // not an archive
        }

        private static byte[] Bytes( ZipArchiveEntry entry ) {
            using var stream = entry.Open();
            using var data = new MemoryStream();
            stream.CopyTo( data );
            return data.ToArray();
        }

        private static SlotFxMod Look( string source, IEnumerable<(string Name, Func<byte[]> Read)> all ) {
            var inside = all.GroupBy( f => f.Name, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First().Read, StringComparer.OrdinalIgnoreCase );
            var mod = new SlotFxMod { Source = source };

            // The lists: every "Files" there is, also in kinds of group this does not know
            var paths = new Dictionary<string, List<string>>( StringComparer.OrdinalIgnoreCase );
            bool broken = false, mentioned = inside.Keys.Any( SlotFx.Is );
            foreach( var name in inside.Keys.Where( IsList ) ) {
                mod.Lists.Add( name );
                var bytes = inside[name]();
                mentioned |= Mentioned( bytes );
                try {
                    using var reader = new JsonTextReader( new StreamReader( new MemoryStream( bytes ), Encoding.UTF8 ) ) { DateParseHandling = DateParseHandling.None };
                    foreach( var line in ( JToken.ReadFrom( reader ) as JContainer )?.DescendantsAndSelf().OfType<JProperty>().Where( p => p.Parent?.Parent is JProperty { Name: "Files" } && p.Value.Type == JTokenType.String ) ?? [] ) {
                        var file = Clean( line.Value.ToString() );
                        if( !paths.TryGetValue( file, out var list ) ) paths[file] = list = [];
                        list.Add( Clean( line.Name.Trim() ).ToLowerInvariant() );
                    }
                }
                catch( JsonException ) { broken = true; }
            }
            mod.Sure = paths.Values.Any( p => p.Any( g => g.StartsWith( "vfx/" ) && SlotFx.Is( g ) ) );
            mentioned |= mod.Sure || paths.Any( p => SlotFx.Is( p.Key ) || p.Value.Any( SlotFx.Is ) );

            var effects = new Dictionary<string, byte[]>( StringComparer.OrdinalIgnoreCase );
            foreach( var (name, read) in inside.Where( f => f.Key.EndsWith( ".avfx", StringComparison.OrdinalIgnoreCase ) || paths.TryGetValue( f.Key, out var to ) && to.Any( g => g.EndsWith( ".avfx" ) ) ) ) {
                var data = read();
                if( Mentioned( data ) ) (mentioned, mod.files[name]) = (true, Mentions);
                else effects[name] = data;
            }
            if( !mentioned ) return null;

            foreach( var name in inside.Keys.Concat( paths.Keys ).Where( n => !IsList( n ) ).Distinct( StringComparer.OrdinalIgnoreCase ) ) {
                var to = paths.GetValueOrDefault( name );
                var why = SlotFx.Is( name ) || to?.Any( SlotFx.Is ) == true ? Container
                    : mod.files.GetValueOrDefault( name ) ?? ( broken ? Broken
                    : to == null ? Unlisted
                    : !to.All( g => g.EndsWith( ".avfx" ) ) || !effects.TryGetValue( name, out var data ) ? NotEffect
                    : !Exact( data ) ? Unread : null );
                mod.files[name] = why;
            }

            // An effect the container knows by path or by contents is part of what it checks
            var open = mod.files.Where( f => f.Value == null ).Select( f => (File: f.Key, Marks: Marks( f.Key, paths[f.Key], effects[f.Key] )) ).ToList();
            foreach( var other in mod.files.Where( f => f.Value is Container or Unlisted or Mentions && inside.ContainsKey( f.Key ) ).Select( f => f.Key ).ToList() ) {
                if( open.Count == 0 ) break;
                var data = inside[other]();
                foreach( var known in open.Where( o => o.Marks.Any( m => data.AsSpan().IndexOf( m ) >= 0 ) ).ToList() ) {
                    mod.files[known.File] = Bound;
                    open.Remove( known );
                }
            }
            return mod;
        }

        /// <summary>What another file would hold if it referred to this one: its places, or a common hash of its contents.</summary>
        private static List<byte[]> Marks( string file, List<string> paths, byte[] data ) {
            List<byte[]> marks = [.. paths.Append( file ).SelectMany( p => new[] { p, p.Replace( '/', '\\' ) } ).Distinct().Select( Encoding.UTF8.GetBytes )];
            foreach( var hash in new[] { SHA256.HashData( data ), SHA1.HashData( data ), MD5.HashData( data ) } )
                marks.AddRange( [hash, Encoding.ASCII.GetBytes( Convert.ToHexString( hash ) ), Encoding.ASCII.GetBytes( Convert.ToHexString( hash ).ToLowerInvariant() )] );
            return marks;
        }

        private static bool Exact( byte[] data ) {
            try {
                var file = FormatRegistry.Parse( data, "vfx/effect.avfx", verify: true );
                try { return file is AvfxFormat.AvfxFile && file.Verified != VerifiedStatus.ERROR && file.ToBytes().AsSpan().SequenceEqual( data ); }
                finally { file.Dispose(); }
            }
            catch( Exception ) { return false; }
        }

        // ===== Asking before a change =====

        private ArgumentException Refuse( string file, string why ) => new( $"{About}：{file}: {Gui.T( why )}。{Advice}" );

        /// <summary>Stops a change to a file of the mod that is read-only.</summary>
        public void Demand( string file ) { if( !Editable( file ) ) throw Refuse( Clean( file ), Why( file ) ); }

        /// <summary>Stops a change to what the mod is made of: options, lists, files taken out.</summary>
        public ArgumentException Fixed() => Refuse( Path.GetFileName( Source.TrimEnd( '\\', '/' ) ), "它的选项和文件清单不能改，只能替换标为“可改”的特效¦its options and lists stay as they are; only effects marked editable can be replaced" );

        /// <summary>Contents that are to take an editable effect's place have to be an effect.</summary>
        public static void DemandEffect( string gamePath, byte[] data ) {
            if( SlotFx.Look( data ).Issues.FirstOrDefault( i => i.Error ) is { } issue ) throw new ArgumentException( $"{gamePath}: {issue.Message}" );
        }

        /// <summary>The folder of the installed mod a file is in; null when it is in none.</summary>
        private static string FolderOf( string file ) {
            for( var at = Path.GetDirectoryName( file ); !string.IsNullOrEmpty( at ); at = Path.GetDirectoryName( at ) )
                if( File.Exists( Path.Combine( at, "meta.json" ) ) || File.Exists( Path.Combine( at, "default_mod.json" ) ) ) return at;
            return null;
        }

        /// <summary>To be called before any file is written to a place the user chose. Refuses one that belongs to a SlotFX mod, but for its editable effects.</summary>
        public static void BeforeWrite( string path ) {
            var full = Path.GetFullPath( path );
            if( full.EndsWith( ".pmp", StringComparison.OrdinalIgnoreCase ) && Of( full ) is { } whole && File.Exists( full ) ) throw whole.Refuse( Path.GetFileName( full ), Whole );
            // A copy unpacked from the open mod stands for the file it came from
            if( EffectMod.EntryOf( full ) is { } entry ) EffectMod.Current.Slot?.Demand( entry.FilePath );
            else if( FolderOf( full ) is { } folder && Of( folder ) is { } mod ) mod.Demand( Path.GetRelativePath( folder, full ) );
        }
        private const string Whole = "不能覆盖它，请换个文件名¦it is not overwritten; choose another name";

        public static void Write( string path, byte[] data ) {
            BeforeWrite( path );
            // Beside it first: a full disk or a crash halfway leaves the file that was there whole
            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try {
                File.WriteAllBytes( temp, data );
                try { File.Move( temp, path, true ); }
                catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { File.WriteAllBytes( path, data ); } // in use by a program that lets it be written but not replaced
            }
            finally { File.Delete( temp ); }
        }

        /// <summary>The same for a save dialog: says why instead of throwing.</summary>
        public static bool TryWrite( string path, byte[] data ) {
            try {
                Write( path, data );
                return true;
            }
            catch( Exception e ) when( e is ArgumentException or IOException or UnauthorizedAccessException ) {
                Dalamud.ErrorNotification( e.Message );
                return false;
            }
        }

        /// <summary>
        /// Before a finished .pmp takes the place of another: when that one is a SlotFX mod, the new one must hold all its read-only
        /// files unchanged, wherever it keeps them. So a pack can be written again over itself, and nothing else can.
        /// </summary>
        public static void BeforeReplace( string existing, string made ) {
            if( !File.Exists( existing ) || Of( existing ) is not { } mod ) return;
            var have = Contents( made ).Values.ToHashSet();
            if( Contents( existing ).Any( f => !mod.Lists.Contains( f.Key ) && !mod.Editable( f.Key ) && !have.Contains( f.Value ) ) ) throw mod.Refuse( Path.GetFileName( existing ), Whole );
        }

        /// <summary>Checks a changed copy: all but the lists and the files meant to change must be as they were.</summary>
        public void DemandSame( string copy, IEnumerable<string> changed ) {
            var (before, after) = (Contents( Source ), Contents( copy ));
            var meant = changed.Select( Clean ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            foreach( var (name, hash) in before )
                if( !meant.Contains( name ) && !name.Equals( "meta.json", StringComparison.OrdinalIgnoreCase ) && after.GetValueOrDefault( name ) != hash ) throw new InvalidDataException( Gui.T( $"副本里的 {name} 变了，没有写出¦{name} changed in the copy; nothing was written" ) );
            if( after.Count != before.Count ) throw new InvalidDataException( Gui.T( "副本里的文件数变了，没有写出¦The copy has more or fewer files; nothing was written" ) );
        }

        private static Dictionary<string, string> Contents( string path ) {
            var found = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
            if( Directory.Exists( path ) ) {
                foreach( var file in Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories ) ) found[Clean( Path.GetRelativePath( path, file ) )] = Convert.ToHexString( SHA256.HashData( File.ReadAllBytes( file ) ) );
                return found;
            }
            using var zip = ZipFile.OpenRead( path );
            foreach( var entry in zip.Entries.Where( e => !e.FullName.EndsWith( '/' ) && !e.FullName.EndsWith( '\\' ) ) ) found[Clean( entry.FullName )] = Convert.ToHexString( SHA256.HashData( Bytes( entry ) ) );
            return found;
        }

        // ===== Exporting =====

        /// <summary>A file that would replace one of SlotFX's own from another mod breaks it just the same.</summary>
        public static IEnumerable<ModChecks.Issue> Issues( IEnumerable<ModExport.Item> items ) => items.Where( i => SlotFx.Is( i.GamePath ) )
            .Select( i => new ModChecks.Issue( true, i.GamePath, Gui.T( Container ) ) );

        /// <summary>The file of this mod an edited one goes back to, or why it cannot.</summary>
        public (ModExport.Item Item, ModChecks.Issue Issue) Place( ModPackage mod, ModExport.Item item ) {
            ModChecks.Issue No( string why ) => new( true, item.GamePath, $"{About}：{Gui.T( why )}" );
            if( item.Option.Length > 0 ) return (item, No( "不能加选项，请把它导出成新模组¦options cannot be added; export it as a new mod" ));
            var entry = item.Entry;
            if( entry == null ) {
                var places = mod.Entries.Where( e => e.GamePath == item.GamePath ).DistinctBy( e => Clean( e.FilePath ).ToLowerInvariant() ).ToList();
                if( places.Count == 0 ) return (item, No( "模组里没有这个文件，不能加进去，请导出成新模组¦the mod does not have this file and none can be added; export it as a new mod" ));
                if( places.Count > 1 ) return (item, No( "有几个选项都有它，请从模组里打开要改的那一个¦several options have it; open the one to change from the mod" ));
                entry = places[0];
            }
            return Editable( entry.FilePath ) ? (item with { Entry = entry }, null) : (item, No( Why( entry.FilePath ) ));
        }

        /// <summary>For the command line and AI clients.</summary>
        public JsonObject Describe() => new() {
            ["sure"] = Sure,
            ["editableEffects"] = new JsonArray( files.Where( f => f.Value == null ).Select( f => ( JsonNode )f.Key ).ToArray() ),
            ["readOnlyFiles"] = files.Values.Count( w => w != null ),
            ["note"] = $"{About}。只有标为 editable 的特效能改，其余只读 / only effects marked editable can be changed, everything else is read-only. {Advice}",
        };
    }
}
