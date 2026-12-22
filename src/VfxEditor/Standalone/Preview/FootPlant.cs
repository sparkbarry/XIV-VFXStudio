using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Takes the sliding out of planted feet (footskate clean-up, as Kovar, Schreiner and Gleicher describe it): where
    /// <see cref="PoseBalance"/> finds a planted foot sliding, the foot stays at the middle of the way it slid, eases
    /// back to its own motion on either side, and the hips come down a little where a leg would not reach. It all goes
    /// into a layer of its own as keys of the always-on leg IK, so it can be weighed, muted, changed by hand or undone.
    /// </summary>
    public static class FootPlant {
        /// <summary>The hips come down at most this far (metres) to let a leg reach; past it the foot is held as near as it goes.</summary>
        public const float DeepestDrop = 0.15f;
        /// <summary>A leg is not pulled straighter than this part of its length, unless the motion already has it so.</summary>
        private const float Straightest = 0.998f;
        /// <summary>While a held foot goes back to its own motion, it is moved this far (metres) a frame at most, over 4 to 15 frames.</summary>
        private const float Ease = 0.01f;
        private const int ShortestEase = 4, LongestEase = 15, DropEase = 6;

        /// <summary>One leg over the motion, in the world.</summary>
        private sealed class Leg {
            public PoseIk.Chain Chain;
            public Vector3[] Hip, Ankle;
            public float[] Length, Reach;
            public PoseBalance.Foot?[] Feet;
            /// <summary>The frames the foot is held, and how far it is moved along the ground at each frame.</summary>
            public bool[] Held;
            public Vector3[] Offset;
        }

        /// <summary>What to do to the feet: worked out by <see cref="Work"/>, put on the pose by <see cref="Put"/>.</summary>
        public sealed class Plan {
            /// <summary>Stretches held, on both feet together.</summary>
            public int Stretches { get; internal set; }
            /// <summary>The furthest a foot is moved, and the hips are lowered (metres).</summary>
            public float Furthest { get; internal set; }
            public float Drop { get; internal set; }
            /// <summary>Some frames ask for more than the hips may come down.</summary>
            public bool OutOfReach { get; internal set; }
            public bool Any => Stretches > 0;
            internal string Carrier;
            internal List<PoseLayer.Key> Hips = [];
            internal readonly Dictionary<string, List<PoseLayer.Key>> Feet = [];
        }

        /// <summary>
        /// Works out how to hold the feet of these findings still (only the sliding ones count), over the whole motion from
        /// frame 0 to <paramref name="last"/>. Changes nothing, so it can run beside the interface.
        /// </summary>
        public static Plan Work( HavokSkeleton skeleton, Func<int, Matrix4x4[]> poseAt, Matrix4x4 world, int last, IEnumerable<PoseBalance.Finding> findings ) {
            var plan = new Plan();
            var slides = findings.Where( f => f.Kind == PoseBalance.Problem.Slide && f.Side is 0 or 1 && f.From <= last ).ToList();
            if( slides.Count == 0 || last < 1 || !Matrix4x4.Invert( world, out var toModel ) ) return plan;
            var poses = new Matrix4x4[last + 1][];
            for( var f = 0; f <= last; f++ ) if( ( poses[f] = poseAt( f ) ) == null ) return plan;

            var carrier = skeleton.IndexOf( "n_hara" ) is >= 0 and var hara ? hara : skeleton.IndexOf( "j_kosi" );
            var soles = PoseBalance.Soles( skeleton );
            var legs = new Leg[2];
            for( var side = 0; side < 2; side++ ) {
                var chain = PoseIk.Chains.First( c => c.Leg && c.End == $"j_asi_d_{PoseBalance.Sides[side]}" );
                int hip = skeleton.IndexOf( chain.Upper ), knee = skeleton.IndexOf( chain.Middle ), ankle = skeleton.IndexOf( chain.End );
                if( hip < 0 || knee < 0 || ankle < 0 || carrier < 0 ) return plan;
                Vector3[] Path( int bone ) => [.. poses.Select( p => Vector3.Transform( p[bone].Translation, world ) )];
                var leg = legs[side] = new Leg { Chain = chain, Hip = Path( hip ), Ankle = Path( ankle ), Held = new bool[last + 1], Offset = new Vector3[last + 1] };
                var knees = Path( knee );
                leg.Length = [.. knees.Select( ( k, f ) => Vector3.Distance( leg.Hip[f], k ) + Vector3.Distance( k, leg.Ankle[f] ) )];
                leg.Reach = [.. leg.Length.Select( ( l, f ) => Math.Max( l * Straightest, Vector3.Distance( leg.Hip[f], leg.Ankle[f] ) ) )];
            }
            for( var side = 0; side < 2; side++ ) legs[side].Feet = [.. poses.Select( p => PoseBalance.At( skeleton, p, world, soles ).Feet[side] )];

            // A motion that ends as it begins is played round and round: its feet must also go on from the last frame to the first
            var loops = last >= 10 && legs.All( l => Vector3.Distance( l.Ankle[0], l.Ankle[last] ) < 0.015f && Vector3.Distance( l.Hip[0], l.Hip[last] ) < 0.015f );

            foreach( var slide in slides ) for( var f = Math.Max( 0, slide.From ); f <= Math.Min( last, slide.To ); f++ ) legs[slide.Side].Held[f] = legs[slide.Side].Feet[f] != null;
            foreach( var leg in legs ) {
                if( !leg.Held.Any( h => h ) ) continue;
                // Easing back can make a foot that was stepping slowly count as planted, and sliding: those frames are held too
                for( var pass = 0; pass < 8; pass++ ) {
                    Settle( leg, loops );
                    var moved = leg.Feet.Select( ( foot, f ) => foot is { } x ? x with { Heel = x.Heel + leg.Offset[f], Toe = x.Toe + leg.Offset[f] } : ( PoseBalance.Foot? )null ).ToList();
                    var more = false;
                    foreach( var (from, to, _) in PoseBalance.Slides( moved ) ) {
                        // Only what this made slide: another slide the motion had, and was not asked about, stays
                        if( !Enumerable.Range( from, to - from + 1 ).Any( f => leg.Offset[f] != Vector3.Zero ) ) continue;
                        for( var f = from; f <= to; f++ ) { more |= !leg.Held[f]; leg.Held[f] = true; }
                    }
                    if( !more ) break;
                }
            }
            if( legs.All( l => !l.Held.Any( h => h ) ) ) return plan;

            // The hips come down where a held foot is out of its leg's reach
            var drop = new float[last + 1];
            for( var f = 0; f <= last; f++ ) foreach( var leg in legs ) {
                if( leg.Offset[f] == Vector3.Zero ) continue;
                var target = leg.Ankle[f] + leg.Offset[f];
                var across = new Vector2( target.X - leg.Hip[f].X, target.Z - leg.Hip[f].Z ).LengthSquared();
                var down = leg.Reach[f] * leg.Reach[f] - across;
                var need = down <= 0 ? float.MaxValue : leg.Hip[f].Y - target.Y - MathF.Sqrt( down );
                if( need > DeepestDrop ) { plan.OutOfReach = true; need = DeepestDrop; }
                drop[f] = Math.Max( drop[f], need );
            }
            drop = Smooth( drop, loops );

            plan.Stretches = legs.Sum( l => Runs( l.Held, loops ).Count );
            plan.Furthest = legs.Max( l => l.Offset.Max( o => o.Length() ) );
            plan.Drop = drop.Max();
            plan.Carrier = skeleton.Names[carrier];

            // As keys. The hips' move is in their parent's space
            if( plan.Drop > 1e-4f ) {
                var parent = skeleton.Parents[carrier];
                var moves = new Vector3[last + 1];
                for( var f = 0; f <= last; f++ ) {
                    var down = Vector3.TransformNormal( new Vector3( 0, -drop[f], 0 ), toModel );
                    moves[f] = parent >= 0 && Matrix4x4.Invert( poses[f][parent], out var toParent ) ? Vector3.TransformNormal( down, toParent ) : down;
                }
                plan.Hips = [.. Needed( moves, 0, last ).Select( f => new PoseLayer.Key { Frame = f, Move = moves[f], Ease = PoseLayer.Linear, Channels = PoseLayer.MoveKey } )];
            }
            // A foot is on its IK wherever it, or the hips above it, is moved: with the hips down, the other foot keeps its place too
            foreach( var leg in legs ) {
                var targets = new Vector3[last + 1];
                var on = new bool[last + 1];
                for( var f = 0; f <= last; f++ ) {
                    targets[f] = Vector3.Transform( leg.Ankle[f] + leg.Offset[f], toModel );
                    on[f] = leg.Offset[f] != Vector3.Zero || drop[f] > 1e-5f;
                }
                var keys = new SortedDictionary<int, PoseLayer.Key>();
                void Key( int f, float weight ) => keys[f] = new PoseLayer.Key { Frame = f, Turn = new( weight, 0, 0 ), Move = targets[f], Ease = PoseLayer.Linear, Channels = PoseLayer.TurnKey | PoseLayer.MoveKey };
                foreach( var (from, to) in Runs( on, false ) ) {
                    foreach( var f in Needed( targets, from, to ) ) Key( f, 1 );
                    // Off on the frames beside, where the foot is where the motion has it anyway
                    if( from > 0 && !keys.ContainsKey( from - 1 ) ) Key( from - 1, 0 );
                    if( to < last ) Key( to + 1, 0 );
                }
                if( keys.Count > 0 ) plan.Feet[PoseIk.Track( leg.Chain )] = [.. keys.Values];
            }
            return plan;
        }

        /// <summary>Puts a plan on the pose as a new layer on top. Returns the keys in it.</summary>
        public static int Put( Plan plan, string layerName ) {
            if( !plan.Any ) return 0;
            PoseLayer.Choose( PoseLayer.Layers.Count - 1 );
            PoseLayer.AddLayer( layerName );
            var layer = PoseLayer.Layers[PoseLayer.Active];
            // With another layer soloed, only soloed ones play
            layer.Solo = PoseLayer.Layers.Any( l => l.Solo );
            foreach( var (track, keys) in plan.Feet ) layer.Bones[track] = [.. keys.Select( k => k.Copy() )];
            if( plan.Hips.Count > 0 ) layer.Bones[plan.Carrier] = [.. plan.Hips.Select( k => k.Copy() )];
            PoseLayer.Enabled = true;
            PoseLayer.Touch();
            return layer.Bones.Values.Sum( k => k.Count );
        }

        /// <summary>Puts a plan straight into poses (one a frame, from frame 0; a transform for every bone in its parent's space), leaving the pose layers alone.</summary>
        public static void Bake( Plan plan, HavokSkeleton skeleton, BoneTransform[][] poses ) {
            if( !plan.Any ) return;
            var carrier = skeleton.IndexOf( plan.Carrier );
            var hips = new Dictionary<string, List<PoseLayer.Key>> { [plan.Carrier] = plan.Hips };
            for( var f = 0; f < poses.Length; f++ ) {
                poses[f][carrier].Translation += PoseLayer.At( hips, plan.Carrier, f ).Move;
                PoseIk.Solve( poses[f], skeleton, f, plan.Feet );
            }
        }

        /// <summary>How far to move the foot at each frame: onto one spot while it is held, easing to and from its own motion between.</summary>
        private static void Settle( Leg leg, bool loops ) {
            var count = leg.Held.Length;
            // In a loop the last frame is the first again: worked out round a ring without it
            var ring = loops ? count - 1 : count;
            if( loops ) leg.Held[0] = leg.Held[ring] = leg.Held[0] || leg.Held[ring];
            Array.Clear( leg.Offset );
            var runs = Runs( loops ? leg.Held[..ring] : leg.Held, loops );
            foreach( var (from, to) in runs ) {
                Vector3 low = new( float.MaxValue ), high = new( float.MinValue );
                for( var f = from; f <= to; f++ ) {
                    var at = PoseBalance.Middle( leg.Feet[f % ring]!.Value );
                    (low, high) = (Vector3.Min( low, at ), Vector3.Max( high, at ));
                }
                for( var f = from; f <= to; f++ ) leg.Offset[f % ring] = ( ( low + high ) / 2 - PoseBalance.Middle( leg.Feet[f % ring]!.Value ) ) with { Y = 0 };
            }
            static int Frames( Vector3 offset ) => Math.Clamp( ( int )MathF.Ceiling( offset.Length() * 1.5f / Ease ), ShortestEase, LongestEase ); // a smooth ease is half as fast again in its middle
            static float Smoothly( float t ) => t * t * ( 3 - 2 * t );
            for( var r = 0; r < runs.Count; r++ ) {
                // The gap after this run, up to the next (round the loop), or the end
                var after = runs[r].To;
                var next = r + 1 < runs.Count ? runs[r + 1].From : loops ? runs[0].From + ring : -1;
                var a = leg.Offset[after % ring];
                var b = next < 0 ? Vector3.Zero : leg.Offset[next % ring];
                var end = next < 0 ? count : next;
                int fromA = Frames( a ), fromB = Frames( b );
                for( var f = after + 1; f < end; f++ ) {
                    int sinceA = f - after, untilB = next < 0 ? int.MaxValue : next - f;
                    leg.Offset[f % ring] = next >= 0 && next - after <= fromA + fromB
                        ? Vector3.Lerp( a, b, Smoothly( sinceA / ( float )( next - after ) ) ) // too near to go back in between
                        : sinceA < fromA ? a * ( 1 - Smoothly( sinceA / ( float )fromA ) )
                        : untilB < fromB ? b * ( 1 - Smoothly( untilB / ( float )fromB ) ) : Vector3.Zero;
                }
            }
            if( loops ) leg.Offset[ring] = leg.Offset[0];
            else if( runs.Count > 0 && runs[0].From is > 0 and var first ) {
                var b = leg.Offset[first];
                var fromB = Frames( b );
                for( var f = Math.Max( 0, first - fromB + 1 ); f < first; f++ ) leg.Offset[f] = b * ( 1 - Smoothly( ( first - f ) / ( float )fromB ) );
            }
        }

        /// <summary>The stretches of frames that are on; round a ring, one over its end goes on past the count.</summary>
        private static List<(int From, int To)> Runs( bool[] on, bool ring ) {
            var runs = new List<(int From, int To)>();
            for( var f = 0; f < on.Length; f++ ) {
                if( !on[f] ) continue;
                if( runs.Count > 0 && runs[^1].To == f - 1 ) runs[^1] = (runs[^1].From, f);
                else runs.Add( (f, f) );
            }
            if( ring && runs.Count > 1 && runs[0].From == 0 && runs[^1].To == on.Length - 1 ) {
                runs[^1] = (runs[^1].From, on.Length + runs[0].To);
                runs.RemoveAt( 0 );
            }
            return runs;
        }

        /// <summary>Smooths the way down without ever being less than asked for: the most near each frame, then their weighed mean.</summary>
        private static float[] Smooth( float[] need, bool loops ) {
            if( need.Max() <= 0 ) return need;
            var ring = loops ? need.Length - 1 : need.Length;
            int At( int f ) => loops ? ( f % ring + ring ) % ring : Math.Clamp( f, 0, ring - 1 );
            var near = new float[ring];
            for( var f = 0; f < ring; f++ ) for( var d = -DropEase; d <= DropEase; d++ ) near[f] = Math.Max( near[f], need[At( f + d )] );
            var result = new float[need.Length];
            for( var f = 0; f < need.Length; f++ ) {
                float sum = 0, weights = 0;
                for( var d = -DropEase; d <= DropEase; d++ ) {
                    var weight = 1 + MathF.Cos( MathF.PI * d / ( DropEase + 1 ) );
                    sum += near[At( f + d )] * weight;
                    weights += weight;
                }
                result[f] = sum / weights;
            }
            return result;
        }

        /// <summary>The frames a path needs keys at to stay within a millimetre when it goes straight between them (Ramer-Douglas-Peucker).</summary>
        private static List<int> Needed( Vector3[] path, int from, int to ) {
            var keep = new SortedSet<int> { from, to };
            var spans = new Stack<(int, int)>();
            spans.Push( (from, to) );
            while( spans.Count > 0 ) {
                var (a, b) = spans.Pop();
                var (worst, at) = (0.001f, -1);
                for( var f = a + 1; f < b; f++ ) {
                    var off = Vector3.Distance( path[f], Vector3.Lerp( path[a], path[b], ( f - a ) / ( float )( b - a ) ) );
                    if( off > worst ) (worst, at) = (off, f);
                }
                if( at < 0 ) continue;
                keep.Add( at );
                spans.Push( (a, at) );
                spans.Push( (at, b) );
            }
            return [.. keep];
        }
    }
}
