using Newtonsoft.Json;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>Finds who a physics file (.phyb) belongs to, and dresses and moves them so it can be watched.</summary>
    public static class PhysicsStage {
        private static readonly Regex FileName = new( @"(?:phy|skl)_([cdmw]\d{4})([a-z])(\d{4})\.(?:phyb|sklb)$", RegexOptions.IgnoreCase );

        public static bool Knows( string path ) => FileName.IsMatch( path ?? "" );

        /// <summary>What to try physics with: a label, the animation file and the clip's name in it.</summary>
        public static List<(string Label, string Pap, int Clip)> Motions( string path ) {
            var code = FileName.Match( path ?? "" ) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : CharacterSetup.Current.Race;
            var found = new List<(string, string, int)>();
            void Add( string pap, params (string Clip, string Label)[] clips ) {
                if( !Dalamud.GameFileExists( pap ) ) return;
                var all = new PapClips( Dalamud.DataManager.GetFile( pap ).Data, pap ).Clips;
                foreach( var (clip, label) in clips ) if( all.FindIndex( c => c.Name == clip ) is var i and >= 0 ) found.Add( (label, pap, i) );
            }
            if( !Creature.IsHuman( code ) ) {
                Add( $"chara/{( code[0] == 'm' ? "monster" : code[0] == 'd' ? "demihuman" : "weapon" )}/{code}/animation/a0001/bt_common/resident/monster.pap",
                    ("cbbm_id0", "战斗待机¦Battle idle"), ("cbnm_id0", "站立¦Idle"), ("cbnm_01f_lp0", "走¦Walk"), ("cbbm_02f_lp0", "跑¦Run"), ("cbbm_atk1", "攻击¦Attack") );
                return found;
            }
            foreach( var race in CharacterSetup.Ancestry( code ) ) {
                var folder = $"chara/human/{race}/animation/a0001/bt_common/resident/";
                if( !Dalamud.GameFileExists( folder + "idle.pap" ) ) continue;
                Add( folder + "idle.pap", ("cbnm_id0", "站立¦Idle") );
                Add( folder + "move_a.pap", ("cbnm_01f_lp0", "走¦Walk"), ("cbnm_02f_lp0", "跑¦Run"), ("cbnm_sprint_lp0", "冲刺¦Sprint") );
                Add( folder + "move_b.pap", ("cbnm_trn_l_lp", "左转¦Turn left"), ("cbnm_trn_r_lp", "右转¦Turn right") );
                break;
            }
            return found;
        }

        /// <summary>Has the preview character wear what a physics file moves, or a skeleton file is of. The user's own character is kept for later.</summary>
        public static void Dress( string path ) {
            if( FileName.Match( path ?? "" ) is not { Success: true } m || !Creature.IsHuman( m.Groups[1].Value.ToLowerInvariant() ) ) return;
            string race = m.Groups[1].Value.ToLowerInvariant(), kind = m.Groups[2].Value.ToLowerInvariant();
            if( PreviewScene.ActorSkeleton?.Source.Contains( $"skl_{race}{kind}{m.Groups[3].Value}.sklb" ) == true && CharacterSetup.Current.Race == race ) return; // already does
            var own = CharacterSetup.Current;
            var shown = own.Race == race ? JsonConvert.DeserializeObject<CharacterSetup>( JsonConvert.SerializeObject( own ) ) : new CharacterSetup { Race = race, Preset = "" };
            if( PartFor( race, kind, int.Parse( m.Groups[3].Value ) ) is var (slot, model) && model != null ) shown.Parts[slot] = new CharacterSetup.PartSource { Path = model };
            CharacterSetup.Borrow( shown );
        }

        private static (EquipSlot, string) PartFor( string race, string kind, int skeleton ) {
            var (slot, table) = kind switch { "h" => (EquipSlot.Hair, "hairskeletontemplate"), "f" => (EquipSlot.Face, "faceskeletontemplate"), "m" => (EquipSlot.Head, "extra_met"), "t" => (EquipSlot.Body, "extra_top"), _ => (EquipSlot.Body, null) };
            if( table == null ) return default;
            // Several models may share one skeleton; the one with its number first.
            foreach( var set in CharacterSetup.Extra( table ).Where( e => e.Race == race && e.Skeleton == skeleton ).Select( e => e.Set ).OrderBy( s => s != skeleton ) ) {
                var paths = kind switch {
                    "h" => [$"chara/human/{race}/obj/hair/h{set:0000}/model/{race}h{set:0000}_hir.mdl"],
                    "f" => [$"chara/human/{race}/obj/face/f{set:0000}/model/{race}f{set:0000}_fac.mdl"],
                    _ => CharacterSetup.Ancestry( race ).Select( r => $"chara/equipment/e{set:0000}/model/{r}e{set:0000}_{( kind == "m" ? "met" : "top" )}.mdl" ),
                };
                if( paths.FirstOrDefault( Dalamud.GameFileExists ) is { } found ) return (slot, found);
            }
            return default;
        }
    }
}
