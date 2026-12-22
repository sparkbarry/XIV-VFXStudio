using System.Text;
using VfxEditor.Standalone.Core;
using HkObject = VfxEditor.Standalone.Core.HavokTagFile.HkObject;

/// <summary>Writes a .pap and a .sklb as the game packs them (a Havok tag file with spline animations, a timeline a clip), from nothing.</summary>
internal static class Pap {
    public sealed record Clip( string Name, int[] Bones, BoneTransform[][] Frames, bool Face = false );

    /// <param name="timeline">The timeline embedded for a clip.</param>
    /// <param name="type">Whose number <paramref name="race"/> is: 0 a person's, 1 a monster's, 2 a demihuman's, 3 a weapon's.</param>
    public static byte[] Write( IReadOnlyList<Clip> clips, Func<Clip, byte[]> timeline, int race = 101, int type = 0 ) {
        var tag = HavokTagFile.Open( Empty( clips ) );
        var bindings = tag.All.First( o => o.Type == "hkaAnimationContainer" ).List( "bindings" ).Cast<HkObject>().ToList();
        for( var i = 0; i < clips.Count; i++ ) HavokAnimationWriter.Write( bindings[i], clips[i].Frames );
        var havok = tag.ToBytes();
        using var bytes = new MemoryStream();
        var w = new BinaryWriter( bytes );
        const int info = 26;
        var at = info + clips.Count * 40;
        var footer = ( at + havok.Length + 15 ) / 16 * 16;
        w.Write( 0x20706170 ); w.Write( 0x00020001 ); w.Write( ( short )clips.Count ); w.Write( ( ushort )race ); w.Write( ( short )type );
        w.Write( info ); w.Write( at ); w.Write( footer );
        for( var i = 0; i < clips.Count; i++ ) {
            var name = new byte[32];
            Encoding.ASCII.GetBytes( clips[i].Name ).CopyTo( name, 0 );
            w.Write( name ); w.Write( ( short )0 ); w.Write( ( short )i ); w.Write( clips[i].Face ? 1 : 0 );
        }
        w.Write( havok );
        while( bytes.Length < footer ) w.Write( ( byte )0 );
        for( var i = 0; i < clips.Count; i++ ) {
            w.Write( timeline( clips[i] ) );
            if( i < clips.Count - 1 ) while( ( bytes.Length - footer ) % 4 != 0 ) w.Write( ( byte )0 );
        }
        return bytes.ToArray();
    }

    // Kinds of a tag file's members
    private const int Byte = 1, Int = 2, Real = 3, Pointer = 8, Struct = 9, Text = 10, Array = 16;

    /// <summary>Writes a skeleton as the game's .sklb.</summary>
    public static byte[] Sklb( HavokSkeleton skeleton ) {
        using var bytes = new MemoryStream();
        bytes.Write( BitConverter.GetBytes( 0x736B6C62 ) ); bytes.Write( BitConverter.GetBytes( 0x31333030 ) );
        bytes.Write( BitConverter.GetBytes( 48 ) ); bytes.Write( BitConverter.GetBytes( 48 ) );
        while( bytes.Length < 48 ) bytes.WriteByte( 0 );
        var tag = new TagWriter( bytes );
        const int vector12 = 6;
        tag.Begin();
        tag.Type( "hkaBone", 0, ("name", Text, null), ("lockTranslation", Byte, null) ); // type 1
        tag.Type( "hkaSkeleton", 0, ("name", Text, null), ("parentIndices", Array | Int, null), ("bones", Array | Struct, "hkaBone"), ("referencePose", Array | vector12, null) ); // 2
        tag.Type( "hkaAnimationContainer", 0, ("skeletons", Array | Pointer, "hkaSkeleton") ); // 3
        tag.Number( 4 ); tag.Number( 2 ); tag.All( 4 );
        tag.String( "skeleton" );
        tag.Number( skeleton.Count ); tag.Number( 4 ); foreach( var parent in skeleton.Parents ) tag.Number( parent );
        tag.Number( skeleton.Count ); tag.All( 1 ); foreach( var name in skeleton.Names ) tag.String( name );
        tag.Number( skeleton.Count );
        foreach( var p in skeleton.ReferencePose )
            foreach( var value in new[] { p.Translation.X, p.Translation.Y, p.Translation.Z, 0, p.Rotation.X, p.Rotation.Y, p.Rotation.Z, p.Rotation.W, p.Scale.X, p.Scale.Y, p.Scale.Z, 0 } ) tag.Float( value );
        tag.Number( 4 ); tag.Number( 3 ); tag.All( 1 );
        tag.Number( 1 ); tag.Number( 1 );
        tag.Number( 7 );
        return bytes.ToArray();
    }

    /// <summary>The tag file with everything but the movement in it.</summary>
    private static byte[] Empty( IReadOnlyList<Clip> clips ) {
        using var bytes = new MemoryStream();
        var tag = new TagWriter( bytes );
        tag.Begin();
        tag.Type( "hkaAnnotationTrack", 0, ("trackName", Text, null) );                                    // type 1
        tag.Type( "hkaAnimation", 0, ("type", Int, null), ("duration", Real, null), ("numberOfTransformTracks", Int, null), ("annotationTracks", Array | Struct, "hkaAnnotationTrack") ); // 2
        tag.Type( "hkaSplineCompressedAnimation", 2, ("numFrames", Int, null), ("numBlocks", Int, null), ("maxFramesPerBlock", Int, null), ("maskAndQuantizationSize", Int, null),
            ("blockDuration", Real, null), ("blockInverseDuration", Real, null), ("frameDuration", Real, null), ("blockOffsets", Array | Int, null), ("floatBlockOffsets", Array | Int, null), ("data", Array | Byte, null) ); // 3
        tag.Type( "hkaAnimationBinding", 0, ("originalSkeletonName", Text, null), ("animation", Pointer, "hkaAnimation"), ("transformTrackToBoneIndices", Array | Int, null), ("blendHint", Int, null) ); // 4
        tag.Type( "hkaAnimationContainer", 0, ("animations", Array | Pointer, "hkaAnimation"), ("bindings", Array | Pointer, "hkaAnimationBinding") ); // 5
        foreach( var clip in clips ) {
            tag.Number( 4 ); tag.Number( 3 ); tag.All( 14 );
            tag.Number( 3 ); tag.Float( 0 ); tag.Number( clip.Bones.Length );
            tag.Number( clip.Bones.Length ); tag.All( 1 ); foreach( var bone in clip.Bones ) tag.String( $"track{bone}" );
            for( var i = 0; i < 4; i++ ) tag.Number( 0 );
            for( var i = 0; i < 3; i++ ) tag.Float( 0 );
            for( var i = 0; i < 2; i++ ) { tag.Number( 0 ); tag.Number( 4 ); }
            tag.Number( 0 );
        }
        for( var i = 0; i < clips.Count; i++ ) {
            tag.Number( 4 ); tag.Number( 4 ); tag.All( 4 );
            tag.String( "skeleton" ); tag.Number( i + 1 ); tag.Number( clips[i].Bones.Length ); tag.Number( 4 ); foreach( var bone in clips[i].Bones ) tag.Number( bone ); tag.Number( 0 );
        }
        tag.Number( 4 ); tag.Number( 5 ); tag.All( 2 );
        tag.Number( clips.Count ); for( var i = 0; i < clips.Count; i++ ) tag.Number( i + 1 );
        tag.Number( clips.Count ); for( var i = 0; i < clips.Count; i++ ) tag.Number( clips.Count + i + 1 );
        tag.Number( 7 );
        return bytes.ToArray();
    }

    private sealed class TagWriter( MemoryStream bytes ) {
        private readonly Dictionary<string, int> known = new() { [""] = 1 };

        public void Begin() {
            bytes.Write( Convert.FromHexString( "1e0db0cacefa11d0" ) );
            Number( 1 ); Number( 3 );
        }
        public void Number( long value ) {
            var rest = Math.Abs( value );
            var first = ( rest & 63 ) << 1 | ( value < 0 ? 1L : 0 );
            for( rest >>= 6; ; rest >>= 7 ) {
                bytes.WriteByte( ( byte )( first | ( rest > 0 ? 128L : 0 ) ) );
                if( rest == 0 ) return;
                first = rest & 127;
            }
        }
        public void String( string text ) {
            if( known.TryGetValue( text, out var index ) ) { Number( -index ); return; }
            known[text] = known.Count + 1;
            Number( Encoding.UTF8.GetByteCount( text ) );
            bytes.Write( Encoding.UTF8.GetBytes( text ) );
        }
        public void Type( string name, int parent, params (string Name, int Kind, string Class)[] members ) {
            Number( 2 ); String( name ); Number( 0 ); Number( parent ); Number( members.Length );
            foreach( var (member, kind, of) in members ) { String( member ); Number( kind ); if( ( kind & 15 ) is Pointer or Struct ) String( of ); }
        }
        // Which members follow: all of them
        public void All( int count ) { for( var i = 0; i < count; i += 8 ) bytes.WriteByte( ( byte )( ( 1 << Math.Min( 8, count - i ) ) - 1 ) ); }
        public void Float( float value ) => bytes.Write( BitConverter.GetBytes( value ) );
    }
}
