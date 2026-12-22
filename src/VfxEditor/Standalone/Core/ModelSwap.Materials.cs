using System.Collections.Generic;
using System.Linq;

namespace VfxEditor.Standalone.Core {
    /// <summary>Which materials the game's things wear, for counting how it uses them.</summary>
    public static partial class ModelSwap {
        /// <summary>The materials of everything with a name, each path once, with all that wear it.</summary>
        public static Dictionary<string, List<Thing>> AllMaterials() {
            var found = new Dictionary<string, List<Thing>>();
            var named = new Dictionary<string, List<string>>(); // by model
            List<string> NamesIn( string model ) {
                if( named.TryGetValue( model, out var names ) ) return names;
                return named[model] = Dalamud.GameFileExists( model ) ? [.. Materials( Dalamud.DataManager.GetFile( model ).Data ).Distinct()] : null;
            }
            var tables = new Dictionary<string, ImcTable>();
            foreach( var thing in All().SelectMany( t => t.Off == null ? new[] { t } : [t, t.Off] ) ) {
                var slots = Slots.GetValueOrDefault( thing.Kind, thing.Type == 'd' ? Worn : [(0, "", "")] );
                if( !tables.TryGetValue( Root( thing ), out var table ) ) tables[Root( thing )] = table = Table( thing );
                foreach( var (part, suffix, _) in slots ) {
                    var models = thing.Type is 'e' or 'a' ? GameTables.Races.Select( r => ModelPath( thing, suffix, r.Code ) ) : [ModelPath( thing, suffix )];
                    var look = table == null ? 1 : table[thing.Variant, part].Material;
                    foreach( var name in models.SelectMany( m => NamesIn( m ) ?? [] ).Distinct() ) {
                        var path = $"{Root( thing )}/material/v{look:0000}/{name.TrimStart( '/' )}".ToLowerInvariant();
                        if( !found.TryGetValue( path, out var wearers ) ) {
                            if( !Dalamud.GameFileExists( path ) ) continue; // skin and the like, which lies with the body
                            found[path] = wearers = [];
                        }
                        wearers.Add( thing );
                    }
                }
            }
            return found;
        }
    }
}
