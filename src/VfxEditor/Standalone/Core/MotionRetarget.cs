using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Puts a motion from another skeleton (BVH, VMD, or FBX through Blender) into a clip of a .pap, retargeted by
    /// <see cref="BvhImport"/> as the pose window's mocap import does: bones matched by name (Mixamo, Unity humanoid,
    /// MMD…), rest poses measured against each other, the hips' travel scaled by hip height. The clip takes the motion's
    /// length; bones it did not move (and that no moved bone hangs from) keep the clip's own movement (held at its last frame), bones the motion moves that
    /// the clip had no track for get one. Nothing here touches the pose window's layers.
    /// </summary>
    public static class MotionRetarget {
        public static readonly string[] Kinds = [".bvh", ".vmd", ".fbx"];

        public static bool Handles( string file ) => Kinds.Contains( Path.GetExtension( file ).ToLowerInvariant() );

        public static BvhImport.Motion Read( string file ) => Path.GetExtension( file ).ToLowerInvariant() switch {
            ".vmd" => VmdImport.Read( file ),
            ".fbx" => FbxImport.Read( file, FbxImport.FindBlender() ?? throw new ArgumentException( "导入 FBX 需要 Blender / FBX needs Blender" ) ),
            _ => BvhImport.Read( file ),
        };

        /// <returns>Frames written, the game bones the motion drives, and the clip's bones it does not.</returns>
        public static (int Frames, List<string> Driven, List<string> Kept) Import( string file, string race, PapEdit pap, int clip, bool moveHips = true ) {
            var motion = Read( file );
            var skeleton = CharacterSetup.LoadSkeleton( race, vanilla: true ) ?? throw new ArgumentException( $"没有 {race} 的骨架 / no skeleton for {race}" );
            var fitted = Fit( motion, skeleton, moveHips );
            var kept = Put( pap, clip, skeleton, fitted.Poses, fitted.Bones );
            return (Math.Max( 2, fitted.Poses.Length ), fitted.Bones, kept);
        }

        /// <summary>The motion on a race's skeleton; refused when the file's joints go by names nobody knows.</summary>
        public static BvhImport.Fitted Fit( BvhImport.Motion motion, HavokSkeleton skeleton, bool moveHips = true ) {
            // The hips are the file's first joint when no name says so: those alone are no match
            if( !Matches( motion ) ) throw new ArgumentException( "动作文件里的骨骼名一个也对不上（支持 Mixamo、Unity 人形、MMD 等命名）/ none of the file's joint names are known" );
            return BvhImport.Retarget( motion, skeleton, moveHips );
        }

        public static bool Matches( BvhImport.Motion motion ) => BvhImport.Match( motion ).Keys.Any( b => b != "j_kosi" );

        /// <summary>
        /// Puts poses (one a frame, a transform for every bone of the skeleton) into a clip. Only the pap is changed.
        /// </summary>
        /// <param name="driven">The bones the poses are for; the clip keeps its own movement for the others.</param>
        /// <param name="addTracks">Bones the clip did not move get a track; without it only what the clip moves already changes.</param>
        /// <returns>The clip's bones that kept their movement.</returns>
        public static List<string> Put( PapEdit pap, int clip, HavokSkeleton skeleton, BoneTransform[][] poses, IReadOnlyCollection<string> driven, bool addTracks = true ) {
            var old = pap.Animation( clip );
            var indices = driven.Select( skeleton.IndexOf ).Where( i => i >= 0 ).Distinct().ToList();
            var wanted = addTracks ? indices.Where( i => !old.Bones.Contains( i ) ).ToArray() : [];
            if( wanted.Length > 0 ) {
                pap.Skeleton = skeleton;
                pap.AddTracks( clip, wanted, [.. wanted.Select( i => old.Additive ? new BoneTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = System.Numerics.Vector3.One } : skeleton.ReferencePose[i] )] );
                old = pap.Animation( clip );
            }
            var own = new bool[skeleton.Count];
            // Driven bones and every bone above them: the retarget measured them standing at the reference pose
            foreach( var bone in indices ) for( var at = bone; at >= 0 && !own[at]; at = skeleton.Parents[at] ) own[at] = true;
            var count = Math.Max( 2, poses.Length );
            var frames = new BoneTransform[count][];
            for( var f = 0; f < count; f++ ) {
                var before = old.Sample( Math.Min( f / 30f, old.Duration ) );
                var pose = poses[Math.Min( f, poses.Length - 1 )];
                frames[f] = [.. old.Bones.Select( ( b, t ) => b >= own.Length || !own[b] ? before[t] : old.Additive ? BoneTransform.Difference( skeleton.ReferencePose[b], pose[b] ) : pose[b] )];
            }
            pap.SetAnimation( clip, frames );
            return [.. old.Bones.Where( b => b < skeleton.Count && !indices.Contains( b ) ).Select( b => skeleton.Names[b] )];
        }
    }
}
