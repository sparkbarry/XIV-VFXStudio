using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Feet on the ground and balance, as animators check them (Cascadeur's centre of mass and support area, Maya's foot
    /// slide checks): where each foot's sole is against the ground, a planted foot that slides, a foot through the ground,
    /// and the body's centre of mass against the area the planted feet hold up. The ground is y = 0 of the world.
    /// </summary>
    public static class PoseBalance {
        /// <summary>A sole this close to the ground (metres) stands on it.</summary>
        public const float Contact = 0.035f;
        /// <summary>Deeper than this under the ground is through it.</summary>
        public const float Through = 0.03f;
        /// <summary>A planted foot moving more than this along the ground (metres) over its contact slides.</summary>
        public const float Slide = 0.04f;
        /// <summary>A foot on the ground moving slower than this (metres a frame) is planted; faster, it is stepping or swivelling on purpose.</summary>
        public const float Planted = 0.02f;

        public static readonly string[] Sides = ["l", "r"];

        // Body parts and their share of the body's mass (Winter, Biomechanics and Motor Control of Human Movement): the part
        // lies between two bones (the same bone twice: at it)
        private static readonly (string From, string To, float Share)[] Parts = [
            ("j_kubi", "j_kao", 0.081f),
            ("j_kosi", "j_sebo_c", 0.497f),
            ("j_ude_a_l", "j_ude_b_l", 0.028f), ("j_ude_a_r", "j_ude_b_r", 0.028f),
            ("j_ude_b_l", "j_te_l", 0.016f), ("j_ude_b_r", "j_te_r", 0.016f),
            ("j_te_l", "j_te_l", 0.006f), ("j_te_r", "j_te_r", 0.006f),
            ("j_asi_a_l", "j_asi_c_l", 0.100f), ("j_asi_a_r", "j_asi_c_r", 0.100f),
            ("j_asi_c_l", "j_asi_d_l", 0.0465f), ("j_asi_c_r", "j_asi_d_r", 0.0465f),
            ("j_asi_d_l", "j_asi_e_l", 0.0145f), ("j_asi_d_r", "j_asi_e_r", 0.0145f),
        ];

        /// <summary>One foot at one moment: its heel and toe on the ground's plane, and how high the sole is above it.</summary>
        public readonly record struct Foot( Vector3 Heel, Vector3 Toe, float Height ) {
            public bool Down => Height < Contact;
            public bool Under => Height < -Through;
        }

        /// <summary>The whole check at one moment.</summary>
        public sealed record State( Foot?[] Feet, Vector3? Centre, List<Vector2> Support, float Outside );

        /// <summary>How far above the ankle and toe bones the sole is when standing at rest (the rest pose stands on the ground).</summary>
        public static (float Ankle, float Toe)[] Soles( HavokSkeleton skeleton ) {
            var rest = skeleton.WorldMatrices( skeleton.ReferencePose );
            return [.. Sides.Select( side => {
                var ankle = skeleton.IndexOf( $"j_asi_d_{side}" );
                var toe = skeleton.IndexOf( $"j_asi_e_{side}" );
                var a = ankle >= 0 ? rest[ankle].Translation.Y : 0.08f;
                var t = toe >= 0 ? rest[toe].Translation.Y : 0.03f;
                return (Math.Max( 0, a ), Math.Max( 0, t ));
            } )];
        }

        /// <summary>Feet, centre of mass and support at one moment; <paramref name="world"/> places the model on the stage.</summary>
        public static State At( HavokSkeleton skeleton, Matrix4x4[] model, Matrix4x4 world, (float Ankle, float Toe)[] soles ) {
            Vector3? Where( string bone ) => skeleton.IndexOf( bone ) is var i and >= 0 && i < model.Length ? Vector3.Transform( model[i].Translation, world ) : null;
            var feet = new Foot?[2];
            for( var s = 0; s < 2; s++ ) {
                if( Where( $"j_asi_d_{Sides[s]}" ) is not { } ankle ) continue;
                var toe = Where( $"j_asi_e_{Sides[s]}" ) ?? ankle;
                var heelHeight = ankle.Y - soles[s].Ankle;
                var toeHeight = toe.Y - soles[s].Toe;
                feet[s] = new Foot( ankle with { Y = 0 }, toe with { Y = 0 }, Math.Min( heelHeight, toeHeight ) );
            }
            // Centre of mass: each part's middle, weighed by its share
            var sum = Vector3.Zero;
            var weight = 0f;
            foreach( var (from, to, share) in Parts ) {
                if( Where( from ) is not { } a || Where( to ) is not { } b ) continue;
                sum += ( a + b ) / 2 * share;
                weight += share;
            }
            Vector3? centre = weight > 0.5f ? sum / weight : null;
            // Support: the planted feet's soles, a little wide, as one outline
            var points = new List<Vector2>();
            foreach( var foot in feet ) {
                if( foot is not { Down: true } f ) continue;
                var along = new Vector2( f.Toe.X - f.Heel.X, f.Toe.Z - f.Heel.Z );
                var across = along.LengthSquared() > 1e-6f ? Vector2.Normalize( new Vector2( -along.Y, along.X ) ) * 0.045f : new Vector2( 0.045f, 0 );
                var heel = new Vector2( f.Heel.X, f.Heel.Z ) - ( along.LengthSquared() > 1e-6f ? Vector2.Normalize( along ) * 0.04f : Vector2.Zero );
                var toe = new Vector2( f.Toe.X, f.Toe.Z ) + ( along.LengthSquared() > 1e-6f ? Vector2.Normalize( along ) * 0.05f : Vector2.Zero );
                points.AddRange( [heel + across, heel - across, toe + across, toe - across] );
            }
            var hull = Hull( points );
            var outside = centre is { } c && hull.Count >= 3 ? Outside( hull, new Vector2( c.X, c.Z ) ) : 0;
            return new State( feet, centre, hull, outside );
        }

        /// <summary>How far a point is outside a convex outline (0 inside).</summary>
        public static float Outside( List<Vector2> hull, Vector2 p ) {
            var inside = true;
            var nearest = float.MaxValue;
            for( var i = 0; i < hull.Count; i++ ) {
                var a = hull[i];
                var b = hull[( i + 1 ) % hull.Count];
                var edge = b - a;
                if( edge.X * ( p.Y - a.Y ) - edge.Y * ( p.X - a.X ) < 0 ) inside = false;
                var t = Math.Clamp( Vector2.Dot( p - a, edge ) / Math.Max( 1e-9f, edge.LengthSquared() ), 0, 1 );
                nearest = Math.Min( nearest, Vector2.Distance( p, a + edge * t ) );
            }
            return inside ? 0 : nearest;
        }

        /// <summary>The convex outline of points, anticlockwise (Andrew's monotone chain).</summary>
        public static List<Vector2> Hull( List<Vector2> points ) {
            var sorted = points.Distinct().OrderBy( p => p.X ).ThenBy( p => p.Y ).ToList();
            if( sorted.Count < 3 ) return sorted;
            static float Cross( Vector2 o, Vector2 a, Vector2 b ) => ( a.X - o.X ) * ( b.Y - o.Y ) - ( a.Y - o.Y ) * ( b.X - o.X );
            var hull = new List<Vector2>();
            foreach( var pass in new[] { sorted, Enumerable.Reverse( sorted ).ToList() } ) {
                var start = hull.Count;
                foreach( var p in pass ) {
                    while( hull.Count >= start + 2 && Cross( hull[^2], hull[^1], p ) <= 0 ) hull.RemoveAt( hull.Count - 1 );
                    hull.Add( p );
                }
                hull.RemoveAt( hull.Count - 1 );
            }
            return hull;
        }

        public enum Problem { Slide, Through, Balance }

        /// <summary>Something wrong over some frames: which foot (or none), how bad at worst (metres).</summary>
        public sealed record Finding( Problem Kind, int Side, int From, int To, float Worst );

        /// <summary>A foot's middle on the ground.</summary>
        public static Vector3 Middle( Foot foot ) => ( foot.Heel + foot.Toe ) / 2;

        /// <summary>Each stretch one foot is planted (down and nearly still) and still goes further along the ground than <see cref="Slide"/>.</summary>
        public static List<(int From, int To, float Worst)> Slides( IReadOnlyList<Foot?> feet ) {
            bool Still( int i, int k ) => k < 0 || k >= feet.Count || feet[k] is not { } other || Vector3.Distance( Middle( feet[i]!.Value ), Middle( other ) ) < Planted;
            bool Stands( int i ) => feet[i] is { Down: true } && Still( i, i - 1 ) && Still( i, i + 1 );
            var found = new List<(int, int, float)>();
            var start = -1;
            for( var i = 0; i <= feet.Count; i++ ) {
                var down = i < feet.Count && Stands( i );
                if( down && start < 0 ) start = i;
                if( down || start < 0 ) continue;
                var first = Middle( feet[start]!.Value );
                var worst = 0f;
                for( var k = start + 1; k < i; k++ ) worst = Math.Max( worst, Vector3.Distance( Middle( feet[k]!.Value ), first ) );
                if( i - start >= 4 && worst > Slide ) found.Add( (start, i - 1, worst) );
                start = -1;
            }
            return found;
        }

        /// <summary>
        /// Goes through the frames: planted feet that slide along the ground, feet through it, and the centre of mass
        /// outside the planted feet for a while (more than a quarter second, 5 cm out) while standing.
        /// </summary>
        public static List<Finding> Check( HavokSkeleton skeleton, Func<int, Matrix4x4[]> poseAt, Matrix4x4 world, int from, int to ) {
            var soles = Soles( skeleton );
            var states = new List<State>();
            for( var f = from; f <= to; f++ ) states.Add( poseAt( f ) is { } pose ? At( skeleton, pose, world, soles ) : new State( new Foot?[2], null, [], 0 ) );
            var found = new List<Finding>();
            for( var side = 0; side < 2; side++ ) {
                var feet = states.Select( x => x.Feet[side] ).ToList();
                found.AddRange( Slides( feet ).Select( x => new Finding( Problem.Slide, side, from + x.From, from + x.To, x.Worst ) ) );
                var start = -1;
                var deepest = 0f;
                for( var i = 0; i <= states.Count; i++ ) {
                    var under = i < states.Count && states[i].Feet[side] is { Under: true };
                    if( under ) { if( start < 0 ) start = i; deepest = Math.Max( deepest, -states[i].Feet[side]!.Value.Height ); continue; }
                    if( start >= 0 && i - start >= 2 ) found.Add( new Finding( Problem.Through, side, from + start, from + i - 1, deepest ) );
                    (start, deepest) = (-1, 0);
                }
            }
            {
                var start = -1;
                var worst = 0f;
                for( var i = 0; i <= states.Count; i++ ) {
                    var off = i < states.Count && states[i].Outside > 0.05f && states[i].Feet.All( f => f is { Down: true } );
                    if( off ) { if( start < 0 ) start = i; worst = Math.Max( worst, states[i].Outside ); continue; }
                    if( start >= 0 && i - start >= 8 ) found.Add( new Finding( Problem.Balance, -1, from + start, from + i - 1, worst ) );
                    (start, worst) = (-1, 0);
                }
            }
            return [.. found.OrderBy( f => f.From )];
        }
    }
}
