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
    /// the clip had no track for get one. The pose window's layers are left as they were.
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
            var enabled = PoseLayer.Enabled;
            PoseLayer.Remember(); // the pose window's own layers come back after
            try {
                PoseLayer.Enabled = true;
                PoseLayer.Clear();
                var (count, driven) = BvhImport.Apply( motion, skeleton, 0, moveHips );
                // The hips are the file's first joint when no name says so, and carry n_hara with them: those alone are no match
                if( driven.All( b => b is "j_kosi" or "n_hara" ) ) throw new ArgumentException( "动作文件里的骨骼名一个也对不上（支持 Mixamo、Unity 人形、MMD 等命名）/ none of the file's joint names are known" );
                var old = pap.Animation( clip );
                var wanted = driven.Select( skeleton.IndexOf ).Where( i => i >= 0 && !old.Bones.Contains( i ) ).Distinct().ToArray();
                if( wanted.Length > 0 ) {
                    pap.Skeleton = skeleton;
                    pap.AddTracks( clip, wanted, [.. wanted.Select( i => old.Additive ? new BoneTransform { Rotation = System.Numerics.Quaternion.Identity, Scale = System.Numerics.Vector3.One } : skeleton.ReferencePose[i] )] );
                    old = pap.Animation( clip );
                }
                count = Math.Max( 2, count );
                var own = new bool[skeleton.Count];
                // Driven bones and every bone above them: the retarget measured them standing at the reference pose
                foreach( var bone in driven ) for( var at = skeleton.IndexOf( bone ); at >= 0 && !own[at]; at = skeleton.Parents[at] ) own[at] = true;
                var frames = new BoneTransform[count][];
                for( var f = 0; f < count; f++ ) {
                    var before = old.Sample( Math.Min( f / 30f, old.Duration ) );
                    var local = ( BoneTransform[] )skeleton.ReferencePose.Clone();
                    for( var t = 0; t < before.Length; t++ ) if( old.Bones[t] is var b && b < local.Length && !own[b] ) local[b] = old.Additive ? BoneTransform.Add( local[b], before[t] ) : before[t];
                    PoseLayer.Apply( local, skeleton, f ); // the layer's keys are changes from the reference pose: driven bones start there, not from the clip's movement
                    frames[f] = [.. old.Bones.Select( ( b, t ) => b >= local.Length ? before[t] : old.Additive ? BoneTransform.Difference( skeleton.ReferencePose[b], local[b] ) : local[b] )];
                }
                pap.SetAnimation( clip, frames );
                var drivenSet = driven.ToHashSet();
                var kept = old.Bones.Where( b => b < skeleton.Count && !drivenSet.Contains( skeleton.Names[b] ) ).Select( b => skeleton.Names[b] ).ToList();
                return (count, driven, kept);
            }
            finally {
                PoseLayer.Revert(); // back to the remembered layers, nothing left to redo
                PoseLayer.Enabled = enabled;
            }
        }
    }
}
