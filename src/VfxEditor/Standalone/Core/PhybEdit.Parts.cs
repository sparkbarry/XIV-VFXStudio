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
            Named( name, part );
            Run( () => Rename( field, name ) );
        }

        /// <summary>Both sides of a pair, in one step.</summary>
        public void RenameBoth( object part, string name, object twin, string other ) {
            if( PhybParts.NameField( part ).Value == name ) return;
            Named( name, part );
            Named( other, twin );
            Run( () => { Rename( PhybParts.NameField( part ), name ); Rename( PhybParts.NameField( twin ), other ); } );
        }

        private void Named( string name, object but ) {
            if( name.Length == 0 || name.Length > 31 ) throw new InvalidOperationException( "名字要有 1 到 31 个字符¦A name has 1 to 31 characters" );
            if( PhybParts.ShapesOf( file ).Any( s => !ReferenceEquals( s, but ) && NameOf( s ) == name ) ) throw new InvalidOperationException( $"已经有叫 {name} 的碰撞体¦There is a shape called {name} already" );
        }

        private void Rename( ParsedPaddedString field, string name ) {
            var old = field.Value;
            Set( field, name );
            foreach( var mention in file.Simulation.Simulators.SelectMany( s => s.CollisionObjects.Concat( s.CollisionConnections ).Concat( s.Chains.SelectMany( c => c.Collisions ) ) ).Select( c => c.CollisionName )
                .Concat( file.Simulation.Simulators.SelectMany( s => s.PostAlignments ).Select( p => p.CollisionName ) ).Where( n => n.Value == old ).ToList() ) Set( mention, name );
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

        /// <summary>A chain with nothing in it yet, for a file whose bones are not known.</summary>
        public PhybChain AddEmptyChain( PhybSimulator into = null ) {
            PhybChain made = null;
            Run( () => {
                into ??= file.Simulation.Simulators.LastOrDefault( s => s.Chains.Count < 250 ) ?? NewSimulator();
                made = new PhybChain( file, into );
                (made.MaxSpeed.Value, made.RepulsionStrength.Value) = (4, 1);
                for( var i = 0; i < 2; i++ ) made.Nodes.Add( new PhybNode( file, into ) );
                Feel( made, Usual, ( value, next ) => value.Value = next );
                SetList( into.Chains, into.Chains.Append( made ) );
            } );
            return made;
        }

        /// <summary>A shape on a bone that is not fitted to the body.</summary>
        public object AddShape( PhybParts.Shape kind, string bone ) {
            object made = null;
            Run( () => {
                made = Shape( kind );
                PhybParts.NameField( made ).Value = Free( bone.Length > 0 ? bone : "new" );
                foreach( var on in PhybParts.Bones( made ) ) on.Value = bone;
                if( made is PhybCapsule capsule ) capsule.EndOffset.Value = new Vector3( 0.1f, 0, 0 );
                Thick( made ).Value = 0.05f;
                Put( made );
            } );
            return made;
        }

        /// <summary>Makes shapes into another kind, on the same bone and as thick; chains go on keeping off them.</summary>
        public List<object> Reshape( IEnumerable<object> parts, PhybParts.Shape kind ) {
            var made = new List<object>();
            Run( () => {
                foreach( var part in parts ) {
                    if( PhybParts.ShapeOf( part ) == kind ) { made.Add( part ); continue; }
                    var next = Shape( kind );
                    PhybParts.NameField( next ).Value = NameOf( part );
                    var (bones, to) = (PhybParts.Bones( part ), PhybParts.Bones( next ));
                    for( var i = 0; i < to.Length; i++ ) to[i].Value = bones[Math.Min( i, bones.Length - 1 )].Value;
                    if( Places( part ) is { Length: > 0 } from && Places( next ) is { Length: > 0 } places ) for( var i = 0; i < places.Length; i++ ) places[i].Value = from[Math.Min( i, from.Length - 1 )].Value;
                    if( next is PhybCapsule capsule && part is not PhybCapsule ) capsule.EndOffset.Value += new Vector3( 0.1f, 0, 0 );
                    Thick( next ).Value = Thick( part ).Value;
                    Take( part );
                    Put( next );
                    made.Add( next );
                }
            } );
            return made;
        }

        private object Shape( PhybParts.Shape kind ) {
            object made = kind switch {
                PhybParts.Shape.Capsule => new PhybCapsule( file ), PhybParts.Shape.Sphere => new PhybSphere( file ), PhybParts.Shape.Ellipsoid => new PhybEllipsoid( file ),
                PhybParts.Shape.NormalPlane => new PhybNormalPlane( file ), PhybParts.Shape.ThreePointPlane => new PhybThreePointPlane( file ), _ => throw new ArgumentException( "no such shape" ),
            };
            if( made is PhybNormalPlane plane ) plane.Normal.Value = Vector3.UnitY;
            return made;
        }

        private void Put( object shape ) {
            var c = file.Collision;
            switch( shape ) {
                case PhybCapsule x: SetList( c.Capsules, c.Capsules.Append( x ) ); break;
                case PhybSphere x: SetList( c.Spheres, c.Spheres.Append( x ) ); break;
                case PhybEllipsoid x: SetList( c.Ellipsoids, c.Ellipsoids.Append( x ) ); break;
                case PhybNormalPlane x: SetList( c.NormalPlanes, c.NormalPlanes.Append( x ) ); break;
                case PhybThreePointPlane x: SetList( c.ThreePointPlanes, c.ThreePointPlanes.Append( x ) ); break;
            }
        }

        /// <summary>Takes a shape out of its list, leaving every mention of it.</summary>
        private void Take( object shape ) {
            var c = file.Collision;
            switch( shape ) {
                case PhybCapsule x: SetList( c.Capsules, c.Capsules.Where( y => y != x ) ); break;
                case PhybSphere x: SetList( c.Spheres, c.Spheres.Where( y => y != x ) ); break;
                case PhybEllipsoid x: SetList( c.Ellipsoids, c.Ellipsoids.Where( y => y != x ) ); break;
                case PhybNormalPlane x: SetList( c.NormalPlanes, c.NormalPlanes.Where( y => y != x ) ); break;
                case PhybThreePointPlane x: SetList( c.ThreePointPlanes, c.ThreePointPlanes.Where( y => y != x ) ); break;
            }
        }

        /// <summary>Puts a simulator saved on its own (.phybsim) in the file.</summary>
        public PhybSimulator Load( byte[] saved ) {
            using var reader = new System.IO.BinaryReader( new System.IO.MemoryStream( saved ) );
            reader.ReadInt32(); // how many there are: one
            var made = new PhybSimulator( file, reader, 0 );
            Run( () => SetList( file.Simulation.Simulators, file.Simulation.Simulators.Append( made ) ) );
            return made;
        }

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
