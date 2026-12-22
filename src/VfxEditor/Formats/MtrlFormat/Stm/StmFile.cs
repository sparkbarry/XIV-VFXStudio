using System.IO;
using VfxEditor.Formats.MtrlFormat.Stm.Entry;

namespace VfxEditor.Formats.MtrlFormat.Stm {
    public class StmFile : StmFileBase<StmEntry> {
        protected override StmEntry ParseEntry( BinaryReader reader, long offset ) => new( reader, offset );

        public override StmDyeData GetDye( int template, int idx ) { // standalone: upstream leaves this out
            if( !Entries.TryGetValue( template, out var entry ) || idx <= 0 || idx > StmEntryBase.MAX ) return null;
            static System.Numerics.Vector3 Colour( Triple c ) => new( ( float )c.R, ( float )c.G, ( float )c.B );
            return new() { Diffuse = Colour( entry.Diffuse[idx - 1] ), Specular = Colour( entry.Specular[idx - 1] ), Emissive = Colour( entry.Emissive[idx - 1] ) };
        }
    }
}
