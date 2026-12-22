using System;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Reads the camera animation of an MMD motion (.vmd) as a <see cref="CameraTrack"/>. It is in the same units and
    /// space as the dance, so it is turned over and scaled as <see cref="VmdImport"/> and <see cref="BvhImport.Apply"/> do
    /// the body: the front (-Z) becomes +Z, and the model's hips come to the height of the character's.
    /// </summary>
    public static class VmdCamera {
        /// <summary>How high the hips (下半身) of <see cref="VmdImport"/>'s standard model are, in its units.</summary>
        public const float ModelHips = 11.5f;

        private const int BoneKey = 111, FaceKey = 23, CameraKey = 61;

        /// <summary>What an MMD unit is in the game's metres on this skeleton (about 8 cm).</summary>
        public static float ScaleFor( HavokSkeleton skeleton ) =>
            skeleton.IndexOf( "j_kosi" ) is >= 0 and var hips && skeleton.WorldMatrices()[hips].Translation.Y is > 0.01f and var height ? height / ModelHips : 0.08f;

        /// <summary>Whether the file has bone keys, and camera keys (camera files usually hold no bones, dances no camera).</summary>
        public static (bool Bones, bool Camera) Holds( byte[] file ) => Sections( file ) is var (bones, _, cameras) ? (bones > 0, cameras > 0) : default;

        private static (uint Bones, int CameraAt, uint Cameras) Sections( byte[] file ) {
            var magic = file.Length < 54 ? "" : Encoding.ASCII.GetString( file, 0, 30 ).TrimEnd( '\0' );
            if( !magic.StartsWith( "Vocaloid Motion Data", StringComparison.Ordinal ) ) throw new InvalidDataException( "不是 VMD 动作文件 / not a VMD motion" );
            long at = 30 + ( magic.Split( '\0' )[0].EndsWith( "0002", StringComparison.Ordinal ) ? 20 : 10 );
            // Each section: how many, then that many keys. Files may stop after any of them
            uint Count( int size ) {
                if( at + 4 > file.Length ) return 0;
                var count = BitConverter.ToUInt32( file, ( int )at );
                at += 4;
                if( count > ( file.Length - at ) / size ) throw new InvalidDataException( "VMD 文件不完整 / the VMD is cut short" );
                return count;
            }
            var bones = Count( BoneKey );
            at += bones * ( long )BoneKey;
            var faces = Count( FaceKey );
            at += faces * ( long )FaceKey;
            var cameras = Count( CameraKey );
            return (bones, ( int )at, cameras);
        }

        /// <summary>The camera animation of a .vmd at this scale (<see cref="ScaleFor"/>), from a frame of the motion on; null when it holds none.</summary>
        public static CameraTrack Parse( byte[] file, float scale, string name = "", int start = 0 ) {
            var (_, at, count) = Sections( file );
            if( count == 0 ) return null;
            var keys = new CameraTrack.Key[count];
            using var reader = new BinaryReader( new MemoryStream( file ) );
            reader.BaseStream.Position = at;
            for( var n = 0; n < count; n++ ) {
                var frame = reader.ReadUInt32();
                var distance = reader.ReadSingle(); // below 0: in front of the character, looking at it
                var target = new Vector3( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
                var turn = new Vector3( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
                var curves = reader.ReadBytes( 24 );
                var fov = reader.ReadUInt32();
                var flat = reader.ReadByte() != 0;
                if( !float.IsFinite( distance + target.X + target.Y + target.Z + turn.X + turn.Y + turn.Z ) ) throw new InvalidDataException( "VMD 的镜头数据已损坏 / the VMD's camera keys are damaged" );
                keys[n] = new() {
                    Frame = ( int )Math.Min( frame, int.MaxValue / 2 ),
                    Target = target with { Z = -target.Z } * scale,
                    Distance = -distance * scale,
                    Turn = turn with { Z = -turn.Z },
                    Fov = fov,
                    Flat = flat,
                    Curves = curves,
                };
            }
            // One key a frame, the last written where a file holds more
            return new CameraTrack { Name = name, Start = start, Keys = [.. keys.GroupBy( k => k.Frame ).OrderBy( g => g.Key ).Select( g => g.Last() )] };
        }
    }
}
