using System;
using System.Collections.Generic;
using System.Linq;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>The game's skills by name, with the timelines they play.</summary>
    public static class SkillCatalog {
        /// <param name="Timeline">What the user of the skill plays (chara/action/….tmb).</param>
        /// <param name="Hit">What its target plays, or null.</param>
        public sealed record Skill( uint Id, string Name, string Job, bool Pvp, string Timeline, string Hit );

        private static List<Skill> all;
        private static ILookup<string, Skill> byTimeline, byHit;

        private static List<Skill> All {
            get {
                if( all != null ) return all;
                if( Dalamud.DataManager == null ) return [];
                static string Tmb( string key ) => string.IsNullOrEmpty( key ) || key.Contains( '[' ) ? null : $"chara/action/{key}.tmb".ToLowerInvariant();
                var list = new List<Skill>();
                foreach( var a in Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>() ) {
                    var name = a.Name.ExtractText();
                    if( name.Length == 0 || !a.IsPlayerAction && a.ClassJob.ValueNullable == null ) continue;
                    if( Tmb( a.AnimationEnd.ValueNullable?.Key.ToString() ) is not { } timeline ) continue;
                    if( timeline.Contains( "/mon_sp/" ) || timeline.Contains( "/mount_sp/" ) || timeline.Contains( "/ornament_sp/" ) ) continue; // not played by the character's body
                    var job = a.ClassJob.RowId is 0 or > 1000 ? a.ClassJobCategory.ValueNullable?.Name.ExtractText() : a.ClassJob.ValueNullable?.Name.ExtractText();
                    list.Add( new Skill( a.RowId, name, job ?? "", a.IsPvP, timeline, Tmb( a.ActionTimelineHit.ValueNullable?.Key.ToString() ) ) );
                }
                byTimeline = list.ToLookup( s => s.Timeline );
                byHit = list.Where( s => s.Hit != null ).ToLookup( s => s.Hit );
                return all = list;
            }
        }

        /// <summary>Every skill by job, in the order the game lists them.</summary>
        public static IEnumerable<IGrouping<string, Skill>> ByJob() => All.GroupBy( s => s.Job );

        /// <summary>The skill that plays a timeline; one without a name when the game knows none (a mod's own timeline).</summary>
        public static Skill Of( string timeline ) => PlayedBy( timeline.ToLowerInvariant() ).OrderBy( s => s.Pvp ).FirstOrDefault()
            ?? new Skill( 0, System.IO.Path.GetFileNameWithoutExtension( timeline ), "", false, timeline, null );

        /// <summary>Stands in for the game's list where there is no game: made-up skills, for self-tests.</summary>
        public static void Use( List<Skill> skills ) {
            byTimeline = skills.ToLookup( s => s.Timeline );
            byHit = skills.Where( s => s.Hit != null ).ToLookup( s => s.Hit );
            all = skills;
        }

        public static IEnumerable<Skill> Search( string query ) {
            var words = ( query ?? "" ).Split( ' ', StringSplitOptions.RemoveEmptyEntries );
            return All.Where( s => words.All( w => $"{s.Name} {s.Job} {s.Timeline}".Contains( w, StringComparison.OrdinalIgnoreCase ) ) )
                .OrderBy( s => words.Length > 0 && s.Name != words[0] ).ThenBy( s => s.Pvp );
        }

        public static IEnumerable<Skill> PlayedBy( string timeline ) => All.Count == 0 ? [] : byTimeline[timeline];
        public static IEnumerable<Skill> HitsWith( string timeline ) => All.Count == 0 ? [] : byHit[timeline];

        /// <summary>A skill by timeline path, action id or exact name; several skills of one name must share a timeline.</summary>
        public static Skill Resolve( string text ) {
            text = text.Trim().Replace( '\\', '/' );
            if( SkillTimeline.IsSkill( text ) ) return PlayedBy( text.ToLowerInvariant() ).FirstOrDefault() ?? new Skill( 0, System.IO.Path.GetFileNameWithoutExtension( text ), "", false, text.ToLowerInvariant(), null );
            var matches = All.Where( s => uint.TryParse( text, out var id ) ? s.Id == id : s.Name.Equals( text, StringComparison.OrdinalIgnoreCase ) ).ToList();
            if( matches.Any( s => !s.Pvp ) ) matches.RemoveAll( s => s.Pvp );
            if( matches.Count == 0 ) throw new ArgumentException( $"找不到技能 {text} / no such skill" );
            if( matches.DistinctBy( s => s.Timeline ).Count() > 1 )
                throw new ArgumentException( $"有多个技能叫 {text}，请用编号 / several skills have that name, use the id: {string.Join( ", ", matches.Select( s => $"{s.Id} ({s.Job} {s.Timeline})" ) )}" );
            return matches[0];
        }
    }
}
