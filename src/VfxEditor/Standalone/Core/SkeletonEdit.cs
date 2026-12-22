using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.SklbFormat.Bones;
using HkList = VfxEditor.Standalone.Core.HavokTagFile.HkList;
using HkObject = VfxEditor.Standalone.Core.HavokTagFile.HkObject;

namespace VfxEditor.Standalone.Core {
    /// <summary>Writes the skeleton editor's bones back. Bones nobody touched keep their exact bytes.</summary>
    public sealed class SkeletonEdit {
        private readonly byte[] Data;
        private List<(SklbBone Bone, State State)> Original = [];
        public HavokSkeleton Skeleton { get; }
        /// <summary>The other skeletons mapped to this one, and with how many bones.</summary>
        public List<string> Mappings { get; }

        private sealed record State( string Name, SklbBone Parent, Vector4 Position, Quaternion Rotation, Vector4 Scale, int Lock ) {
            public static State Of( SklbBone b ) => new( b.Name.Value, b.Parent, b.Position.Value, b.Rotation.Quaternion, b.Scale.Value, b.LockTranslation.Value );
        }

        public SkeletonEdit( byte[] havok ) {
            Data = havok;
            var file = HavokTagFile.Open( havok );
            Skeleton = HavokSkeleton.FromHkaSkeleton( Find( file ) );
            Mappings = [.. file.All.Where( o => o.Type == "hkaSkeletonMapper" ).Select( o => o.Get<HkObject>( "mapping" ) ).Where( m => m != null )
                .Select( m => $"{m.Get<HkObject>( "skeletonA" )?.Get<string>( "name" )} → {m.Get<HkObject>( "skeletonB" )?.Get<string>( "name" )} ({m.List( "simpleMappings" ).Count})" )];
        }

        /// <summary>The skeleton the animations use, not the ones it is mapped to.</summary>
        private static HkObject Find( HavokTagFile file ) => file.All.First( o => o.Type == "hkaAnimationContainer" ).List( "skeletons" ).OfType<HkObject>().First();

        public void Loaded( List<SklbBone> bones ) {
            var locks = Find( HavokTagFile.Open( Data ) ).List( "bones" ).Cast<HkObject>().ToList();
            for( var i = 0; i < bones.Count; i++ ) bones[i].LockTranslation.Value = locks[i].TryGetValue( "lockTranslation", out var value ) ? Convert.ToInt32( value ) : 0;
            Original = [.. bones.Select( b => (b, State.Of( b )) )];
        }

        public byte[] Write( List<SklbBone> bones ) {
            if( bones.Count == Original.Count && bones.Select( ( b, i ) => Original[i].Bone == b && Original[i].State == State.Of( b ) ).All( same => same ) ) return Data;
            // The game walks bones in order, so parents have to come first.
            for( var i = 0; i < bones.Count; i++ ) if( bones[i].Parent != null && bones.IndexOf( bones[i].Parent ) is var p && ( p < 0 || p >= i ) )
                throw new InvalidOperationException( $"{bones[i].Name.Value} 要排在它的父骨骼后面 / has to come after its parent" );

            var file = HavokTagFile.Open( Data );
            var target = Find( file );
            List<object> oldBones = target.List( "bones" ), oldPoses = target.List( "referencePose" );
            List<object> newBones = [], newPoses = [];
            var numbers = new Dictionary<int, int>(); // old to new
            for( var i = 0; i < bones.Count; i++ ) {
                var bone = bones[i];
                var from = Original.FindIndex( o => o.Bone == bone );
                var state = State.Of( bone );
                var old = from < 0 ? null : Original[from].State;
                if( from >= 0 ) numbers[from] = i;
                var written = ( HkObject )oldBones[Math.Max( 0, from )];
                if( old == null || old.Name != state.Name || old.Lock != state.Lock ) {
                    written = written.Copy();
                    written.Set( "name", state.Name );
                    written.Set( "lockTranslation", ( byte )state.Lock );
                }
                newBones.Add( written );
                var (t, r, s) = (state.Position, state.Rotation, state.Scale);
                float[] now = [t.X, t.Y, t.Z, t.W, r.X, r.Y, r.Z, r.W, s.X, s.Y, s.Z, s.W];
                if( old != null ) {
                    // Every number that was not changed stays exactly as it was in the file: the fourth of a position is not shown, a rotation is made even when it is read
                    var (a, b, c) = (old.Position, old.Rotation, old.Scale);
                    float[] shown = [a.X, a.Y, a.Z, a.W, b.X, b.Y, b.Z, b.W, c.X, c.Y, c.Z, c.W];
                    for( var n = 0; n < now.Length; n++ ) if( now[n] == shown[n] && ( n is < 4 or > 7 || r == b ) ) now[n] = ( ( float[] )oldPoses[from] )[n];
                }
                newPoses.Add( now );
            }
            HkList Like( string member, IEnumerable<object> items ) => new( items, ( target[member] as HkList )?.Encoding ?? 2 );
            target.Set( "bones", Like( "bones", newBones ) );
            target.Set( "referencePose", Like( "referencePose", newPoses ) );
            target.Set( "parentIndices", Like( "parentIndices", bones.Select( b => ( object )( long )( b.Parent == null ? -1 : bones.IndexOf( b.Parent ) ) ) ) );
            if( numbers.Any( n => n.Key != n.Value ) || numbers.Count < Original.Count ) Renumber( file, target, numbers );
            return file.ToBytes();
        }

        /// <summary>Other skeletons are mapped to this one by bone number.</summary>
        private static void Renumber( HavokTagFile file, HkObject skeleton, Dictionary<int, int> numbers ) {
            foreach( var mapping in file.All.Where( o => o.Type == "hkaSkeletonMapper" ).Select( o => o.Get<HkObject>( "mapping" ) ).Where( m => m != null ) ) {
                foreach( var side in new[] { "A", "B" } ) {
                    if( mapping.Get<HkObject>( $"skeleton{side}" ) != skeleton ) continue;
                    var simple = mapping.List( "simpleMappings" ).Cast<HkObject>().Where( m => numbers.ContainsKey( Convert.ToInt32( m[$"bone{side}"] ) ) ).ToList();
                    foreach( var m in simple ) m.Set( $"bone{side}", ( long )numbers[Convert.ToInt32( m[$"bone{side}"] )] );
                    mapping.Set( "simpleMappings", new HkList( simple ) );
                    if( side == "B" ) mapping.Set( "unmappedBones", new HkList( mapping.List( "unmappedBones" ).Select( Convert.ToInt32 ).Where( numbers.ContainsKey ).Select( n => ( object )( long )numbers[n] ), ( mapping["unmappedBones"] as HkList )?.Encoding ?? 2 ) );
                }
            }
        }
    }
}
