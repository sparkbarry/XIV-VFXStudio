using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Fits a motion from a body of other proportions onto the game's, for <see cref="BvhImport.Apply"/>.
    /// Turns alone put the feet wherever the game's leg lengths happen to take them: floating, through the ground, sliding.
    /// So the whole motion is scaled by leg length, which keeps a planted foot planted, and each leg is bent a little more
    /// or less until its foot is where the file's is, at the same height over the ground.
    /// </summary>
    internal sealed class MotionFit {
        /// <summary>How far the hips may come down for a foot on the ground that the leg would not reach.</summary>
        private const float DeepestDrop = 0.15f;

        private sealed record Leg( int Thigh, int Shin, int Foot, int Toe );

        private readonly HavokSkeleton Skeleton;
        private readonly Quaternion[] RestTurns;
        private readonly Vector3[] Rest;
        private readonly Leg[] Game;
        private readonly Leg[] File;
        private readonly Vector3[] FileRest;
        private readonly Vector3 Left;
        private readonly Vector3 Origin;
        private readonly float Ground;

        /// <summary>The game's size against the file's, by the length of the legs.</summary>
        public float Scale { get; }

        /// <summary>The length of a skeleton's legs, hip to ankle, or 0 when it has none.</summary>
        public static float LegLength( HavokSkeleton skeleton ) {
            var rest = skeleton.WorldMatrices().Select( m => m.Translation ).ToArray();
            var legs = GameLegs( skeleton );
            return legs == null ? 0 : legs.Average( l => Length( rest, l ) );
        }

        private static float Length( Vector3[] at, Leg leg ) => Vector3.Distance( at[leg.Thigh], at[leg.Shin] ) + Vector3.Distance( at[leg.Shin], at[leg.Foot] );

        private static Leg[] GameLegs( HavokSkeleton skeleton ) {
            var legs = PoseIk.Chains.Where( c => c.Leg ).Select( c => new Leg( skeleton.IndexOf( c.Upper ), skeleton.IndexOf( c.Middle ), skeleton.IndexOf( c.End ), skeleton.IndexOf( c.End.Replace( "_d_", "_e_" ) ) ) ).ToArray();
            return legs.All( l => l.Thigh >= 0 && l.Shin >= 0 && l.Foot >= 0 ) ? legs : null;
        }

        /// <summary>Null when the file has no whole legs to go by (a capture of the upper body).</summary>
        /// <param name="places">Where the file's joints are, in the game's space, at a frame of the file (null: at rest).</param>
        public static MotionFit For( BvhImport.Motion motion, Dictionary<string, int> match, HavokSkeleton skeleton, Func<int?, Vector3[]> places ) {
            if( GameLegs( skeleton ) is not { } game ) return null;
            var file = new Leg[2];
            for( var i = 0; i < 2; i++ ) {
                var side = i == 0 ? "l" : "r";
                if( !match.TryGetValue( $"j_asi_a_{side}", out var thigh ) || !match.TryGetValue( $"j_asi_c_{side}", out var shin ) || !match.TryGetValue( $"j_asi_d_{side}", out var foot ) ) return null;
                file[i] = new Leg( thigh, shin, foot, match.TryGetValue( $"j_asi_e_{side}", out var toe ) ? toe : motion.Joints.FindIndex( j => j.Parent == foot && j.Offset.LengthSquared() > 1e-10f ) );
            }
            var rest = places( null );
            return file.Any( l => Length( rest, l ) < 1e-4f ) ? null : new MotionFit( motion, skeleton, game, file, rest, places );
        }

        private MotionFit( BvhImport.Motion motion, HavokSkeleton skeleton, Leg[] game, Leg[] file, Vector3[] fileRest, Func<int?, Vector3[]> places ) {
            (Skeleton, Game, File, FileRest) = (skeleton, game, file, fileRest);
            var rest = skeleton.WorldMatrices();
            Rest = [.. rest.Select( m => m.Translation )];
            RestTurns = [.. rest.Select( Turn )];
            Left = Vector3.Normalize( ( Rest[game[0].Thigh] - Rest[game[1].Thigh] ) with { Y = 0 } );
            var length = file.Average( l => Length( fileRest, l ) );
            Scale = game.Average( l => Length( Rest, l ) ) / length;
            Origin = Middle( motion.MovesFromRest ? fileRest : places( 0 ), file );
            // MMD's ground is where its model stands. A capture's is where its feet are lowest, but for a few stray frames:
            // its rest pose may hang from the origin, and its floor is seldom quite level with the file's.
            if( motion.MovesFromRest ) return;
            var lowest = Enumerable.Range( 0, motion.Frames.Count ).Select( f => { var at = places( f ); return file.Min( l => Height( at, l ) ); } ).Order().ToArray();
            Ground = lowest[( lowest.Length - 1 ) / 20];
            // Never down there though the rest pose stands on the file's floor: sitting or hanging, not standing on air
            var standsOnFloor = MathF.Abs( file.Min( l => Math.Min( fileRest[l.Foot].Y, l.Toe >= 0 ? fileRest[l.Toe].Y : float.MaxValue ) ) ) < 0.1f * length;
            if( standsOnFloor && Ground > 0.1f * length ) Ground = 0;
        }

        private static Quaternion Turn( Matrix4x4 m ) {
            Matrix4x4.Decompose( m, out _, out var r, out _ );
            return Quaternion.Normalize( r );
        }

        private static Vector3 Middle( Vector3[] at, Leg[] legs ) => ( at[legs[0].Thigh] + at[legs[1].Thigh] ) / 2;

        /// <summary>How much higher than at rest a foot of the file is: its ankle or its toes, whichever is lower.</summary>
        private float Height( Vector3[] at, Leg leg ) {
            var ankle = at[leg.Foot].Y - FileRest[leg.Foot].Y;
            return leg.Toe < 0 ? ankle : Math.Min( ankle, at[leg.Toe].Y - FileRest[leg.Toe].Y );
        }

        private Vector3[] Places( Quaternion[] turns ) {
            var at = new Vector3[turns.Length];
            for( var i = 0; i < at.Length; i++ ) at[i] = Skeleton.Parents[i] is >= 0 and var p ? at[p] + Vector3.Transform( Skeleton.ReferencePose[i].Translation, turns[p] ) : Skeleton.ReferencePose[i].Translation;
            return at;
        }

        /// <summary>
        /// Bends the legs of a frame: <paramref name="turns"/> are the game bones' turns in the character's space, of which
        /// the thighs' and shins' change. Gives back how far the whole body moves.
        /// </summary>
        /// <param name="file">Where the file's joints are, in the game's space.</param>
        /// <param name="moveHips">Off: the hips stay where they are and the feet are placed against them.</param>
        public Vector3 Fit( Vector3[] file, Quaternion[] turns, bool moveHips ) {
            var at = Places( turns );
            var hips = Middle( file, File );
            var body = Middle( at, Game );
            var move = Vector3.Zero;
            if( moveHips ) {
                var wanted = ( hips - Origin ) * Scale + Middle( Rest, Game );
                wanted.Y = ( hips.Y - Ground - File.Average( l => FileRest[l.Foot].Y ) ) * Scale + Game.Average( l => Rest[l.Foot].Y );
                move = wanted - body;
            }
            var targets = new Vector3[2];
            var drop = 0f;
            for( var i = 0; i < 2; i++ ) {
                var (leg, from) = (Game[i], File[i]);
                if( !moveHips ) { targets[i] = body + ( file[from.Foot] - hips ) * Scale; continue; }
                // Placed by the middle of the foot, so that feet of another length roll and turn on the spot too
                var toe = leg.Toe >= 0 && from.Toe >= 0 ? at[leg.Toe] - at[leg.Foot] : Vector3.Zero;
                var middle = toe == Vector3.Zero ? file[from.Foot] : ( file[from.Foot] + file[from.Toe] ) / 2;
                var target = ( middle - Origin ) * Scale + Middle( Rest, Game ) - toe / 2;
                var height = ( Height( file, from ) - Ground ) * Scale;
                target.Y = height + ( toe == Vector3.Zero ? Rest[leg.Foot].Y : Math.Max( Rest[leg.Foot].Y, Rest[leg.Toe].Y - toe.Y ) );
                targets[i] = target;
                // A foot on the ground the leg does not reach brings the hips down; one in the air does not
                var hip = at[leg.Thigh] + move;
                var reach = Length( at, leg ) * 0.9995f;
                var across = ( ( target - hip ) with { Y = 0 } ).Length();
                if( across >= reach ) continue;
                var over = hip.Y - target.Y - MathF.Sqrt( reach * reach - across * across );
                var near = Math.Clamp( 1 - height / 0.1f, 0, 1 );
                drop = Math.Max( drop, over * near * near * ( 3 - 2 * near ) );
            }
            move.Y -= Math.Min( drop, DeepestDrop );
            for( var i = 0; i < 2; i++ ) Bend( Game[i], at, turns, targets[i] - move );
            return move;
        }

        /// <summary>Bends the knee until the leg is as long as it has to be, then swings the whole leg onto the target; its own twist stays.</summary>
        private void Bend( Leg leg, Vector3[] at, Quaternion[] turns, Vector3 target ) {
            var (hip, knee, foot) = (at[leg.Thigh], at[leg.Shin], at[leg.Foot]);
            var (thigh, shin) = (knee - hip, foot - knee);
            var (upper, lower) = (thigh.Length(), shin.Length());
            var reach = target - hip;
            if( upper < 1e-4f || lower < 1e-4f || reach.LengthSquared() < 1e-8f ) return;
            var length = Math.Clamp( reach.Length(), MathF.Abs( upper - lower ) + 1e-3f, ( upper + lower ) * 0.9999f );
            (thigh, shin) = (thigh / upper, shin / lower);
            // The knee's hinge: as the leg is bent already, or across the body when it is as good as straight. Never the wrong way
            var across = Vector3.Transform( Left, turns[leg.Thigh] * Quaternion.Inverse( RestTurns[leg.Thigh] ) );
            var hinge = Vector3.Cross( thigh, shin ) + across * 0.1f;
            if( Vector3.Dot( hinge, across ) <= 0 ) hinge = across;
            hinge -= thigh * Vector3.Dot( hinge, thigh );
            if( hinge.LengthSquared() < 1e-8f ) return;
            hinge = Vector3.Normalize( hinge );
            var cos = Math.Clamp( ( length * length - upper * upper - lower * lower ) / ( 2 * upper * lower ), -1, 1 );
            var bent = thigh * cos + Vector3.Cross( hinge, thigh ) * MathF.Sqrt( 1 - cos * cos );
            var swing = PoseIk.FromTo( thigh * upper + bent * lower, reach );
            turns[leg.Shin] = Quaternion.Normalize( swing * PoseIk.FromTo( shin, bent ) * turns[leg.Shin] );
            turns[leg.Thigh] = Quaternion.Normalize( swing * turns[leg.Thigh] );
        }

        // ===== Rest poses =====

        /// <summary>The game bone a limb's direction is measured to, for matching rest poses.</summary>
        private static readonly Dictionary<string, string> Towards = new[] { "l", "r" }.SelectMany( s => new[] {
            ("j_sako", "j_ude_a"), ("j_ude_a", "j_ude_b"), ("j_ude_b", "j_te"), ("j_asi_a", "j_asi_c"), ("j_asi_c", "j_asi_d"),
            ("j_oya_a", "j_oya_b"), ("j_hito_a", "j_hito_b"), ("j_naka_a", "j_naka_b"), ("j_kusu_a", "j_kusu_b"), ("j_ko_a", "j_ko_b"),
        }.Select( p => ($"{p.Item1}_{s}", $"{p.Item2}_{s}") ) ).ToDictionary( p => p.Item1, p => p.Item2 );

        /// <summary>
        /// Where the rests differ (a T pose against the game's A pose): for every driven bone, the turn taking the game's
        /// limb onto the file's. Hands go by the way their knuckles lie, and fingers start from their hand's turn, so that a
        /// palm facing down in the file does in the game, and fingers curl towards it.
        /// </summary>
        public static Dictionary<string, Quaternion> RestFixes( Dictionary<string, int> match, HavokSkeleton skeleton, Vector3[] file ) {
            var game = skeleton.WorldMatrices().Select( m => m.Translation ).ToArray();
            Vector3? Way( string from, string to, bool inGame ) =>
                match.TryGetValue( from, out var a ) && match.TryGetValue( to, out var b ) && ( inGame ? game[skeleton.IndexOf( to )] - game[skeleton.IndexOf( from )] : file[b] - file[a] ) is var way && way.LengthSquared() > 1e-10f ? way : null;
            var fixes = new Dictionary<string, Quaternion>();
            foreach( var bone in match.Keys.OrderBy( skeleton.IndexOf ) ) {
                var side = bone[^2..];
                Quaternion Of( string part ) => fixes.TryGetValue( part + side, out var fix ) ? fix : Quaternion.Identity;
                if( bone.StartsWith( "j_asi_d", StringComparison.Ordinal ) ) { fixes[bone] = Foot( Way( bone, "j_asi_e" + side, true ), Way( bone, "j_asi_e" + side, false ) ); continue; }
                if( bone.StartsWith( "j_asi_e", StringComparison.Ordinal ) ) { fixes[bone] = Of( "j_asi_d" ); continue; }
                if( bone.StartsWith( "j_te", StringComparison.Ordinal ) ) {
                    Quaternion? Lies( bool inGame ) => Way( bone, "j_hito_a" + side, inGame ) is { } index && Way( bone, "j_ko_a" + side, inGame ) is { } little ? Facing( index + little, index - little ) : null;
                    fixes[bone] = Lies( true ) is { } ours && Lies( false ) is { } theirs ? Quaternion.Normalize( theirs * Quaternion.Inverse( ours ) ) : Of( "j_ude_b" );
                    continue;
                }
                var finger = Fingers.FirstOrDefault( f => bone.StartsWith( f, StringComparison.Ordinal ) );
                // A finger's end has nothing after it to measure to: as its first bone
                var start = finger == null ? Quaternion.Identity : bone.StartsWith( finger + "b", StringComparison.Ordinal ) && fixes.ContainsKey( finger + "a" + side ) ? Of( finger + "a" ) : Of( "j_te" );
                fixes[bone] = Towards.TryGetValue( bone, out var next ) && Way( bone, next, true ) is { } from && Way( bone, next, false ) is { } to
                    ? Quaternion.Normalize( PoseIk.FromTo( Vector3.Transform( from, start ), to ) * start ) : start;
            }
            return fixes;
        }

        private static readonly string[] Fingers = ["j_oya_", "j_hito_", "j_naka_", "j_kusu_", "j_ko_"];

        /// <summary>
        /// Both stand flat, however high the ankle is over the toes, so only the way they point is matched. A file's foot
        /// that points down at rest is not standing: that one is matched whole.
        /// </summary>
        private static Quaternion Foot( Vector3? ours, Vector3? theirs ) {
            if( ours is not { } a || theirs is not { } b ) return Quaternion.Identity;
            var (flatA, flatB) = (a with { Y = 0 }, b with { Y = 0 });
            return flatA.LengthSquared() < 1e-10f || flatB.Length() < 0.5f * b.Length() ? PoseIk.FromTo( a, b ) : PoseIk.FromTo( flatA, flatB );
        }

        /// <summary>The turn whose X goes along and whose Y lies as near as it can to across.</summary>
        private static Quaternion? Facing( Vector3 along, Vector3 across ) {
            if( along.LengthSquared() < 1e-10f ) return null;
            var x = Vector3.Normalize( along );
            var y = across - x * Vector3.Dot( across, x );
            if( y.LengthSquared() < 1e-10f ) return null;
            y = Vector3.Normalize( y );
            var z = Vector3.Cross( x, y );
            return Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( new( x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1 ) ) );
        }
    }
}
