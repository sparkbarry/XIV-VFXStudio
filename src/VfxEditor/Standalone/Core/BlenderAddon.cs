#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Puts the Blender add-on (blender/ffxiv_vfx, which comes along as a package) into a Blender of the user's, updates it and takes
    /// it out. Blender itself does the work, in the background and through its own extension system: it knows where its folders are,
    /// also when the user moved them, and nothing but the add-on's own folder and the note that it is enabled changes.
    /// </summary>
    public static class BlenderAddon {
        public const string Id = "ffxiv_vfx";

        /// <summary>A Blender as it told about itself.</summary>
        /// <param name="Version">Such as 4.5.3; empty when it could not be asked, see <paramref name="Problem"/>.</param>
        /// <param name="Folder">Where the add-on is, or would go.</param>
        /// <param name="Installed">The version of the add-on that is there; empty for none.</param>
        /// <param name="Preferences">Blender's settings file, which notes that the add-on is enabled.</param>
        /// <param name="Fresh">There is no settings file yet: this Blender was never set up.</param>
        /// <param name="Older">A copy put in as an add-on of the old kind, which would get in the way.</param>
        /// <param name="Problem">Why it cannot be put in, as 中文¦English; empty when it can.</param>
        public sealed record Place( string Exe, string Version, string Folder, string Installed, bool Enabled, string Preferences, bool Fresh, string Older, string Problem ) {
            public bool Ready => Problem.Length == 0;
            /// <summary>In there, enabled, and not older than the one that comes along.</summary>
            public bool Current => Installed.Length > 0 && Enabled && !Outdated( Installed );
        }

        // Blender 4.2 is the first with extensions. The bridge folder is moved away for this run (see Run): an add-on that starts in
        // here must not take the place of the one in a Blender that is open.
        private const string Script = """
import json, os, re, sys
import bpy
ID = "ffxiv_vfx"
action, package, wanted = sys.argv[sys.argv.index("--") + 1:][:3]


def tell(**about):
    print("VFXSTUDIO:" + json.dumps(about), flush=True)  # ASCII, whatever the console's code page


version = ".".join(map(str, bpy.app.version))
if bpy.app.version < (4, 2, 0):
    tell(version=version, problem="old")
    sys.exit(0)
preferences = bpy.context.preferences
repos = [r for r in preferences.extensions.repos if r.enabled and not r.use_remote_url and r.source == "USER"]
repo = next((r for r in repos if os.path.isdir(os.path.join(r.directory, ID))), None) or next((r for r in repos if r.module == "user_default"), None) or next(iter(repos), None)
if repo is None:
    tell(version=version, problem="repo")
    sys.exit(0)
module, folder = repo.module, os.path.join(repo.directory, ID)
index = list(preferences.extensions.repos).index(repo)
settings = os.path.join(bpy.utils.user_resource("CONFIG"), "userpref.blend")


def state():
    installed, problem = "", ""
    try:
        with open(os.path.join(folder, "blender_manifest.toml"), encoding="utf-8") as file:
            found = re.search(r'^version\s*=\s*"([^"]+)"', file.read(), re.M)
        installed = found.group(1) if found else "0"
    except OSError:
        if os.path.isdir(folder) and os.listdir(folder):
            problem = "foreign"
    if os.path.isdir(folder) and os.path.normcase(os.path.realpath(folder)) != os.path.normcase(os.path.join(os.path.realpath(repo.directory), ID)):
        problem = "link"
    older = next((p for d in bpy.utils.script_paths(subdir="addons") for p in (os.path.join(d, ID), os.path.join(d, ID + ".py")) if os.path.exists(p)), "")
    return dict(version=version, folder=os.path.normpath(folder), installed=installed, enabled=f"bl_ext.{module}.{ID}" in preferences.addons,
                preferences=os.path.normpath(settings), fresh=not os.path.isfile(settings), older=os.path.normpath(older) if older else "", problem=problem)


now = state()
if action != "look" and not now["problem"]:
    try:
        if action == "install":
            bpy.ops.extensions.package_install_files(filepath=package, repo=module, enable_on_install=True)
        elif now["installed"]:
            bpy.ops.extensions.package_uninstall(repo_index=index, pkg_id=ID)
        # Its own errors are only printed. The settings are left as they were when something went wrong
        now = state()
        if now["installed"] != (wanted if action == "install" else ""):
            raise RuntimeError("the files in the folder could not be changed")
        if "FINISHED" not in bpy.ops.wm.save_userpref():
            raise RuntimeError("the preferences could not be saved")
        now = state()
    except Exception as error:
        now = dict(state(), error=str(error).strip() or type(error).__name__)
tell(**now)
""";

        // ===== The add-on that comes along =====

        /// <summary>The package beside the program.</summary>
        public static string Package => Path.Combine( AppContext.BaseDirectory, "Files", "Blender", Id + ".zip" );

        private static string? OfferedVersion;
        /// <summary>The version of the add-on that comes along; empty when the package is missing.</summary>
        public static string Offered => OfferedVersion ??= ReadOffered();

        private static string ReadOffered() {
            try {
                using var zip = ZipFile.OpenRead( Package );
                using var reader = new StreamReader( zip.GetEntry( "blender_manifest.toml" )!.Open() );
                return Regex.Match( reader.ReadToEnd(), "^version\\s*=\\s*\"([^\"]+)\"", RegexOptions.Multiline ).Groups[1].Value;
            }
            catch( Exception e ) when( e is IOException or InvalidDataException or NullReferenceException or UnauthorizedAccessException ) { return ""; }
        }

        /// <summary>The files in the package: all that is written into the add-on's folder.</summary>
        public static List<string> Files() {
            using var zip = ZipFile.OpenRead( Package );
            return [.. zip.Entries.Select( e => e.FullName )];
        }

        /// <summary>Is this version of the add-on older than the one that comes along?</summary>
        public static bool Outdated( string version ) =>
            Version.TryParse( Offered, out var offered ) && ( !Version.TryParse( version, out var there ) || there < offered );

        // ===== Finding Blender =====

        /// <summary>Every Blender on this computer that can be found, the one chosen by hand first.</summary>
        public static List<string> Find( string? chosen = null ) {
            var found = new List<string>( chosen is { Length: > 0 } ? [chosen] : [] );
            if( OperatingSystem.IsWindows() ) {
                found.AddRange( Running().Select( r => r.Path ).OfType<string>() ); // one that was only unpacked somewhere
                foreach( var key in new[] { @"Applications\blender.exe\shell\open\command", @"Applications\blender-launcher.exe\shell\open\command", @"blendfile\shell\open\command" } ) {
                    try {
                        using var command = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey( key );
                        if( command?.GetValue( "" ) is string line && Regex.Match( line, "^\\s*(?:\"([^\"]+)\"|(\\S+))" ) is { Success: true } m )
                            found.Add( Path.Combine( Path.GetDirectoryName( m.Groups[1].Value + m.Groups[2].Value ) ?? "", "blender.exe" ) );
                    }
                    catch( Exception e ) when( e is System.Security.SecurityException or IOException or UnauthorizedAccessException or ArgumentException ) { }
                }
                try {
                    var foundation = Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ProgramFiles ), "Blender Foundation" );
                    if( Directory.Exists( foundation ) ) found.AddRange( Directory.GetDirectories( foundation ).OrderByDescending( d => d ).Select( d => Path.Combine( d, "blender.exe" ) ) );
                }
                catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { }
                found.AddRange( Steam() );
            }
            else found.AddRange( ( Environment.GetEnvironmentVariable( "PATH" ) ?? "" ).Split( Path.PathSeparator ).Where( d => d.Length > 0 ).Select( d => Path.Combine( d, "blender" ) ) );
            return [.. found.Where( File.Exists ).Select( Path.GetFullPath ).Distinct( StringComparer.OrdinalIgnoreCase )];
        }

        private static List<string> Steam() {
            try {
                if( !OperatingSystem.IsWindows() || Microsoft.Win32.Registry.GetValue( @"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null ) is not string steam ) return [];
                var list = Path.Combine( steam, "steamapps", "libraryfolders.vdf" );
                var libraries = File.Exists( list ) ? Regex.Matches( File.ReadAllText( list ), "\"path\"\\s+\"([^\"]+)\"" ).Select( m => m.Groups[1].Value.Replace( @"\\", @"\" ) ) : [];
                return [.. libraries.Prepend( steam ).Select( l => Path.Combine( l, "steamapps", "common", "Blender", "blender.exe" ) )];
            }
            catch( Exception e ) when( e is System.Security.SecurityException or IOException or UnauthorizedAccessException ) { return []; }
        }

        /// <summary>The Blenders that are open; no path for one that does not let itself be looked at.</summary>
        private static List<(int Id, string? Path)> Running() {
            List<(int, string?)> open = [];
            foreach( var process in Process.GetProcessesByName( "blender" ) ) {
                using( process ) {
                    try { open.Add( (process.Id, process.MainModule?.FileName) ); }
                    catch( Exception e ) when( e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException ) { open.Add( (process.Id, null) ); }
                }
            }
            return open;
        }

        /// <summary>
        /// Is this Blender open? Then it must be closed first: it writes its settings when it quits, over the note that the add-on is
        /// enabled, and keeps the old add-on loaded.
        /// </summary>
        public static bool IsOpen( string exe ) => Running().Any( r => r.Path == null || string.Equals( Path.GetFullPath( r.Path ), Path.GetFullPath( exe ), StringComparison.OrdinalIgnoreCase ) );

        // ===== Asking and telling Blender =====

        /// <summary>What this Blender is and where the add-on goes; changes nothing. Takes a few seconds.</summary>
        public static Place Look( string exe ) {
            try { return Read( exe, Run( exe, "look" ) ); }
            catch( Exception e ) when( e is InvalidOperationException or TimeoutException or IOException or System.ComponentModel.Win32Exception ) {
                return new( exe, "", "", "", false, "", false, "", e.Message.Contains( '¦' ) ? e.Message : $"没能启动它：{e.Message}¦It did not start: {e.Message}" );
            }
        }

        /// <summary>Puts the add-on in, or the newer one in place of the older, and enables it.</summary>
        public static Place Install( string exe ) {
            if( Offered.Length == 0 ) throw new FileNotFoundException( $"安装包不见了，请重新安装本工具¦The add-on's package is missing; install this program again: {Package}" );
            var place = Change( exe, "install" );
            if( !place.Current ) throw new InvalidOperationException( "Blender 说装好了，但没有找到新的插件¦Blender reported no error, but the new add-on is not there" );
            return place;
        }

        /// <summary>Takes the add-on out again.</summary>
        public static Place Remove( string exe ) {
            var place = Change( exe, "remove" );
            if( place.Installed.Length > 0 ) throw new InvalidOperationException( $"没有删干净¦It is still there: {place.Folder}" );
            return place;
        }

        private static Place Change( string exe, string action ) {
            if( IsOpen( exe ) ) throw new InvalidOperationException( "这个 Blender 正开着，请先保存并关掉它¦This Blender is open: save your work and close it first" );
            var told = Run( exe, action );
            if( told["error"]?.ToString() is { Length: > 0 } error ) throw new InvalidOperationException( $"Blender 没有完成：{error}¦Blender could not do it: {error}" );
            var place = Read( exe, told );
            return place.Ready ? place : throw new InvalidOperationException( place.Problem );
        }

        private static Place Read( string exe, JsonObject told ) {
            string Text( string key ) => told[key]?.ToString() ?? "";
            var (version, folder) = (Text( "version" ), Text( "folder" ));
            var problem = Text( "problem" ) switch {
                "" => "",
                "old" => "插件需要 Blender 4.2 或更新的版本¦The add-on needs Blender 4.2 or later",
                "repo" => "它的“用户默认”扩展库被关掉了，请在 Blender 的 偏好设置 > 获取扩展 > 软件仓库 里打开¦Its User Default repository is off: turn it on in Blender under Preferences > Get Extensions > Repositories",
                "link" => $"插件文件夹是指向别处的链接，没有动它¦The add-on's folder is a link to another place; it was left alone: {folder}",
                _ => $"这个文件夹里是别的东西，没有动它¦Something else is in this folder; it was left alone: {folder}",
            };
            return new( exe, version, folder, Text( "installed" ), told["enabled"]?.GetValue<bool>() == true, Text( "preferences" ), told["fresh"]?.GetValue<bool>() == true, Text( "older" ), problem );
        }

        private static JsonObject Run( string exe, string action ) {
            if( !File.Exists( exe ) ) throw new FileNotFoundException( $"没有这个文件¦No such file: {exe}" );
            var folder = Directory.CreateTempSubdirectory( "vfxstudio-blender-" ).FullName;
            try {
                var script = Path.Combine( folder, "addon.py" );
                File.WriteAllText( script, Script );
                var start = new ProcessStartInfo( exe ) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach( var a in new[] { "-b", "--python-exit-code", "5", "--python", script, "--", action, Path.GetFullPath( Package ), Offered } ) start.ArgumentList.Add( a );
                start.Environment["FFXIV_VFX_BRIDGE"] = Path.Combine( folder, "link" );
                using var run = Process.Start( start ) ?? throw new InvalidOperationException( "Blender 没有启动¦Blender did not start" );
                var output = run.StandardOutput.ReadToEndAsync();
                var errors = run.StandardError.ReadToEndAsync();
                if( !run.WaitForExit( 120_000 ) ) {
                    try { run.Kill( true ); } catch( Exception ) { }
                    throw new TimeoutException( "Blender 超过 2 分钟没有回应¦Blender did not answer within 2 minutes" );
                }
                var lines = ( output.Result + "\n" + errors.Result ).Split( '\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries );
                if( lines.LastOrDefault( l => l.StartsWith( "VFXSTUDIO:" ) ) is { } told ) {
                    var answer = JsonNode.Parse( told[10..] )!.AsObject();
                    if( answer["error"] != null && lines.LastOrDefault( l => l.StartsWith( "Error" ) ) is { } said ) answer["error"] = $"{answer["error"]} ({said})";
                    return answer;
                }
                throw new InvalidOperationException( $"Blender 没有回答：{lines.LastOrDefault() ?? $"exit {run.ExitCode}"}¦Blender gave no answer: {lines.LastOrDefault() ?? $"exit {run.ExitCode}"}" );
            }
            finally { try { Directory.Delete( folder, true ); } catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { } }
        }
    }
}
