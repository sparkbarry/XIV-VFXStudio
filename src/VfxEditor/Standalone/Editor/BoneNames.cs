using System;
using System.Linq;

namespace VfxEditor.Standalone.Editor {
    /// <summary>What a character bone is, from the game's naming (j_ude_a_l: upper arm, left).</summary>
    public static class BoneNames {
        // The longest prefix that fits counts
        private static readonly (string Prefix, string Name, string English)[] Parts = [
            ("n_root", "根", "Root"), ("n_hara", "重心", "Whole body"), ("j_kosi", "骨盆", "Pelvis"), ("j_sebo_a", "腰", "Waist"), ("j_sebo_b", "腹", "Belly"), ("j_sebo_c", "胸", "Chest"),
            ("j_kubi", "颈", "Neck"), ("j_kao", "头", "Head"), ("j_mune", "胸部", "Breast"), ("j_sako", "锁骨", "Collar"), ("j_ude_a", "大臂", "Upper arm"), ("j_ude_b", "小臂", "Forearm"),
            ("j_te", "手", "Hand"), ("j_kata", "肩", "Shoulder"), ("j_asi_a", "大腿", "Thigh"), ("j_asi_b", "膝", "Knee"), ("j_asi_c", "小腿", "Shin"), ("j_asi_d", "脚", "Foot"), ("j_asi_e", "脚趾", "Toes"),
            ("j_oya", "拇指", "Thumb"), ("j_hito", "食指", "Index"), ("j_naka", "中指", "Middle"), ("j_kusu", "无名指", "Ring"), ("j_ko_", "小指", "Little"),
            ("iv_hito_c", "食指", "Index"), ("iv_naka_c", "中指", "Middle"), ("iv_kusu_c", "无名指", "Ring"), ("iv_ko_c", "小指", "Little"),
            // Helpers
            ("n_hte", "手腕捩骨", "Wrist twist"), ("n_hhiji", "手肘捩骨", "Elbow twist"), ("n_hkata", "肩膀捩骨", "Shoulder twist"), ("n_buki", "武器挂点", "Weapon"), ("j_buki", "武器", "Weapon"),
            ("n_throw", "投掷点", "Throw"), ("n_kataarmor", "肩甲", "Pauldron"), ("n_hizasoubi", "护膝", "Knee guard"), ("n_hijisoubi", "护肘", "Elbow guard"), ("j_buki_sebo", "背上武器", "Weapon, back"), ("j_buki_kosi", "腰上武器", "Weapon, waist"), ("j_buki2_kosi", "腰上武器 2", "Weapon 2, waist"),
            // What sways
            ("j_kami", "头发", "Hair"), ("j_kami_a", "后发", "Back hair"), ("j_kami_b", "后发", "Back hair"), ("j_kami_f", "前发", "Front hair"), ("j_mimi", "耳", "Ear"), ("j_zera", "长耳", "Long ear"), ("n_ear", "耳饰", "Earring"),
            ("n_sippo", "尾巴", "Tail"), ("j_sippo", "尾巴", "Tail"), ("iv_sippo", "尾巴", "Tail"), ("j_sk_f", "裙前", "Skirt, front"), ("j_sk_b", "裙后", "Skirt, back"), ("j_sk_s", "裙侧", "Skirt, side"), ("j_sk", "裙", "Skirt"),
            ("j_ex_h", "附加头发", "Extra hair"), ("j_ex_met", "帽饰", "Hat"), ("j_ex_top", "上衣附加", "Top"), ("j_ex_", "附加", "Extra"),
            // Face
            ("j_f_", "面部", "Face"), ("j_ago", "下巴", "Jaw"), ("j_f_ago", "下巴", "Jaw"), ("j_f_dago", "下巴尖", "Chin"), ("j_f_mayu", "眉", "Brow"), ("j_f_mmayu", "眉中", "Brow, middle"), ("j_f_miken", "眉心", "Between brows"),
            ("j_f_eye", "眼球", "Eye"), ("j_f_eyepuru", "眼光", "Eye light"), ("j_f_irisprm", "虹膜", "Iris"), ("j_f_umab", "上眼皮", "Upper lid"), ("j_f_dmab", "下眼皮", "Lower lid"), ("j_f_mab", "眼皮", "Lid"), ("j_f_mabup", "上眼皮", "Upper lid"), ("j_f_mabdn", "下眼皮", "Lower lid"),
            ("j_f_memoto", "山根", "Nose bridge"), ("j_f_dmemoto", "内眼角", "Inner eye"), ("j_f_hana", "鼻翼", "Nostril"), ("j_f_uhana", "鼻尖", "Nose tip"), ("j_f_hoho", "脸颊", "Cheek"), ("j_f_dhoho", "下脸颊", "Lower cheek"), ("j_f_shoho", "颧骨", "Cheekbone"),
            ("j_f_lip", "嘴角", "Mouth corner"), ("j_f_uslip", "上嘴角", "Upper corner"), ("j_f_dslip", "下嘴角", "Lower corner"), ("j_f_ulip", "上唇", "Upper lip"), ("j_f_umlip", "上唇中", "Upper lip, middle"), ("j_f_dlip", "下唇", "Lower lip"), ("j_f_dmlip", "下唇中", "Lower lip, middle"),
            ("j_f_bero", "舌头", "Tongue"), ("j_f_hagukiup", "上牙", "Upper teeth"), ("j_f_hagukidn", "下牙", "Lower teeth"),
            // IVCS
            ("iv_asi_oya", "大脚趾", "Big toe"), ("iv_asi_hito", "二脚趾", "2nd toe"), ("iv_asi_naka", "三脚趾", "3rd toe"), ("iv_asi_kusu", "四脚趾", "4th toe"), ("iv_asi_ko", "小脚趾", "Little toe"), ("iv_nitoukin", "二头肌", "Biceps"), ("iv_c_mune", "胸部", "Breast"),
        ];
        private static readonly string[] Fingers = ["j_oya", "j_hito", "j_naka", "j_kusu", "j_ko_", "iv_hito_c", "iv_naka_c", "iv_kusu_c", "iv_ko_c"];

        /// <summary>The part of the body, "中文¦English", without the side; null for a name nobody knows.</summary>
        public static string Part( string bone ) {
            if( string.IsNullOrEmpty( bone ) ) return null;
            var best = Parts.Where( p => bone.StartsWith( p.Prefix, StringComparison.OrdinalIgnoreCase ) ).OrderByDescending( p => p.Prefix.Length ).FirstOrDefault();
            return best.Prefix == null ? null : $"{best.Name}¦{best.English}";
        }

        /// <summary>Which joint of a finger or chain it is, counted from 1 at the body; 0 when it has no letter.</summary>
        public static int Joint( string bone ) {
            var name = bone.EndsWith( "_l", StringComparison.Ordinal ) || bone.EndsWith( "_r", StringComparison.Ordinal ) ? bone[..^2] : bone;
            return name.Length > 2 && name[^2] == '_' && name[^1] is >= 'a' and <= 'h' ? name[^1] - 'a' + 1 : 0;
        }

        public static bool IsFinger( string bone ) => Fingers.Any( f => bone.StartsWith( f, StringComparison.Ordinal ) );

        public static string Of( string bone ) {
            if( !Gui.Chinese || Part( bone ) is not { } part ) return null;
            var side = bone.EndsWith( "_l" ) ? "（左）" : bone.EndsWith( "_r" ) ? "（右）" : "";
            var joint = Joint( bone ) is > 0 and var j && ( IsFinger( bone ) || bone.StartsWith( "n_sippo" ) || bone.StartsWith( "j_sk_" ) ) ? $" {j}" : "";
            return part.Split( '¦' )[0] + joint + side;
        }

        /// <summary>For people: the Chinese name first and the game's after it; only the game's in English.</summary>
        public static string Full( string bone ) => Of( bone ) is { } name ? $"{name}  {bone}" : bone;

        /// <summary>Whether a search finds the bone, by either name.</summary>
        public static bool Matches( string bone, string query ) => bone.Contains( query, StringComparison.OrdinalIgnoreCase ) || Part( bone )?.Contains( query, StringComparison.OrdinalIgnoreCase ) == true || Of( bone )?.Contains( query, StringComparison.OrdinalIgnoreCase ) == true;
    }
}
