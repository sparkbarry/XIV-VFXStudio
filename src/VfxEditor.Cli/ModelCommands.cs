using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli {
    /// <summary>
    /// New models from glTF or FBX. These need neither a graphics device nor, but for bone checks, the game:
    ///   vfx model box &lt;out.glb&gt; [--bone j_kao] [--at x,y,z] [--size 0.2] [--race c0101]
    ///   vfx model build &lt;in.glb|in.fbx&gt; &lt;out.mdl&gt; [--for game path] [--like model.mdl|game path] [--bone name] [--race c0101] [--blender path]
    ///   vfx model compare &lt;a.mdl&gt; &lt;b.mdl&gt;
    ///   vfx model test-mod &lt;out.pmp&gt; [--item name|id] [--garment]   what to look at in the game; needs its files
    ///   vfx gear-import-check [--keep folder]   putting one in place of gear: materials, pictures, bones, races, projects; needs no game. With a folder, the gear and models it made up stay there to try the window with
    ///   vfx model-check [--game-models]   with it, also models of the game taken out to glTF and made anew
    /// </summary>
    internal static class ModelCommands {
        private static readonly string[] Names = ["box", "build", "compare", "test-mod"];
        public static bool Handles( List<string> args ) => args[0] is "model-check" or "gear-import-check" || args[0] == "model" && args.Count > 1 && Names.Contains( args[1] ) && !File.Exists( args[1] );

        public static int Run( List<string> args ) {
            args = [.. args];
            string Option( string name ) {
                var i = args.IndexOf( name );
                if( i < 0 || i + 1 >= args.Count ) return null;
                var value = args[i + 1];
                args.RemoveRange( i, 2 );
                return value;
            }
            if( args[0] == "gear-import-check" ) return GearImportCheck.Run( Option( "--keep" ) );
            if( args[0] == "model-check" ) return ModelCheck.Run( args.Contains( "--game-models" ) );
            var (bone, race, target, like, blender) = (Option( "--bone" ), Option( "--race" ), Option( "--for" ), Option( "--like" ), Option( "--blender" ));
            var item = Option( "--item" );
            var garment = args.Contains( "--garment" );
            var size = float.TryParse( Option( "--size" ), CultureInfo.InvariantCulture, out var s ) && s > 0 ? s : 0.2f;
            var place = Option( "--at" )?.Split( ',' ).Select( v => float.Parse( v, CultureInfo.InvariantCulture ) ).ToArray();
            args.RemoveAll( a => a.StartsWith( "--" ) );
            try {
                switch( args[1] ) {
                    case "box" when args.Count >= 3: {
                        var skeleton = SkeletonOf( race ?? "c0101" );
                        var at = place is [var x, var y, var z] ? new Vector3( x, y, z ) : skeleton != null ? new( 0, 0.35f, 0 ) : new( 0, 1.95f, 0 );
                        Folder( args[2] );
                        ModelBuild.Box( args[2], bone ?? "j_kao", at, size, skeleton );
                        Console.WriteLine( $"wrote {args[2]}: a {size} m box on {bone ?? "j_kao"}, {( skeleton != null ? "counted from the bone" : "counted from the feet (no game data)" )} {at}" );
                        return 0;
                    }
                    case "build" when args.Count >= 4: {
                        var made = Build( args[2], target, like, bone, race, blender );
                        Folder( args[3] );
                        File.WriteAllBytes( args[3], made.Data );
                        Console.WriteLine( $"wrote {args[3]}: {made.Meshes} meshes, {made.Vertices} vertices, {made.Triangles} triangles, {made.Bones.Count} bones, materials {string.Join( ", ", made.Materials )}" );
                        foreach( var note in made.Notes ) Console.WriteLine( "  ! " + note );
                        return 0;
                    }
                    case "test-mod" when args.Count >= 3:
                        return ModelTestMod.Run( args[2], item, garment );
                    case "compare" when args.Count >= 4: {
                        var (text, same) = ModelCheck.Compare( FormatRegistry.ReadBytes( args[2], out _ ), FormatRegistry.ReadBytes( args[3], out _ ) );
                        Console.WriteLine( text );
                        return same ? 0 : 1;
                    }
                }
            }
            catch( Exception e ) when( e is ArgumentException or IOException or InvalidDataException or InvalidOperationException or TimeoutException ) {
                Console.Error.WriteLine( e.Message );
                return 1;
            }
            Console.Error.WriteLine( "vfx model box <out.glb> | build <in.glb|in.fbx> <out.mdl> [--for <game path>] [--like <model>] | compare <a.mdl> <b.mdl> | test-mod <out.pmp>" );
            return 1;
        }

        /// <summary>A model from a glTF or FBX file. The game path gives the race, the names of materials, and, unless told otherwise, the model to go by.</summary>
        public static ModelBuild.Result Build( string file, string target = null, string like = null, string bone = null, string race = null, string blender = null ) {
            byte[] model = null;
            if( like != null ) model = FormatRegistry.ReadBytes( like, out _ );
            else if( target != null && global::VfxEditor.Dalamud.DataManager?.FileExists( target ) == true ) model = global::VfxEditor.Dalamud.DataManager.GetFile( target ).Data;
            race ??= Regex.Match( Path.GetFileName( target ?? like ?? "" ), @"^c\d{4}" ) is { Success: true } m ? m.Value : null;
            var glb = file;
            if( ModelFbx.Is( file ) ) ModelFbx.ToGlb( file, glb = Path.Combine( StudioPaths.FbxTempDir, $"{Guid.NewGuid():N}.glb" ), FbxImport.FindBlender( blender == "auto" ? null : blender ) );
            try { return ModelBuild.Build( glb, new() { For = target ?? "", Like = model, Bone = bone, Skeleton = race == null ? null : SkeletonOf( race ) } ); }
            finally { if( glb != file && File.Exists( glb ) ) File.Delete( glb ); }
        }

        /// <summary>A glTF or FBX file in place of a thing, as the window for local files does it with what it can tell by itself. Pictures and materials go where their names say.</summary>
        public static ModelSwap.Swap Swap( ModelSwap.Thing target, string file, string blender = null, IEnumerable<string> with = null, string race = null, string bone = null ) {
            var import = new GearImport( target, file ) { Blender = blender == "auto" ? null : blender, Bone = bone };
            if( race != null ) import.ChooseRace( race );
            try {
                import.Read();
                if( import.Error != null ) throw new ArgumentException( import.Error );
                foreach( var left in import.Take( with ?? [] ) ) Console.WriteLine( $"  ! {Path.GetFileName( left )} 的名字看不出用在哪里，没有用¦{Path.GetFileName( left )} does not say by its name where it goes; left out" );
                var swap = ModelSwap.Add( import.Make() );
                var made = import.Result;
                Console.WriteLine( $"{Path.GetFileName( file )}: {made.Meshes} meshes, {made.Vertices} vertices, {made.Triangles} triangles, for {( import.Race is "" or null ? "everyone" : import.Race )}" );
                foreach( var m in import.Materials ) Console.WriteLine( $"  {m.Name} -> {( m.Own ? $"{m.OwnName} (after {Path.GetFileName( m.Uses )})" : m.Uses )}{string.Concat( m.Pictures.Select( p => $"  {p.Key}={( p.Value == GearImport.Packed ? "in the file" : Path.GetFileName( p.Value ) )}" ) )}" );
                return swap;
            }
            finally { import.Clean(); }
        }

        private static HavokSkeleton SkeletonOf( string race ) => global::VfxEditor.Dalamud.DataManager == null ? null : CharacterSetup.LoadSkeleton( race, vanilla: true );
        private static void Folder( string file ) => Directory.CreateDirectory( Path.GetDirectoryName( Path.GetFullPath( file ) )! );
    }
}
