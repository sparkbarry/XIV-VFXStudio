using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Editor {
    /// <summary>
    /// Where each bone's button is in the bone panel, as in the character pickers of animation programs: a person drawn in
    /// buttons that never move, both hands open beside the legs, the face larger on a page of its own, and hair, skirt and
    /// tail as chains. Only works the places out, so it can be checked without a window: every bone is on exactly one page,
    /// no two buttons overlap, and none is smaller than <see cref="Least"/>.
    /// </summary>
    public static class BoneLayout {
        /// <summary>The smallest a button gets, in pixels at 100%.</summary>
        public const float Least = 28;

        public enum Page { Body, Face, Chains, More }

        /// <param name="Bone">The bone the button is; null for one that chooses several.</param>
        /// <param name="Label">"中文¦English".</param>
        /// <param name="Bones">What a click chooses, the first one leading.</param>
        /// <param name="Together">Chosen by this button, the bones turn together (a hand closes, a tail curls).</param>
        public sealed record Button( string Bone, string Label, Vector2 At, Vector2 Size, string[] Bones, bool Together = false ) {
            public int Side => Bones.All( b => b.EndsWith( "_l", StringComparison.Ordinal ) ) ? -1 : Bones.All( b => b.EndsWith( "_r", StringComparison.Ordinal ) ) ? 1 : 0;
        }

        /// <summary>A page as laid out: its buttons, the words between them and how much room it takes.</summary>
        public sealed record Map( List<Button> Buttons, List<(string Text, Vector2 At)> Words, Vector2 Size );

        private static bool Starts( string bone, params string[] starts ) => starts.Any( s => bone.StartsWith( s, StringComparison.Ordinal ) );

        // ===== Which page =====

        private static readonly string[] Middle = ["j_kao", "j_kubi", "j_sebo_c", "j_sebo_b", "j_sebo_a", "j_kosi", "n_hara"];
        private static readonly string[] Limbs = ["j_sako", "j_ude_a", "j_ude_b", "j_te", "j_asi_a", "j_asi_b", "j_asi_c", "j_asi_d", "j_asi_e"];
        private static readonly (string Label, string[] Joints)[] Fingers = [
            ("拇¦Th", ["j_oya_a", "j_oya_b"]), ("食¦In", ["j_hito_a", "j_hito_b", "iv_hito_c"]), ("中¦Mi", ["j_naka_a", "j_naka_b", "iv_naka_c"]),
            ("无¦Ri", ["j_kusu_a", "j_kusu_b", "iv_kusu_c"]), ("小¦Li", ["j_ko_a", "j_ko_b", "iv_ko_c"])];

        private static readonly HashSet<string> OnBody = [.. Middle, .. Limbs.Concat( Fingers.SelectMany( f => f.Joints ) ).SelectMany( b => new[] { b + "_l", b + "_r" } )];

        public static Page PageOf( string bone ) =>
            OnBody.Contains( bone ) ? Page.Body
            : Starts( bone, "j_f_", "j_ago" ) ? Page.Face
            : ChainKind( bone ) != null ? Page.Chains
            : Page.More;

        /// <summary>A person's skeleton, which has the usual places; others are shown as a tree.</summary>
        public static bool IsPerson( HavokSkeleton skeleton ) => new[] { "j_kosi", "j_sebo_a", "j_kao", "j_ude_a_l", "j_ude_a_r", "j_asi_a_l", "j_asi_a_r" }.All( b => skeleton.IndexOf( b ) >= 0 );

        private static string ChainKind( string bone ) =>
            Starts( bone, "j_kami", "j_ex_h" ) ? "头发¦Hair" : Starts( bone, "j_mimi", "j_zera", "n_ear" ) ? "耳朵和耳饰¦Ears and earrings" : Starts( bone, "j_sk_" ) ? "裙摆¦Skirt"
            : Starts( bone, "n_sippo", "j_sippo", "iv_sippo" ) ? "尾巴¦Tail" : Starts( bone, "j_ex_" ) ? "衣物附加¦Clothes" : null;

        private static readonly string[] ChainKinds = ["头发¦Hair", "耳朵和耳饰¦Ears and earrings", "裙摆¦Skirt", "尾巴¦Tail", "衣物附加¦Clothes"];

        // ===== Laying out =====

        /// <param name="width">The room there is; a map that cannot be that narrow comes out wider.</param>
        /// <param name="scale">Of the interface: 1 at 100%.</param>
        /// <param name="text">How wide a label is drawn.</param>
        public static Map Of( HavokSkeleton skeleton, Page page, float width, float scale, Func<string, float> text ) => page switch {
            Page.Body => Body( skeleton, width, scale, text ),
            Page.Face => Face( skeleton, width, scale, text ),
            Page.Chains => Chained( skeleton, width, scale, text ),
            _ => More( skeleton, width, scale, text ),
        };

        /// <summary>A bone and everything that hangs from it, on the pages for people without the helper bones.</summary>
        public static string[] Below( HavokSkeleton skeleton, string bone ) {
            var start = skeleton.IndexOf( bone );
            if( start < 0 ) return [];
            var page = PageOf( bone );
            var inside = new HashSet<int> { start };
            for( var i = start + 1; i < skeleton.Count; i++ ) if( inside.Contains( skeleton.Parents[i] ) ) inside.Add( i );
            return [.. inside.Order().Select( i => skeleton.Names[i] ).Where( n => n == bone || PageOf( n ) == page )];
        }

        private static Map Body( HavokSkeleton skeleton, float width, float scale, Func<string, float> text ) {
            var gap = 3 * scale;
            var least = Least * scale;
            var buttons = new List<Button>();
            bool Has( string bone ) => skeleton.IndexOf( bone ) >= 0;
            string[] There( IEnumerable<string> bones ) => [.. bones.Where( Has )];
            void One( string bone, float x, float y, float w, float h, string label = null ) {
                if( Has( bone ) ) buttons.Add( new( bone, label ?? BoneNames.Part( bone ), new( x, y ), new( w, h ), [bone] ) );
            }
            void Many( string label, IEnumerable<string> bones, float x, float y, float w, float h, bool together = false ) {
                if( There( bones ) is { Length: > 0 } there ) buttons.Add( new( null, label, new( x, y ), new( w, h ), there, together ) );
            }

            var joints = Math.Max( 2, Fingers.Max( f => f.Joints.Count( j => Has( j + "_l" ) || Has( j + "_r" ) ) ) );
            // Beside the two legs stand both hands, open: that is the widest row, and says how narrow the map can be
            width = Math.Max( width, joints * 2 * least + 2 * least + ( joints * 2 + 2 ) * gap );
            var row = Math.Clamp( width / 12.5f, least, 38 * scale );
            var step = row + gap;
            var finger = Math.Clamp( ( width - 2 * least - ( joints * 2 + 2 ) * gap ) / ( joints * 2 + 2 ), least, 42 * scale );
            var hand = joints * finger + ( joints - 1 ) * gap;
            var leg = Math.Clamp( ( width - 2 * hand - 5 * gap ) / 2, least, row * 1.7f );
            var middle = width / 2;
            var torso = Math.Min( row * 2.1f, width - 4 * least - 4 * gap );
            var arm = Math.Clamp( ( width - torso ) / 2 - 2 * gap, least, row * 1.9f );
            var spread = Math.Max( 0, ( width - torso ) / 2 - gap - arm ); // how far the arms can hang outward

            // The head and the trunk
            var head = Math.Min( row * 1.6f, torso );
            One( "j_kao", middle - head / 2, 0, head, row );
            One( "j_kubi", middle - row * 0.6f, step, row * 1.2f, row );
            One( "j_sebo_c", middle - torso / 2, 2 * step, torso, row );
            One( "j_sebo_b", middle - torso / 2, 3 * step, torso, row );
            One( "j_sebo_a", middle - torso / 2, 4 * step, torso, row );
            One( "j_kosi", middle - torso / 2, 5 * step, torso, row );

            foreach( var side in new[] { "_r", "_l" } ) {
                // Its right hand is on the left: the person faces us
                float X( float fromMiddle, float w ) => side == "_l" ? middle + fromMiddle : middle - fromMiddle - w;
                string[] limb = ["j_sako", "j_ude_a", "j_ude_b", "j_te"];
                for( var i = 0; i < limb.Length; i++ ) {
                    var w = i == 0 ? Math.Max( least, arm * 0.85f ) : arm;
                    One( limb[i] + side, X( torso / 2 + gap + Math.Min( spread, row * 0.4f * i ), w ), ( 2 + i ) * step, w, row );
                }
                string[] down = ["j_asi_a", "j_asi_b", "j_asi_c", "j_asi_d", "j_asi_e"];
                for( var i = 0; i < down.Length; i++ ) One( down[i] + side, X( gap / 2, leg ), ( 6 + i ) * step, leg, row );
                for( var f = 0; f < Fingers.Length; f++ ) for( var j = 0; j < Fingers[f].Joints.Length; j++ ) {
                        var x = side == "_l" ? width - hand + j * ( finger + gap ) : hand - finger - j * ( finger + gap );
                        var names = Fingers[f].Label.Split( '¦' );
                        One( Fingers[f].Joints[j] + side, x, ( 6 + f ) * step, finger, row, $"{names[0]}{j + 1}¦{names[1]}{j + 1}" );
                    }
                // In the corners over the shoulders: the arm and the hand in one click
                var room = ( width - Math.Max( head, row * 1.2f ) ) / 2 - 2 * gap;
                var both = Math.Clamp( Math.Max( text( "整条手臂¦Whole arm" ), text( "整只手¦Whole hand" ) ) + 14 * scale, least, room );
                var at = side == "_l" ? width - both : 0;
                Many( "整条手臂¦Whole arm", ["j_ude_a" + side, "j_ude_b" + side, "j_te" + side], at, 0, both, row, true );
                Many( "整只手¦Whole hand", Fingers.SelectMany( f => f.Joints ).Select( j => j + side ), at, step, both, row, true );
            }

            // Under the feet: what moves it all, and the larger groups
            var y = 11 * step;
            string[] Sides( params string[] bones ) => [.. new[] { "_l", "_r" }.SelectMany( s => bones.Select( b => b + s ) )];
            string[] legs = Sides( "j_asi_a", "j_asi_c", "j_asi_d", "j_asi_e" ), arms = Sides( "j_sako", "j_ude_a", "j_ude_b", "j_te" ), spine = ["j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao"];
            var wide = ( width - 4 * gap ) / 5;
            One( "n_hara", 0, y, wide, row );
            Many( "脊椎¦Spine", spine[..3], wide + gap, y, wide, row, true );
            Many( "双腿¦Legs", legs, 2 * ( wide + gap ), y, wide, row );
            Many( "上半身¦Upper", [.. spine, .. arms], 3 * ( wide + gap ), y, wide, row );
            Many( "全身¦Body", ["j_kosi", .. spine, .. arms, .. legs, .. Fingers.SelectMany( f => f.Joints ).SelectMany( j => new[] { j + "_l", j + "_r" } )], 4 * ( wide + gap ), y, wide, row );
            return new( buttons, [], new( width, y + row ) );
        }

        // ===== The face =====

        private static readonly (string Name, string[] Parts)[] FaceBands = [
            ("眉¦Brows", ["mayu", "miken"]), ("眼¦Eyes", ["eye", "mab", "memoto", "iris"]), ("鼻¦Nose", ["hana"]), ("脸颊¦Cheeks", ["hoho"]), ("嘴¦Mouth", ["lip", "bero", "haguki"]), ("下巴¦Chin", ["ago"])];

        /// <summary>From the brows down to the chin, its right on the left, as a face looks at us; each part as large as fits.</summary>
        private static Map Face( HavokSkeleton skeleton, float width, float scale, Func<string, float> text ) {
            var gap = 3 * scale;
            var row = 32 * scale;
            var buttons = new List<Button>();
            var words = new List<(string, Vector2)>();
            var y = 0f;
            var left = skeleton.Names.Distinct().Where( n => PageOf( n ) == Page.Face ).ToList();
            var bands = FaceBands.Select( b => (b.Name, Bones: left.Where( n => b.Parts.Any( n.Contains ) ).ToList()) ).ToList();
            bands.Add( ("其他¦Other", [.. left.Except( bands.SelectMany( b => b.Bones ) )]) );
            var done = new HashSet<string>();
            foreach( var (name, all) in bands ) {
                var bones = all.Where( done.Add ).ToList();
                if( bones.Count == 0 ) continue;
                words.Add( (name, new( 0, y )) );
                y += 20 * scale;
                var sides = new[] { bones.Where( b => b.EndsWith( "_r", StringComparison.Ordinal ) ).ToList(), [.. bones.Where( b => !b.EndsWith( "_l", StringComparison.Ordinal ) && !b.EndsWith( "_r", StringComparison.Ordinal ) )], bones.Where( b => b.EndsWith( "_l", StringComparison.Ordinal ) ).ToList() };
                var columns = sides.Where( s => s.Count > 0 ).ToList();
                var column = ( width - gap * 3 * ( columns.Count - 1 ) ) / columns.Count;
                var tallest = 0f;
                for( var c = 0; c < columns.Count; c++ ) {
                    var labels = Numbered( columns[c] );
                    var fit = Math.Max( Least * scale, labels.Max( text ) + 10 * scale );
                    var across = Math.Clamp( ( int )( ( column + gap ) / ( fit + gap ) ), 1, columns[c].Count );
                    var w = Math.Max( Least * scale, ( column - ( across - 1 ) * gap ) / across );
                    for( var i = 0; i < columns[c].Count; i++ ) {
                        // Mirrored, so that what is near the nose is near the middle on both sides
                        var place = columns[c] == sides[0] ? across - 1 - i % across : i % across;
                        buttons.Add( new( columns[c][i], labels[i], new( c * ( column + 3 * gap ) + place * ( w + gap ), y + i / across * ( row + gap ) ), new( w, row ), [columns[c][i]] ) );
                    }
                    tallest = Math.Max( tallest, ( ( columns[c].Count - 1 ) / across + 1 ) * ( row + gap ) );
                }
                y += tallest + 5 * scale;
            }
            return new( buttons, words, new( width, y ) );
        }

        /// <summary>Short names, numbered where several bones have the same one.</summary>
        private static List<string> Numbered( List<string> bones ) {
            var names = bones.Select( b => BoneNames.Part( b ) ?? $"{b}¦{b}" ).ToList();
            return [.. names.Select( ( n, i ) => names.Count( m => m == n ) == 1 ? n : string.Join( '¦', n.Split( '¦' ).Select( part => $"{part}{names.Take( i + 1 ).Count( m => m == n )}" ) ) )];
        }

        // ===== Hair, skirt, tail =====

        /// <summary>The chains of the page's bones: each goes on while its bones hang from each other; where it forks, new ones begin.</summary>
        public static List<(string Kind, List<string> Bones)> ChainsOf( HavokSkeleton skeleton ) {
            var chains = new List<(string Kind, List<string> Bones)>();
            var of = new Dictionary<int, List<string>>();
            for( var i = 0; i < skeleton.Count; i++ ) {
                var name = skeleton.Names[i];
                if( PageOf( name ) != Page.Chains || skeleton.IndexOf( name ) != i ) continue;
                var kind = ChainKind( name );
                var parent = skeleton.Parents[i];
                if( parent >= 0 && of.TryGetValue( parent, out var chain ) && chain[^1] == skeleton.Names[parent] && ChainKind( chain[0] ) == kind ) chain.Add( name );
                else chains.Add( (kind, chain = [name]) );
                of[i] = chain;
            }
            return chains;
        }

        private static Map Chained( HavokSkeleton skeleton, float width, float scale, Func<string, float> text ) {
            var gap = 3 * scale;
            var row = 30 * scale;
            var buttons = new List<Button>();
            var words = new List<(string, Vector2)>();
            var chains = ChainsOf( skeleton );
            if( chains.Count == 0 ) return new( buttons, [("这个骨架没有头发、裙摆或尾巴的骨骼¦This skeleton has no bones for hair, skirt or tail", default)], new( width, 24 * scale ) );
            string Name( List<string> chain ) {
                var part = ( BoneNames.Part( chain[0] ) ?? $"{chain[0]}¦{chain[0]}" ).Split( '¦' );
                return chain[0].EndsWith( "_l", StringComparison.Ordinal ) ? $"{part[0]} 左¦{part[1]} L" : chain[0].EndsWith( "_r", StringComparison.Ordinal ) ? $"{part[0]} 右¦{part[1]} R" : $"{part[0]}¦{part[1]}";
            }
            var cell = Math.Max( Least, 30 ) * scale;
            var name = Math.Clamp( chains.Max( c => text( Name( c.Bones ) ) ) + 16 * scale, 60 * scale, Math.Max( 60 * scale, width * 0.5f ) );
            var across = Math.Max( 1, ( int )( ( width - name - gap ) / ( cell + gap ) ) );
            var half = ( width + 3 * gap ) / 2;
            var y = 0f;
            float Chain( List<string> bones, float x ) {
                buttons.Add( new( null, Name( bones ), new( x, y ), new( name, row ), [.. bones], true ) );
                for( var i = 0; i < bones.Count; i++ ) buttons.Add( new( bones[i], $"{i + 1}¦{i + 1}", new( x + name + gap + i % across * ( cell + gap ), y + i / across * ( row + gap ) ), new( cell, row ), [bones[i]] ) );
                return ( ( bones.Count - 1 ) / across + 1 ) * ( row + gap );
            }
            foreach( var kind in chains.GroupBy( c => c.Kind ).OrderBy( k => Array.IndexOf( ChainKinds, k.Key ) ) ) {
                words.Add( (kind.Key, new( 0, y )) );
                y += 20 * scale;
                // The same chain of both sides in one row where there is room, its right on the left as on the body
                foreach( var pair in kind.Select( c => c.Bones ).GroupBy( b => Preview.PoseTools.IsLeft( b[0] ) || Preview.PoseTools.IsRight( b[0] ) ? b[0][..^2] : b[0] ) ) {
                    var sides = pair.OrderBy( b => Preview.PoseTools.IsLeft( b[0] ) ).ToList();
                    if( sides.Count == 2 && name + sides.Max( b => b.Count ) * ( cell + gap ) + 3 * gap <= half ) y += Math.Max( Chain( sides[0], 0 ), Chain( sides[1], half ) );
                    else foreach( var bones in sides ) y += Chain( bones, 0 );
                }
                y += 5 * scale;
            }
            return new( buttons, words, new( Math.Max( width, name + gap + cell ), y ) );
        }

        // ===== The rest =====

        private static Map More( HavokSkeleton skeleton, float width, float scale, Func<string, float> text ) {
            var gap = 3 * scale;
            var row = 28 * scale;
            var buttons = new List<Button>();
            var words = new List<(string, Vector2)>();
            string Kind( string bone ) => Starts( bone, "iv_" ) ? "IVCS¦IVCS" : bone.Contains( "buki" ) || bone == "n_throw" ? "武器挂点¦Weapons" : Starts( bone, "n_h", "n_kata" ) ? "捩骨和护具¦Twists and guards" : "其他¦Other";
            string Name( string bone ) {
                if( BoneNames.Part( bone )?.Split( '¦' ) is not { } part ) return $"{bone}¦{bone}";
                return bone.EndsWith( "_l", StringComparison.Ordinal ) ? $"{part[0]} 左¦{part[1]} L" : bone.EndsWith( "_r", StringComparison.Ordinal ) ? $"{part[0]} 右¦{part[1]} R" : $"{part[0]}¦{part[1]}";
            }
            var y = 0f;
            foreach( var kind in skeleton.Names.Distinct().Where( n => PageOf( n ) == Page.More ).GroupBy( Kind ) ) {
                words.Add( (kind.Key, new( 0, y )) );
                y += 20 * scale;
                var bones = kind.ToList();
                var fit = Math.Max( Least * scale, bones.Max( b => text( Name( b ) ) ) + 14 * scale );
                var across = Math.Max( 1, ( int )( ( width + gap ) / ( fit + gap ) ) );
                var w = Math.Max( Least * scale, ( width - ( across - 1 ) * gap ) / across );
                for( var i = 0; i < bones.Count; i++ ) buttons.Add( new( bones[i], Name( bones[i] ), new( i % across * ( w + gap ), y + i / across * ( row + gap ) ), new( w, row ), [bones[i]] ) );
                y += ( ( bones.Count - 1 ) / across + 1 ) * ( row + gap ) + 5 * scale;
            }
            return new( buttons, words, new( width, y ) );
        }
    }
}
