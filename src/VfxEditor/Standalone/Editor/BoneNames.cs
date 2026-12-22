using System.Linq;

namespace VfxEditor.Standalone.Editor {
    /// <summary>What a character bone is, in Chinese, from the game's naming (j_ude_a_l: upper arm, left).</summary>
    public static class BoneNames {
        private static readonly (string Prefix, string Name)[] Parts = [
            ("n_root", "根"), ("n_hara", "重心"), ("j_kosi", "腰"), ("j_sebo_a", "脊椎下"), ("j_sebo_b", "脊椎中"), ("j_sebo_c", "脊椎上"),
            ("j_kubi", "脖子"), ("j_kao", "头"), ("j_mune", "胸"), ("j_sako", "锁骨"), ("j_ude_a", "上臂"), ("j_ude_b", "前臂"), ("n_hte", "手腕"),
            ("j_te", "手"), ("j_oya", "拇指"), ("j_hito", "食指"), ("j_naka", "中指"), ("j_kusu", "无名指"), ("j_ko", "小指"),
            ("j_asi_a", "大腿"), ("j_asi_b", "膝"), ("j_asi_c", "小腿"), ("j_asi_d", "脚"), ("j_asi_e", "脚趾"), ("j_kami", "头发"),
            ("j_mimi", "耳"), ("j_zera", "长耳"), ("n_sippo", "尾巴"), ("j_sippo", "尾巴"), ("j_sk", "裙"), ("j_f_", "面部"), ("j_ex_", "附加"), ("n_buki", "武器挂点"), ("j_buki", "武器"),
            ("n_throw", "投掷点"), ("j_kata", "肩"), ("n_kataarmor", "肩甲"), ("n_hizasoubi", "护膝"), ("n_ear", "耳饰"), ("j_kosi_a", "腰"),
        ];

        public static string Of( string bone ) {
            if( string.IsNullOrEmpty( bone ) ) return null;
            var part = Parts.Where( p => bone.StartsWith( p.Prefix, System.StringComparison.OrdinalIgnoreCase ) ).OrderByDescending( p => p.Prefix.Length ).Select( p => p.Name ).FirstOrDefault();
            if( part == null ) return null;
            var side = bone.EndsWith( "_l" ) ? "（左）" : bone.EndsWith( "_r" ) ? "（右）" : "";
            return Gui.Chinese ? part + side : null;
        }
    }
}
