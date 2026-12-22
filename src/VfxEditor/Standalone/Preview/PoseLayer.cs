using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Bone changes laid over whatever the character plays, as Brio and LivePose pose a character: each bone turned
    /// (degrees, in its own space) and moved (metres, in its parent's space). Without keys a change holds for the
    /// whole animation; with keys it eases from one keyed frame to the next.
    /// </summary>
    public static class PoseLayer {
        /// <summary>What a key holds: each channel is keyed on its own, as in Blender and Spine.</summary>
        public const int TurnKey = 1, MoveKey = 2, SizeKey = 4, AllKeys = 7;

        /// <summary>Eases: 0 smooth, 1 even, 2 hold, 3 the key's own curve (<see cref="Key.Curve"/>).</summary>
        public const int Smooth = 0, Linear = 1, Hold = 2, Custom = 3;

        public sealed class Key {
            public int Frame { get; set; }
            public Vector3 Turn { get; set; }
            public Vector3 Move { get; set; }
            /// <summary>Size change: 0 keeps the bone's size, 0.5 makes it half as big again.</summary>
            public Vector3 Size { get; set; }
            /// <summary>How the change goes on to the next key: 0 eases in and out, 1 evenly, 2 holds then jumps, 3 by <see cref="Curve"/>.</summary>
            public int Ease { get; set; }
            /// <summary>The channels keyed here (<see cref="TurnKey"/> and so on); the others pass through to the keys around.</summary>
            public int Channels { get; set; } = AllKeys;
            /// <summary>For <see cref="Custom"/>: a Bézier from (0,0) to (1,1) through (x1,y1) and (x2,y2), as Spine stores curves; y may go past 0..1 to overshoot.</summary>
            public float[] Curve { get; set; }
            public bool Has( int channel ) => ( Channels & channel ) != 0;
            public Key Copy() { var copy = ( Key )MemberwiseClone(); copy.Curve = Curve?.ToArray(); return copy; }
        }

        public readonly record struct Change( Vector3 Turn, Vector3 Move, Vector3 Size ) {
            public static implicit operator (Vector3, Vector3)( Change c ) => (c.Turn, c.Move);
            public void Deconstruct( out Vector3 turn, out Vector3 move ) => (turn, move) = (Turn, Move);
        }

        /// <summary>
        /// An animation layer, as Maya's and MotionBuilder's: its own keys, laid over the layers below it. Additive adds
        /// its changes (turns as rotations, by the weight); Override replaces what the layers below did with its own
        /// change on the animation, blended by the weight. Muted layers do nothing; when any is soloed only those play.
        /// </summary>
        public enum Blend { Add, Override, Scale }

        public sealed class Layer {
            public string Name { get; set; } = "";
            public Dictionary<string, List<Key>> Bones { get; set; } = new( StringComparer.OrdinalIgnoreCase );
            public float Weight { get; set; } = 1;
            /// <summary>Add: its changes go on top. Override: in place of the layers below. Scale: the motion below, bigger or smaller (the old amplitude layer).</summary>
            public Blend Mode { get; set; }
            /// <summary>For <see cref="Blend.Scale"/>: how big the motion away from the rest pose becomes (1 as it is, 1.5 half as big again).</summary>
            public float Amount { get; set; } = 1.5f;
            /// <summary>For <see cref="Blend.Scale"/>: only these bones (and their children); none: every bone.</summary>
            public List<string> Only { get; set; } = [];
            [System.Text.Json.Serialization.JsonIgnore]
            public bool Override { get => Mode == Blend.Override; set => Mode = value ? Blend.Override : Mode == Blend.Override ? Blend.Add : Mode; }
            /// <summary>Bones whose physics sway this layer holds as keys: the live sway leaves them alone while it plays.</summary>
            public List<string> Sways { get; set; } = [];
            public bool Mute { get; set; }
            public bool Solo { get; set; }
        }

        /// <summary>The layers, the lowest first; there is always one.</summary>
        public static List<Layer> Layers { get; private set; } = [new() { Name = "基础层¦Base" }];
        /// <summary>The layer keys go into and the timeline shows.</summary>
        public static int Active { get; private set; }

        /// <summary>Keys of the layer being edited, by bone name, in frame order. A bone with one key holds it at every frame.</summary>
        public static Dictionary<string, List<Key>> Bones => Layers[Active].Bones;

        /// <summary>The layers that play: none muted, or only the soloed ones.</summary>
        public static IEnumerable<Layer> Playing => Layers.Any( l => l.Solo ) ? Layers.Where( l => l.Solo ) : Layers.Where( l => !l.Mute );

        /// <summary>Bones whose sway is baked into a layer that plays.</summary>
        public static HashSet<string> Swaying => Enabled ? [.. Playing.Where( l => l.Weight > 0 ).SelectMany( l => l.Sways.Where( l.Bones.ContainsKey ) )] : [];

        /// <summary>Every bone some playing layer changes.</summary>
        public static IEnumerable<string> AllBones => Playing.Where( l => l.Weight > 0 ).SelectMany( l => l.Bones.Keys )
            .Concat( PoseConstraints.List.Where( c => c.On && c.Weight > 0 ).Select( c => c.Bone ) ).Distinct( StringComparer.OrdinalIgnoreCase );

        public static void Choose( int layer ) {
            Active = Math.Clamp( layer, 0, Layers.Count - 1 );
            Version++;
        }

        public static int AddLayer( string name, bool copy = false ) {
            var layer = new Layer { Name = name };
            if( copy ) {
                var from = Layers[Active];
                (layer.Weight, layer.Mode, layer.Amount, layer.Only, layer.Sways) = (from.Weight, from.Mode, from.Amount, [.. from.Only], [.. from.Sways]);
                foreach( var (bone, keys) in from.Bones ) layer.Bones[bone] = [.. keys.Select( k => k.Copy() )];
            }
            Layers.Insert( Active + 1, layer );
            Active++;
            Version++;
            return Active;
        }

        public static void RemoveLayer( int index ) {
            if( Layers.Count == 1 ) { Layers[0].Bones.Clear(); Version++; return; }
            Layers.RemoveAt( index );
            Active = Math.Clamp( Active > index ? Active - 1 : Active, 0, Layers.Count - 1 );
            Version++;
        }

        /// <summary>Moves a layer up (+1) or down (-1) the stack.</summary>
        public static void MoveLayer( int index, int by ) {
            var to = Math.Clamp( index + by, 0, Layers.Count - 1 );
            if( to == index ) return;
            var layer = Layers[index];
            Layers.RemoveAt( index );
            Layers.Insert( to, layer );
            if( Active == index ) Active = to;
            else if( Active == to ) Active = index;
            Version++;
        }

        /// <summary>Whether the chosen layer can be baked into the one below (scale layers and a part-weight override below cannot).</summary>
        public static bool CanMergeDown => Active > 0 && Layers[Active] is { Mode: not Blend.Scale } && Layers[Active - 1] is { Mode: not Blend.Scale } below && ( below.Mode == Blend.Add || below.Weight >= 1 );

        /// <summary>
        /// Bakes the chosen layer into the one below and removes it: both changes worked out together at every frame
        /// up to the last (and every key), keyed into the lower layer, which then keeps full weight. As the two blend
        /// the same on any animation (a turn on top of the animation's), no animation is needed.
        /// </summary>
        /// <returns>Keys in the lower layer.</returns>
        public static int MergeDown( HavokSkeleton skeleton, int last ) {
            if( !CanMergeDown ) return 0;
            var upper = Layers[Active];
            var lower = Layers[Active - 1];
            var uw = Math.Clamp( upper.Weight, 0, 1 );
            var lw = lower.Mode == Blend.Add ? Math.Clamp( lower.Weight, 0, 1 ) : 1;
            var frames = upper.Bones.Values.Concat( lower.Bones.Values ).SelectMany( k => k ).Select( k => k.Frame ).Append( 0 ).ToList();
            last = Math.Max( last, frames.Max() );
            var bones = upper.Bones.Keys.Concat( lower.Bones.Keys ).Where( b => !PoseIk.IsChain( b ) ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
            var merged = new Dictionary<string, List<Key>>( StringComparer.OrdinalIgnoreCase );
            foreach( var bone in bones ) {
                var upperKeys = upper.Bones.GetValueOrDefault( bone );
                bool UpperHas( int channel ) => upperKeys != null && upperKeys.Any( k => k.Has( channel ) );
                var list = new List<Key>();
                for( var f = 0; f <= last; f++ ) {
                    var l = At( lower.Bones, bone, f );
                    var lt = Quaternion.Slerp( Quaternion.Identity, TurnAt( lower.Bones, bone, f ), lw );
                    var (lm, ls) = (l.Move * lw, Vector3.Lerp( Vector3.One, Vector3.One + l.Size, lw ));
                    var u = At( upper.Bones, bone, f );
                    var ut = TurnAt( upper.Bones, bone, f );
                    var us = Vector3.One + u.Size;
                    Quaternion turn; Vector3 move, size;
                    if( upper.Mode == Blend.Override ) {
                        turn = UpperHas( TurnKey ) ? Quaternion.Slerp( lt, ut, uw ) : lt;
                        move = UpperHas( MoveKey ) ? Vector3.Lerp( lm, u.Move, uw ) : lm;
                        size = UpperHas( SizeKey ) ? Vector3.Lerp( ls, us, uw ) : ls;
                    }
                    else {
                        turn = Quaternion.Slerp( Quaternion.Identity, ut, uw ) * lt;
                        move = lm + u.Move * uw;
                        size = ls * Vector3.Lerp( Vector3.One, us, uw );
                    }
                    list.Add( new Key { Frame = f, Turn = Degrees( Quaternion.Normalize( turn ) ), Move = move, Size = size - Vector3.One, Ease = Linear } );
                }
                merged[bone] = list;
            }
            // IK chains go across as they are (the upper's where both have one)
            foreach( var (track, keys) in lower.Bones.Where( b => PoseIk.IsChain( b.Key ) ) ) merged[track] = keys;
            foreach( var (track, keys) in upper.Bones.Where( b => PoseIk.IsChain( b.Key ) ) ) merged[track] = [.. keys.Select( k => k.Copy() )];
            lower.Bones = merged;
            lower.Sways = [.. lower.Sways.Union( upper.Sways )];
            lower.Weight = 1;
            Layers.RemoveAt( Active );
            Active--;
            Version++;
            Reduce( bones, 0.05f );
            return merged.Values.Sum( k => k.Count );
        }

        /// <summary>A layer's settings changed (weight, mute, solo, mode).</summary>
        public static void LayersChanged() => Version++;
        public static bool Enabled { get; set; } = true;
        /// <summary>
        /// Turns go from key to key by their numbers (degrees) rather than the shortest way round. Off: no gimbal
        /// flips and no long way round; on: a key of 0° and one of 360° spin a whole turn.
        /// </summary>
        public static bool EulerTurns { get; set; }
        /// <summary>Changed whenever a key is, so poses are worked out again.</summary>
        public static int Version { get; private set; }

        public static bool Any => Enabled && ( Playing.Any( l => l.Weight > 0 && ( l.Bones.Count > 0 || l.Mode == Blend.Scale && l.Amount != 1 ) ) || PoseConstraints.List.Any( c => c.On && c.Weight > 0 ) );

        public static readonly (string Name, float[] Curve)[] Presets = [
            ("缓入¦Ease in", [0.42f, 0, 1, 1]),
            ("缓出¦Ease out", [0, 0, 0.58f, 1]),
            ("缓入缓出¦Ease in-out", [0.42f, 0, 0.58f, 1]),
            ("强烈缓入缓出¦Strong in-out", [0.8f, 0, 0.2f, 1]),
            ("回弹（超出再回来）¦Back out (overshoot)", [0.34f, 1.56f, 0.64f, 1]),
            ("预备（先反向）¦Anticipate", [0.36f, -0.5f, 0.66f, 1]),
            ("快进慢出¦Fast then slow", [0.1f, 0.7f, 0.1f, 1]),
        ];

        /// <summary>The y of a Bézier from (0,0) to (1,1) at x.</summary>
        public static float Bezier( float[] c, float x ) {
            if( x <= 0 ) return 0;
            if( x >= 1 ) return 1;
            float x1 = Math.Clamp( c[0], 0, 1 ), x2 = Math.Clamp( c[2], 0, 1 );
            static float B( float a, float b, float u ) { var v = 1 - u; return 3 * v * v * u * a + 3 * v * u * u * b + u * u * u; }
            // x(u) only grows when the handles stay within 0..1, so halving finds u
            float lo = 0, hi = 1, u = x;
            for( var i = 0; i < 30; i++ ) {
                u = ( lo + hi ) / 2;
                if( B( x1, x2, u ) < x ) lo = u; else hi = u;
            }
            return B( c[1], c[3], u );
        }

        /// <summary>How far along from key a to the next it is, t from 0 to 1 eased by a's ease.</summary>
        public static float Eased( Key a, float t ) => a.Ease switch {
            Linear => t,
            Hold => 0,
            Custom when a.Curve is { Length: 4 } c => Bezier( c, t ),
            _ => t * t * ( 3 - 2 * t ),
        };

        /// <summary>The keys of a channel around a frame: (a, null, 0) when it holds a, (null, null, 0) when it has none.</summary>
        private static (Key A, Key B, float T) Span( List<Key> keys, int channel, float frame ) {
            Key a = null, b = null;
            // Keys are in frame order: find the last at or before the frame, then the nearest holding the channel each way
            int low = 0, high = keys.Count - 1, split = -1;
            while( low <= high ) {
                var mid = ( low + high ) / 2;
                if( keys[mid].Frame <= frame ) { split = mid; low = mid + 1; }
                else high = mid - 1;
            }
            for( var i = split; i >= 0; i-- ) if( keys[i].Has( channel ) ) { a = keys[i]; break; }
            for( var i = split + 1; i < keys.Count; i++ ) if( keys[i].Has( channel ) ) { b = keys[i]; break; }
            if( a == null ) return (b, null, 0); // before the first: hold it
            if( b == null ) return (a, null, 0);
            return (a, b, Eased( a, ( frame - a.Frame ) / ( float )( b.Frame - a.Frame ) ));
        }

        /// <summary>The change of a bone at a frame.</summary>
        public static Change At( string bone, float frame ) => At( Bones, bone, frame );

        public static Change At( Dictionary<string, List<Key>> layer, string bone, float frame ) {
            if( !layer.TryGetValue( bone, out var keys ) || keys.Count == 0 ) return default;
            // IK chains keep numbers (a weight), not turns, in their turn channel
            return new( PoseIk.IsChain( bone ) ? Channel( keys, TurnKey, frame, k => k.Turn ) : TurnDegrees( keys, frame ), Channel( keys, MoveKey, frame, k => k.Move ), Channel( keys, SizeKey, frame, k => k.Size ) );
        }

        private static Vector3 Channel( List<Key> keys, int channel, float frame, Func<Key, Vector3> value ) {
            var (a, b, t) = Span( keys, channel, frame );
            return a == null ? Vector3.Zero : b == null ? value( a ) : Vector3.Lerp( value( a ), value( b ), t );
        }

        private static Vector3 TurnDegrees( List<Key> keys, float frame ) {
            var (a, b, t) = Span( keys, TurnKey, frame );
            if( a == null ) return Vector3.Zero;
            if( b == null || t == 0 ) return a.Turn;
            if( t == 1 ) return b.Turn;
            return EulerTurns ? Vector3.Lerp( a.Turn, b.Turn, t ) : Degrees( Slerp( Rotation( a.Turn ), Rotation( b.Turn ), t ) );
        }

        /// <summary>The turn of a bone at a frame, worked out as a rotation (no trip through degrees).</summary>
        public static Quaternion TurnAt( string bone, float frame ) => TurnAt( Bones, bone, frame );

        public static Quaternion TurnAt( Dictionary<string, List<Key>> layer, string bone, float frame ) {
            if( !layer.TryGetValue( bone, out var keys ) ) return Quaternion.Identity;
            var (a, b, t) = Span( keys, TurnKey, frame );
            if( a == null ) return Quaternion.Identity;
            if( b == null ) return Rotation( a.Turn );
            return EulerTurns ? Rotation( Vector3.Lerp( a.Turn, b.Turn, t ) ) : Slerp( Rotation( a.Turn ), Rotation( b.Turn ), t );
        }

        /// <summary>The shortest way from a to b; t past 0..1 (overshooting curves) carries on the same way.</summary>
        private static Quaternion Slerp( Quaternion a, Quaternion b, float t ) {
            if( Quaternion.Dot( a, b ) < 0 ) b = -b;
            var dot = Math.Clamp( Quaternion.Dot( a, b ), -1f, 1f );
            var angle = MathF.Acos( dot );
            if( angle < 1e-4f ) return Quaternion.Normalize( Quaternion.Lerp( a, b, t ) );
            var sin = MathF.Sin( angle );
            return Quaternion.Normalize( a * ( MathF.Sin( ( 1 - t ) * angle ) / sin ) + b * ( MathF.Sin( t * angle ) / sin ) );
        }

        public static Quaternion Rotation( Vector3 degrees ) {
            var r = degrees * ( MathF.PI / 180 );
            return Quaternion.CreateFromAxisAngle( Vector3.UnitZ, r.Z ) * Quaternion.CreateFromAxisAngle( Vector3.UnitY, r.Y ) * Quaternion.CreateFromAxisAngle( Vector3.UnitX, r.X );
        }

        /// <summary>Turn in degrees that <see cref="Rotation"/> makes into this quaternion (X, then Y, then Z).</summary>
        public static Vector3 Degrees( Quaternion q ) {
            q = Quaternion.Normalize( q );
            var x = MathF.Atan2( 2 * ( q.W * q.X + q.Y * q.Z ), 1 - 2 * ( q.X * q.X + q.Y * q.Y ) );
            var y = MathF.Asin( Math.Clamp( 2 * ( q.W * q.Y - q.Z * q.X ), -1f, 1f ) );
            var z = MathF.Atan2( 2 * ( q.W * q.Z + q.X * q.Y ), 1 - 2 * ( q.Y * q.Y + q.Z * q.Z ) );
            return new Vector3( x, y, z ) * ( 180 / MathF.PI );
        }

        private static float[] Numbers( System.Text.Json.JsonElement bone, string name, int count ) {
            if( !bone.TryGetProperty( name, out var value ) ) return null;
            var result = new float[count];
            if( value.ValueKind == JsonValueKind.String ) {
                var parts = ( value.GetString() ?? "" ).Split( ',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries );
                if( parts.Length < count ) return null;
                for( var i = 0; i < count; i++ ) if( !float.TryParse( parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result[i] ) || !float.IsFinite( result[i] ) ) return null;
                return result;
            }
            if( value.ValueKind != JsonValueKind.Object ) return null;
            string[] axes = ["X", "Y", "Z", "W"];
            for( var i = 0; i < count; i++ ) if( !value.TryGetProperty( axes[i], out var axis ) || !axis.TryGetSingle( out result[i] ) || !float.IsFinite( result[i] ) ) return null;
            return result;
        }

        /// <summary>
        /// Takes a .pose file of Brio, Anamnesis or Ktisis (each bone in the character's model space) as the changes that
        /// turn <paramref name="rest"/> into it, replacing the changes made so far. Keyed at the frame, or for the whole
        /// animation. Bones of the file the skeleton lacks (another race's, weapons) are left out.
        /// </summary>
        /// <returns>Bones changed, and the file's bones the skeleton has not.</returns>
        public static (int Changed, int Missing, string Tool) LoadPoseFile( string path, HavokSkeleton skeleton, BoneTransform[] rest, int frame, bool key ) {
            var (changes, missing, tool) = ReadPose( path, skeleton, rest );
            Bones.Clear();
            foreach( var (bone, (turn, move)) in changes ) Bones[bone] = [new Key { Frame = key ? frame : 0, Turn = turn, Move = move }];
            Enabled = true;
            Version++;
            return (changes.Count, missing, tool);
        }

        /// <summary>The changes a pose file makes to a rest pose: turn and move by bone; and the file's bones the skeleton has not.</summary>
        public static (Dictionary<string, (Vector3 Turn, Vector3 Move)> Changes, int Missing, string Tool) ReadPose( string path, HavokSkeleton skeleton, BoneTransform[] rest ) {
            var bytes = File.ReadAllBytes( path );
            var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            using var document = JsonDocument.Parse( bytes.AsMemory( start ), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip } );
            var root = document.RootElement;
            if( root.ValueKind != JsonValueKind.Object || !root.TryGetProperty( "Bones", out var bones ) || bones.ValueKind != JsonValueKind.Object )
                throw new InvalidDataException( "文件里没有骨骼，不是姿势文件？/ no bones: is it a pose file?" );
            var model = new Dictionary<string, (Vector3 Position, Quaternion Rotation)>( StringComparer.Ordinal );
            foreach( var bone in bones.EnumerateObject() ) {
                if( bone.Value.ValueKind != JsonValueKind.Object || Numbers( bone.Value, "Position", 3 ) is not { } p || Numbers( bone.Value, "Rotation", 4 ) is not { } r ) continue;
                if( p.Any( v => MathF.Abs( v ) > 1000 ) ) continue; // a damaged file, not a pose
                var q = new Quaternion( r[0], r[1], r[2], r[3] );
                model[bone.Name] = (new Vector3( p[0], p[1], p[2] ), q.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize( q ));
            }
            if( model.Count == 0 ) throw new InvalidDataException( "文件里没有骨骼，不是姿势文件？/ no bones: is it a pose file?" );

            // Each bone's place in the pose: the file's, or its rest one carried along by its parent
            var placed = new (Vector3 Position, Quaternion Rotation)[skeleton.Count];
            var changes = new Dictionary<string, (Vector3 Turn, Vector3 Move)>();
            for( var i = 0; i < skeleton.Count; i++ ) {
                var parent = skeleton.Parents[i];
                var (up, upTurn) = parent < 0 ? (Vector3.Zero, Quaternion.Identity) : placed[parent];
                if( !model.TryGetValue( skeleton.Names[i], out var target ) ) {
                    placed[i] = (up + Vector3.Transform( rest[i].Translation, upTurn ), Quaternion.Normalize( upTurn * rest[i].Rotation ));
                    continue;
                }
                placed[i] = target;
                var inverse = Quaternion.Inverse( upTurn );
                var localTurn = Quaternion.Normalize( inverse * target.Rotation );
                var localMove = Vector3.Transform( target.Position - up, inverse );
                var delta = Quaternion.Normalize( localTurn * Quaternion.Inverse( rest[i].Rotation ) );
                if( delta.W < 0 ) delta = -delta;
                var turn = Degrees( delta );
                var move = parent < 0 ? Vector3.Zero : localMove - rest[i].Translation; // the root stays where the preview stands it
                if( turn.LengthSquared() < 0.05f * 0.05f && move.LengthSquared() < 0.0005f * 0.0005f ) continue;
                changes[skeleton.Names[i]] = (turn, move);
            }
            var tool = root.TryGetProperty( "TypeName", out var type ) && type.ValueKind == JsonValueKind.String ? type.GetString() ?? "" : "";
            return (changes, model.Keys.Count( k => skeleton.IndexOf( k ) < 0 ), tool);
        }

        /// <summary>
        /// Puts a pose (as <see cref="ReadPose"/> gives it) on some bones at a frame, as Blender's pose library does:
        /// part of the way from the pose there now (amount 0..1), and mirrored if asked. Bones the pose leaves at rest
        /// go back to rest. Keyed at the frame when key is on, otherwise held at every frame.
        /// </summary>
        /// <returns>Bones changed.</returns>
        public static int PutPose( IReadOnlyDictionary<string, (Vector3 Turn, Vector3 Move)> pose, HavokSkeleton skeleton, int frame, bool key, Func<string, bool> only, float amount = 1, bool mirror = false ) {
            amount = Math.Clamp( amount, 0, 1 );
            var count = 0;
            foreach( var bone in skeleton.Names.Where( only ).ToList() ) {
                var source = mirror ? PoseTools.MirrorBone( bone ) : bone;
                var hasPose = pose.TryGetValue( source, out var wanted );
                if( !hasPose && !Bones.ContainsKey( bone ) ) continue;
                var target = hasPose ? new Change( wanted.Turn, wanted.Move, Vector3.Zero ) : default;
                if( mirror && hasPose ) target = PoseTools.MirrorChange( source, target );
                var now = At( bone, frame );
                var turn = amount >= 1 ? target.Turn : Degrees( Slerp( Rotation( now.Turn ), Rotation( target.Turn ), amount ) );
                var move = Vector3.Lerp( now.Move, target.Move, amount );
                if( Differs( now, new Change( turn, move, now.Size ) ) == 0 ) continue;
                Set( bone, frame, turn, move, key, now.Size, TurnKey | MoveKey );
                count++;
            }
            Enabled = true;
            Version++;
            return count;
        }

        /// <summary>Puts the changes on a local pose.</summary>
        public static void Apply( BoneTransform[] local, HavokSkeleton skeleton, float frame ) {
            if( !Any ) return;
            var animation = ( BoneTransform[] )local.Clone(); // what override layers start from
            foreach( var layer in Playing.ToList() ) {
                var weight = Math.Clamp( layer.Weight, 0, 1 );
                if( weight <= 0 ) continue;
                if( layer.Mode == Blend.Scale ) { Amplify( local, skeleton, layer, 1 + ( layer.Amount - 1 ) * weight ); continue; }
                foreach( var bone in layer.Bones.Keys ) {
                    var i = skeleton.IndexOf( bone );
                    if( i < 0 || i >= local.Length ) continue;
                    var change = At( layer.Bones, bone, frame );
                    var turn = TurnAt( layer.Bones, bone, frame );
                    var size = Vector3.Max( Vector3.One + change.Size, new Vector3( 0.001f ) );
                    if( layer.Override ) {
                        // This layer's change on the animation, in place of what the layers below made of it
                        var keys = layer.Bones[bone];
                        bool Has( int channel ) => keys.Any( k => k.Has( channel ) );
                        if( Has( TurnKey ) ) local[i].Rotation = Quaternion.Normalize( Quaternion.Slerp( local[i].Rotation, Quaternion.Normalize( turn * animation[i].Rotation ), weight ) );
                        if( Has( MoveKey ) ) local[i].Translation = Vector3.Lerp( local[i].Translation, animation[i].Translation + change.Move, weight );
                        if( Has( SizeKey ) ) local[i].Scale = Vector3.Lerp( local[i].Scale, animation[i].Scale * size, weight );
                    }
                    else {
                        local[i].Rotation = Quaternion.Normalize( ( weight < 1 ? Quaternion.Slerp( Quaternion.Identity, turn, weight ) : turn ) * local[i].Rotation );
                        local[i].Translation += change.Move * weight;
                        if( change.Size != Vector3.Zero ) local[i].Scale *= Vector3.Lerp( Vector3.One, size, weight );
                    }
                }
                PoseIk.Solve( local, skeleton, frame, layer.Bones, weight );
            }
            PoseConstraints.Solve( local, skeleton, frame );
        }

        /// <summary>Makes the motion so far bigger or smaller: each bone's way from its rest pose, times the amount.</summary>
        private static void Amplify( BoneTransform[] local, HavokSkeleton skeleton, Layer layer, float amount ) {
            if( amount == 1 ) return;
            var rest = skeleton.ReferencePose;
            var only = layer.Only.Select( skeleton.IndexOf ).Where( i => i >= 0 ).ToHashSet();
            for( var i = 0; i < local.Length && i < rest.Length; i++ ) {
                if( only.Count > 0 && !Under( skeleton, i, only ) ) continue;
                local[i].Rotation = Quaternion.Normalize( Slerp( rest[i].Rotation, local[i].Rotation, amount ) );
                if( skeleton.Parents[i] < 0 || i == skeleton.IndexOf( "n_hara" ) ) continue; // the root's walk stays
                local[i].Translation = rest[i].Translation + ( local[i].Translation - rest[i].Translation ) * amount;
            }
        }

        private static bool Under( HavokSkeleton skeleton, int bone, HashSet<int> roots ) {
            for( var b = bone; b >= 0; b = skeleton.Parents[b] ) if( roots.Contains( b ) ) return true;
            return false;
        }

        /// <summary>
        /// Writes the changes into a clip of a .pap, so the game plays them. Clip frame f is skill frame
        /// start + (f - from) / speed, where the keys were made. Only bones the clip already moves can change.
        /// </summary>
        /// <returns>Frames written, and the changed bones the clip has no track for.</returns>
        public static (int Frames, List<string> Skipped) Bake( VfxEditor.Standalone.Core.PapEdit pap, int clip, string race, float start = 0, float from = 0, float speed = 1, bool addTracks = false ) {
            if( !Any ) throw new InvalidOperationException( "姿势窗口里还没有改动 / nothing is posed" );
            var old = pap.Animation( clip );
            var skeleton = CharacterSetup.LoadSkeleton( race, vanilla: true );
            // A skeleton mod (IVCS) that keeps the game's bones in their order and adds its own after them: its bones can get tracks too
            BakedWithMod = false;
            // It moves a skeleton mod's bones already: they are counted as that mod has them
            if( skeleton != null && old.Bones.Any( b => b >= skeleton.Count ) && CharacterSetup.TracksOf( race, old ) is var tracks && tracks.Count > skeleton.Count ) (skeleton, BakedWithMod) = (tracks, true);
            if( addTracks && !BakedWithMod && CharacterSetup.LoadSkeleton( race ) is { } modded && Shared( skeleton, modded ) is var shared && old.Bones.All( b => b < shared ) ) {
                BakedWithMod = AllBones.Any( b => skeleton.IndexOf( b ) < 0 && modded.IndexOf( b ) >= 0 );
                if( BakedWithMod ) skeleton = modded;
            }
            if( addTracks ) {
                // Bones the clip does not move yet get tracks of their own (and IK chains' bones, which they turn)
                var wanted = AllBones.SelectMany( b => PoseIk.Of( b ) is { } chain ? new[] { chain.Upper, chain.Middle, chain.End } : [b] )
                    .Select( skeleton.IndexOf ).Where( i => i >= 0 && !old.Bones.Contains( i ) ).Distinct().ToArray();
                if( wanted.Length > 0 ) {
                    pap.Skeleton = skeleton;
                    pap.AddTracks( clip, wanted, [.. wanted.Select( i => old.Additive ? new BoneTransform { Rotation = Quaternion.Identity, Scale = Vector3.One } : skeleton.ReferencePose[i] )] );
                    old = pap.Animation( clip );
                }
            }
            var tracked = old.Bones.Where( b => b < skeleton.Count ).Select( b => skeleton.Names[b] ).ToHashSet();
            var skipped = AllBones.Where( b => !PoseIk.IsChain( b ) && !tracked.Contains( b ) ).ToList();
            if( !Playing.Any( l => l.Mode == Blend.Scale ) && skipped.Count == AllBones.Count( b => !PoseIk.IsChain( b ) ) && !AllBones.Any( PoseIk.IsChain ) ) throw new InvalidOperationException( $"这个动作没有动到改过的骨骼（{string.Join( ", ", skipped )}）/ the clip has no track for any posed bone" );
            var count = Math.Max( 2, ( int )MathF.Round( old.Duration * 30 ) + 1 );
            var frames = new BoneTransform[count][];
            speed = speed <= 0 ? 1 : speed;
            for( var f = 0; f < count; f++ ) {
                var before = old.Sample( f / 30f );
                var local = ( BoneTransform[] )skeleton.ReferencePose.Clone();
                for( var t = 0; t < before.Length; t++ ) if( old.Bones[t] is var b && b < local.Length ) local[b] = old.Additive ? BoneTransform.Add( local[b], before[t] ) : before[t];
                Apply( local, skeleton, start + ( f - from ) / speed );
                frames[f] = [.. old.Bones.Select( ( b, t ) => b >= local.Length ? before[t] : old.Additive ? BoneTransform.Difference( skeleton.ReferencePose[b], local[b] ) : local[b] )];
            }
            pap.SetAnimation( clip, frames );
            return (count, skipped);
        }

        /// <summary>The last bake wrote bones only a skeleton mod (IVCS) has: the animation needs that mod in the game.</summary>
        public static bool BakedWithMod { get; private set; }

        /// <summary>
        /// How many bones a modded skeleton keeps as the game's has them, from the first (IVCS keeps all but the last,
        /// n_hara_noanim_trans). An animation whose tracks all fall among them plays the same on both.
        /// </summary>
        public static int Shared( VfxEditor.Standalone.Core.HavokSkeleton game, VfxEditor.Standalone.Core.HavokSkeleton modded ) {
            var i = 0;
            while( i < game.Count && i < modded.Count && modded.Names[i] == game.Names[i] && modded.Parents[i] == game.Parents[i] ) i++;
            return i;
        }

        /// <summary>
        /// Sets a bone's change at a frame: a key there holding the channels given (turn, move, size), or the one change
        /// when the bone has no others and keying is off.
        /// </summary>
        public static void Set( string bone, int frame, Vector3 turn, Vector3 move, bool key, Vector3? size = null, int channels = AllKeys ) {
            if( !Bones.TryGetValue( bone, out var keys ) ) Bones[bone] = keys = [];
            var single = !key && keys.Count <= 1;
            if( single ) frame = keys.FirstOrDefault()?.Frame ?? 0;
            // Keys put on in order (an import): after the last one, it holds there, so no search or sorting
            var at = keys.Count > 0 && keys[^1].Frame < frame ? null : keys.Find( k => k.Frame == frame );
            if( at == null && keys.Count > 0 && keys[^1].Frame < frame ) {
                var last = keys[^1];
                keys.Add( at = new Key { Frame = frame, Turn = last.Turn, Move = last.Move, Size = last.Size, Ease = last.Ease, Curve = last.Curve?.ToArray(), Channels = 0 } );
            }
            else if( at == null ) {
                // A new key between others starts with what the bone has there, and the ease of the key before
                var before = keys.LastOrDefault( k => k.Frame < frame );
                var now = At( bone, frame );
                keys.Add( at = new Key { Frame = frame, Turn = now.Turn, Move = now.Move, Size = now.Size, Ease = before?.Ease ?? 0, Curve = before?.Curve?.ToArray(), Channels = 0 } );
                keys.Sort( ( a, b ) => a.Frame.CompareTo( b.Frame ) );
            }
            at.Channels |= single ? AllKeys : channels;
            if( ( channels & TurnKey ) != 0 || single ) at.Turn = turn;
            if( ( channels & MoveKey ) != 0 || single ) at.Move = move;
            if( size is { } s && ( ( channels & SizeKey ) != 0 || single ) ) at.Size = s;
            Version++;
        }

        public static void Set( string bone, int frame, Change change, bool key, int channels = AllKeys ) => Set( bone, frame, change.Turn, change.Move, key, change.Size, channels );

        /// <summary>The channels in which two changes differ: what a drag or a typed number changed.</summary>
        public static int Differs( Change a, Change b ) =>
            ( Vector3.DistanceSquared( a.Turn, b.Turn ) > 1e-8f ? TurnKey : 0 ) | ( Vector3.DistanceSquared( a.Move, b.Move ) > 1e-12f ? MoveKey : 0 ) | ( Vector3.DistanceSquared( a.Size, b.Size ) > 1e-10f ? SizeKey : 0 );

        /// <summary>A key's value in one of nine curves: 0-2 turn x y z, 3-5 move, 6-8 size.</summary>
        public static float Value( Key key, int curve ) => ( curve / 3 ) switch { 0 => Get( key.Turn, curve % 3 ), 1 => Get( key.Move, curve % 3 ), _ => Get( key.Size, curve % 3 ) };

        public static void SetValue( Key key, int curve, float value ) {
            switch( curve / 3 ) {
                case 0: key.Turn = With( key.Turn, curve % 3, value ); break;
                case 1: key.Move = With( key.Move, curve % 3, value ); break;
                default: key.Size = With( key.Size, curve % 3, value ); break;
            }
            Version++;
        }

        public static int ChannelOf( int curve ) => curve < 3 ? TurnKey : curve < 6 ? MoveKey : SizeKey;
        private static float Get( Vector3 v, int i ) => i == 0 ? v.X : i == 1 ? v.Y : v.Z;
        private static Vector3 With( Vector3 v, int i, float value ) => i == 0 ? v with { X = value } : i == 1 ? v with { Y = value } : v with { Z = value };

        // ===== Working on many keys (the dope sheet) =====

        /// <summary>Keys every changed bone (or the ones given) at the frame with what it has there, so the pose holds.</summary>
        public static int KeyAll( int frame, IEnumerable<string> bones = null, int channels = AllKeys ) {
            var count = 0;
            foreach( var bone in ( bones ?? Bones.Keys ).ToList() ) {
                if( !Bones.ContainsKey( bone ) && bones == null ) continue;
                var change = At( bone, frame );
                // An IK chain keys only what it has: keying a pole it never had would pin its bend
                var these = PoseIk.IsChain( bone ) && Bones.TryGetValue( bone, out var had ) ? channels & had.Aggregate( 0, ( a, k ) => a | k.Channels ) : channels;
                if( these == 0 ) continue;
                Set( bone, frame, change, true, these );
                count++;
            }
            return count;
        }

        /// <summary>Shifts keys by some frames; keys landing on another key of their bone replace it.</summary>
        public static void MoveKeys( IEnumerable<(string Bone, int Frame)> which, int by ) {
            if( by == 0 ) return;
            foreach( var group in which.GroupBy( k => k.Bone, StringComparer.OrdinalIgnoreCase ) ) {
                if( !Bones.TryGetValue( group.Key, out var keys ) ) continue;
                var frames = group.Select( k => k.Frame ).ToHashSet();
                var moving = keys.Where( k => frames.Contains( k.Frame ) ).ToList();
                foreach( var k in moving ) k.Frame = Math.Max( 0, k.Frame + by );
                var landed = moving.Select( k => k.Frame ).ToHashSet();
                keys.RemoveAll( k => !moving.Contains( k ) && landed.Contains( k.Frame ) );
                keys.Sort( ( a, b ) => a.Frame.CompareTo( b.Frame ) );
            }
            Version++;
        }

        public static void RemoveKeys( IEnumerable<(string Bone, int Frame)> which ) {
            foreach( var (bone, frame) in which.ToList() ) if( Bones.TryGetValue( bone, out var keys ) ) keys.RemoveAll( k => k.Frame == frame );
            foreach( var empty in Bones.Where( b => b.Value.Count == 0 ).Select( b => b.Key ).ToList() ) Bones.Remove( empty );
            Version++;
        }

        /// <summary>
        /// A breakdown (Blender's breakdowner, Maya's tween machine): keys the bone at the frame part way between its keys
        /// before and after, 0 the one before, 1 the one after, past those to push further. Each channel goes by its own
        /// keys; a channel without keys on both sides stays. Returns the channels keyed.
        /// </summary>
        public static int Breakdown( string bone, int frame, float part ) {
            if( !Bones.TryGetValue( bone, out var keys ) ) return 0;
            var now = At( bone, frame );
            var (turn, move, size) = (now.Turn, now.Move, now.Size);
            var channels = 0;
            foreach( var channel in new[] { TurnKey, MoveKey, SizeKey } ) {
                var a = keys.LastOrDefault( k => k.Frame < frame && k.Has( channel ) );
                var b = keys.FirstOrDefault( k => k.Frame > frame && k.Has( channel ) );
                if( a == null || b == null ) continue;
                channels |= channel;
                if( channel == TurnKey ) turn = EulerTurns ? Vector3.Lerp( a.Turn, b.Turn, part ) : Degrees( Slerp( Rotation( a.Turn ), Rotation( b.Turn ), part ) );
                else if( channel == MoveKey ) move = Vector3.Lerp( a.Move, b.Move, part );
                else size = Vector3.Lerp( a.Size, b.Size, part );
            }
            if( channels != 0 ) Set( bone, frame, turn, move, true, size, channels );
            return channels;
        }

        /// <summary>The nearest key frame of any of the bones (all posed bones when none) before or after a frame.</summary>
        public static int? NextKey( int frame, bool forward, IEnumerable<string> bones = null ) {
            var frames = ( bones ?? Bones.Keys ).Where( Bones.ContainsKey ).SelectMany( b => Bones[b] ).Select( k => k.Frame );
            return forward ? frames.Where( f => f > frame ).Cast<int?>().Min() : frames.Where( f => f < frame ).Cast<int?>().Max();
        }

        /// <summary>
        /// Spreads or squeezes keys in time about a frame (the dope sheet's scale): factor 2 makes the gaps twice as long.
        /// A key landing on another of its bone replaces it. Returns where the keys went.
        /// </summary>
        public static List<(string Bone, int Frame)> ScaleKeys( IEnumerable<(string Bone, int Frame)> which, int pivot, float factor ) {
            var result = new List<(string, int)>();
            foreach( var group in which.GroupBy( k => k.Bone, StringComparer.OrdinalIgnoreCase ) ) {
                if( !Bones.TryGetValue( group.Key, out var keys ) ) continue;
                var frames = group.Select( k => k.Frame ).ToHashSet();
                var moving = keys.Where( k => frames.Contains( k.Frame ) ).OrderBy( k => k.Frame ).ToList();
                keys.RemoveAll( moving.Contains );
                foreach( var k in moving ) {
                    k.Frame = Math.Max( 0, ( int )MathF.Round( pivot + ( k.Frame - pivot ) * factor ) );
                    keys.RemoveAll( o => o.Frame == k.Frame );
                    keys.Add( k );
                    result.Add( (group.Key, k.Frame) );
                }
                keys.Sort( ( a, b ) => a.Frame.CompareTo( b.Frame ) );
            }
            Version++;
            return [.. result.Distinct()];
        }

        /// <summary>Copies keys some frames on (Alt-drag in the dope sheet), replacing keys there. Returns the copies.</summary>
        public static List<(string Bone, int Frame)> DuplicateKeys( IEnumerable<(string Bone, int Frame)> which, int by ) {
            var result = new List<(string, int)>();
            foreach( var (bone, frame) in which.ToList() ) {
                if( Bones.GetValueOrDefault( bone )?.Find( k => k.Frame == frame ) is not { } key ) continue;
                var copy = key.Copy();
                copy.Frame = Math.Max( 0, frame + by );
                var keys = Bones[bone];
                keys.RemoveAll( k => k.Frame == copy.Frame );
                keys.Add( copy );
                keys.Sort( ( a, b ) => a.Frame.CompareTo( b.Frame ) );
                result.Add( (bone, copy.Frame) );
            }
            Version++;
            return result;
        }

        /// <summary>
        /// Takes out keys the curve does not need (Maya's Simplify Curve): a key goes when, without it, the bone's turn, move
        /// and size stay within the tolerance (degrees; metres and size a hundredth of it) at every frame. Keeps the first and last.
        /// Returns how many went.
        /// </summary>
        public static int Reduce( IEnumerable<string> bones, float degrees = 0.5f ) {
            var removed = 0;
            // Each bone on its own, side by side: a long import has dozens of bones of thousands of keys
            var lists = bones.Distinct().Select( b => (Bone: b, Keys: Bones.GetValueOrDefault( b )) ).Where( b => b.Keys is { Count: >= 3 } ).ToList();
            System.Threading.Tasks.Parallel.ForEach( lists, item => {
                var (bone, keys) = item;
                // What the bone does now, frame by frame
                var first = keys[0].Frame;
                var last = keys[^1].Frame;
                var before = Enumerable.Range( first, last - first + 1 ).Select( f => At( bone, f ) ).ToArray();
                bool Close( Change now, Change was ) => Vector3.Distance( now.Turn, was.Turn ) <= degrees && Vector3.Distance( now.Move, was.Move ) <= degrees / 100 && Vector3.Distance( now.Size, was.Size ) <= degrees / 100;
                if( keys.All( k => k.Channels == keys[0].Channels ) ) {
                    // Every key holds the same channels (an import): split where a straight run between two keys strays most
                    // (Ramer-Douglas-Peucker), so long dances reduce in moments
                    var keep = new bool[keys.Count];
                    keep[0] = keep[^1] = true;
                    var spans = new Stack<(int, int)>();
                    spans.Push( (0, keys.Count - 1) );
                    var pair = new Dictionary<string, List<Key>>();
                    while( spans.Count > 0 ) {
                        var (lo, hi) = spans.Pop();
                        if( hi - lo < 2 ) continue;
                        pair[bone] = [keys[lo], keys[hi]];
                        int worstKey = -1; float worst = 0;
                        for( var k = lo + 1; k < hi; k++ ) {
                            // The frames up to this key: how far the straight run is from what the bone did
                            var next = keys[k].Frame;
                            for( var f = keys[k - 1].Frame + 1; f <= next; f++ ) {
                                var now = At( pair, bone, f );
                                var was = before[f - first];
                                if( Close( now, was ) ) continue;
                                var off = Vector3.Distance( now.Turn, was.Turn ) + Vector3.Distance( now.Move, was.Move ) * 100 + Vector3.Distance( now.Size, was.Size ) * 100;
                                if( off > worst ) (worst, worstKey) = (off, k);
                            }
                        }
                        if( worstKey < 0 ) continue;
                        keep[worstKey] = true;
                        spans.Push( (lo, worstKey) );
                        spans.Push( (worstKey, hi) );
                    }
                    var count = keys.Count;
                    var kept = keys.Where( ( _, i ) => keep[i] ).ToList();
                    keys.Clear();
                    keys.AddRange( kept );
                    System.Threading.Interlocked.Add( ref removed, count - kept.Count );
                    return;
                }
                for( var i = keys.Count - 2; i >= 1; i-- ) {
                    var key = keys[i];
                    keys.RemoveAt( i );
                    // Taking a key out changes only the frames between the keys either side that hold its channels
                    var from = first;
                    for( var j = i - 1; j >= 0; j-- ) if( ( keys[j].Channels & key.Channels ) == key.Channels ) { from = keys[j].Frame; break; }
                    var to = last;
                    for( var j = i; j < keys.Count; j++ ) if( ( keys[j].Channels & key.Channels ) == key.Channels ) { to = keys[j].Frame; break; }
                    var fine = true;
                    for( var f = from; f <= to && fine; f++ ) {
                        var now = At( bone, f );
                        var was = before[f - first];
                        fine = Close( now, was );
                    }
                    if( fine ) System.Threading.Interlocked.Increment( ref removed );
                    else keys.Insert( i, key );
                }
            } );
            Version++;
            return removed;
        }

        /// <summary>Takes channels out of keys (the curve editor's delete); a key left with none goes.</summary>
        public static void RemoveChannels( IEnumerable<(string Bone, int Frame, int Channel)> which ) {
            foreach( var (bone, frame, channel) in which.ToList() ) if( Bones.GetValueOrDefault( bone )?.Find( k => k.Frame == frame ) is { } key ) key.Channels &= ~channel;
            foreach( var keys in Bones.Values ) keys.RemoveAll( k => k.Channels == 0 );
            foreach( var empty in Bones.Where( b => b.Value.Count == 0 ).Select( b => b.Key ).ToList() ) Bones.Remove( empty );
            Version++;
        }

        public static void SetEase( IEnumerable<(string Bone, int Frame)> which, int ease, float[] curve = null ) {
            foreach( var group in which.GroupBy( w => w.Bone ) ) {
                if( Bones.GetValueOrDefault( group.Key ) is not { } keys ) continue;
                var byFrame = keys.ToDictionary( k => k.Frame );
                foreach( var (_, frame) in group ) if( byFrame.TryGetValue( frame, out var key ) ) {
                    key.Ease = ease;
                    if( ease == Custom ) key.Curve = ( curve ?? key.Curve ?? [0.42f, 0, 0.58f, 1] ).ToArray();
                }
            }
            Version++;
        }

        /// <summary>Copied keys, by bone, with frames counted from the first.</summary>
        public static List<(string Bone, Key Key)> Copied { get; private set; } = [];

        public static int Copy( IEnumerable<(string Bone, int Frame)> which ) {
            var list = which.Select( w => (w.Bone, Key: Bones.GetValueOrDefault( w.Bone )?.Find( k => k.Frame == w.Frame )) ).Where( w => w.Key != null ).Select( w => (w.Bone, w.Key.Copy()) ).ToList();
            if( list.Count == 0 ) return 0;
            var first = list.Min( l => l.Item2.Frame );
            foreach( var (_, key) in list ) key.Frame -= first;
            Copied = list;
            return list.Count;
        }

        /// <summary>The copied keys from a frame on; mirrored puts each on the bone of the other side, turned over.</summary>
        public static int Paste( int frame, bool mirrored = false ) {
            foreach( var (bone, key) in Copied ) {
                var change = new Change( key.Turn, key.Move, key.Size );
                var target = mirrored ? PoseTools.MirrorBone( bone ) : bone;
                Set( target, frame + key.Frame, mirrored ? PoseTools.MirrorChange( bone, change ) : change, true, key.Channels );
                var pasted = Bones[target].Find( k => k.Frame == frame + key.Frame )!;
                (pasted.Ease, pasted.Curve) = (key.Ease, key.Curve?.ToArray());
            }
            return Copied.Count;
        }

        // ===== Undo =====

        private static readonly List<string> Undos = [], Redos = [];
        private sealed class Saved {
            public List<Layer> Layers { get; set; } = [];
            public int Active { get; set; }
            public List<PoseConstraints.Constraint> Constraints { get; set; } = [];
            public CameraTrack Camera { get; set; }
        }

        private static readonly JsonSerializerOptions Fields = new() { IncludeFields = true };
        private static string Snapshot() => JsonSerializer.Serialize( new Saved { Layers = Layers, Active = Active, Constraints = PoseConstraints.List, Camera = CameraTrack.Current }, Fields );
        private static void Restore( string json ) {
            var read = JsonSerializer.Deserialize<Saved>( json, Fields );
            if( read == null || read.Layers.Count == 0 ) return;
            Use( read );
            CameraTrack.Current = read.Camera;
        }

        private static void Use( Saved read ) {
            foreach( var layer in read.Layers ) layer.Bones = new( layer.Bones.Where( b => b.Value.Count > 0 ).ToDictionary( b => b.Key, b => b.Value.OrderBy( k => k.Frame ).ToList() ), StringComparer.OrdinalIgnoreCase );
            Layers = read.Layers;
            Active = Math.Clamp( read.Active, 0, Layers.Count - 1 );
            PoseConstraints.List = read.Constraints ?? [];
            Version++;
        }

        /// <summary>Call before a change that should be undoable (once per drag, not every frame).</summary>
        public static void Remember() {
            var now = Snapshot();
            if( Undos.Count > 0 && Undos[^1] == now ) return;
            Undos.Add( now );
            if( Undos.Count > 200 ) Undos.RemoveAt( 0 );
            Redos.Clear();
        }

        public static bool CanUndo => Undos.Count > 0;
        public static bool CanRedo => Redos.Count > 0;

        public static void Undo() {
            if( Undos.Count == 0 ) return;
            Redos.Add( Snapshot() );
            Restore( Undos[^1] );
            Undos.RemoveAt( Undos.Count - 1 );
        }

        /// <summary>Goes back to before the last <see cref="Remember"/> with nothing to redo: a cancelled drag.</summary>
        public static void Revert() {
            if( Undos.Count == 0 ) return;
            Restore( Undos[^1] );
            Undos.RemoveAt( Undos.Count - 1 );
        }

        public static void Redo() {
            if( Redos.Count == 0 ) return;
            Undos.Add( Snapshot() );
            Restore( Redos[^1] );
            Redos.RemoveAt( Redos.Count - 1 );
        }

        public static void RemoveKey( string bone, int frame ) {
            if( !Bones.TryGetValue( bone, out var keys ) ) return;
            keys.RemoveAll( k => k.Frame == frame );
            if( keys.Count == 0 ) Bones.Remove( bone );
            Version++;
        }

        /// <summary>Takes a bone's keys out of the layer being edited; with no bone, every layer goes (back to one empty base layer).</summary>
        public static void Clear( string bone = null ) {
            if( bone == null ) {
                Layers = [new() { Name = "基础层¦Base" }];
                Active = 0;
                PoseConstraints.List = [];
            }
            else Bones.Remove( bone );
            Version++;
        }

        public static void Touch() => Version++;

        /// <summary>Saves every layer (one layer alone is saved as before: bone name to keys, which older versions read).</summary>
        public static void Save( string path ) {
            var options = new JsonSerializerOptions { WriteIndented = true, IncludeFields = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            var single = Layers.Count == 1 && Layers[0] is { Weight: 1, Mode: Blend.Add, Mute: false, Solo: false } && PoseConstraints.List.Count == 0 && CameraTrack.Current == null;
            Core.SlotFxMod.Write( path, System.Text.Encoding.UTF8.GetBytes( single ? JsonSerializer.Serialize( Layers[0].Bones, options ) : JsonSerializer.Serialize( new Saved { Layers = Layers, Active = Active, Constraints = PoseConstraints.List, Camera = CameraTrack.Current }, options ) ) );
        }

        public static void Load( string path ) {
            var text = File.ReadAllText( path );
            var options = new JsonSerializerOptions { IncludeFields = true };
            using var document = JsonDocument.Parse( text );
            if( document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty( "Layers", out var layers ) && layers.ValueKind == JsonValueKind.Array ) {
                var read = JsonSerializer.Deserialize<Saved>( text, options ) ?? new() { Layers = [new() { Name = "基础层¦Base" }] };
                Use( read );
                if( read.Camera is { } camera ) CameraTrack.Current = camera; // a file without one leaves the camera there is
            }
            else {
                // The older file: one layer, bone name to keys
                var read = JsonSerializer.Deserialize<Dictionary<string, List<Key>>>( text, options ) ?? [];
                Use( new Saved { Layers = [new() { Name = "基础层¦Base", Bones = read }] } );
            }
        }
    }
}
