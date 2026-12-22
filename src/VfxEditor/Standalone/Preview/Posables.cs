using System;
using System.Collections.Generic;
using System.Linq;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    /// <summary>What can be posed besides people: minions, mounts, monsters, fashion accessories and the weapons that have bones of their own.</summary>
    public static class Posables {
        public static readonly (string Name, string[] Kinds)[] Groups = [
            ("宠物¦Minions", ["minion"]), ("坐骑¦Mounts", ["mount"]), ("怪物¦Monsters", ["monster"]), ("武器¦Weapons", ["weapon", "offHand"]), ("配饰¦Accessories", ["ornament"]),
        ];

        private static readonly object Listing = new();
        private static List<ModelSwap.Thing>[] all;

        /// <summary>By group, each look once. The first call reads the game's tables, which takes a moment.</summary>
        public static List<ModelSwap.Thing>[] All() {
            lock( Listing ) return all ??= Sort( StandInBody.On ? StandInBody.Things() : ModelSwap.All(), code => StandInBody.On || Dalamud.GameFileExists( Creature.SkeletonPath( code ) ) );
        }

        /// <param name="moves">Whether the game has a skeleton for a code; most weapons are one stiff piece.</param>
        public static List<ModelSwap.Thing>[] Sort( IEnumerable<ModelSwap.Thing> things, Func<string, bool> moves ) {
            var known = new Dictionary<string, bool>();
            bool Moves( ModelSwap.Thing thing ) => known.TryGetValue( thing.Code, out var yes ) ? yes : known[thing.Code] = moves( thing.Code );
            var by = things.Where( t => t.Type is 'm' or 'd' or 'w' ).ToLookup( t => Array.FindIndex( Groups, g => g.Kinds.Contains( t.Kind ) ) );
            // The same model under one name in another colour is one entry; under another name it can be found by both
            return [.. Groups.Select( ( _, i ) => by[i].Where( Moves ).DistinctBy( t => (t.Name, t.Code, t.Body) ).ToList() )];
        }

        public static ModelSwap.Thing[] Find( List<ModelSwap.Thing> things, string words ) {
            words = words.Trim();
            return words.Length == 0 ? [.. things] : [.. things.Where( t => t.Name.Contains( words, StringComparison.OrdinalIgnoreCase ) || t.About.Contains( words, StringComparison.OrdinalIgnoreCase ) || t.Code.Contains( words, StringComparison.OrdinalIgnoreCase ) )];
        }

        /// <summary>It stands in the preview in its idle, or still where it has none, ready to be posed.</summary>
        public static SkillTimeline Stand( ModelSwap.Thing thing ) {
            if( !StandInBody.On ) ModelSwap.Show( thing );
            Creature.Wear( thing.Code, thing.Body );
            var path = thing.Type == 'w' ? $"chara/weapon/{thing.Code}/animation/a0001/wp_common/resident/weapon.pap" : ModelSwap.IdleOf( thing );
            if( path == null || CharacterSetup.ReadCharacterFile( path ) is not { } pap ) return SkillTimeline.Still( thing.Name, 120, Creature.Load( thing.Code ) );
            return SkillTimeline.OfClip( pap, Idle( new PapClips( pap, path ).Clips ), CharacterSetup.Current.Race, thing.Name, path );
        }

        private static readonly string[] Idles = ["cbnm_id0", "cbbm_id0"];

        /// <summary>The one it stands in, else the first that moves the body.</summary>
        public static int Idle( List<PapClips.Clip> clips ) => Idles.Select( n => clips.FindIndex( c => c.Name == n ) ).FirstOrDefault( i => i >= 0, Math.Max( 0, clips.FindIndex( c => !c.IsFace ) ) );
    }
}
