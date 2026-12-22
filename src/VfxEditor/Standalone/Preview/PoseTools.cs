using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// The working parts of posing that are not keys: the two sides of the body, a bone's change from where it is drawn,
    /// reaching for a point with a chain of bones (IK), and writing a pose for Brio.
    /// </summary>
    public static class PoseTools {
        // ===== Sides =====

        /// <summary>The bone of the other side (_l / _r), or the bone itself in the middle.</summary>
        public static string MirrorBone( string bone ) =>
            bone.EndsWith( "_l", StringComparison.Ordinal ) ? bone[..^2] + "_r" : bone.EndsWith( "_r", StringComparison.Ordinal ) ? bone[..^2] + "_l" : bone;

        public static bool IsLeft( string bone ) => bone.EndsWith( "_l", StringComparison.Ordinal );
        public static bool IsRight( string bone ) => bone.EndsWith( "_r", StringComparison.Ordinal );

        /// <summary>The skeleton the sides are worked out on (where each side's parent faces); set when a character is posed.</summary>
        public static HavokSkeleton Skeleton {
            get => skeleton;
            set { if( value != skeleton ) (skeleton, rest) = (value, value?.WorldMatrices()); }
        }
        private static HavokSkeleton skeleton;
        private static Matrix4x4[] rest;

        private static Quaternion ParentTurn( string bone ) {
            var i = skeleton.IndexOf( bone );
            if( i < 0 || skeleton.Parents[i] < 0 ) return Quaternion.Identity;
            Matrix4x4.Decompose( rest[skeleton.Parents[i]], out _, out var turn, out _ );
            return Quaternion.Normalize( turn );
        }

        /// <summary>
        /// A change of <paramref name="bone"/> as the other side makes it. A change is in the parent's space, and the two
        /// sides' parents face differently, so it is mirrored across the body's middle in the character's space.
        /// </summary>
        public static PoseLayer.Change MirrorChange( string bone, PoseLayer.Change c ) {
            if( PoseIk.IsChain( bone ) ) return new( c.Turn, c.Move with { X = -c.Move.X }, c.Size with { X = -c.Size.X } ); // a target and a pole across
            var other = MirrorBone( bone );
            if( skeleton == null || skeleton.IndexOf( bone ) < 0 || skeleton.IndexOf( other ) < 0 )
                return new( new Vector3( c.Turn.X, -c.Turn.Y, -c.Turn.Z ), c.Move with { X = -c.Move.X }, c.Size );
            Quaternion from = ParentTurn( bone ), to = ParentTurn( other );
            var model = from * PoseLayer.Rotation( c.Turn ) * Quaternion.Inverse( from );
            var mirrored = Quaternion.Normalize( new Quaternion( model.X, -model.Y, -model.Z, model.W ) );
            var turn = Quaternion.Normalize( Quaternion.Inverse( to ) * mirrored * to );
            if( turn.W < 0 ) turn = -turn;
            var move = Vector3.Transform( c.Move, from );
            move.X = -move.X;
            return new( PoseLayer.Degrees( turn ), Vector3.Transform( move, Quaternion.Inverse( to ) ), c.Size );
        }

        /// <summary>How the bone of the other side follows a change: not, mirrored, the same way, or the opposite way.</summary>
        public enum Side { None, Mirror, Same, Opposite }

        /// <summary>
        /// The change of the other side's bone that follows this one's. Mirror: as in a mirror (both arms raise outward).
        /// Same: turned and moved the same way in the character's space (both arms swing to the left). Opposite: the
        /// mirrored change undone (one arm swings forward as the other swings back, as in walking).
        /// </summary>
        public static PoseLayer.Change OtherSide( Side side, string bone, PoseLayer.Change c ) {
            if( side == Side.Mirror ) return MirrorChange( bone, c );
            var other = MirrorBone( bone );
            if( skeleton == null || skeleton.IndexOf( bone ) < 0 || skeleton.IndexOf( other ) < 0 ) return c;
            Quaternion from = ParentTurn( bone ), to = ParentTurn( other );
            var model = from * PoseLayer.Rotation( c.Turn ) * Quaternion.Inverse( from );
            var move = Vector3.Transform( c.Move, from );
            if( side == Side.Opposite ) {
                model = Quaternion.Inverse( new Quaternion( model.X, -model.Y, -model.Z, model.W ) );
                move = -( move with { X = -move.X } );
            }
            var turn = Quaternion.Normalize( Quaternion.Inverse( to ) * model * to );
            if( turn.W < 0 ) turn = -turn;
            return new( PoseLayer.Degrees( turn ), Vector3.Transform( move, Quaternion.Inverse( to ) ), c.Size );
        }

        private static PoseLayer.Key Mirrored( string bone, PoseLayer.Key k ) {
            var m = MirrorChange( bone, new( k.Turn, k.Move, k.Size ) );
            var c = k.Copy();
            (c.Turn, c.Move, c.Size) = (m.Turn, m.Move, m.Size);
            return c;
        }

        /// <summary>
        /// Mirrors the pose: <paramref name="from"/> "_l" or "_r" copies that side over the other; null flips the whole
        /// pose, both sides and the middle.
        /// </summary>
        public static void MirrorPose( string from = null ) {
            var old = PoseLayer.Bones.ToDictionary( b => b.Key, b => b.Value.Select( k => k.Copy() ).ToList(), StringComparer.OrdinalIgnoreCase );
            var result = new Dictionary<string, List<PoseLayer.Key>>( StringComparer.OrdinalIgnoreCase );
            if( from == null ) foreach( var (bone, keys) in old ) result[MirrorBone( bone )] = [.. keys.Select( k => Mirrored( bone, k ) )];
            else {
                var to = from == "_l" ? "_r" : "_l";
                foreach( var (bone, keys) in old ) if( !bone.EndsWith( to, StringComparison.Ordinal ) ) result[bone] = keys;
                foreach( var (bone, keys) in old ) if( bone.EndsWith( from, StringComparison.Ordinal ) ) result[MirrorBone( bone )] = [.. keys.Select( k => Mirrored( bone, k ) )];
            }
            PoseLayer.Bones.Clear();
            foreach( var (bone, keys) in result ) PoseLayer.Bones[bone] = keys;
            PoseLayer.Touch();
        }

        // ===== From what is drawn =====

        /// <summary>Each bone's transform in its parent's space, from where the bones are (model space).</summary>
        public static BoneTransform[] Locals( HavokSkeleton skeleton, Matrix4x4[] model ) {
            var result = new BoneTransform[skeleton.Count];
            for( var i = 0; i < skeleton.Count && i < model.Length; i++ ) {
                var parent = skeleton.Parents[i];
                var m = parent < 0 ? model[i] : model[i] * ( Matrix4x4.Invert( model[parent], out var inverse ) ? inverse : Matrix4x4.Identity );
                Matrix4x4.Decompose( m, out var scale, out var rotation, out var translation );
                result[i] = new BoneTransform { Translation = translation, Rotation = Quaternion.Normalize( rotation ), Scale = scale };
            }
            return result;
        }

        /// <summary>What the animation alone gives a bone (the drawn pose less the hand-made change at the frame).</summary>
        public static BoneTransform Base( BoneTransform drawn, PoseLayer.Change change ) => new() {
            Rotation = Quaternion.Normalize( Quaternion.Inverse( PoseLayer.Rotation( change.Turn ) ) * drawn.Rotation ),
            Translation = drawn.Translation - change.Move,
            Scale = drawn.Scale / Vector3.Max( Vector3.One + change.Size, new Vector3( 0.001f ) ),
        };

        /// <summary>The change that makes the animation's <paramref name="base"/> into <paramref name="wanted"/> (parent space).</summary>
        public static PoseLayer.Change ChangeFor( BoneTransform @base, Quaternion rotation, Vector3 translation, Vector3 size ) {
            var delta = Quaternion.Normalize( rotation * Quaternion.Inverse( @base.Rotation ) );
            if( delta.W < 0 ) delta = -delta;
            return new( PoseLayer.Degrees( delta ), translation - @base.Translation, size );
        }

        /// <summary>
        /// Turns a chain of bones (the end bone's parents, <paramref name="depth"/> of them) so the end reaches the target,
        /// by turning each in turn toward it (cyclic coordinate descent). Works on <paramref name="local"/>.
        /// </summary>
        /// <returns>The bones turned.</returns>
        public static List<int> ReachFor( HavokSkeleton skeleton, BoneTransform[] local, int end, Vector3 target, int depth = 2, int iterations = 12 ) {
            var chain = new List<int>();
            for( var p = skeleton.Parents[end]; p >= 0 && chain.Count < depth; p = skeleton.Parents[p] ) chain.Add( p );
            for( var round = 0; round < iterations; round++ ) {
                foreach( var joint in chain ) {
                    var model = skeleton.WorldMatrices( local );
                    var at = model[joint].Translation;
                    Vector3 toEnd = model[end].Translation - at, toTarget = target - at;
                    if( toEnd.LengthSquared() < 1e-10f || toTarget.LengthSquared() < 1e-10f ) continue;
                    toEnd = Vector3.Normalize( toEnd );
                    toTarget = Vector3.Normalize( toTarget );
                    var dot = Math.Clamp( Vector3.Dot( toEnd, toTarget ), -1f, 1f );
                    if( dot > 0.99999f ) continue;
                    var axis = Vector3.Cross( toEnd, toTarget );
                    if( axis.LengthSquared() < 1e-12f ) continue;
                    var turn = Quaternion.CreateFromAxisAngle( Vector3.Normalize( axis ), MathF.Acos( dot ) );
                    // In the parent's space: model = parent * local, so local' = parent⁻¹ * turn * model
                    var parent = skeleton.Parents[joint];
                    Matrix4x4.Decompose( model[joint], out _, out var modelRotation, out _ );
                    var parentRotation = Quaternion.Identity;
                    if( parent >= 0 ) Matrix4x4.Decompose( model[parent], out _, out parentRotation, out _ );
                    local[joint].Rotation = Quaternion.Normalize( Quaternion.Inverse( parentRotation ) * turn * modelRotation );
                }
                var reached = skeleton.WorldMatrices( local )[end].Translation;
                if( Vector3.DistanceSquared( reached, target ) < 1e-6f ) break;
            }
            return chain;
        }

        // ===== Brio =====

        private static string Text( params float[] values ) => string.Join( ", ", values.Select( v => v.ToString( "R", CultureInfo.InvariantCulture ) ) );

        /// <summary>
        /// Writes the pose of the bones as Brio saves one (version 3): each bone in the character's model space. Brio, and
        /// this editor, can load it back.
        /// </summary>
        public static int ExportPose( string path, HavokSkeleton skeleton, Matrix4x4[] model, string description = "", IEnumerable<string> only = null ) {
            var (json, count) = PoseJson( skeleton, model, description, only );
            Core.SlotFxMod.Write( path, System.Text.Encoding.UTF8.GetBytes( json ) );
            return count;
        }

        /// <summary>The same as a Brio .pose file, as text (for Brio in the running game).</summary>
        public static (string Json, int Bones) PoseJson( HavokSkeleton skeleton, Matrix4x4[] model, string description = "", IEnumerable<string> only = null, bool indented = true ) {
            var keep = only?.ToHashSet( StringComparer.Ordinal );
            var bones = new Dictionary<string, object>();
            for( var i = 0; i < skeleton.Count && i < model.Length; i++ ) {
                var name = skeleton.Names[i];
                if( keep != null && !keep.Contains( name ) ) continue;
                Matrix4x4.Decompose( model[i], out var scale, out var rotation, out var translation );
                rotation = Quaternion.Normalize( rotation );
                bones[name] = new Dictionary<string, string> {
                    ["Position"] = Text( translation.X, translation.Y, translation.Z ),
                    ["Rotation"] = Text( rotation.X, rotation.Y, rotation.Z, rotation.W ),
                    ["Scale"] = Text( scale.X, scale.Y, scale.Z ),
                };
            }
            var file = new Dictionary<string, object> {
                ["FileExtension"] = ".pose",
                ["TypeName"] = "Brio Pose",
                ["FileVersion"] = 3,
                ["ModelDifference"] = new Dictionary<string, string> { ["Position"] = "0, 0, 0", ["Rotation"] = "0, 0, 0, 1", ["Scale"] = "0, 0, 0" },
                ["ModelAbsoluteValues"] = new Dictionary<string, string> { ["Position"] = "0, 0, 0", ["Rotation"] = "0, 0, 0, 1", ["Scale"] = "1, 1, 1" },
                ["Bones"] = bones,
                ["MainHand"] = new Dictionary<string, object>(),
                ["OffHand"] = new Dictionary<string, object>(),
                ["Prop"] = new Dictionary<string, object>(),
                ["Ornament"] = new Dictionary<string, object>(),
                ["Position"] = "0, 0, 0",
                ["Rotation"] = "0, 0, 0, 1",
                ["Scale"] = "1, 1, 1",
                ["Author"] = "XIV-VFXStudio",
                ["Description"] = description,
                ["Version"] = "1",
                ["Tags"] = new[] { "VFX Studio" },
            };
            return (JsonSerializer.Serialize( file, new JsonSerializerOptions { WriteIndented = indented, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping } ), bones.Count);
        }

        /// <summary>The pose at a frame: the race's standing pose (or the skeleton's rest one) with the changes on it.</summary>
        public static Matrix4x4[] PoseAt( HavokSkeleton skeleton, BoneTransform[] standing, float frame ) {
            var local = ( BoneTransform[] )( standing != null && standing.Length == skeleton.Count ? standing : skeleton.ReferencePose ).Clone();
            PoseLayer.Apply( local, skeleton, frame );
            return skeleton.WorldMatrices( local );
        }

        // ===== Pages of bones, as Brio groups them =====

        public enum Page { Body, Face, Hands, Tail, Extra, All, Ivcs }

        private static readonly string[] FaceStarts = ["j_f_", "j_ago", "j_mimi", "j_zera", "j_kami"];
        private static readonly string[] FingerStarts = ["j_oya_", "j_hito_", "j_naka_", "j_kusu_", "j_ko_", "n_hte_", "iv_ko_c", "iv_kusu_c", "iv_naka_c", "iv_hito_c"];
        private static readonly string[] TailStarts = ["n_sippo", "j_sippo", "iv_sippo"];

        /// <summary>The page a bone is on: body, face, hands (fingers), tail, or extra (IVCS, clothes, weapons and the like).</summary>
        public static Page PageOf( string bone ) {
            bool Starts( string[] starts ) => starts.Any( s => bone.StartsWith( s, StringComparison.Ordinal ) );
            if( Starts( FaceStarts ) ) return Page.Face;
            if( Starts( FingerStarts ) ) return Page.Hands;
            if( Starts( TailStarts ) ) return Page.Tail;
            // IVCS (Illusio Vitae custom skeleton) bones: toes, muscles, chest, hips and their physics
            if( bone.StartsWith( "iv_", StringComparison.Ordinal ) ) return Page.Ivcs;
            if( bone.StartsWith( "j_ex_", StringComparison.Ordinal ) || bone.StartsWith( "j_sk_", StringComparison.Ordinal )
                || bone.StartsWith( "j_buki", StringComparison.Ordinal ) || bone.StartsWith( "n_", StringComparison.Ordinal ) && bone != "n_hara" ) return Page.Extra;
            return Page.Body;
        }

        /// <summary>Whether a bone shows on a page: the hand page has the wrists too, the face page the head.</summary>
        public static bool OnPage( string bone, Page page ) => page switch {
            Page.All => true,
            Page.Hands => PageOf( bone ) == Page.Hands || bone.StartsWith( "j_te_", StringComparison.Ordinal ),
            Page.Face => PageOf( bone ) == Page.Face || bone == "j_kao",
            // With the bones they hang from, to find one's way
            Page.Ivcs => PageOf( bone ) == Page.Ivcs || bone is "j_kosi" or "j_sebo_b" or "j_sebo_c" or "j_asi_d_l" or "j_asi_d_r" or "j_ude_a_l" or "j_ude_a_r",
            _ => PageOf( bone ) == page,
        };
    }
}
