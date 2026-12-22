using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Parsing;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Collision;
using VfxEditor.PhybFormat.Collision.Capsule;
using VfxEditor.PhybFormat.Collision.Ellipsoid;
using VfxEditor.PhybFormat.Collision.NormalPlane;
using VfxEditor.PhybFormat.Collision.Sphere;
using VfxEditor.PhybFormat.Collision.ThreePointPlane;
using VfxEditor.PhybFormat.Simulator;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.PhybFormat.Simulator.CollisionData;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>How a chain behaves, with the values the game's own files mostly use for such things.</summary>
    public sealed record PhysicsFeel( string Name, float Damping, float Cone, float Pull, float Wind, float Gravity, float Radius ) {
        public static readonly PhysicsFeel[] All = [
            new( "短发¦Short hair", 0.01f, 25, 0.03f, 0.005f, 0.5f, 0.01f ), new( "长发¦Long hair", 0.03f, 45, 0.005f, 0.008f, 0.8f, 0.015f ), new( "衣摆裙子¦Cloth", 0.1f, 45, 0.01f, 0.01f, 1, 0.03f ),
            new( "尾巴¦Tail", 0.1f, 50, 0.03f, 0.005f, 0.75f, 0.04f ), new( "挂坠¦Pendant", 0.02f, 60, 0, 0.01f, 1, 0.01f ), new( "轻微抖动¦Slight jiggle", 0.1f, 10, 0.08f, 0, 0.1f, 0.01f ),
        ];
    }

    /// <summary>Makes and changes the parts of a physics file as whole things: a chain from a bone, a collision shape that fits the body. Each call is one undo step.</summary>
    public sealed partial class PhybEdit( PhybFile file, HavokSkeleton skeleton, CharacterModel model, IReadOnlyList<PhybFile> others, string path ) {
        private readonly Matrix4x4[] Rest = skeleton.WorldMatrices();

        public bool Run( Action edit ) {
            var before = file.Command.CanUndo;
            file.Command.ExecuteAutomation( edit );
            return before || file.Command.CanUndo;
        }

        private static void Do( ICommand command ) => CommandManager.Add( command );
        public static void Set<T>( ParsedSimpleBase<T> value, T next ) { if( !Equals( value.Value, next ) ) Do( new ParsedSimpleCommand<T>( value, next ) ); }
        private static void SetList<T>( List<T> list, IEnumerable<T> next ) => Do( new ListSetCommand<T>( list, next.ToList() ) );
        private static Matrix4x4 Inverse( Matrix4x4 m ) => Matrix4x4.Invert( m, out var inverse ) ? inverse : Matrix4x4.Identity;

        private IEnumerable<PhybChain> Chains => file.Simulation.Simulators.SelectMany( s => s.Chains );
        private IEnumerable<int> Children( int bone ) => Enumerable.Range( 0, skeleton.Count ).Where( i => skeleton.Parents[i] == bone );
        private int Depth( int bone ) => 1 + Children( bone ).Select( Depth ).DefaultIfEmpty( 0 ).Max();
        private HashSet<string> Taken() => [.. others.Append( file ).SelectMany( f => f.Simulation.Simulators ).SelectMany( s => s.Chains ).SelectMany( c => c.Nodes ).Select( n => n.BoneName.Value ).Where( n => n.Length > 0 )];

        // ===== Chains =====

        /// <summary>A chain from a bone down to its tip.</summary>
        public PhybChain AddChain( int bone, PhysicsFeel feel, PhybSimulator into = null ) {
            PhybChain made = null;
            Run( () => made = Chain( bone, feel, into ) );
            return made;
        }

        private PhybChain Chain( int bone, PhysicsFeel feel, PhybSimulator into ) {
            var taken = Taken();
            if( taken.Contains( skeleton.Names[bone] ) ) throw new InvalidOperationException( $"{skeleton.Names[bone]} 已经在骨链里了¦{skeleton.Names[bone]} is in a chain already" );
            var bones = new List<int> { bone };
            while( bones.Count < 12 && Children( bones[^1] ).Where( c => !taken.Contains( skeleton.Names[c] ) ).OrderByDescending( Depth ).FirstOrDefault( -1 ) is var next and >= 0 ) bones.Add( next );
            into ??= file.Simulation.Simulators.LastOrDefault( s => s.Chains.Count < 250 ) ?? NewSimulator();
            var chain = new PhybChain( file, into );
            chain.MaxSpeed.Value = 4;
            chain.RepulsionStrength.Value = 1;
            // The last point has no bone: it marks how far the last bone reaches.
            for( var i = 0; i <= bones.Count; i++ ) {
                var node = new PhybNode( file, into );
                node.BoneName.Value = i < bones.Count ? skeleton.Names[bones[i]] : "";
                chain.Nodes.Add( node );
            }
            chain.LastBoneOffset.Value = Tip( bones[^1], bones.Count > 1 ? Vector3.Distance( Rest[bones[^1]].Translation, Rest[bones[^2]].Translation ) : 0.1f );
            for( var i = 0; i < chain.Nodes.Count; i++ ) chain.Nodes[i].ConeAxisOffset.Value = Axis( chain, bones, i );
            Feel( chain, feel, ( value, next ) => value.Value = next );
            SetList( into.Chains, into.Chains.Append( chain ) );
            return chain;
        }

        /// <summary>Which way a segment points at rest, in the frame of the bone above it: the middle of the cone it may swing in.</summary>
        private Vector3 Axis( PhybChain chain, List<int> bones, int i ) {
            if( i >= bones.Count ) return Vector3.UnitX;
            var to = i + 1 < bones.Count ? Rest[bones[i + 1]].Translation : Vector3.Transform( chain.LastBoneOffset.Value, Rest[bones[i]] );
            var along = to - Rest[bones[i]].Translation;
            var parent = skeleton.Parents[bones[i]];
            if( parent >= 0 ) along = Vector3.TransformNormal( along, Inverse( Rest[parent] ) );
            return along.LengthSquared() < 1e-10f ? Vector3.UnitX : Vector3.Normalize( along );
        }

        /// <summary>The far end of what hangs on a bone, in its own frame.</summary>
        private Vector3 Tip( int bone, float fallback ) {
            var points = Skin( bone ).ToList();
            if( points.Count == 0 ) return new Vector3( fallback, 0, 0 );
            // Bones point along X; what hangs off another way keeps its own direction.
            var far = points.Select( p => p.X ).Order().ElementAt( points.Count * 9 / 10 );
            if( far > 0.01f ) return new Vector3( far, 0, 0 );
            return points.OrderBy( p => p.Length() ).ElementAt( points.Count * 9 / 10 ) is var end && end.Length() > 0.01f ? end : new Vector3( fallback, 0, 0 );
        }

        /// <summary>The model's points that mostly follow a bone, in its frame.</summary>
        private IEnumerable<Vector3> Skin( int bone ) {
            if( model == null ) yield break;
            for( var i = 0; i < model.Triangles.Count && i < model.Skin.Count; i++ ) foreach( var (index, weight) in model.Skin[i] )
                if( weight > 0.45f && index < model.Rig.Count && model.Rig[index].Bone == bone ) yield return Vector3.Transform( model.Triangles[i].Position, model.Rig[index].ToBone );
        }

        private static void Feel( PhybChain chain, PhysicsFeel feel, Action<ParsedSimpleBase<float>, float> set ) {
            set( chain.Dampening, feel.Damping );
            for( var i = 0; i < chain.Nodes.Count; i++ ) {
                var (node, last) = (chain.Nodes[i], i == chain.Nodes.Count - 1);
                set( node.Radius, feel.Radius );
                set( node.AttractByAnimation, i == 0 ? 0 : feel.Pull );
                set( node.WindScale, feel.Wind );
                set( node.GravityScale, i == 0 ? 1 : feel.Gravity );
                set( node.ConeMaxAngle, last ? MathF.PI : feel.Cone * MathF.PI / 180 );
            }
        }

        public bool Apply( PhybChain chain, PhysicsFeel feel ) => Run( () => Feel( chain, feel, Set ) );

        private PhybSimulator NewSimulator() {
            var made = new PhybSimulator( file );
            made.Params.Gravity.Value = new Vector3( 0, -9.8f, 0 );
            made.Params.ConstraintLoop.Value = 2;
            made.Params.CollisionLoop.Value = 1;
            made.Params.Flags.Value = SimulatorFlags.Simulating | SimulatorFlags.Collisions_Handled | SimulatorFlags.Fixed_Length;
            made.Params.Group.Value = Kind switch { 'h' => 3, 'm' => 9, 't' => 16, _ => ( byte )( path.Contains( "phy_m" ) ? 10 : 2 ) }; // as the game's files have it
            SetList( file.Simulation.Simulators, file.Simulation.Simulators.Append( made ) );
            return made;
        }

        private char Kind => Regex.Match( path, @"phy_[cdmw]\d{4}([a-z])\d{4}" ) is { Success: true } m ? m.Groups[1].Value[0] : 'b';

        /// <summary>The feel most likely wanted for this kind of file.</summary>
        public PhysicsFeel Usual => PhysicsFeel.All[Kind switch { 'h' => 0, 'm' => 4, 't' => 2, _ => 3 }];

        /// <summary>A chain for every free bone that was added for physics and has none yet.</summary>
        public int AddMissing() {
            var number = Regex.Match( path, @"[a-z](\d{4})\.phyb" ).Groups[1].Value;
            var mark = Kind switch { 'h' => $"j_ex_h{number}", 'm' => "j_ex_met", 't' => "j_ex_top", _ => "j_ex_" };
            var taken = Taken();
            bool Free( int b ) => b >= 0 && skeleton.Names[b].StartsWith( mark, StringComparison.OrdinalIgnoreCase ) && !taken.Contains( skeleton.Names[b] );
            var roots = Enumerable.Range( 0, skeleton.Count ).Where( b => Free( b ) && !Free( skeleton.Parents[b] ) ).ToList();
            if( roots.Count > 0 ) Run( () => { foreach( var root in roots ) Chain( root, Usual, null ); } );
            return roots.Count;
        }

        // ===== Collision =====

        public static string NameOf( object part ) => part is PhybChain c ? c.Nodes.FirstOrDefault()?.BoneName.Value ?? "" : PhybParts.NameField( part )?.Value ?? "";

        private static IEnumerable<string> Names( PhybCollision c ) => c.Capsules.Select( x => x.Name.Value ).Concat( c.Spheres.Select( x => x.Name.Value ) ).Concat( c.NormalPlanes.Select( x => x.Name.Value ) ).Concat( c.Ellipsoids.Select( x => x.Name.Value ) ).Concat( c.ThreePointPlanes.Select( x => x.Name.Value ) );

        /// <summary>Collision shapes chains can be kept off: this file's, then those of the files loaded with it.</summary>
        public IEnumerable<string> Shapes => Names( file.Collision ).Concat( others.SelectMany( f => Names( f.Collision ) ) ).Distinct();

        private string Free( string name ) {
            name = Regex.Replace( name, "^[jn]_", "" );
            if( name.Length > 26 ) name = name[..26];
            var used = Shapes.ToHashSet();
            var free = name;
            for( var i = 2; used.Contains( free ); i++ ) free = $"{name}_{i}";
            return free;
        }

        /// <summary>A capsule along a bone, as thick as the body there.</summary>
        public PhybCapsule AddCapsule( int bone ) {
            PhybCapsule made = null;
            Run( () => made = Capsule( bone ) );
            return made;
        }

        private PhybCapsule Capsule( int bone ) {
            var points = Skin( bone ).ToList();
            var next = Children( bone ).OrderByDescending( Depth ).FirstOrDefault( -1 );
            var end = next >= 0 ? Vector3.Transform( Rest[next].Translation, Inverse( Rest[bone] ) ) : Tip( bone, 0.1f );
            if( end.Length() < 0.01f ) end = new Vector3( 0.05f, 0, 0 );
            var along = Vector3.Normalize( end );
            var made = new PhybCapsule( file );
            made.Name.Value = Free( skeleton.Names[bone] );
            made.StartBone.Value = made.EndBone.Value = skeleton.Names[bone];
            made.EndOffset.Value = end;
            made.Radius.Value = Thickness( points.Select( p => ( p - along * Vector3.Dot( p, along ) ).Length() ), 0.04f );
            SetList( file.Collision.Capsules, file.Collision.Capsules.Append( made ) );
            return made;
        }

        public PhybSphere AddSphere( int bone ) {
            PhybSphere made = null;
            Run( () => made = Sphere( bone ) );
            return made;
        }

        private PhybSphere Sphere( int bone ) {
            var points = Skin( bone ).ToList();
            Vector3 low = new( float.MaxValue ), high = new( float.MinValue );
            foreach( var p in points ) (low, high) = (Vector3.Min( low, p ), Vector3.Max( high, p ));
            var made = new PhybSphere( file );
            made.Name.Value = Free( skeleton.Names[bone] );
            made.Bone.Value = skeleton.Names[bone];
            made.BoneOffset.Value = points.Count == 0 ? default : ( low + high ) / 2;
            made.Thickness.Value = Thickness( points.Select( p => Vector3.Distance( p, made.BoneOffset.Value ) ), 0.05f );
            SetList( file.Collision.Spheres, file.Collision.Spheres.Append( made ) );
            return made;
        }

        // A little inside the skin, so that what lies on it is not pushed off.
        private static float Thickness( IEnumerable<float> distances, float fallback ) => distances.Order().ToList() is { Count: > 8 } all ? MathF.Max( 0.005f, MathF.Round( all[all.Count / 2] * 0.85f, 4 ) ) : fallback;

        /// <summary>Shapes for the parts of the body this kind of file rubs against, with every chain kept off them.</summary>
        public int AddBody() {
            string[] capsules = Kind switch {
                'h' => ["j_kubi", "j_sebo_c", "j_sako_l", "j_sako_r"], 'm' => ["j_kubi", "j_sebo_c"],
                _ => ["j_sebo_b", "j_kosi", "j_asi_a_l", "j_asi_a_r", "j_asi_c_l", "j_asi_c_r"],
            };
            var made = 0;
            Run( () => {
                foreach( var name in capsules.Where( n => skeleton.IndexOf( n ) >= 0 && !file.Collision.Capsules.Any( c => c.EndBone.Value == n ) ) ) {
                    // The body's own file may have one already, which is what the game's hair uses.
                    var shape = others.SelectMany( f => f.Collision.Capsules ).FirstOrDefault( c => c.EndBone.Value == name )?.Name.Value ?? Capsule( skeleton.IndexOf( name ) ).Name.Value;
                    if( Chains.Any() && Chains.All( c => c.Simulator.CollisionObjects.Any( o => o.CollisionName.Value == shape ) ) ) continue;
                    foreach( var chain in Chains ) Keep( chain, shape, true );
                    made++;
                }
            } );
            return made;
        }

        public bool Avoids( PhybChain chain, string name ) => chain.Simulator.CollisionObjects.FindIndex( c => c.CollisionName.Value == name ) is var i and >= 0 and < 32 && chain.Nodes.Any( n => ( n.CollisionFlag.Value & 1u << i ) != 0 );

        /// <summary>Keeps a chain off a shape, or lets it through.</summary>
        public bool Avoid( PhybChain chain, string name, bool on ) => Run( () => Keep( chain, name, on ) );
        public bool AvoidAll( string name ) => Run( () => { foreach( var chain in Chains ) Keep( chain, name, true ); } );

        private void Keep( PhybChain chain, string name, bool on ) {
            var list = chain.Simulator.CollisionObjects;
            var at = list.FindIndex( c => c.CollisionName.Value == name );
            if( at < 0 ) {
                if( !on || list.Count >= 32 ) return;
                var entry = new PhybCollisionData( file, chain.Simulator );
                entry.CollisionName.Value = name;
                entry.Type.Value = CollisionType.Outside;
                SetList( list, list.Append( entry ) );
                at = list.Count - 1;
            }
            var shape = PhysicsSway.ShapeOf( skeleton, others.Prepend( file ), name, false, Rest );
            for( var i = 1; i < chain.Nodes.Count; i++ ) {
                var node = chain.Nodes[i];
                // A point that rests inside, like a hair's root in the head, would be pushed out for good.
                var bone = skeleton.IndexOf( node.BoneName.Value );
                var place = bone >= 0 ? Rest[bone].Translation : skeleton.IndexOf( chain.Nodes[i - 1].BoneName.Value ) is var last and >= 0 ? Vector3.Transform( chain.LastBoneOffset.Value, Rest[last] ) : default;
                var inside = shape != null && PhysicsSway.Push( shape, place, place, node.Radius.Value * 0.5f, out _ ).Length() > 0.01f;
                Set( node.CollisionFlag, on && !inside ? node.CollisionFlag.Value | 1u << at : node.CollisionFlag.Value & ~( 1u << at ) );
            }
        }

        // ===== Both =====

        public void Delete( object part ) => Run( () => Remove( part ) );

        private void Remove( object part ) {
            if( RemoveRare( part ) ) return;
            if( part is PhybChain chain ) {
                var simulator = chain.Simulator;
                var at = simulator.Chains.IndexOf( chain );
                SetList( simulator.Chains, simulator.Chains.Where( c => c != chain ) );
                // What joins chains counts them.
                SetList( simulator.Connectors, simulator.Connectors.Where( c => c.ChainId1.Value != at && c.ChainId2.Value != at ) );
                SetList( simulator.Springs, simulator.Springs.Where( c => c.ChainId1.Value != at && c.ChainId2.Value != at ) );
                SetList( simulator.Attracts, simulator.Attracts.Where( c => c.ChainId.Value != at ) );
                SetList( simulator.Pins, simulator.Pins.Where( c => c.ChainId.Value != at ) );
                SetList( simulator.PostAlignments, simulator.PostAlignments.Where( c => c.ChainId.Value != at ) );
                foreach( var id in simulator.Connectors.SelectMany( c => new[] { c.ChainId1, c.ChainId2 } ).Concat( simulator.Springs.SelectMany( c => new[] { c.ChainId1, c.ChainId2 } ) ).Concat( simulator.Attracts.Select( c => c.ChainId ) )
                    .Concat( simulator.Pins.Select( c => c.ChainId ) ).Concat( simulator.PostAlignments.Select( c => c.ChainId ) ).Where( i => i.Value > at ) ) Set( id, id.Value - 1 );
                if( simulator.Chains.Count == 0 ) SetList( file.Simulation.Simulators, file.Simulation.Simulators.Where( s => s != simulator ) );
                return;
            }
            var name = NameOf( part );
            if( part is PhybCapsule capsule ) SetList( file.Collision.Capsules, file.Collision.Capsules.Where( c => c != capsule ) );
            else if( part is PhybSphere sphere ) SetList( file.Collision.Spheres, file.Collision.Spheres.Where( c => c != sphere ) );
            else if( part is PhybNormalPlane plane ) SetList( file.Collision.NormalPlanes, file.Collision.NormalPlanes.Where( c => c != plane ) );
            else if( part is PhybEllipsoid ellipsoid ) SetList( file.Collision.Ellipsoids, file.Collision.Ellipsoids.Where( c => c != ellipsoid ) );
            else if( part is PhybThreePointPlane three ) SetList( file.Collision.ThreePointPlanes, file.Collision.ThreePointPlanes.Where( c => c != three ) );
            foreach( var simulator in file.Simulation.Simulators ) {
                var at = simulator.CollisionObjects.FindIndex( c => c.CollisionName.Value == name );
                if( at < 0 ) continue;
                SetList( simulator.CollisionObjects, simulator.CollisionObjects.Where( ( _, i ) => i != at ) );
                // The flags count in that list.
                foreach( var flag in simulator.Chains.SelectMany( c => c.Nodes ).SelectMany( n => new[] { n.CollisionFlag, n.ContinuousCollisionFlag } ).Concat( simulator.Connectors.SelectMany( c => new[] { c.CollisionFlag, c.ContinuousCollisionFlag } ) ) )
                    Set( flag, flag.Value & ( 1u << at ) - 1 | ( at >= 31 ? 0 : flag.Value >> at + 1 << at ) );
            }
        }

        private static string Opposite( string name ) => PhybParts.Opposite( name );
        private static readonly Vector3 Flip = new( -1, 1, 1 );

        /// <summary>The same on the other side of the body. Null when there is no other side.</summary>
        public object Mirror( object part ) {
            object made = null;
            Run( () => made = Reflect( part ) );
            return made;
        }

        private object Reflect( object part ) {
            int Other( string bone ) => skeleton.IndexOf( Opposite( bone ) );
            (string, Vector3) Across( string bone, Vector3 offset ) {
                var to = Other( bone );
                if( to < 0 || skeleton.IndexOf( bone ) < 0 ) return (bone, offset);
                return (skeleton.Names[to], Vector3.Transform( Vector3.Transform( offset, Rest[skeleton.IndexOf( bone )] ) * Flip, Inverse( Rest[to] ) ));
            }
            object made = null;
            if( part is PhybChain chain && chain.Nodes.Count > 1 ) {
                var taken = Taken();
                if( chain.Nodes.SkipLast( 1 ).Any( n => Opposite( n.BoneName.Value ) == n.BoneName.Value || Other( n.BoneName.Value ) < 0 || taken.Contains( Opposite( n.BoneName.Value ) ) ) ) return null;
                {
                    var copy = new PhybChain( file, chain.Simulator );
                    foreach( var (to, from) in new[] { (copy.Dampening, chain.Dampening), (copy.MaxSpeed, chain.MaxSpeed), (copy.Friction, chain.Friction), (copy.CollisionDampening, chain.CollisionDampening), (copy.RepulsionStrength, chain.RepulsionStrength) } ) to.Value = from.Value;
                    copy.Type.Value = chain.Type.Value;
                    copy.LastBoneOffset.Value = Across( chain.Nodes[^2].BoneName.Value, chain.LastBoneOffset.Value ).Item2;
                    foreach( var node in chain.Nodes ) {
                        var twin = new PhybNode( file, chain.Simulator );
                        twin.BoneName.Value = Opposite( node.BoneName.Value );
                        foreach( var (to, from) in new ( ParsedFloat, ParsedFloat )[] { (twin.Radius, node.Radius), (twin.AttractByAnimation, node.AttractByAnimation), (twin.WindScale, node.WindScale), (twin.GravityScale, node.GravityScale), (twin.ConeMaxAngle, node.ConeMaxAngle) } ) to.Value = from.Value;
                        int bone = skeleton.IndexOf( node.BoneName.Value ), over = Other( node.BoneName.Value );
                        int above = bone < 0 ? -1 : skeleton.Parents[bone], aboveOver = over < 0 ? -1 : skeleton.Parents[over];
                        Vector3 Turn( Vector3 v ) => above < 0 || aboveOver < 0 ? v : Vector3.TransformNormal( Vector3.TransformNormal( v, Rest[above] ) * Flip, Inverse( Rest[aboveOver] ) );
                        twin.ConeAxisOffset.Value = Turn( node.ConeAxisOffset.Value );
                        twin.ConstraintPlaneNormal.Value = Turn( node.ConstraintPlaneNormal.Value );
                        copy.Nodes.Add( twin );
                    }
                    SetList( chain.Simulator.Chains, chain.Simulator.Chains.Append( copy ) );
                    foreach( var name in Shapes.ToList() ) if( Avoids( chain, name ) ) Keep( copy, Shapes.Contains( Opposite( name ) ) ? Opposite( name ) : name, true );
                    made = copy;
                }
            }
            else if( part is PhybCapsule capsule ) {
                var copy = new PhybCapsule( file );
                copy.Name.Value = Free( Opposite( capsule.Name.Value ) );
                (copy.StartBone.Value, copy.StartOffset.Value) = Across( capsule.StartBone.Value, capsule.StartOffset.Value );
                (copy.EndBone.Value, copy.EndOffset.Value) = Across( capsule.EndBone.Value, capsule.EndOffset.Value );
                copy.Radius.Value = capsule.Radius.Value;
                SetList( file.Collision.Capsules, file.Collision.Capsules.Append( copy ) );
                made = copy;
            }
            else if( part is PhybSphere sphere ) {
                var copy = new PhybSphere( file );
                copy.Name.Value = Free( Opposite( sphere.Name.Value ) );
                (copy.Bone.Value, copy.BoneOffset.Value) = Across( sphere.Bone.Value, sphere.BoneOffset.Value );
                copy.Thickness.Value = sphere.Thickness.Value;
                SetList( file.Collision.Spheres, file.Collision.Spheres.Append( copy ) );
                made = copy;
            }
            else if( part is PhybNormalPlane plane ) {
                var copy = new PhybNormalPlane( file );
                copy.Name.Value = Free( Opposite( plane.Name.Value ) );
                (copy.Bone.Value, copy.BoneOffset.Value) = Across( plane.Bone.Value, plane.BoneOffset.Value );
                copy.Normal.Value = this.Across( plane.Bone.Value, copy.Bone.Value, plane.Normal.Value );
                copy.Thickness.Value = plane.Thickness.Value;
                SetList( file.Collision.NormalPlanes, file.Collision.NormalPlanes.Append( copy ) );
                made = copy;
            }
            return made;
        }
    }
}
