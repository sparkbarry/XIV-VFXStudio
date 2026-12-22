using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli {
    /// <summary>
    /// The Blender add-on; needs neither the game nor a graphics device:
    ///   vfx blender [--blender path]   every Blender found, with the add-on's folder and version; changes nothing
    ///   vfx blender install [--blender path]   puts the add-on in or updates it
    ///   vfx blender remove [--blender path]
    /// </summary>
    internal static class BlenderCommands {
        public static bool Handles( List<string> args ) => args[0] == "blender";

        public static int Run( List<string> args ) {
            var at = args.IndexOf( "--blender" );
            var given = at > 0 && at + 1 < args.Count ? args[at + 1] : null;
            var action = args.Count > 1 && at != 1 ? args[1] : "list";
            if( action is not ("list" or "install" or "remove") || at > 0 && given == null ) {
                Console.Error.WriteLine( "vfx blender [install | remove] [--blender <blender.exe>]" );
                return 1;
            }
            if( given != null && !File.Exists( given ) ) { Console.Error.WriteLine( $"no such file: {given}" ); return 1; }
            var all = given != null ? [given] : BlenderAddon.Find();
            if( all.Count == 0 ) { Console.Error.WriteLine( "No Blender found. Say where it is: --blender <blender.exe>" ); return 1; }
            Console.WriteLine( $"add-on that comes along: {( BlenderAddon.Offered.Length > 0 ? BlenderAddon.Offered : "missing" )}" );
            var places = all.Select( BlenderAddon.Look ).ToList();
            foreach( var p in places ) {
                Console.WriteLine( $"Blender {( p.Version.Length > 0 ? p.Version : "?" )}  {p.Exe}" );
                if( p.Folder.Length > 0 ) {
                    Console.WriteLine( $"  add-on   : {( p.Installed.Length == 0 ? "not installed" : p.Installed + ( p.Enabled ? "" : " (disabled)" ) + ( BlenderAddon.Outdated( p.Installed ) ? $", {BlenderAddon.Offered} available" : "" ) )}" );
                    Console.WriteLine( $"  folder   : {p.Folder}" );
                    Console.WriteLine( $"  enabled in {p.Preferences}{( p.Fresh ? " (not there yet)" : "" )}" );
                }
                if( p.Older.Length > 0 ) Console.WriteLine( $"  ! an older copy gets in the way, remove it in Blender: {p.Older}" );
                if( !p.Ready ) Console.WriteLine( $"  ! {p.Problem.Split( '¦' )[^1]}" );
            }
            if( action == "list" ) return 0;
            if( places.Count > 1 ) { Console.Error.WriteLine( "More than one Blender: choose with --blender <blender.exe>" ); return 1; }
            var place = places[0];
            if( !place.Ready ) return 1;
            if( place.Older.Length > 0 && action == "install" ) return 1;
            if( action == "remove" && place.Installed.Length == 0 ) { Console.WriteLine( "nothing to remove" ); return 0; }
            try {
                place = action == "install" ? BlenderAddon.Install( place.Exe ) : BlenderAddon.Remove( place.Exe );
                Console.WriteLine( action == "install" ? $"installed {place.Installed} into {place.Folder}" : $"removed from {place.Folder}" );
                return 0;
            }
            catch( Exception e ) when( e is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception ) {
                Console.Error.WriteLine( e.Message.Split( '¦' )[^1] );
                return 1;
            }
        }
    }
}
