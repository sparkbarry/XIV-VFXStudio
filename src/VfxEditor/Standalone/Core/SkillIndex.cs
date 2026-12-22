using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Which skills play an effect or an animation: every skill's timeline names its effects (vfx/….avfx) and the animations
    /// it starts (by clip name). Read once in the background and kept beside the settings until the game changes.
    /// </summary>
    public static partial class SkillIndex {
        private sealed record Saved( string Version, Dictionary<string, string[]> Effects, Dictionary<string, string[]> Clips );

        private static Dictionary<string, string[]> effects, clips;
        private static Task building;

        public static bool Ready => effects != null;

        private static string FilePath => Path.Combine( Dalamud.PluginInterface.ConfigDirectory.ToString(), "skill-index.json" );

        /// <summary>Starts reading, unless that has happened already.</summary>
        public static void Start() {
            if( building != null || Dalamud.DataManager == null ) return;
            building = Task.Run( () => {
                try { Build(); }
                catch( Exception e ) { Dalamud.Error( $"skill index: {e.Message}" ); }
            } );
        }

        /// <summary>Skills whose timeline plays this effect, most likely first.</summary>
        public static List<SkillCatalog.Skill> ForEffect( string gamePath ) => Find( effects, gamePath?.Replace( '\\', '/' ).ToLowerInvariant() );

        /// <summary>Skills whose timeline starts an animation of this name.</summary>
        public static List<SkillCatalog.Skill> ForClip( string clip ) => Find( clips, clip?.ToLowerInvariant() );

        /// <summary>The animations a skill's timeline starts, by name.</summary>
        public static List<string> EffectsOf( string timeline ) => effects == null ? [] : [.. effects.Where( e => e.Value.Contains( timeline ) ).Select( e => e.Key )];
        public static List<string> ClipsOf( string timeline ) => clips == null ? [] : [.. clips.Where( c => c.Value.Contains( timeline ) ).Select( c => c.Key )];

        private static List<SkillCatalog.Skill> Find( Dictionary<string, string[]> index, string key ) {
            Start();
            if( index == null || key == null || !index.TryGetValue( key, out var timelines ) ) return [];
            return [.. timelines.SelectMany( t => SkillCatalog.PlayedBy( t ).Concat( SkillCatalog.HitsWith( t ) ) ).DistinctBy( s => s.Id ).OrderBy( s => s.Pvp )];
        }

        private static void Build() {
            var skills = SkillCatalog.Search( "" ).ToList();
            var timelines = skills.Select( s => s.Timeline ).Concat( skills.Select( s => s.Hit ) ).Where( t => t != null ).Distinct().ToList();
            var version = $"4:{timelines.Count}:{string.Join( ",", timelines.Take( 3 ) )}";
            try {
                if( File.Exists( FilePath ) && JsonSerializer.Deserialize<Saved>( File.ReadAllText( FilePath ) ) is { } saved && saved.Version == version ) {
                    (clips, effects) = (saved.Clips, saved.Effects);
                    return;
                }
            }
            catch( JsonException ) { }

            var byEffect = new Dictionary<string, HashSet<string>>();
            var byClip = new Dictionary<string, HashSet<string>>();
            static void Add( Dictionary<string, HashSet<string>> index, string key, string timeline ) {
                if( !index.TryGetValue( key, out var set ) ) index[key] = set = [];
                set.Add( timeline );
            }
            foreach( var timeline in timelines ) {
                byte[] data;
                try { data = Dalamud.DataManager.GetFile( timeline )?.Data; }
                catch { continue; }
                if( data == null ) continue;
                foreach( Match m in Text().Matches( Encoding.Latin1.GetString( data ) ) ) {
                    var text = m.Value.ToLowerInvariant();
                    if( text.EndsWith( ".avfx" ) ) Add( byEffect, text, timeline );
                    else if( Clip().IsMatch( text ) ) Add( byClip, text, timeline );
                }
            }
            effects = byEffect.ToDictionary( e => e.Key, e => e.Value.ToArray() );
            clips = byClip.ToDictionary( e => e.Key, e => e.Value.ToArray() );
            try { File.WriteAllText( FilePath, JsonSerializer.Serialize( new Saved( version, effects, clips ) ) ); }
            catch( IOException ) { }
        }

        [GeneratedRegex( @"[\x21-\x7e]{4,}" )]
        private static partial Regex Text();

        // Animation names: cbbm_ws_s01, cbbm_mgc_pct_3g, … (not the timeline's own block names tmlb… and c094…)
        [GeneratedRegex( @"^(?!tm[a-z0-9]{2,3}$|c\d{3}[a-z]?$)[a-z][a-z0-9_]{3,40}$" )]
        private static partial Regex Clip();
    }
}
