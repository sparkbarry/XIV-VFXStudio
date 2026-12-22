using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.Parsing;
using VfxEditor.Parsing.String;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Collision.Capsule;
using VfxEditor.PhybFormat.Collision.Ellipsoid;
using VfxEditor.PhybFormat.Collision.NormalPlane;
using VfxEditor.PhybFormat.Collision.Sphere;
using VfxEditor.PhybFormat.Collision.ThreePointPlane;
using VfxEditor.PhybFormat.Simulator;
using VfxEditor.PhybFormat.Simulator.Attract;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.PhybFormat.Simulator.Connector;
using VfxEditor.PhybFormat.Simulator.Pin;
using VfxEditor.PhybFormat.Simulator.PostAlignment;
using VfxEditor.PhybFormat.Simulator.Spring;

namespace VfxEditor.Standalone.Core {
    // Changes to several parts at once, both sides of a pair, names, and the parts there is little of. Each call is one undo step.
    public sealed partial class PhybEdit {
        /// <summary>Changes a file that no character wears: everything works but what has to know where bones are.</summary>
        public static PhybEdit Without( PhybFile file ) => new( file, new HavokSkeleton(), null, [], "" );

        /// <summary>Whether a character wears it, so parts can be made to fit and mirrored.</summary>
        public bool Worn => skeleton.Count > 0;

        public void DeleteAll( IReadOnlyCollection<object> parts ) => Run( () => { foreach( var part in parts ) Remove( part ); } );

        /// <summary>Mirrors what can be; returns the copies.</summary>
        public List<object> MirrorAll( IEnumerable<object> parts ) {
            var made = new List<object>();
            Run( () => { foreach( var part in parts ) if( Reflect( part ) is { } copy ) made.Add( copy ); } );
            return made;
        }

        // ===== Names and bones =====

        /// <summary>Renames a shape and every mention of it in the file, so chains go on keeping off it.</summary>
        public void Rename( object part, string name ) {
            if( PhybParts.NameField( part ) is not { } field || name == field.Value ) return;
            if( name.Length == 0 || name.Length > 31 ) throw new InvalidOperationException( "名字要有 1 到 31 个字符¦A name has 1 to 31 characters" );
            if( PhybParts.ShapesOf( file ).Any( s => !ReferenceEquals( s, part ) && NameOf( s ) == name ) ) throw new InvalidOperationException( $"已经有叫 {name} 的碰撞体¦There is a shape called {name} already" );
            Run( () => {
                var old = field.Value;
                Set( field, name );
                foreach( var mention in file.Simulation.Simulators.SelectMany( s => s.CollisionObjects.Concat( s.CollisionConnections ).Concat( s.Chains.SelectMany( c => c.Collisions ) ) ).Select( c => c.CollisionName )
                    .Concat( file.Simulation.Simulators.SelectMany( s => s.PostAlignments ).Select( p => p.CollisionName ) ).Where( n => n.Value == old ).ToList() ) Set( mention, name );
            } );
        }

        /// <summary>Hangs a part on another bone; its twin, when given, on the bone of the other side.</summary>
        /// <param name="which">Which of <see cref="PhybParts.Bones"/>.</param>
        public void SetBone( object part, int which, string bone, object twin = null ) {
            if( bone.Length > 31 ) throw new InvalidOperationException( "骨骼名最多 31 个字符¦A bone's name has at most 31 characters" );
            Run( () => {
                var before = PhybParts.Bones( part )[which].Value;
                Set( PhybParts.Bones( part )[which], bone );
                if( twin != null && PhybParts.Bones( twin ) is var there && which < there.Length && there[which].Value == PhybParts.Opposite( before ) ) Set( there[which], PhybParts.Opposite( bone ) );
            } );
        }

        /// <summary>A move in one bone's frame, as the same move mirrored in the frame of the bone on the other side. As it is when nobody knows the bones.</summary>
        public Vector3 Across( string from, string to, Vector3 by ) {
            int a = skeleton.IndexOf( from ), b = skeleton.IndexOf( to );
            return a < 0 || b < 0 ? by : Vector3.TransformNormal( Vector3.TransformNormal( by, Rest[a] ) * Flip, Inverse( Rest[b] ) );
        }

        // ===== Values =====

        /// <summary>What is copied from a part: how it feels, not where it is.</summary>
        public sealed record Values( bool Chain, float[] Whole, List<float[]> Along );

        private static ParsedFloat[] Whole( object part ) => part switch {
            PhybChain c => [c.Dampening, c.MaxSpeed, c.Friction, c.CollisionDampening, c.RepulsionStrength],
            PhybCapsule c => [c.Radius], PhybSphere s => [s.Thickness], PhybEllipsoid e => [e.Radius], PhybNormalPlane p => [p.Thickness], PhybThreePointPlane p => [p.Thickness], _ => [],
        };
        private static ParsedFloat[] Along( PhybNode n ) => [n.Radius, n.AttractByAnimation, n.WindScale, n.GravityScale, n.ConeMaxAngle];

        /// <summary>How thick a shape is.</summary>
        public static ParsedFloat Thick( object part ) => PhybParts.ShapeOf( part ) == PhybParts.Shape.None ? null : Whole( part )[0];

        /// <summary>Where a shape is on its bones.</summary>
        public static ParsedFloat3[] Places( object part ) => part switch {
            PhybCapsule c => [c.StartOffset, c.EndOffset], PhybSphere s => [s.BoneOffset], PhybNormalPlane p => [p.BoneOffset], PhybThreePointPlane p => [p.BoneOffset], _ => [],
        };

        public static Values Copy( object part ) => new( part is PhybChain, [.. Whole( part ).Select( v => v.Value )], part is PhybChain c ? [.. c.Nodes.Select( n => Along( n ).Select( v => v.Value ).ToArray() )] : [] );

        /// <summary>Gives parts of the same kind copied values. Along a chain of another length they are spread out.</summary>
        public void Paste( IEnumerable<object> parts, Values values ) => Run( () => {
            foreach( var part in parts.Where( p => p is PhybChain == values.Chain ) ) {
                foreach( var (to, from) in Whole( part ).Zip( values.Whole ) ) Set( to, from );
                if( part is not PhybChain chain || values.Along.Count == 0 ) continue;
                // The first node hangs on its bone and the last only marks the tip: each has values of its own
                int Like( int i, int count ) => i == 0 || count < 2 ? 0 : i == count - 1 ? values.Along.Count - 1 : count < 4 || values.Along.Count < 4 ? Math.Min( i, Math.Max( 0, values.Along.Count - 2 ) )
                    : 1 + ( int )MathF.Round( ( i - 1f ) / ( count - 3 ) * ( values.Along.Count - 3 ) );
                for( var i = 0; i < chain.Nodes.Count; i++ ) foreach( var (to, from) in Along( chain.Nodes[i] ).Zip( values.Along[Like( i, chain.Nodes.Count )] ) ) Set( to, from );
            }
        } );

        // ===== What there is little of =====

        /// <summary>Adds an empty one, which is then filled in by hand.</summary>
        public object AddExtra( PhybParts.Extra kind, PhybSimulator into ) {
            object made = null;
            Run( () => {
                if( kind == PhybParts.Extra.Simulator ) { made = NewSimulator(); return; }
                into ??= file.Simulation.Simulators.LastOrDefault() ?? NewSimulator();
                T Add<T>( List<T> list, T item ) where T : class { SetList( list, list.Append( item ) ); return item; }
                made = kind switch {
                    PhybParts.Extra.Connector => Add( into.Connectors, new PhybConnector( file, into ) ), PhybParts.Extra.Spring => Add( into.Springs, new PhybSpring( file, into ) ),
                    PhybParts.Extra.Attract => Add( into.Attracts, new PhybAttract( file, into ) ), PhybParts.Extra.Pin => Add( into.Pins, new PhybPin( file, into ) ),
                    PhybParts.Extra.PostAlignment => Add( into.PostAlignments, new PhybPostAlignment( file, into ) ), _ => null,
                };
            } );
            return made;
        }

        /// <summary>A shape of a kind that is not fitted to the body: a plane or an ellipsoid, on a bone.</summary>
        public object AddShape( PhybParts.Shape kind, string bone ) {
            object made = null;
            Run( () => {
                T Add<T>( List<T> list, T item ) where T : class {
                    PhybParts.NameField( item ).Value = Free( bone );
                    PhybParts.Bones( item )[0].Value = bone;
                    SetList( list, list.Append( item ) );
                    return item;
                }
                made = kind switch {
                    PhybParts.Shape.Ellipsoid => Add( file.Collision.Ellipsoids, new PhybEllipsoid( file ) ), PhybParts.Shape.ThreePointPlane => Add( file.Collision.ThreePointPlanes, new PhybThreePointPlane( file ) ),
                    PhybParts.Shape.NormalPlane => Add( file.Collision.NormalPlanes, new PhybNormalPlane( file ) ), _ => null,
                };
                if( made is PhybNormalPlane plane ) (plane.Normal.Value, plane.Thickness.Value) = (Vector3.UnitY, 0.05f);
                if( Thick( made ) is { Value: 0 } thick ) thick.Value = 0.05f;
            } );
            return made;
        }

        /// <summary>Adds an item to one of the file's lists, or takes one out.</summary>
        public void Put<T>( List<T> list, IEnumerable<T> next ) => Run( () => SetList( list, next ) );

        /// <summary>Whether <see cref="Remove"/> knew what to do with it.</summary>
        private bool RemoveRare( object part ) {
            switch( part ) {
                case PhybSimulator s: SetList( file.Simulation.Simulators, file.Simulation.Simulators.Where( x => x != s ) ); return true;
                case PhybConnector c: SetList( c.Simulator.Connectors, c.Simulator.Connectors.Where( x => x != c ) ); return true;
                case PhybSpring c: SetList( c.Simulator.Springs, c.Simulator.Springs.Where( x => x != c ) ); return true;
                case PhybAttract c: SetList( c.Simulator.Attracts, c.Simulator.Attracts.Where( x => x != c ) ); return true;
                case PhybPin c: SetList( c.Simulator.Pins, c.Simulator.Pins.Where( x => x != c ) ); return true;
                case PhybPostAlignment c: SetList( c.Simulator.PostAlignments, c.Simulator.PostAlignments.Where( x => x != c ) ); return true;
                case PhybFile or Formats.PhybFormat.Extended.PhybExtended: return true; // part of the file itself
                default: return false;
            }
        }
    }
}
