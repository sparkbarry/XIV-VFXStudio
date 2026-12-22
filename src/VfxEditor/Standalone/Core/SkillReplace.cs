using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using VfxEditor.Select;
using VfxEditor.Standalone.Preview;
using VfxEditor.TmbFormat;
using VfxEditor.TmbFormat.Entries;
using VfxEditor.TmbFormat.Utils;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Makes one skill look like another. A skill's effects and sounds are events on its timeline (.tmb) and its body animation
    /// is a .pap per race which the timeline starts by clip name, so either can be taken from another skill. The results stand in
    /// for the game's files (previews show them) until exported or removed; effects and textures are referenced, not copied.
    /// </summary>
    public static class SkillReplace {
        public enum Part { All, Motion, Effects }

        public sealed class Change {
            public SkillCatalog.Skill Target, Source;
            public Part What;
            public readonly Dictionary<string, byte[]> Files = [];
            public readonly List<string> Notes = [];
        }

        public static readonly List<Change> Changes = [];
        /// <summary>Single files put in place of the game's, such as an imported animation.</summary>
        public static readonly Dictionary<string, byte[]> Loose = [];
        /// <summary>The open mod's own file that a loose one was made from, so an updated mod gets it back in place.</summary>
        public static readonly Dictionary<string, string> Entries = [];
        private static readonly Dictionary<string, string> Written = []; // game path -> file on disk

        /// <summary>The stand-in for a game path, as a file on disk; null when no replacement touches it.</summary>
        public static string Resolve( string gamePath ) => Paused ? null : Written.GetValueOrDefault( gamePath.ToLowerInvariant() );

        /// <summary>For the moment only the untouched files count, to show how something looked before.</summary>
        public static bool Paused;

        public static string GamePathOf( string localPath ) => Written.FirstOrDefault( w => string.Equals( w.Value, Path.GetFullPath( localPath ), StringComparison.OrdinalIgnoreCase ) ).Key;

        /// <summary>Everything to export, except paths that are exported from elsewhere (an open editor).</summary>
        public static IEnumerable<ModExport.Item> Items( IEnumerable<string> except ) {
            var skip = except.ToHashSet( StringComparer.OrdinalIgnoreCase );
            return Loose.Concat( Changes.SelectMany( c => c.Files ) ).Concat( ModelSwap.Swaps.AsEnumerable().Reverse().SelectMany( s => s.Files ) ).DistinctBy( f => f.Key ).Where( f => !skip.Contains( f.Key ) )
                .Select( f => new ModExport.Item( f.Key, f.Value, Entries.TryGetValue( f.Key, out var file ) ? EffectMod.Current?.Entries.FirstOrDefault( e => e.FilePath == file ) : null ) );
        }

        public static void Remove( string timeline ) {
            foreach( var change in Changes.Where( c => c.Target.Timeline == timeline ).ToList() ) {
                foreach( var path in change.Files.Keys.Where( p => !Loose.ContainsKey( p ) ) ) Written.Remove( path );
                Changes.Remove( change );
            }
        }

        public static void Clear() {
            Changes.Clear();
            Loose.Clear();
            Entries.Clear();
            ModelSwap.Swaps.Clear();
            ModelSwap.Changed();
            Written.Clear();
        }

        public static Change Apply( string target, string source, Part what ) {
            var change = Make( SkillCatalog.Resolve( target ), SkillCatalog.Resolve( source ), what );
            Add( change );
            return change;
        }

        /// <summary>Brings back a replacement from a project, with the files as they were.</summary>
        internal static void Restore( SkillCatalog.Skill target, SkillCatalog.Skill source, Part what, Dictionary<string, byte[]> files, IEnumerable<string> notes ) {
            var change = new Change { Target = target, Source = source, What = what };
            foreach( var (path, data) in files ) change.Files[path] = data;
            change.Notes.AddRange( notes );
            Add( change );
        }

        private static void Add( Change change ) {
            Remove( change.Target.Timeline );
            foreach( var (path, data) in change.Files ) {
                Loose.Remove( path );
                Write( path, data );
            }
            Changes.Add( change );
        }

        public static void Put( string gamePath, byte[] data, string modFile = null ) {
            gamePath = gamePath.Trim().Replace( '\\', '/' ).ToLowerInvariant();
            Loose[gamePath] = data;
            if( modFile != null ) Entries[gamePath] = modFile;
            else Entries.Remove( gamePath );
            Write( gamePath, data );
            if( Path.GetExtension( gamePath ) is ".atex" or ".tex" ) EffectMod.ForgetTextures();
        }

        public static void Take( string gamePath ) {
            Loose.Remove( gamePath );
            Entries.Remove( gamePath );
            Written.Remove( gamePath );
            Rewrite( gamePath );
        }

        /// <summary>Puts on disk what stands in for a path now: a single file, a skill's, a model swap's or nothing.</summary>
        internal static void Rewrite( string gamePath ) {
            if( ( Loose.GetValueOrDefault( gamePath ) ?? Changes.LastOrDefault( c => c.Files.ContainsKey( gamePath ) )?.Files[gamePath] ?? ModelSwap.FileOf( gamePath ) ) is { } data ) Write( gamePath, data );
            else Written.Remove( gamePath );
        }

        private static void Write( string path, byte[] data ) => Written[path] = Store( path, data );

        /// <summary>Keeps data on disk under a name of its own, so programs that cache files by name see every change.</summary>
        internal static string Store( string path, byte[] data ) {
            var file = Path.GetFullPath( Path.Combine( Plugin.Configuration.WriteLocation, "replaced", Convert.ToHexString( SHA256.HashData( data ) )[..16], Path.GetFileName( path ) ) );
            Directory.CreateDirectory( Path.GetDirectoryName( file )! );
            if( !File.Exists( file ) ) File.WriteAllBytes( file, data );
            return file;
        }

        // ===== Making the files =====

        // Sources are always the untouched files, so two skills can trade places.
        internal static byte[] Read( string path ) => EffectMod.Original( path ) is { } file ? File.ReadAllBytes( file )
            : Dalamud.GameFileExists( path ) ? Dalamud.DataManager.GetFile( path ).Data : null;

        private static TmbFile Timeline( string path ) => new( new BinaryReader( new MemoryStream( Read( path ) ?? throw new FileNotFoundException( $"没有这个技能时间轴 / no such timeline: {path}" ) ) ), false );

        private static IEnumerable<C010> Motions( TmbFile tmb ) => tmb.Actors.SelectMany( a => a.Tracks ).SelectMany( t => t.Entries ).OfType<C010>();
        internal static string ClipOf( C010 entry ) => SkillTimeline.Value<string>( entry, "Path", "" ).TrimEnd( ( char )0 );

        /// <summary>Where a skill keeps its own animation: shared by all weapons or in its weapon's folder. The game's load table fixes which races have one.</summary>
        internal static (string Path, List<string> Races) Animation( string timeline, Func<string, bool> exists = null ) {
            exists ??= Dalamud.GameFileExists;
            var key = timeline[13..^4];
            var folders = key.StartsWith( "ws/" ) ? new[] { key.Split( '/' )[1], "bt_common" } : ["bt_common"];
            foreach( var folder in folders ) {
                var path = $"{folder}/{key}.pap";
                var races = GameTables.Races.Select( r => r.Code ).Where( r => exists( GameTables.AnimationPath( r, path ) ) ).ToList();
                if( races.Count > 0 ) return (path, races);
            }
            return (null, []);
        }

        private static Change Make( SkillCatalog.Skill target, SkillCatalog.Skill source, Part what ) {
            if( target.Timeline == source.Timeline ) throw new ArgumentException( "两个技能用的是同一条时间轴 / both skills play the same timeline" );
            var change = new Change { Target = target, Source = source, What = what };
            var own = Timeline( target.Timeline );
            var other = Timeline( source.Timeline );

            if( what != Part.Effects ) {
                var clips = Motions( other ).Select( ClipOf ).Where( c => !c.StartsWith( "cf" ) ).Distinct().ToList();
                if( clips.Count == 0 ) throw new ArgumentException( $"{source.Name} 没有身体动作 / has no body animation" );
                if( CopyAnimation( change, clips ) is { } problem ) {
                    if( what == Part.Motion ) throw new ArgumentException( problem );
                    change.Notes.Add( problem + "；只替换了特效 / only its effects were replaced" );
                    what = change.What = Part.Effects;
                }
            }

            byte[] timeline;
            if( what == Part.All ) timeline = Read( source.Timeline );
            else if( what == Part.Motion ) timeline = WithMotions( own, other );
            else timeline = WithMotions( other, own );
            change.Files[target.Timeline] = timeline;

            var sharers = SkillCatalog.PlayedBy( target.Timeline ).Select( s => s.Name ).Distinct().Where( n => n != target.Name ).ToList();
            if( sharers.Count > 0 ) change.Notes.Add( $"这些技能共用同一条时间轴，会一起变 / also changes: {string.Join( ", ", sharers.Take( 8 ) )}" );
            if( what != Part.Motion ) ReplaceHit( change );
            return change;
        }

        /// <summary>Puts the source's animation where the target's is loaded from; returns why it cannot.</summary>
        private static string CopyAnimation( Change change, List<string> clips ) {
            var (to, races) = Animation( change.Target.Timeline );
            var (from, _) = Animation( change.Source.Timeline );
            // Spells have no animation of their own: they play clips every character always has loaded.
            var resident = Resident();
            var missing = clips.Where( c => !resident.Contains( c ) ).ToList();
            if( missing.Count == 0 ) return null;
            if( from == null ) return $"{change.Source.Name} 的动作属于它的职业武器，其他技能加载不到 / its animation belongs to its weapon";
            if( to == null ) return $"{change.Target.Name} 没有自己的动作文件，装不下 {change.Source.Name} 的动作 / it has no animation file of its own";
            foreach( var race in races ) {
                var lender = CharacterSetup.Ancestry( race ).FirstOrDefault( r => Read( SelectDataUtils.GetSkeletonPath( r, from ) ) != null );
                if( lender == null ) continue;
                var data = Read( SelectDataUtils.GetSkeletonPath( lender, from ) );
                var names = new PapClips( data, from ).Clips.Select( c => c.Name ).ToHashSet();
                if( missing.Any( c => !names.Contains( c ) ) ) return $"{change.Source.Name} 的动作分散在别的文件里 / its animation is spread over other files";
                change.Files[SelectDataUtils.GetSkeletonPath( race, to )] = lender == race ? data : Retarget( data, from, lender, race );
            }
            return null;
        }

        /// <summary>Fits another race's animation to this one's bone lengths, as the game does when a race has none of its own.</summary>
        internal static byte[] Retarget( byte[] data, string path, string lender, string race ) {
            var pap = new PapEdit( data, path );
            HavokSkeleton from = CharacterSetup.LoadSkeleton( lender, vanilla: true ), to = CharacterSetup.LoadSkeleton( race, vanilla: true );
            for( var c = 0; c < pap.Clips.Count; c++ ) {
                var animation = pap.Animation( c );
                // The two races number their bones alike only if the names say so.
                if( pap.Clips[c].IsFace || animation.Additive || animation.Bones.Any( b => b >= from.Count || b >= to.Count || from.Names[b] != to.Names[b] ) ) continue;
                pap.SetAnimation( c, [.. Enumerable.Range( 0, ( int )MathF.Round( animation.Duration * 30 ) + 1 ).Select( f => {
                    var pose = animation.Sample( f / 30f );
                    for( var i = 0; i < pose.Length; i++ ) pose[i].Translation += to.ReferencePose[animation.Bones[i]].Translation - from.ReferencePose[animation.Bones[i]].Translation;
                    return pose;
                } )] );
            }
            pap.ModelId = int.Parse( race.AsSpan( 1 ) );
            return pap.ToBytes();
        }

        private static HashSet<string> residentClips;
        private static HashSet<string> Resident() {
            if( residentClips != null ) return residentClips;
            var clips = new HashSet<string>();
            foreach( var pack in new[] { "action", "sub" } )
                if( Read( $"chara/human/c0101/animation/a0001/bt_common/resident/{pack}.pap" ) is { } data ) clips.UnionWith( new PapClips( data, pack ).Clips.Select( c => c.Name ) );
            return residentClips = clips;
        }

        /// <summary>A timeline with its animation events exchanged for another's.</summary>
        private static byte[] WithMotions( TmbFile timeline, TmbFile motions ) {
            var tracks = timeline.Actors.SelectMany( a => a.Tracks ).Where( t => t.Entries.Any( e => e is C010 ) ).ToList();
            var track = tracks.FirstOrDefault() ?? timeline.Actors.SelectMany( a => a.Tracks ).FirstOrDefault() ?? throw new ArgumentException( "时间轴是空的 / empty timeline" );
            foreach( var t in tracks ) foreach( var entry in t.Entries.OfType<C010>().ToList() ) {
                t.Entries.Remove( entry );
                timeline.AllEntries.Remove( entry );
            }
            foreach( var entry in Motions( motions ) ) {
                TmbReader.Import( timeline, entry.ToBytes(), out _, out _, out var copies, out _, false );
                timeline.AllEntries.Insert( track.AllEntriesIdx, copies[0] );
                track.Entries.Add( copies[0] );
            }
            return timeline.ToBytes();
        }

        /// <summary>What the target of the skill plays, when no unrelated skill uses it.</summary>
        private static void ReplaceHit( Change change ) {
            var (target, source) = (change.Target, change.Source);
            if( target.Hit == null || source.Hit == null || target.Hit == source.Hit ) return;
            if( SkillCatalog.HitsWith( target.Hit ).Any( s => s.Timeline != target.Timeline ) ) {
                change.Notes.Add( "受击效果由多个技能共用，保持原样 / the hit reaction is shared by other skills and was left alone" );
                return;
            }
            if( Read( source.Hit ) is { } data && Read( target.Hit ) != null ) change.Files[target.Hit] = data;
        }
    }
}
