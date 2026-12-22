using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace VfxEditor.Standalone.Core {
    /// <summary>What an imported motion can take the place of: an emote, a skill, or any animation file of the characters.</summary>
    public static partial class MotionTargets {
        /// <summary>One of the ways an emote is performed: standing, its start, sitting…</summary>
        /// <param name="Place">Which column of the game's table it is in (0 the emote itself, 1 its start, 2 on the ground, 3 on a chair, 4 the upper body alone).</param>
        public sealed record Way( int Place, string Key, bool Loops ) {
            public string Timeline => $"chara/action/{Key}.tmb";
            public string Label => Place switch {
                0 => "站着¦Standing", 1 => "开头¦Start", 2 => "坐在地上¦On the ground", 3 => "坐在椅子上¦On a chair", 4 => "只有上半身¦Upper body only", _ => $"其他 {Place}¦Other {Place}",
            };
        }

        public sealed record Emote( uint Id, string Name, string Command, List<Way> Ways );

        /// <param name="Timeline">The timeline that plays it (chara/action/….tmb); null for a file chosen by its path.</param>
        /// <param name="Intro">The timeline of its start, played before it; null when it has none.</param>
        /// <param name="Loops">Played round and round.</param>
        /// <param name="UpperBody">It lies over another movement: legs and hips are not its own.</param>
        /// <param name="File">The animation file, for one chosen by its path.</param>
        public sealed record Target( string Name, string Timeline, string Intro = null, bool Loops = false, bool UpperBody = false, string File = null );

        private static List<Emote> emotes;

        /// <summary>The emotes that move the body with animations of their own, not of a job's stance or the face alone.</summary>
        public static List<Emote> Emotes {
            get {
                if( emotes != null ) return emotes;
                if( Dalamud.DataManager == null ) return [];
                var list = new List<Emote>();
                foreach( var row in Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>() ) {
                    var name = row.Name.ExtractText();
                    if( name.Length == 0 ) continue;
                    var ways = new List<Way>();
                    for( var i = 0; i < row.ActionTimeline.Count; i++ ) {
                        if( row.ActionTimeline[i].ValueNullable is not { } timeline ) continue;
                        var key = timeline.Key.ToString().ToLowerInvariant();
                        if( key.Length == 0 || key.StartsWith( "facial/" ) || timeline.LoadType == 1 || ways.Any( w => w.Key == key ) ) continue;
                        ways.Add( new Way( i, key, timeline.IsLoop ) );
                    }
                    if( ways.Count > 0 ) list.Add( new Emote( row.RowId, name, row.TextCommand.ValueNullable?.Command.ExtractText() ?? "", ways ) );
                }
                return emotes = list;
            }
        }

        public static IEnumerable<Emote> Search( string query ) {
            var words = ( query ?? "" ).Split( ' ', StringSplitOptions.RemoveEmptyEntries );
            return Emotes.Where( e => words.All( w => $"{e.Name} {e.Command} {string.Join( ' ', e.Ways.Select( x => x.Key ) )}".Contains( w, StringComparison.OrdinalIgnoreCase ) ) )
                .OrderBy( e => words.Length > 0 && e.Name != words[0] && e.Command != words[0] );
        }

        public static Target Of( Emote emote, Way way ) => new( emote.Name, way.Timeline, way.Place == 0 ? emote.Ways.FirstOrDefault( w => w.Place == 1 )?.Timeline : null, way.Loops, way.Place == 4 );

        public static Target Of( SkillCatalog.Skill skill ) => new( skill.Name, skill.Timeline );

        /// <summary>An animation file by its path in the game.</summary>
        public static Target OfFile( string path ) {
            path = ( path ?? "" ).Trim().Replace( '\\', '/' ).ToLowerInvariant();
            if( !HumanPap().IsMatch( path ) ) throw new ArgumentException( "要写角色动作在游戏里的路径，形如 chara/human/c0101/animation/a0001/bt_common/….pap / expected the game path of a character's animation" );
            return new( System.IO.Path.GetFileNameWithoutExtension( path ), null, File: path );
        }

        /// <summary>An emote by number, name or command.</summary>
        public static Emote FindEmote( string text ) {
            text = text.Trim();
            var found = Emotes.Where( e => uint.TryParse( text, out var id ) ? e.Id == id : e.Name.Equals( text, StringComparison.OrdinalIgnoreCase ) || e.Command.Equals( text, StringComparison.OrdinalIgnoreCase ) ).ToList();
            return found.Count switch {
                0 => throw new ArgumentException( $"找不到表情 {text} / no such emote" ),
                1 => found[0],
                _ => throw new ArgumentException( $"有多个表情叫 {text}，请用编号 / several emotes have that name, use the id: {string.Join( ", ", found.Select( e => e.Id ) )}" ),
            };
        }

        /// <summary>The target's animation file of every race that has one of its own; the other races borrow a relative's in the game.</summary>
        public static List<(string Race, string Path)> Files( Target target, Func<string, bool> exists ) => target.File is { } file
            ? [.. GameTables.Races.Select( r => (r.Code, HumanPap().Replace( file, $"chara/human/{r.Code}/$2" )) ).Where( f => f.Item2 == file || exists( f.Item2 ) )]
            : Files( target.Timeline, exists );

        public static List<(string Race, string Path)> Files( string timeline, Func<string, bool> exists ) {
            var (path, races) = SkillReplace.Animation( timeline, exists );
            return [.. races.Select( r => (r, GameTables.AnimationPath( r, path )) )];
        }

        [GeneratedRegex( @"^chara/human/(c\d{4})/(.+\.pap)$" )]
        private static partial Regex HumanPap();
    }
}
