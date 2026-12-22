using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    // What a new model needs to know of the thing it stands in for (see GearImport)
    public static partial class ModelSwap {
        // Rings have a file for each hand
        private static (int Part, string Suffix, string Slot) SlotFor( Thing t, string file ) {
            var slots = Slots.GetValueOrDefault( t.Kind, [(0, "", "")] );
            return slots.FirstOrDefault( s => s.Suffix.Length > 0 && Path.GetFileNameWithoutExtension( file ).EndsWith( s.Suffix, StringComparison.OrdinalIgnoreCase ), slots[0] );
        }

        /// <summary>The thing's own model for a race, or the nearest one it has, untouched by any swap. The path is that race's, also when there is no model.</summary>
        internal static (string Path, byte[] Data) OwnModel( Thing t, string race, string file ) {
            var slot = SlotFor( t, file );
            if( t.Type is not ('e' or 'a') ) return (ModelPath( t, slot.Suffix ), Read( ModelPath( t, slot.Suffix ) ));
            var like = CharacterSetup.Ancestry( race ).Concat( GameTables.Races.Select( r => r.Code ) ).Select( r => Read( ModelPath( t, slot.Suffix, r ) ) ).FirstOrDefault( d => d != null );
            return (ModelPath( t, slot.Suffix, race ), like);
        }

        /// <summary>The materials of the thing's own model in the look it has, by file name.</summary>
        internal static Dictionary<string, byte[]> GearMaterials( Thing t, byte[] mdl, string file ) {
            var look = LookOf( null, t, SlotFor( t, file ) );
            return ( mdl == null ? [] : Materials( mdl ) ).Select( n => n.TrimStart( '/' ).ToLowerInvariant() ).Distinct().Where( n => !n.Contains( '/' ) && !Skin.IsMatch( n ) )
                .Select( n => (Name: n, Data: Read( $"{Root( t )}/material/v{look:0000}/{n}" )) ).Where( m => m.Data != null ).ToDictionary( m => m.Name, m => m.Data );
        }

        internal static bool IsSkin( string material ) => Skin.IsMatch( Path.GetFileName( material ) );

        /// <summary>A material of the game's by its file name: this thing's, or the gear's it is named after.</summary>
        internal static byte[] GameMaterial( Thing t, string file ) => Read( $"{Root( t )}/material/v0001/{file}".ToLowerInvariant() ) ?? Borrowed( file );

        /// <summary>Whether the game, or the open mod, has a material of this name in any of the thing's looks.</summary>
        internal static bool HasMaterial( Thing t, string file ) => Folders( t, SlotFor( t, "" ) ).Any( f => Read( $"{Root( t )}/material/v{f:0000}/{file}".ToLowerInvariant() ) != null );

        internal static byte[] Untouched( string path ) => Read( path );
        internal static string TextureFolder( Thing t ) => $"{Root( t )}/texture";
        internal static string Role( string texture ) => RoleOf( texture );
        internal static List<string> BonesOf( byte[] mdl ) => mdl == null ? [] : [.. Bones( mdl )];

        /// <summary>A file by this name beside another, or in the folders materials and textures usually go to.</summary>
        internal static string Beside( string file, string name ) => new[] { "", "material", "materials", "texture", "textures", "../material/v0001", "../texture" }
            .Select( f => Path.GetFullPath( Path.Combine( Path.GetDirectoryName( Path.GetFullPath( file ) )!, f, name ) ) ).FirstOrDefault( File.Exists );

        // The folders the looks of a thing have their materials in
        private static List<int> Folders( Thing t, (int Part, string Suffix, string Slot) slot ) => Table( t ) is not { } table ? [1]
            : [.. Enumerable.Range( 0, table.Count + 1 ).Append( t.Variant ).Select( v => ( int )table[v, slot.Part].Material ).Distinct().Where( f => f > 0 )];

        /// <summary>A model made from another kind of file, in place of a thing's. <paramref name="materials"/>: what it brings, by file name.</summary>
        internal static Swap FromMade( Thing target, string file, string race, byte[] mdl, Dictionary<string, byte[]> materials ) => FromFile( target, file, race, mdl, materials );
    }
}
