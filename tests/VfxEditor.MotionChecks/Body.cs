using System.Numerics;
using System.Text;
using VfxEditor.Standalone.Core;

/// <summary>A made-up person with the game's bone names, about 1.7 m tall, its bones turned against each other as the game's are.</summary>
internal static class Body {
    public static HavokSkeleton Make() {
        var bones = new List<(string Name, string Parent, Vector3 At)> {
            ("n_root", null, default), ("n_hara", "n_root", new( 0, 1.0f, 0 )), ("j_kosi", "n_hara", new( 0, 0.98f, 0 )),
            ("j_sebo_a", "n_hara", new( 0, 1.05f, 0 )), ("j_sebo_b", "j_sebo_a", new( 0, 1.18f, 0 )), ("j_sebo_c", "j_sebo_b", new( 0, 1.32f, 0 )),
            ("j_kubi", "j_sebo_c", new( 0, 1.46f, 0 )), ("j_kao", "j_kubi", new( 0, 1.55f, 0 )),
        };
        foreach( var (side, x) in new[] { ("l", 1f), ("r", -1f) } ) bones.AddRange( [
            ($"j_sako_{side}", "j_sebo_c", new( 0.04f * x, 1.42f, 0 )), ($"j_ude_a_{side}", $"j_sako_{side}", new( 0.16f * x, 1.4f, 0 )),
            ($"j_ude_b_{side}", $"j_ude_a_{side}", new( 0.34f * x, 1.22f, 0 )), ($"j_te_{side}", $"j_ude_b_{side}", new( 0.5f * x, 1.04f, 0.02f )),
            ($"j_asi_a_{side}", "j_kosi", new( 0.09f * x, 0.92f, 0 )), ($"j_asi_c_{side}", $"j_asi_a_{side}", new( 0.1f * x, 0.5f, 0.02f )),
            ($"j_asi_d_{side}", $"j_asi_c_{side}", new( 0.1f * x, 0.09f, -0.02f )), ($"j_asi_e_{side}", $"j_asi_d_{side}", new( 0.11f * x, 0.02f, 0.11f )),
        ] );
        // Fingers along the lowered hand, the index in front, a little curled as the game's are; the thumb in front of them
        foreach( var (side, x) in new[] { ("l", 1f), ("r", -1f) } ) {
            var wrist = new Vector3( 0.5f * x, 1.04f, 0.02f );
            foreach( var (finger, z) in new[] { ("hito", 0.03f), ("naka", 0.01f), ("kusu", -0.01f), ("ko", -0.03f) } ) bones.AddRange( [
                ($"j_{finger}_a_{side}", $"j_te_{side}", wrist + new Vector3( 0.06f * x, -0.06f, z )), ($"j_{finger}_b_{side}", $"j_{finger}_a_{side}", wrist + new Vector3( 0.08f * x, -0.09f, z )),
            ] );
            bones.AddRange( [($"j_oya_a_{side}", $"j_te_{side}", wrist + new Vector3( 0.01f * x, -0.03f, 0.03f )), ($"j_oya_b_{side}", $"j_oya_a_{side}", wrist + new Vector3( 0.02f * x, -0.06f, 0.05f ))] );
        }
        var names = bones.Select( b => b.Name ).ToArray();
        var parents = bones.Select( b => Array.IndexOf( names, b.Parent ) ).ToArray();
        // A turn of its own for every bone but the root
        var turns = bones.Select( ( _, i ) => i == 0 ? Quaternion.Identity : Quaternion.CreateFromYawPitchRoll( 0.7f * i, 0.4f * i, 1.1f * i ) ).ToArray();
        return new HavokSkeleton {
            Names = names, Parents = parents,
            ReferencePose = [.. bones.Select( ( b, i ) => parents[i] is var p && p < 0 ? BoneTransform.Identity : new BoneTransform {
                Rotation = Quaternion.Normalize( Quaternion.Inverse( turns[p] ) * turns[i] ),
                Translation = Vector3.Transform( b.At - bones[p].At, Quaternion.Inverse( turns[p] ) ), Scale = Vector3.One,
            } )],
        };
    }
}

/// <summary>Writes a .vmd as MikuMikuDance does.</summary>
internal static class Vmd {
    public sealed record Bone( string Name, int Frame, Vector3 Move, Quaternion Turn );
    public sealed record Camera( int Frame, float Distance, Vector3 Target, Vector3 Turn, uint Fov = 30, bool Flat = false, byte[] Curves = null );

    public static byte[] Write( IReadOnlyCollection<Bone> bones, IReadOnlyCollection<Camera> cameras = null, int faces = 0 ) {
        Encoding.RegisterProvider( CodePagesEncodingProvider.Instance );
        var japanese = Encoding.GetEncoding( 932 );
        using var bytes = new MemoryStream();
        var w = new BinaryWriter( bytes );
        void Text( string text, int length ) { var b = japanese.GetBytes( text ); Array.Resize( ref b, length ); w.Write( b ); }
        void Three( Vector3 v ) { w.Write( v.X ); w.Write( v.Y ); w.Write( v.Z ); }
        Text( "Vocaloid Motion Data 0002", 30 );
        Text( cameras == null ? "model" : "カメラ・照明", 20 );
        w.Write( ( uint )bones.Count );
        foreach( var b in bones ) {
            Text( b.Name, 15 ); w.Write( ( uint )b.Frame ); Three( b.Move );
            w.Write( b.Turn.X ); w.Write( b.Turn.Y ); w.Write( b.Turn.Z ); w.Write( b.Turn.W );
            w.Write( [.. Enumerable.Range( 0, 64 ).Select( i => ( byte )( i % 16 < 8 ? 20 : 107 ) )] );
        }
        w.Write( ( uint )faces );
        for( var i = 0; i < faces; i++ ) { Text( "まばたき", 15 ); w.Write( ( uint )i ); w.Write( 0.5f ); }
        if( cameras == null ) return bytes.ToArray(); // files may end after any section
        w.Write( ( uint )cameras.Count );
        foreach( var c in cameras ) {
            w.Write( ( uint )c.Frame ); w.Write( c.Distance ); Three( c.Target ); Three( c.Turn );
            w.Write( c.Curves ?? [.. Enumerable.Range( 0, 24 ).Select( i => ( byte )( i % 2 == 0 ? 20 : 107 ) )] );
            w.Write( c.Fov ); w.Write( ( byte )( c.Flat ? 1 : 0 ) );
        }
        w.Write( 0u ); // lights
        w.Write( 0u ); // shadows
        return bytes.ToArray();
    }
}
