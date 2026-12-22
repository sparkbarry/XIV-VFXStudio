using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Simulator;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.PhybFormat.Simulator.CollisionData;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Hair, skirts and ears swaying by the skeleton's physics files (.phyb): chains of points hang from animated bones under
    /// gravity, wind and damping, drawn back to the animation, kept within cones, off the body and apart from each other. An
    /// approximation: post alignment and friction are left out, and the game's exact step (60 a second here) is not known.
    /// </summary>
    public sealed class PhysicsSway {
        public static bool Enabled = true;
        /// <summary>Lets an editor supply the physics file it has open, so edits show at once.</summary>
        public static Func<string, PhybFile> OpenFile;

        /// <summary>Metres per second, on top of the wind the files themselves name.</summary>
        public static Vector3 Wind;
        /// <summary>The wind when no wind field is on: what a plain slider sets.</summary>
        public static Vector3 Steady;

        private const float Step60 = 1f / 60;
        // How much of a correction the upper end of a segment takes. In the game a lower bone's cone moves the bone above it too
        // (measured there on c…t6242: 1.3 and 6 degrees above for 6 and 26 below); about this gives the same.
        private const float Back = 0.2f;

        private sealed class Chain {
            public Vector3[] Position, Previous;
        }

        private sealed record Link( PhybChain Chain, int[] Bones, Chain State, float[] Length );

        private Chain StateOf( PhybChain chain, int[] bones, Matrix4x4[] pose ) {
            if( States.TryGetValue( chain, out var state ) && state.Position.Length == bones.Length ) return state;
            Vector3[] start = [.. bones.Select( ( _, i ) => Animated( chain, bones, pose, i ) )];
            return States[chain] = new Chain { Position = start, Previous = [.. start] };
        }

        private readonly List<(string Path, PhybFile File)> Files = [];
        private readonly Dictionary<PhybChain, Chain> States = [];
        private readonly Dictionary<int, Quaternion> Turn = []; // skeleton bone -> rotation on top of the animation, in the bone's frame
        public readonly HavokSkeleton Skeleton;
        private Matrix4x4[] Last;

        public PhysicsSway( HavokSkeleton skeleton ) {
            Skeleton = skeleton;
            foreach( var source in skeleton.Source.Split( '+' ) ) {
                var path = source.Replace( " (mod)", "" ).Replace( "/skl_", "/phy_" ).Replace( ".sklb", ".phyb" );
                if( !path.EndsWith( ".phyb" ) ) continue;
                try { if( CharacterSetup.ReadCharacterFile( path ) is { } data ) Files.Add( (path, ( PhybFile )FormatRegistry.Parse( data, path, verify: false )) ); }
                catch( Exception e ) { Dalamud.Error( e, $"Could not read {path}" ); }
            }
            // Physics files open in the editor move whatever bones of theirs the character has, whatever they are called
            foreach( var (path, file) in Opened() ) Add( path, file );
        }

        /// <summary>Physics files open in the editor, with where they came from.</summary>
        public static Func<IEnumerable<(string Path, PhybFile File)>> Opened = () => [];

        /// <summary>For looking at a file whose name does not say whose it is.</summary>
        public void Add( string path, PhybFile file ) {
            if( !Files.Any( f => SameName( f.Path, path ) ) ) Files.Add( (path, file) );
        }

        private static bool SameName( string a, string b ) => System.IO.Path.GetFileName( a ).Equals( System.IO.Path.GetFileName( b ), StringComparison.OrdinalIgnoreCase );

        // ===== To be drawn =====

        public sealed record Strand( PhybSimulator Simulator, PhybChain Chain, Vector3[] Points );
        public sealed record Solid( string Name, object Part, Obstacle Shape, bool Own );

        /// <summary>The other physics files loaded with one: a hair's chains may be kept off shapes the body's file names.</summary>
        public List<PhybFile> Others( string path ) => [.. Files.Where( f => !SameName( f.Path, path ) ).Select( f => OpenFile?.Invoke( f.Path ) ?? f.File )];

        /// <summary>A file's chains and everything they may bump into, where they are now.</summary>
        public (List<Strand> Strands, List<Solid> Solids) Shapes( string path ) {
            var strands = new List<Strand>();
            var solids = new List<Solid>();
            foreach( var (at, parsed) in Files.Where( f => SameName( f.Path, path ) ) ) {
                var file = OpenFile?.Invoke( at ) ?? parsed;
                foreach( var simulator in file.Simulation.Simulators ) foreach( var chain in simulator.Chains ) if( States.TryGetValue( chain, out var state ) ) strands.Add( new( simulator, chain, state.Position ) );
                if( Last == null ) continue;
                var used = file.Simulation.Simulators.SelectMany( s => s.CollisionObjects ).ToList();
                bool Inside( string name ) => used.Find( u => u.CollisionName.Value == name )?.Type.Value == CollisionType.Inside;
                void Add( string name, object part, bool own ) { if( ShapeOf( Skeleton, Others( path ).Prepend( file ), name, Inside( name ), Last ) is { } shape ) solids.Add( new( name, part, shape, own ) ); }
                foreach( var c in file.Collision.Capsules ) Add( c.Name.Value, c, true );
                foreach( var c in file.Collision.Spheres ) Add( c.Name.Value, c, true );
                foreach( var c in file.Collision.NormalPlanes ) Add( c.Name.Value, c, true );
                foreach( var name in used.Select( u => u.CollisionName.Value ).Distinct().Where( n => !solids.Any( s => s.Name == n ) ).ToList() ) Add( name, null, false );
            }
            return (strands, solids);
        }

        /// <summary>Where a bone is now.</summary>
        public Matrix4x4 Bone( string name ) => Last != null && Skeleton.IndexOf( name ) is var i and >= 0 ? Last[i] : Matrix4x4.Identity;

        /// <summary>A point someone is pulling at.</summary>
        public (PhybChain Chain, int Node, Vector3 To)? Held;

        public int Chains => Files.Sum( f => f.File.Simulation.Simulators.Sum( s => s.Chains.Count ) );

        /// <summary>Every chain that moves this character: the file it is in and the bones it turns.</summary>
        public IEnumerable<(string Path, PhybChain Chain, string[] Bones)> Swinging => from f in Files let file = OpenFile?.Invoke( f.Path ) ?? f.File from s in file.Simulation.Simulators from c in s.Chains
            let bones = c.Nodes.Select( n => n.BoneName.Value ).Where( n => Skeleton.IndexOf( n ) >= 0 ).ToArray() where bones.Length > 0 && c.Nodes.Count > 1 select (f.Path, c, bones);

        public void Reset() {
            States.Clear();
            Turn.Clear();
            Last = null;
        }

        /// <summary>The sway found by the last step: skeleton bone -> turn after the animated one, in the bone's own frame.</summary>
        public IReadOnlyDictionary<int, Quaternion> Turns => Turn;

        /// <summary>Adds the sway found so far to an animated pose.</summary>
        public void Apply( BoneTransform[] local ) {
            if( local == null ) return;
            var baked = PoseLayer.Swaying; // these sway by their keys
            foreach( var (bone, turn) in Turn ) if( bone >= 0 && bone < local.Length && !baked.Contains( Skeleton.Names[bone] ) ) local[bone].Rotation = Quaternion.Normalize( local[bone].Rotation * turn );
        }

        /// <summary>Advances one frame (1/30 second) towards an animated pose.</summary>
        public void Advance( BoneTransform[] local ) {
            if( local == null || local.Length < Skeleton.Count ) return;
            var now = Skeleton.WorldMatrices( local );
            var before = Last ?? now;
            Turn.Clear();
            foreach( var (path, parsed) in Files ) {
                var file = OpenFile?.Invoke( path ) ?? parsed;
                foreach( var simulator in file.Simulation.Simulators ) {
                    var links = new List<Link>();
                    foreach( var chain in simulator.Chains ) {
                        var bones = chain.Nodes.Select( n => Skeleton.IndexOf( n.BoneName.Value ) ).ToArray();
                        // Only the last node may be without a bone: it marks the tip.
                        links.Add( bones.Length < 2 || bones.SkipLast( 1 ).Any( b => b < 0 ) ? null : new Link( chain, bones, StateOf( chain, bones, before ),
                            [.. bones.Select( ( _, i ) => i == 0 ? 0 : Vector3.Distance( Animated( chain, bones, now, i - 1 ), Animated( chain, bones, now, i ) ) )] ) );
                    }
                    Simulate( file, simulator, links, before, now, local );
                }
            }
            Last = now;
        }

        private static Vector3 Animated( PhybChain chain, int[] bones, Matrix4x4[] pose, int i ) =>
            bones[i] >= 0 ? pose[bones[i]].Translation : Vector3.Transform( chain.LastBoneOffset.Value, pose[bones[i - 1]] );

        private void Simulate( PhybFile file, PhybSimulator simulator, List<Link> links, Matrix4x4[] before, Matrix4x4[] now, BoneTransform[] local ) {
            var obstacles = simulator.CollisionObjects.Take( 32 ).Select( o => ShapeOf( Skeleton, Files.Select( f => OpenFile?.Invoke( f.Path ) ?? f.File ).Where( f => f != file ).Prepend( file ), o.CollisionName.Value, o.Type.Value == CollisionType.Inside, now ) ).ToList();
            var wind = simulator.Params.Wind.Value + Wind;
            for( var half = 1; half <= 2; half++ ) {
                foreach( var (chain, bones, state, _) in links.OfType<Link>() ) {
                    Vector3 Goal( int i ) => Vector3.Lerp( Animated( chain, bones, before, i ), Animated( chain, bones, now, i ), half / 2f );
                    var keep = 1 - Math.Clamp( chain.Dampening.Value, 0, 1 );
                    var furthest = Math.Max( 0, chain.MaxSpeed.Value ) * Step60;
                    state.Previous[0] = state.Position[0];
                    state.Position[0] = Goal( 0 );
                    for( var i = 1; i < bones.Length; i++ ) {
                        var node = chain.Nodes[i];
                        var move = ( state.Position[i] - state.Previous[i] ) * keep;
                        move += ( wind * Step60 - move ) * Math.Clamp( node.WindScale.Value, 0, 1 ) * ( wind == Vector3.Zero ? 0 : 1 ); // carried along by the air
                        if( move.Length() > furthest ) move *= furthest / move.Length();
                        state.Previous[i] = state.Position[i];
                        state.Position[i] += move + simulator.Params.Gravity.Value * node.GravityScale.Value * ( Step60 * Step60 );
                        state.Position[i] = Vector3.Lerp( state.Position[i], Goal( i ), Math.Clamp( node.AttractByAnimation.Value, 0, 1 ) );
                        if( Held is { } held && held.Chain == chain && held.Node == i ) state.Position[i] = state.Previous[i] = held.To;
                    }
                }
                for( var loop = 0; loop < Math.Clamp( ( int )simulator.Params.ConstraintLoop.Value, 1, 8 ); loop++ ) {
                    Extras( simulator, links, now );
                    Connect( simulator, links, obstacles );
                    foreach( var (chain, _, state, _) in links.OfType<Link>() ) for( var i = 1; i < state.Position.Length; i++ ) for( var o = 0; o < obstacles.Count; o++ )
                        if( ( chain.Nodes[i].CollisionFlag.Value & 1u << o ) != 0 ) state.Position[i] += Push( obstacles[o], state.Position[i], state.Position[i], chain.Nodes[i].Radius.Value, out var _ );
                    foreach( var (chain, bones, state, length) in links.OfType<Link>() ) {
                        Constrain( chain, bones, state, length, local, now, Back );
                        Constrain( chain, bones, state, length, local, now, 0 );
                    }
                }
            }
            foreach( var link in links.OfType<Link>() ) Finish( link, local, now );
        }

        private void Finish( Link link, BoneTransform[] local, Matrix4x4[] now ) {
            var (chain, bones, state, _) = link;
            var count = bones.Length;
            // Turn each bone so it points at the next simulated point.
            var parent = Parent( bones[0], now );
            for( var i = 0; i < count - 1; i++ ) {
                var rest = local[bones[i]].ToMatrix() * parent; // where the bone would be if only the chain above it had moved
                var along = bones[i + 1] >= 0 ? local[bones[i + 1]].Translation : chain.LastBoneOffset.Value;
                var want = Vector3.TransformNormal( state.Position[i + 1] - state.Position[i], Inverse( rest ) );
                var turn = Between( along, want );
                // A chain may skip bones; those follow their parent.
                Turn[bones[i]] = turn;
                var own = local[bones[i]] with { Rotation = Quaternion.Normalize( local[bones[i]].Rotation * turn ) };
                parent = own.ToMatrix() * parent;
                if( bones[i + 1] >= 0 && Skeleton.Parents[bones[i + 1]] != bones[i] ) break;
            }
        }

        private Matrix4x4 Parent( int bone, Matrix4x4[] pose ) => Skeleton.Parents[bone] < 0 ? Matrix4x4.Identity : pose[Skeleton.Parents[bone]];
        private static Matrix4x4 Inverse( Matrix4x4 m ) => Matrix4x4.Invert( m, out var inverse ) ? inverse : Matrix4x4.Identity;

        private static Quaternion Between( Vector3 from, Vector3 to ) {
            if( from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f ) return Quaternion.Identity;
            from = Vector3.Normalize( from );
            to = Vector3.Normalize( to );
            var dot = Vector3.Dot( from, to );
            if( dot < -0.9999f ) return Quaternion.CreateFromAxisAngle( Vector3.Normalize( Vector3.Cross( from, MathF.Abs( from.X ) < 0.9f ? Vector3.UnitX : Vector3.UnitY ) ), MathF.PI );
            return Quaternion.Normalize( new Quaternion( Vector3.Cross( from, to ), 1 + dot ) );
        }

        /// <summary>Segments keep their length and stay inside each node's cone, which turns with the chain above it.</summary>
        private void Constrain( PhybChain chain, int[] bones, Chain state, float[] length, BoneTransform[] local, Matrix4x4[] now, float back ) {
            var parent = Parent( bones[0], now );
            for( var i = 0; i < bones.Length - 1; i++ ) {
                var node = chain.Nodes[i];
                var frame = local[bones[i]].ToMatrix() * parent;
                var direction = state.Position[i + 1] - state.Position[i];
                direction = direction.LengthSquared() < 1e-12f ? Vector3.TransformNormal( Vector3.UnitX, frame ) : Vector3.Normalize( direction );
                var axis = Vector3.TransformNormal( node.ConeAxisOffset.Value, parent ); // in the parent bone's frame: there 92-98% of the game's rest poses lie inside
                if( axis.LengthSquared() > 1e-10f && node.ConeMaxAngle.Value is >= 0 and < MathF.PI ) {
                    axis = Vector3.Normalize( axis );
                    var angle = MathF.Acos( Math.Clamp( Vector3.Dot( axis, direction ), -1, 1 ) );
                    if( angle > node.ConeMaxAngle.Value ) direction = Vector3.Transform( axis, Quaternion.Slerp( Quaternion.Identity, Between( axis, direction ), node.ConeMaxAngle.Value / angle ) );
                }
                // What a segment lacks is made up at both ends, so a bone also moves the one above it.
                var lacks = state.Position[i] + direction * length[i + 1] - state.Position[i + 1];
                if( i > 0 && back > 0 ) state.Position[i] -= lacks * back;
                state.Position[i + 1] = state.Position[i] + direction * length[i + 1];
                var along = bones[i + 1] >= 0 ? local[bones[i + 1]].Translation : chain.LastBoneOffset.Value;
                var turn = Between( along, Vector3.TransformNormal( direction, Inverse( frame ) ) );
                parent = ( local[bones[i]] with { Rotation = Quaternion.Normalize( local[bones[i]].Rotation * turn ) } ).ToMatrix() * parent;
                if( bones[i + 1] >= 0 && Skeleton.Parents[bones[i + 1]] != bones[i] ) return;
            }
        }

        // ===== What else acts on the points =====

        public sealed record Obstacle( Vector3 A, Vector3 B, float Radius, bool Inside, Vector3? Normal = null );

        /// <summary>A collision shape by name, from the first file that has it.</summary>
        public static Obstacle ShapeOf( HavokSkeleton skeleton, IEnumerable<PhybFile> files, string name, bool inside, Matrix4x4[] now ) {
            Vector3? At( string bone, Vector3 offset ) => skeleton.IndexOf( bone ) is var i and >= 0 ? Vector3.Transform( offset, now[i] ) : null;
            foreach( var collision in files.Select( f => f.Collision ) ) {
                if( collision.Capsules.FirstOrDefault( c => c.Name.Value == name ) is { } capsule )
                    return At( capsule.StartBone.Value, capsule.StartOffset.Value ) is { } a && At( capsule.EndBone.Value, capsule.EndOffset.Value ) is { } b ? new( a, b, capsule.Radius.Value, inside ) : null;
                if( collision.Spheres.FirstOrDefault( c => c.Name.Value == name ) is { } sphere )
                    return At( sphere.Bone.Value, sphere.BoneOffset.Value ) is { } centre ? new( centre, centre, sphere.Thickness.Value, inside ) : null;
                if( collision.NormalPlanes.FirstOrDefault( c => c.Name.Value == name ) is { } plane )
                    return At( plane.Bone.Value, plane.BoneOffset.Value ) is { } point && plane.Normal.Value.LengthSquared() > 1e-8f
                        ? new( point, point, plane.Thickness.Value, inside, Vector3.Normalize( Vector3.TransformNormal( plane.Normal.Value, now[skeleton.IndexOf( plane.Bone.Value )] ) ) ) : null;
            }
            return null;
        }

        /// <summary>How far a point, or a line between two, has to move to leave an obstacle (or stay within it), and where along the line it touches.</summary>
        public static Vector3 Push( Obstacle o, Vector3 from, Vector3 to, float radius, out float along ) {
            along = 0;
            if( o == null ) return default;
            if( o.Normal is { } normal ) {
                float start = Vector3.Dot( from - o.A, normal ), end = Vector3.Dot( to - o.A, normal );
                along = end < start ? 1 : 0;
                var depth = radius - Math.Min( start, end );
                return depth > 0 && depth < radius + o.Radius ? normal * depth : default; // past its thickness a plane lets go
            }
            // Nearest points of the two lines, by turns; a few rounds are plenty for a preview.
            var touch = ( from + to ) / 2;
            var nearest = o.A;
            for( var i = 0; i < 4; i++ ) {
                nearest = Nearest( o.A, o.B, touch, out _ );
                touch = Nearest( from, to, nearest, out along );
            }
            var away = touch - nearest;
            var distance = away.Length();
            if( distance < 1e-6f ) return default;
            var limit = o.Inside ? Math.Max( 0, o.Radius - radius ) : o.Radius + radius;
            return o.Inside == distance > limit ? away * ( ( limit - distance ) / distance ) : default;
        }

        private static Vector3 Nearest( Vector3 a, Vector3 b, Vector3 point, out float along ) {
            var line = b - a;
            along = line.LengthSquared() < 1e-12f ? 0 : Math.Clamp( Vector3.Dot( point - a, line ) / line.LengthSquared(), 0, 1 );
            return a + line * along;
        }

        /// <summary>Pins and attractions to bones, springs between points, and the cloth stretched between two chains.</summary>
        private void Extras( PhybSimulator simulator, List<Link> links, Matrix4x4[] now ) {
            Vector3? At( string bone, Vector3 offset ) => Skeleton.IndexOf( bone ) is var i and >= 0 ? Vector3.Transform( offset, now[i] ) : null;
            Link LinkOf( int chain, int node ) => chain >= 0 && chain < links.Count && links[chain] is { } link && node >= 0 && node < link.Bones.Length ? link : null;
            // The first point of a chain is fixed to its bone.
            static void Move( Link link, int node, Vector3 by ) { if( node > 0 ) link.State.Position[node] += by; }

            foreach( var a in simulator.Attracts ) if( LinkOf( a.ChainId.Value, a.NodeId.Value ) is { } link && At( a.BoneName.Value, a.BoneOffset.Value ) is { } goal )
                Move( link, a.NodeId.Value, ( goal - link.State.Position[a.NodeId.Value] ) * Math.Clamp( a.Stiffness.Value, 0, 1 ) );
            foreach( var p in simulator.Pins ) if( LinkOf( p.ChainId.Value, p.NodeId.Value ) is { } link && At( p.BoneName.Value, p.BoneOffset.Value ) is { } goal )
                Move( link, p.NodeId.Value, goal - link.State.Position[p.NodeId.Value] );
            foreach( var x in simulator.Springs ) if( LinkOf( x.ChainId1.Value, x.NodeId1.Value ) is { } one && LinkOf( x.ChainId2.Value, x.NodeId2.Value ) is { } two ) {
                int i = x.NodeId1.Value, j = x.NodeId2.Value;
                var between = two.State.Position[j] - one.State.Position[i];
                var length = between.Length();
                if( length < 1e-6f ) continue;
                var off = length - Vector3.Distance( Animated( one.Chain, one.Bones, now, i ), Animated( two.Chain, two.Bones, now, j ) );
                var correction = between / length * ( off * Math.Clamp( off > 0 ? x.StretchStiffness.Value : x.CompressStiffness.Value, 0, 1 ) / 2 );
                Move( one, i, correction );
                Move( two, j, -correction );
            }
        }

        /// <summary>Connectors keep the cloth between two chains off the body.</summary>
        private static void Connect( PhybSimulator simulator, List<Link> links, List<Obstacle> obstacles ) {
            foreach( var c in simulator.Connectors ) {
                int i = c.NodeId1.Value, j = c.NodeId2.Value;
                if( c.ChainId1.Value < 0 || c.ChainId1.Value >= links.Count || c.ChainId2.Value < 0 || c.ChainId2.Value >= links.Count || links[c.ChainId1.Value] is not { } one || links[c.ChainId2.Value] is not { } two
                    || i < 0 || j < 0 || i >= one.Bones.Length || j >= two.Bones.Length ) continue;
                for( var o = 0; o < obstacles.Count; o++ ) {
                    if( ( c.CollisionFlag.Value & 1u << o ) == 0 ) continue;
                    var push = Push( obstacles[o], one.State.Position[i], two.State.Position[j], c.CollisionRadius.Value, out var along ) * Math.Clamp( c.Repulsion.Value, 0, 1 );
                    if( i > 0 ) one.State.Position[i] += push * ( 1 - along );
                    if( j > 0 ) two.State.Position[j] += push * along;
                }
            }
        }
    }
}
