using System.Collections.Generic;
using System.Linq;
using VfxEditor.AvfxFormat;
using VFXEditor.Formats.AvfxFormat.Curve;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// What the game reads without looking whether it is there. Every one of its own particles has these texture layers, switched
    /// off when unused; a model particle without them crashes the game as soon as the effect loads.
    /// </summary>
    public static class EffectRepair {
        /// <summary>Raises the child limits that would cut emitters short. One undo step; returns how many were.</summary>
        /// <param name="write">Straight into the file, for changes that keep an undo step of their own (<see cref="EffectState"/>).</param>
        public static int RaiseLimits( AvfxFile file, bool write = false ) {
            var low = Standalone.Preview.AvfxRuntime.Needs( file ).Where( n => n.Key.ChildLimit.IsAssigned() && n.Key.ChildLimit.Value > 0 && n.Key.ChildLimit.Value < n.Value ).ToList();
            if( write ) foreach( var (emitter, needed) in low ) emitter.ChildLimit.Value = needed + needed / 10 + 1;
            else if( low.Count > 0 ) file.Command.ExecuteAutomation( () => { foreach( var (emitter, needed) in low ) CommandManager.Add( new VfxEditor.Parsing.ParsedSimpleCommand<int>( emitter.ChildLimit.Parsed, needed + needed / 10 + 1 ) ); } );
            return low.Count;
        }

        // Parts of a layer that the game's files may leave out.
        private static readonly HashSet<string> Optional = ["TLst", "bUOS", "TxN", "TxNR", "NPow", "Rate", "DPow", "POff"];

        public static IEnumerable<AvfxParticleAttribute> Needed( AvfxParticle p ) => [p.TC1, p.TC2, p.TN, p.TR, p.TD, p.TP];

        /// <summary>Called before a particle is written.</summary>
        public static void Complete( AvfxParticle particle ) {
            foreach( var layer in Needed( particle ).Where( l => !l.IsAssigned() ) ) {
                layer.SetAssigned( true );
                foreach( var part in EffectBatch.Children( layer ) ) {
                    part.SetAssigned( !Optional.Contains( part.GetAvfxName() ) );
                    if( part is AvfxBool flag ) flag.Value = false;
                }
            }
        }

        /// <summary>A node's new data has every curve on, without keys. The game's files never do; it copes, but there is no need.</summary>
        public static void Tidy( AvfxBase data ) {
            foreach( var part in EffectBatch.Children( data ) ) if( part is AvfxCurveData { IsColor: false, Keys.Count: 0 } ) part.SetAssigned( false );
        }
    }
}
