using System.Text;
using VfxEditor.Standalone.Core;
using HkObject = VfxEditor.Standalone.Core.HavokTagFile.HkObject;

/// <summary>Writes a .pap as the game packs them (a Havok tag file with spline animations, a timeline a clip), from nothing.</summary>
internal static class Pap {
    public sealed record Clip( string Name, int[] Bones, BoneTransform[][] Frames, bool Face = false );

    /// <param name="timeline">The timeline embedded for a clip.</param>
    public static byte[] Write( IReadOnlyList<Clip> clips, Func<Clip, byte[]> timeline, int race = 101 ) {
        var tag = HavokTagFile.Open( Empty( clips ) );
        var bindings = tag.All.First( o => o.Type == "hkaAnimationContainer" ).List( "bindings" ).Cast<HkObject>().ToList();
        for( var i = 0; i < clips.Count; i++ ) HavokAnimationWriter.Write( bindings[i], clips[i].Frames );
        var havok = tag.ToBytes();
        using var bytes = new MemoryStream();
        var w = new BinaryWriter( bytes );
        const int info = 26;
        var at = info + clips.Count * 40;
        var footer = ( at + havok.Length + 15 ) / 16 * 16;
        w.Write( 0x20706170 ); w.Write( 0x00020001 ); w.Write( ( short )clips.Count ); w.Write( ( ushort )race ); w.Write( ( short )0 );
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

    /// <summary>The tag file with everything but the movement in it.</summary>
    private static byte[] Empty( IReadOnlyList<Clip> clips ) {
        using var bytes = new MemoryStream();
        var known = new Dictionary<string, int> { [""] = 1 };
        void Number( long value ) {
            var rest = Math.Abs( value );
            var first = ( rest & 63 ) << 1 | ( value < 0 ? 1L : 0 );
            for( rest >>= 6; ; rest >>= 7 ) {
                bytes.WriteByte( ( byte )( first | ( rest > 0 ? 128L : 0 ) ) );
                if( rest == 0 ) return;
                first = rest & 127;
            }
        }
        void String( string text ) {
            if( known.TryGetValue( text, out var index ) ) { Number( -index ); return; }
            known[text] = known.Count + 1;
            Number( Encoding.UTF8.GetByteCount( text ) );
            bytes.Write( Encoding.UTF8.GetBytes( text ) );
        }
        void Type( string name, int parent, params (string Name, int Kind, string Class)[] members ) {
            Number( 2 ); String( name ); Number( 0 ); Number( parent ); Number( members.Length );
            foreach( var (member, kind, of) in members ) { String( member ); Number( kind ); if( ( kind & 15 ) is Pointer or Struct ) String( of ); }
        }
        // Which members follow: all of them
        void All( int count ) { for( var i = 0; i < count; i += 8 ) bytes.WriteByte( ( byte )( ( 1 << Math.Min( 8, count - i ) ) - 1 ) ); }
        void Float( float value ) => bytes.Write( BitConverter.GetBytes( value ) );

        bytes.Write( Convert.FromHexString( "1e0db0cacefa11d0" ) );
        Number( 1 ); Number( 3 );
        Type( "hkaAnnotationTrack", 0, ("trackName", Text, null) );                                    // type 1
        Type( "hkaAnimation", 0, ("type", Int, null), ("duration", Real, null), ("numberOfTransformTracks", Int, null), ("annotationTracks", Array | Struct, "hkaAnnotationTrack") ); // 2
        Type( "hkaSplineCompressedAnimation", 2, ("numFrames", Int, null), ("numBlocks", Int, null), ("maxFramesPerBlock", Int, null), ("maskAndQuantizationSize", Int, null),
            ("blockDuration", Real, null), ("blockInverseDuration", Real, null), ("frameDuration", Real, null), ("blockOffsets", Array | Int, null), ("floatBlockOffsets", Array | Int, null), ("data", Array | Byte, null) ); // 3
        Type( "hkaAnimationBinding", 0, ("originalSkeletonName", Text, null), ("animation", Pointer, "hkaAnimation"), ("transformTrackToBoneIndices", Array | Int, null), ("blendHint", Int, null) ); // 4
        Type( "hkaAnimationContainer", 0, ("animations", Array | Pointer, "hkaAnimation"), ("bindings", Array | Pointer, "hkaAnimationBinding") ); // 5
        foreach( var clip in clips ) {
            Number( 4 ); Number( 3 ); All( 14 );
            Number( 3 ); Float( 0 ); Number( clip.Bones.Length );
            Number( clip.Bones.Length ); All( 1 ); foreach( var bone in clip.Bones ) String( $"track{bone}" );
            for( var i = 0; i < 4; i++ ) Number( 0 );
            for( var i = 0; i < 3; i++ ) Float( 0 );
            for( var i = 0; i < 2; i++ ) { Number( 0 ); Number( 4 ); }
            Number( 0 );
        }
        for( var i = 0; i < clips.Count; i++ ) {
            Number( 4 ); Number( 4 ); All( 4 );
            String( "skeleton" ); Number( i + 1 ); Number( clips[i].Bones.Length ); Number( 4 ); foreach( var bone in clips[i].Bones ) Number( bone ); Number( 0 );
        }
        Number( 4 ); Number( 5 ); All( 2 );
        Number( clips.Count ); for( var i = 0; i < clips.Count; i++ ) Number( i + 1 );
        Number( clips.Count ); for( var i = 0; i < clips.Count; i++ ) Number( clips.Count + i + 1 );
        Number( 7 );
        return bytes.ToArray();
    }
}
