using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli {
    /// <summary>
    /// vfx slotfx-check: a made-up SlotFX mod, attacked in every way the editor, the command line and AI clients can write. After each
    /// refused attempt every file must still be what it was. The mod only imitates the published paths: no real one was at hand.
    /// Needs no game. With names of mods after it, says what it makes of them (they are only read).
    /// </summary>
    internal static class SlotFxCheck {
        private const string Entry = "vfx/common/eff/slotfx3s08m0053.avfx", Plain = "vfx/custom/plain.avfx", Known = "vfx/custom/known.avfx", Junk = "vfx/custom/junk.avfx", Twice = "vfx/custom/twice.avfx", Named = "vfx/custom/named.avfx", Texture = "vfx/custom/a.atex";

        private static byte[] Changed( byte[] data, float by ) {
            var file = ( AvfxFile )FormatRegistry.Parse( data, Plain, verify: false );
            file.Main.RevisedValuesPosX.SetAssigned( true );
            file.Main.RevisedValuesPosX.Value = by;
            var bytes = file.ToBytes();
            file.Dispose();
            return bytes;
        }

        private static void Make( string folder, byte[] effect, bool slot, string about = "" ) {
            void Put( string name, byte[] data ) { var to = Path.Combine( folder, name ); Directory.CreateDirectory( Path.GetDirectoryName( to )! ); File.WriteAllBytes( to, data ); }
            void Text( string name, string text ) => Put( name, Encoding.UTF8.GetBytes( text ) );
            var known = Changed( effect, 7 );
            Put( "files/plain.avfx", effect );
            Put( "files/known.avfx", known );
            Put( "files/junk.avfx", [1, 2, 3] );
            Put( "files/a.atex", [4, 5, 6] );
            Put( "files/twice.avfx", Changed( effect, 8 ) );
            Put( "other/label.bin", [9, .. slot ? SHA256.HashData( known ) : [], 9] ); // no list names it
            var own = "";
            if( slot ) {
                Put( "files/entry.avfx", [0x58, 0x46, 0x56, 0x41, 1, 2, 3, 4] );
                Put( "files/named.avfx", [.. effect, .. Encoding.ASCII.GetBytes( "vfx/texture/SlotFX/x.atex" )] );
                own = $"\"{Entry}\": \"files\\\\entry.avfx\", \"{Named}\": \"files\\\\named.avfx\", ";
            }
            Text( "meta.json", $$"""{ "FileVersion": 3, "Name": "Ring", "Author": "a", "Description": "{{about}}", "Version": "1.0", "Extra": { "When": "2026-01-02T03:04:05Z" } }""" );
            Text( "default_mod.json", $$"""{ "Files": { {{own}}"{{Plain}}": "files\\plain.avfx", "{{Known}}": "files\\known.avfx", "{{Junk}}": "files\\junk.avfx", "{{Texture}}": "files\\a.atex" }, "FileSwaps": {}, "Manipulations": [] }""" );
            Text( "group_001_look.json", $$"""{ "Name": "Look", "Type": "Single", "Options": [ { "Name": "one", "Files": { "{{Twice}}": "files\\twice.avfx" } }, { "Name": "two", "Files": { "{{Twice}}": "files\\twice.avfx" } } ] }""" );
        }

        public static int Run( List<string> mods ) {
            var problems = 0;
            foreach( var path in mods ) {
                var found = SlotFxMod.Of( path );
                Console.WriteLine( found == null ? $"{path}: not a SlotFX mod" : $"{path}: {found.About}, {found.EditableCount} editable, {found.Files.Count - found.EditableCount} read-only" );
                foreach( var (file, _) in found?.Files ?? new Dictionary<string, string>() ) Console.WriteLine( $"  {( found.Editable( file ) ? "editable " : "read-only" )} {file}  {found.Why( file )}" );
            }

            var work = Directory.CreateTempSubdirectory( "vfx-slotfx-" ).FullName;
            var backups = ModFolder.BackupRoot;
            try {
                ModFolder.BackupRoot = Path.Combine( work, "backups" );
                // As if chosen by hand: a Penumbra that happens to run is left alone
                PenumbraLibrary.Override = Directory.CreateDirectory( Path.Combine( work, "library" ) ).FullName;
                void Fail( string text ) { problems++; Console.WriteLine( $"FAIL {text}" ); }
                void True( bool good, string text ) { if( !good ) Fail( text ); }
                static Dictionary<string, string> State( string path ) {
                    if( File.Exists( path ) ) return new() { [""] = Convert.ToHexString( SHA256.HashData( File.ReadAllBytes( path ) ) ) };
                    return Directory.GetFiles( path, "*", SearchOption.AllDirectories ).ToDictionary( f => Path.GetRelativePath( path, f ).Replace( '\\', '/' ), f => Convert.ToHexString( SHA256.HashData( File.ReadAllBytes( f ) ) ) );
                }
                static List<string> Differences( Dictionary<string, string> a, Dictionary<string, string> b ) => [.. a.Keys.Union( b.Keys ).Where( k => a.GetValueOrDefault( k ) != b.GetValueOrDefault( k ) )];

                var effect = File.ReadAllBytes( Path.Combine( AppContext.BaseDirectory, "Files", "default_weapon.avfx" ) );
                var edited = Changed( effect, 3 );
                True( !edited.AsSpan().SequenceEqual( effect ), "the test's own edit changes nothing" );
                string folder = Path.Combine( work, "mod" ), pmp = Path.Combine( work, "mod.pmp" ), ordinary = Path.Combine( work, "ordinary" );
                Make( folder, effect, true );
                Make( ordinary, effect, false );
                ZipFile.CreateFromDirectory( folder, pmp );
                var (folderBefore, pmpBefore) = (State( folder ), State( pmp ));

                // ===== What it is taken for =====
                foreach( var path in new[] { folder, pmp } ) {
                    if( SlotFxMod.Of( path ) is not { Sure: true } mod ) { Fail( $"{path} is not recognised" ); continue; }
                    True( mod.Files.Where( f => f.Value == null ).Select( f => f.Key ).Order( StringComparer.Ordinal ).SequenceEqual( ["files/plain.avfx", "files/twice.avfx"] ), $"editable: {string.Join( ", ", mod.Files.Where( f => f.Value == null ).Select( f => f.Key ) )}" );
                    foreach( var file in new[] { "files/entry.avfx", "files/named.avfx", "files/known.avfx", "files/junk.avfx", "files/a.atex", "other/label.bin", "meta.json", "nowhere.avfx" } ) True( mod.Why( file ).Length > 0, $"no reason for {file}" );
                }
                True( SlotFxMod.Of( ordinary ) == null, "an ordinary mod is taken for a SlotFX one" );
                var mention = Path.Combine( work, "mention" );
                Make( mention, effect, false, "made with SlotFX" );
                True( SlotFxMod.Of( mention ) is { Sure: false } unsure && unsure.Editable( "files/plain.avfx" ) && !unsure.Editable( "files/a.atex" ), "a mod that only mentions SlotFX" );
                var broken = Path.Combine( work, "broken" );
                Make( broken, effect, true );
                File.WriteAllText( Path.Combine( broken, "group_001_look.json" ), "{ \"Name\": " );
                True( SlotFxMod.Of( broken ) is { EditableCount: 0 }, "a mod whose lists cannot be read has editable files" );

                // ===== Nothing gets through =====
                void Refused( string what, Action action, string path = null ) {
                    try { action(); Fail( $"not refused: {what}" ); }
                    catch( ArgumentException e ) { True( e.Message.Contains( "SlotFX" ), $"{what}: refused for another reason: {e.Message}" ); }
                    foreach( var (mod, before) in new[] { (folder, folderBefore), (pmp, pmpBefore) } ) if( Differences( before, State( mod ) ) is { Count: > 0 } changed ) Fail( $"{what} changed {string.Join( ", ", changed )}" );
                }
                var layout = ModFolder.Read( folder );
                foreach( var path in new[] { Entry, Named, Known, Junk, Texture, "vfx/custom/new.avfx" } ) Refused( $"write {path}", () => ModFolder.Write( folder, "", "", [(path, edited)] ) );
                Refused( "write one good and one bad", () => ModFolder.Write( folder, "", "", [(Plain, edited), (Entry, edited)] ) );
                Refused( "a new option", () => ModFolder.Write( folder, "Look", "three", [(Plain, edited)] ) );
                Refused( "a file two options share", () => ModFolder.Write( folder, "Look", "one", [(Twice, edited)] ) );
                foreach( var entry in layout.Entries ) Refused( $"remove {entry.GamePath}", () => ModFolder.Remove( folder, entry ) );
                Refused( "clean", () => ModFolder.CleanUp( folder ) );
                Refused( "add files", () => PenumbraLibrary.AddFiles( folder, [(Plain, edited)] ) );
                Refused( "container into another mod", () => ModFolder.Write( ordinary, "", "", [(Entry, edited)] ) );
                foreach( var file in new[] { "files/entry.avfx", "files/known.avfx", "other/label.bin", "meta.json", "default_mod.json", "files/new.avfx" } ) Refused( $"save over {file}", () => SlotFxMod.Write( Path.Combine( folder, file ), edited ) );
                Refused( "save over the .pmp", () => SlotFxMod.Write( pmp, edited ) );
                try { ModFolder.Write( folder, "", "", [(Plain, [1, 2, 3])] ); Fail( "contents that are no effect were written" ); } catch( ArgumentException ) { }
                True( Differences( folderBefore, State( folder ) ).Count == 0, "contents that are no effect changed the mod" );

                // ===== As an AI client does it: vfx_mod, vfx_open, vfx_save, vfx_export_mod =====
                var session = new EditorSession();
                string Open( string path ) => session.Open( path )["data"]?["id"]?.GetValue<string>() ?? throw new InvalidOperationException( $"{path} does not open" );
                static bool Ok( JsonObject reply ) => reply["ok"]?.GetValue<bool>() == true;
                static string Said( JsonObject reply ) => reply.ToJsonString( new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } );
                var output = Path.Combine( work, "out.pmp" );
                var newEffect = Path.Combine( work, "edited.avfx" );
                File.WriteAllBytes( newEffect, edited );
                foreach( var mod in new[] { pmp, folder } ) {
                    var listed = session.Mod( mod, "", "" );
                    var files = listed["data"]!["files"]!.AsArray();
                    True( listed["data"]!["slotfx"]?["sure"]?.GetValue<bool>() == true && files.Count( f => f!["editable"]!.GetValue<bool>() ) == 2 && files.Where( f => !f!["editable"]!.GetValue<bool>() ).All( f => f!["why"]!.ToString().Length > 0 ), $"vfx_mod: {Said( listed )}" );
                    foreach( var path in new[] { Entry, Known, Texture, Twice + "@Look/three", "vfx/custom/new.avfx" } ) {
                        var at = path.IndexOf( '@' );
                        var refused = session.ExportMod( output, new( "" ), [], [at < 0 ? $"{path}={newEffect}" : $"{path[..at]}={newEffect}{path[at..]}"], true, true, false );
                        True( !Ok( refused ) && Said( refused ).Contains( "SlotFX" ) && !File.Exists( output ), $"vfx_export_mod {path}: {Said( refused )}" );
                    }
                    var alone = session.ExportMod( output, new( "x" ), [], [$"{Entry}={newEffect}"], false, true, false );
                    True( !Ok( alone ) && !File.Exists( output ), $"a new mod over SlotFX's own file: {Said( alone )}" );
                    // The one that may be changed: everything else in the copy is as it was
                    var made = session.ExportMod( output, new( "Ring 2" ), [], [$"{Plain}={newEffect}"], true, true, false );
                    True( Ok( made ), $"an editable effect is refused: {Said( made )}" );
                    if( File.Exists( output ) ) {
                        var unpacked = Path.Combine( work, "unpacked" );
                        ZipFile.ExtractToDirectory( output, unpacked );
                        True( Differences( folderBefore, State( unpacked ) ).Order( StringComparer.Ordinal ).SequenceEqual( ["files/plain.avfx", "meta.json"] ), $"the copy differs in {string.Join( ", ", Differences( folderBefore, State( unpacked ) ) )}" );
                        True( File.ReadAllBytes( Path.Combine( unpacked, "files", "plain.avfx" ) ).AsSpan().SequenceEqual( edited ) && File.ReadAllText( Path.Combine( unpacked, "meta.json" ) ).Contains( "2026-01-02T03:04:05Z" ), "the copy does not hold the change" );
                        Directory.Delete( unpacked, true );
                        // Over itself: yes. Something else over it: no
                        True( Ok( session.ExportMod( output, new( "Ring 3" ), [], [$"{Plain}={newEffect}"], true, true, false ) ), "a copy cannot be exported again" );
                        session.Mod( "none", "", "" );
                        var kept = State( output );
                        var over = session.ExportMod( output, new( "x" ), [], [$"vfx/custom/x.avfx={newEffect}"], false, true, false );
                        True( !Ok( over ) && Differences( kept, State( output ) ).Count == 0, "a SlotFX mod is overwritten by another" );
                        var pack = new ModPack { Name = "x" };
                        ModPack.SetFile( pack.Always, "vfx/custom/x.avfx", edited );
                        try { pack.Write( output ); Fail( "a pack was written over a SlotFX mod" ); } catch( ArgumentException ) { }
                        True( Differences( kept, State( output ) ).Count == 0, "a refused pack changed the mod" );
                        // A pack that has the whole of it can be written again and again
                        var whole = ModPack.Open( output, [] );
                        whole.Write( output );
                        whole.Write( output );
                        File.Delete( output );
                    }
                    session.Mod( "none", "", "" );
                }
                var bad = Open( Path.Combine( folder, "files", "known.avfx" ) );
                var saved = session.Save( bad, Path.Combine( folder, "files", "known.avfx" ), true );
                True( !Ok( saved ) && Said( saved ).Contains( "SlotFX" ) && Differences( folderBefore, State( folder ) ).Count == 0, $"vfx_save over a read-only file: {Said( saved )}" );
                var good = session.Save( Open( newEffect ), Path.Combine( folder, "files", "plain.avfx" ), true );
                True( Ok( good ) && Differences( folderBefore, State( folder ) ) is ["files/plain.avfx"], $"vfx_save over an editable effect: {Said( good )}" );
                File.WriteAllBytes( Path.Combine( folder, "files", "plain.avfx" ), effect );

                // ===== In a pack: SlotFX's files and what they refer to stay whole =====
                var held = ModPack.Open( pmp, [] );
                True( held.Always.Files.Where( f => f.Whole ).Select( f => f.GamePath ).Order( StringComparer.Ordinal ).SequenceEqual( new[] { Entry, Known, Named }.Order( StringComparer.Ordinal ) ) && ModPack.FromJson( held.ToJson() ).Always.Files.Count( f => f.Whole ) == 3, "a pack does not know which files belong to SlotFX" );
                foreach( var path in new[] { Entry, Known } ) {
                    var spoilt = held.Clone();
                    ModPack.SetFile( spoilt.Always, path, edited );
                    True( spoilt.CheckFiles().SelectMany( f => f.Found ).Any( p => p.Error && p.Path == path ), $"a pack with {path} replaced passes its check" );
                }

                // ===== In place, and back =====
                ModFolder.Write( folder, "", "", [(Plain, edited)] );
                True( Differences( folderBefore, State( folder ) ) is ["files/plain.avfx"], $"writing an editable effect changed {string.Join( ", ", Differences( folderBefore, State( folder ) ) )}" );
                var backup = ModFolder.Backups( folder )[0];
                ModFolder.Restore( backup );
                True( Differences( folderBefore, State( folder ) ).Count == 0, "the backup does not bring it back" );
                File.AppendAllText( Path.Combine( folder, "default_mod.json" ), "\n" ); // as after an update of the mod
                var updated = State( folder );
                try { ModFolder.Restore( backup ); Fail( "a backup of an earlier version was put over an updated mod" ); } catch( ArgumentException ) { }
                True( Differences( updated, State( folder ) ).Count == 0, "a refused backup changed the mod" );

                // ===== An ordinary mod is edited as before =====
                ModFolder.Write( ordinary, "Look", "three", [(Plain, edited), (Texture, [1])] );
                ModFolder.Remove( ordinary, ModFolder.Read( ordinary ).Entries.First( e => e.GamePath == Junk ) );
                True( ModFolder.CleanUp( ordinary ) > 0, "an ordinary mod is not cleaned" );
                SlotFxMod.Write( Path.Combine( ordinary, "files", "plain.avfx" ), edited );
            }
            finally {
                EffectMod.Use( null );
                (ModFolder.BackupRoot, PenumbraLibrary.Override) = (backups, "");
                Directory.Delete( work, true );
            }
            Console.WriteLine( $"SlotFX mods stay whole: {problems} problems" );
            return problems == 0 ? 0 : 2;
        }
    }
}
