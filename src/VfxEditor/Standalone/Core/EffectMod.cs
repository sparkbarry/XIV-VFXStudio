using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// The mod being worked on: its files stand in for the game's everywhere (opened documents, textures in editors
    /// and previews), the way Penumbra would serve them. The mod itself is only read; files are unpacked to a cache.
    /// </summary>
    public static class EffectMod {
        public static ModPackage Current { get; private set; }
        private static string Cache = "";

        public static void Use( string path ) {
            var mod = string.IsNullOrEmpty( path ) ? null : ModPackage.Open( path );
            Current?.Dispose();
            Current = mod;
            if( mod != null ) Cache = Path.Combine( Plugin.Configuration.WriteLocation, "mods", Hash( Path.GetFullPath( path ) + File.GetLastWriteTimeUtc( path ).Ticks ) );
            ForgetTextures();
            Preview.MdlMaterials.Forget();
        }

        /// <summary>Turns options of the mod on or off for the preview.</summary>
        public static void Choose( string group, ulong on ) {
            Current?.Choose( group, on );
            ForgetTextures();
            Preview.MdlMaterials.Forget();
        }

        /// <summary>Decoded textures are cached by game path; what stands behind a path may have changed.</summary>
        public static void ForgetTextures() {
            if( Plugin.TextureManager == null ) return; // none decoded yet
            ( typeof( Formats.TextureFormat.TextureManager ).GetField( "Previews", BindingFlags.Instance | BindingFlags.NonPublic )?.GetValue( Plugin.TextureManager ) as System.Collections.IDictionary )?.Clear();
        }

        private static string Hash( string text ) => Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( text ) ) )[..16];

        /// <summary>Unpacks one file of the mod and returns its path on disk.</summary>
        public static string Extract( ModPackage.Entry entry ) {
            // Mods choose their own file names, so the cache uses the game file's name under a hashed folder.
            var target = Path.Combine( Cache, Hash( entry.FilePath ), Path.GetFileName( entry.GamePath ) );
            if( !File.Exists( target ) ) {
                var data = Current.Read( entry );
                Directory.CreateDirectory( Path.GetDirectoryName( target )! );
                File.WriteAllBytes( target, data );
            }
            return target;
        }

        /// <summary>Which of the mod's files an unpacked one is; null when it is none of them.</summary>
        public static ModPackage.Entry EntryOf( string localPath ) =>
            Current == null || localPath == null || !Path.GetFullPath( localPath ).StartsWith( Path.GetFullPath( Cache ), StringComparison.OrdinalIgnoreCase ) ? null
                : Current.Entries.FirstOrDefault( e => Hash( e.FilePath ) == Path.GetFileName( Path.GetDirectoryName( localPath ) ) );

        /// <summary>While one option of a pack is looked at: its files on disk by game path. They count instead of everything else that stands in.</summary>
        public static IReadOnlyDictionary<string, string> Shown => SetAside > 0 ? null : Option;
        private static IReadOnlyDictionary<string, string> Option;
        private static int SetAside;

        public static void Show( IReadOnlyDictionary<string, string> files ) {
            Option = files;
            ForgetTextures();
            Preview.MdlMaterials.Forget();
        }

        /// <summary>What stands in for a game path, as a file on disk: a skill replacement, else the mod's file; null when neither.</summary>
        public static string Resolve( string gamePath ) => Changed( gamePath ) ?? ( Shown == null ? Original( gamePath ) : null );

        /// <summary>What an editor opens for a game path: never the option looked at, which is only for the preview.</summary>
        public static string Opened( string gamePath ) => SkillReplace.Resolve( gamePath ) ?? Original( gamePath );

        /// <summary>Does something as if no option were being looked at.</summary>
        internal static T Aside<T>( Func<T> action ) {
            SetAside++;
            try { return action(); }
            finally { SetAside--; }
        }

        /// <summary>The same without the open mod: what was replaced here, or belongs to the option looked at.</summary>
        public static string Changed( string gamePath ) => Shown is { } only ? only.GetValueOrDefault( ( gamePath ?? "" ).Replace( '\\', '/' ).ToLowerInvariant() ) : SkillReplace.Resolve( gamePath );

        /// <summary>The mod's replacement of a game path, as a file on disk; null when it has none.</summary>
        public static string Original( string gamePath ) {
            if( Current?.Find( gamePath ) is not { } entry ) return null;
            try { return Extract( entry ); }
            catch( Exception e ) {
                Dalamud.Error( e, $"Could not read {gamePath} from the mod" );
                return null;
            }
        }

        /// <summary>Distinct files (one per packed file), for listing and checking.</summary>
        public static IEnumerable<ModPackage.Entry> Files( string extension = null, string query = null ) => Current == null ? [] :
            Current.Entries.DistinctBy( e => e.FilePath )
                .Where( e => extension == null || e.GamePath.EndsWith( "." + extension ) )
                .Where( e => string.IsNullOrWhiteSpace( query ) || query.Split( ' ' ).All( q => ( e.GamePath + e.Option ).Contains( q, StringComparison.OrdinalIgnoreCase ) ) );
    }
}
