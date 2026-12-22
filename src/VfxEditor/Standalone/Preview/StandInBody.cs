using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// A made-up skeleton with the game's bone names, for looking at the posing panels on a machine without the game (the
    /// program's --stand-in). It has what the real ones have: fingers, face, hair, skirt, tail and helper bones.
    /// </summary>
    public static class StandInBody {
        public static bool On { get; set; }

        /// <summary>Made-up skills to go with it, so that the list of skills has something by job.</summary>
        public static List<SkillCatalog.Skill> Skills() => [.. new[] { "剑术师", "武僧", "武士", "白魔法师", "黑魔法师", "忍者" }.SelectMany( ( job, j ) => Enumerable.Range( 1, 14 ).Select( i =>
            new SkillCatalog.Skill( ( uint )( j * 100 + i ), $"{job}技能 {i}", job, i > 11, j == 5 && i == 1 ? "chara/action/ws/bt_2sw_emp/ws_s01.tmb" : j == 5 && i == 2 ? "chara/action/ability/2sw_test/abl001.tmb" : $"chara/action/test/{j}/{i:000}.tmb", null ) ) )];

        /// <summary>Made-up creatures and a weapon, to choose among.</summary>
        public static List<ModelSwap.Thing> Things() => [
            new( "minion", 1, "测试小狗", 'm', 9001, 1, 1 ), new( "minion", 2, "测试小猫", 'm', 9002, 1, 1 ), new( "mount", 1, "测试大狼", 'm', 9003, 1, 1 ),
            .. Enumerable.Range( 1, 40 ).Select( i => new ModelSwap.Thing( "monster", ( uint )i, $"测试怪物 {i}", 'm', 9100 + i, 1, 1 ) ),
            new( "weapon", 1, "测试弓", 'w', 9001, 1, 1, "弓" ), new( "ornament", 1, "测试翅膀", 'd', 9001, 1, 1 )];

        /// <summary>A four-legged animal with a tail, or, for a weapon, a bow.</summary>
        public static HavokSkeleton MakeCreature( string code ) {
            var size = code switch { "m9001" or "m9002" => 0.4f, "m9003" => 1.6f, _ => 1f };
            var bones = new List<(string Name, int Parent, Vector3 At)>();
            int Add( string name, int parent, float x, float y, float z ) { bones.Add( (name, parent, new Vector3( x, y, z ) * size) ); return bones.Count - 1; }
            var root = Add( "n_root", -1, 0, 0, 0 );
            if( code[0] == 'w' ) {
                var grip = Add( "j_grip", root, 0, 0.8f, 0 );
                foreach( var (side, y) in new[] { ("up", 1f), ("dn", -1f) } ) {
                    var at = grip;
                    for( var i = 0; i < 4; i++ ) at = Add( $"j_{side}_{( char )( 'a' + i )}", at, 0, 0.18f * y, -0.03f * i );
                }
                Add( "j_string", grip, 0, 0, -0.2f );
            }
            else {
                var body = Add( "n_hara", root, 0, 0.9f, 0 );
                var hips = Add( "j_kosi", body, 0, 0, -0.35f );
                var chest = Add( "j_sebo_b", Add( "j_sebo_a", body, 0, 0.03f, 0.1f ), 0, 0.02f, 0.3f );
                var head = Add( "j_kao", Add( "j_kubi_b", Add( "j_kubi_a", chest, 0, 0.12f, 0.15f ), 0, 0.12f, 0.12f ), 0, 0.1f, 0.12f );
                Add( "j_ago", head, 0, -0.06f, 0.1f );
                foreach( var (side, x) in new[] { ("l", 1f), ("r", -1f) } ) {
                    Add( $"j_mimi_{side}", head, 0.07f * x, 0.12f, -0.03f );
                    foreach( var (leg, from) in new[] { ("mae", chest), ("ato", hips) } ) {
                        var at = Add( $"j_{leg}_a_{side}", from, 0.15f * x, -0.05f, 0 );
                        at = Add( $"j_{leg}_b_{side}", at, 0, -0.3f, 0.05f );
                        at = Add( $"j_{leg}_c_{side}", at, 0, -0.3f, -0.08f );
                        Add( $"j_{leg}_d_{side}", at, 0, -0.22f, 0.08f );
                    }
                }
                var tail = hips;
                for( var i = 0; i < 6; i++ ) tail = Add( $"n_sippo_{( char )( 'a' + i )}", tail, 0, i == 0 ? 0.05f : -0.03f, -0.13f );
            }
            return new HavokSkeleton {
                Source = $"stand-in {code}", Names = [.. bones.Select( b => b.Name )], Parents = [.. bones.Select( b => b.Parent )],
                ReferencePose = [.. bones.Select( b => BoneTransform.Identity with { Translation = b.At } )],
            };
        }

        /// <param name="race">Size and tail follow the race a little, so that going from one to another shows.</param>
        /// <param name="extra">With the bones of an IVCS skeleton.</param>
        public static HavokSkeleton Make( string race = "c0101", bool extra = false ) {
            var number = int.TryParse( ( race ?? "" ).TrimStart( 'c' ), out var n ) ? n / 100 : 1;
            var size = number switch { 11 or 12 => 0.55f, 9 or 10 => 1.2f, 2 or 4 or 6 or 8 or 14 or 18 => 0.95f, _ => 1f };
            var bones = new List<(string Name, string Parent, Vector3 At)>();
            void Add( string name, string parent, float x, float y, float z ) => bones.Add( (name, parent, new Vector3( x, y, z ) * size) );

            Add( "n_root", null, 0, 0, 0 );
            Add( "n_hara", "n_root", 0, 1, 0 );
            Add( "j_kosi", "n_hara", 0, 0.98f, 0 );
            Add( "j_sebo_a", "n_hara", 0, 1.05f, 0 );
            Add( "j_sebo_b", "j_sebo_a", 0, 1.18f, 0 );
            Add( "j_sebo_c", "j_sebo_b", 0, 1.32f, 0 );
            Add( "j_kubi", "j_sebo_c", 0, 1.46f, 0 );
            Add( "j_kao", "j_kubi", 0, 1.55f, 0 );
            Add( "n_throw", "n_root", 0, 1.3f, 0.3f );
            foreach( var (side, x) in new[] { ("l", 1f), ("r", -1f) } ) {
                Add( $"j_sako_{side}", "j_sebo_c", 0.04f * x, 1.42f, 0 );
                Add( $"j_mune_{side}", "j_sebo_b", 0.07f * x, 1.28f, 0.1f );
                Add( $"j_ude_a_{side}", $"j_sako_{side}", 0.16f * x, 1.4f, 0 );
                Add( $"n_hkata_{side}", $"j_ude_a_{side}", 0.18f * x, 1.38f, 0 );
                Add( $"j_ude_b_{side}", $"j_ude_a_{side}", 0.34f * x, 1.22f, 0 );
                Add( $"n_hhiji_{side}", $"j_ude_b_{side}", 0.35f * x, 1.21f, 0 );
                Add( $"n_hte_{side}", $"j_ude_b_{side}", 0.45f * x, 1.09f, 0.015f );
                Add( $"j_te_{side}", $"j_ude_b_{side}", 0.5f * x, 1.04f, 0.02f );
                Add( $"n_buki_{side}", $"j_te_{side}", 0.54f * x, 1f, 0.05f );
                foreach( var (finger, z) in new[] { ("hito", 0.03f), ("naka", 0.01f), ("kusu", -0.01f), ("ko", -0.03f) } ) {
                    Add( $"j_{finger}_a_{side}", $"j_te_{side}", 0.56f * x, 0.98f, 0.02f + z );
                    Add( $"j_{finger}_b_{side}", $"j_{finger}_a_{side}", 0.58f * x, 0.95f, 0.02f + z );
                    if( extra ) Add( $"iv_{finger}_c_{side}", $"j_{finger}_b_{side}", 0.59f * x, 0.93f, 0.02f + z );
                }
                Add( $"j_oya_a_{side}", $"j_te_{side}", 0.51f * x, 1.01f, 0.05f );
                Add( $"j_oya_b_{side}", $"j_oya_a_{side}", 0.52f * x, 0.98f, 0.07f );
                Add( $"j_asi_a_{side}", "j_kosi", 0.09f * x, 0.92f, 0 );
                Add( $"j_asi_b_{side}", $"j_asi_a_{side}", 0.1f * x, 0.52f, 0.02f );
                Add( $"j_asi_c_{side}", $"j_asi_a_{side}", 0.1f * x, 0.5f, 0.02f );
                Add( $"j_asi_d_{side}", $"j_asi_c_{side}", 0.1f * x, 0.09f, -0.02f );
                Add( $"j_asi_e_{side}", $"j_asi_d_{side}", 0.11f * x, 0.02f, 0.11f );
                foreach( var (part, z) in new[] { ("f", 0.1f), ("s", 0f), ("b", -0.1f) } ) for( var j = 0; j < 3; j++ )
                        Add( $"j_sk_{part}_{( char )( 'a' + j )}_{side}", j == 0 ? "j_kosi" : $"j_sk_{part}_{( char )( 'a' + j - 1 )}_{side}", ( part == "s" ? 0.16f : 0.08f ) * x, 0.92f - 0.13f * j, z );
                // Face
                foreach( var (name, fx, fy) in new[] { ("mayu", 0.035f, 1.68f), ("miken_01", 0.015f, 1.675f), ("eye", 0.033f, 1.65f), ("mabup_01", 0.033f, 1.657f), ("mabup_02out", 0.045f, 1.655f), ("mabdn_01", 0.033f, 1.642f),
                    ("mabdn_02out", 0.044f, 1.643f), ("dmemoto", 0.015f, 1.648f), ("hana", 0.012f, 1.622f), ("hoho", 0.04f, 1.615f), ("shoho", 0.05f, 1.625f), ("lip", 0.022f, 1.592f), ("ulip_01", 0.01f, 1.598f), ("dlip_01", 0.01f, 1.586f) } )
                    Add( $"j_f_{name}_{side}", "j_kao", fx * x, fy, 0.1f );
                Add( $"j_kami_f_{side}", "j_kao", 0.06f * x, 1.72f, 0.07f );
                Add( $"j_ex_h0101_ke_{side}", "j_kao", 0.08f * x, 1.68f, -0.02f );
                Add( $"j_ex_h0101_ke_b_{side}", $"j_ex_h0101_ke_{side}", 0.09f * x, 1.55f, -0.03f );
                Add( $"n_ear_a_{side}", "j_kao", 0.08f * x, 1.62f, 0 );
                Add( $"n_ear_b_{side}", $"n_ear_a_{side}", 0.08f * x, 1.6f, 0 );
                if( number is 7 or 8 ) Add( $"j_mimi_{side}", "j_kao", 0.05f * x, 1.76f, 0 );
                if( number is 17 or 18 ) { Add( $"j_zera_a_{side}", "j_kao", 0.05f * x, 1.78f, 0 ); Add( $"j_zera_b_{side}", $"j_zera_a_{side}", 0.06f * x, 1.9f, -0.03f ); }
                if( extra ) foreach( var muscle in new[] { "nitoukin", "c_mune" } ) Add( $"iv_{muscle}_{side}", muscle == "nitoukin" ? $"j_ude_a_{side}" : $"j_mune_{side}", 0.2f * x, 1.3f, 0.05f );
                if( extra ) foreach( var toe in new[] { "oya", "hito", "naka", "kusu", "ko" } ) Add( $"iv_asi_{toe}_a_{side}", $"j_asi_e_{side}", 0.11f * x, 0.02f, 0.13f );
            }
            Add( "j_ago", "j_kao", 0, 1.58f, 0.05f );
            Add( "j_f_memoto", "j_kao", 0, 1.65f, 0.105f );
            Add( "j_f_uhana", "j_kao", 0, 1.628f, 0.12f );
            Add( "j_f_bero_01", "j_ago", 0, 1.59f, 0.09f );
            Add( "j_kami_a", "j_kao", 0, 1.76f, -0.03f );
            Add( "j_kami_b", "j_kami_a", 0, 1.62f, -0.1f );
            if( number is 7 or 8 or 13 or 14 or 15 or 16 ) for( var i = 0; i < 5; i++ ) Add( $"n_sippo_{( char )( 'a' + i )}", i == 0 ? "j_kosi" : $"n_sippo_{( char )( 'a' + i - 1 )}", 0, 0.96f - 0.09f * i, -0.12f - 0.06f * i );

            var names = bones.Select( b => b.Name ).ToArray();
            var parents = bones.Select( b => Array.IndexOf( names, b.Parent ) ).ToArray();
            return new HavokSkeleton {
                Source = $"stand-in {race}{( extra ? " + IVCS" : "" )}", Names = names, Parents = parents,
                ReferencePose = [.. bones.Select( ( b, i ) => parents[i] < 0 ? BoneTransform.Identity : BoneTransform.Identity with { Translation = b.At - bones[parents[i]].At } )],
            };
        }
    }
}
