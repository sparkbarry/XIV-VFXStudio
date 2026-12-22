using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;

/// <summary>The bone panel's buttons: every bone can be reached, and none is too small or under another.</summary>
internal static class BonePanel {
    public static void Check( Action<bool, string> report ) {
        Console.WriteLine( "Bone panel" );
        // About what the interface's font takes
        static float Text( string label ) => label.Split( '¦' )[0].Sum( c => c > 0x2E80 ? 15f : 8f );
        foreach( var (race, extra) in new[] { ("c0101", false), ("c0801", false), ("c1201", true), ("c1801", true) } ) {
            var skeleton = StandInBody.Make( race, extra );
            var name = $"{race}{( extra ? " with IVCS" : "" )}";
            var pages = Enum.GetValues<BoneLayout.Page>();
            var overlaps = new List<string>();
            var small = new List<string>();
            var outside = new List<string>();
            foreach( var scale in new[] { 1f, 1.5f } ) foreach( var width in new[] { 200f, 312f, 440f, 700f } ) foreach( var page in pages ) {
                        var map = BoneLayout.Of( skeleton, page, width * scale, scale, l => Text( l ) * scale );
                        for( var i = 0; i < map.Buttons.Count; i++ ) {
                            var a = map.Buttons[i];
                            if( a.Size.X < BoneLayout.Least * scale - 0.01f || a.Size.Y < BoneLayout.Least * scale - 0.01f ) small.Add( $"{a.Label} {a.Size}" );
                            if( a.At.X < -0.01f || a.At.Y < -0.01f || a.At.X + a.Size.X > map.Size.X + 0.01f || a.At.Y + a.Size.Y > map.Size.Y + 0.01f ) outside.Add( $"{a.Label} at {width}" );
                            foreach( var b in map.Buttons.Skip( i + 1 ) )
                                if( a.At.X + a.Size.X > b.At.X + 0.01f && b.At.X + b.Size.X > a.At.X + 0.01f && a.At.Y + a.Size.Y > b.At.Y + 0.01f && b.At.Y + b.Size.Y > a.At.Y + 0.01f ) overlaps.Add( $"{a.Label}/{b.Label} at {width}" );
                        }
                    }
            report( overlaps.Count == 0, $"{name}: no buttons overlap {string.Join( ", ", overlaps.Take( 3 ) )}" );
            report( small.Count == 0, $"{name}: none is under {BoneLayout.Least} pixels {string.Join( ", ", small.Take( 3 ) )}" );
            report( outside.Count == 0, $"{name}: none is outside its page {string.Join( ", ", outside.Take( 3 ) )}" );
            var buttons = pages.SelectMany( p => BoneLayout.Of( skeleton, p, 440, 1, Text ).Buttons ).ToList();
            var own = buttons.Where( b => b.Bone != null ).Select( b => b.Bone ).ToList();
            report( own.Count == own.Distinct().Count() && own.ToHashSet().SetEquals( skeleton.Names ), $"{name}: all {skeleton.Count} bones have one button each {string.Join( ", ", skeleton.Names.Except( own ).Take( 3 ) )}" );
            report( buttons.Any( b => b.Bone == null && b.Bones.SequenceEqual( ["j_ude_a_l", "j_ude_b_l", "j_te_l"] ) ), $"{name}: the whole arm is one click" );
        }
        var person = StandInBody.Make( "c0801" );
        report( BoneLayout.Below( person, "j_hito_a_l" ).SequenceEqual( ["j_hito_a_l", "j_hito_b_l"] ), "from a finger down: its joints" );
        report( BoneLayout.Below( person, "j_sk_f_a_r" ).Length == 3 && BoneLayout.Below( person, "n_sippo_a" ).Length == 5, "from a skirt or tail bone down: the rest of the chain" );
        report( BoneLayout.ChainsOf( person ).Single( c => c.Bones[0] == "n_sippo_a" ).Bones.Count == 5, "a tail is one chain" );
        report( BoneLayout.IsPerson( person ) && BoneLayout.IsPerson( Body.Make() ), "a person is known as one" );
    }
}
