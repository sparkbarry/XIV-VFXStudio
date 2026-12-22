using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using VfxEditor.Standalone.Preview;
using VfxEditor.TmbFormat;
using VfxEditor.TmbFormat.Entries;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Makes the files of a mod out of a motion made elsewhere, in one go: the motion worked out on the skeleton of every
    /// race whose file it replaces, sliding feet pinned, put into the animation files, and the timeline that plays them made
    /// as long. Changes nothing but what it returns, so it can run beside the interface.
    /// </summary>
    public static class MotionMod {
        /// <summary>Frames the start of an emote holds the motion's first pose, instead of playing the old start.</summary>
        public const int IntroFrames = 8;

        /// <summary>Where the game's files come from; tests bring their own.</summary>
        /// <param name="Read">A file as the game has it, or null.</param>
        public sealed record Game( Func<string, byte[]> Read, Func<string, bool> Exists, Func<string, HavokSkeleton> Skeleton ) {
            public static readonly Game Installed = new( SkillReplace.Read, Dalamud.GameFileExists, race => CharacterSetup.LoadSkeleton( race, vanilla: true ) );
        }

        /// <param name="Race">Only this race's file; empty for every race that has its own.</param>
        public sealed record Options( bool MoveHips = true, bool PinFeet = true, bool SkipIntro = true, string Race = "" );

        /// <summary>How it went on one race's skeleton.</summary>
        /// <param name="Slides">Planted feet that slid before, and still do.</param>
        /// <param name="Under">Stretches a foot goes through the ground.</param>
        public sealed record Fit( string Race, string Path, string Clip, int Slides, int Left, int Under, float Drop );

        public sealed class Result {
            public readonly Dictionary<string, byte[]> Files = [];
            public readonly List<Fit> Races = [];
            public readonly List<string> Notes = [];
            public int Frames, OldFrames, Bones;
            public float Seconds => ( Frames - 1 ) / 30f;
        }

        public static Result Make( BvhImport.Motion motion, MotionTargets.Target target, Options options = null, Game game = null, Action<float> progress = null, CancellationToken cancel = default ) {
            options ??= new();
            game ??= Game.Installed;
            List<(string Race, string Path)> Chosen( List<(string Race, string Path)> files ) => options.Race.Length == 0 ? files : [.. files.Where( f => f.Race == options.Race )];

            var every = MotionTargets.Files( target, game.Exists );
            if( every.Count == 0 ) throw new ArgumentException( $"{target.Name} 没有自己的动作文件（它播放的是公用动作），换一个表情或技能 / it plays shared animations and has no file of its own: choose another" );
            var files = Chosen( every );
            if( files.Count == 0 ) throw new ArgumentException( $"{target.Name} 没有 {options.Race} 自己的动作文件，有 / no file for that race, there are: {string.Join( ", ", every.Select( f => f.Race ) )}" );
            var result = new Result();
            var timeline = target.Timeline == null ? null : game.Read( target.Timeline );
            var played = timeline == null ? [] : Played( timeline );
            // The start of an emote is a file of its own; one that shares the emote's is replaced with it
            var intros = options.SkipIntro && target.Intro != null && target.Intro != target.Timeline ? Chosen( MotionTargets.Files( target.Intro, game.Exists ) ).ToDictionary( f => f.Race, f => f.Path ) : [];
            var introTimeline = intros.Count > 0 ? game.Read( target.Intro ) : null;
            var introPlayed = introTimeline == null ? [] : Played( introTimeline );

            // Read one after another, worked out side by side; a long dance is large, so only a few at a time
            var work = files.Concat( intros.Where( i => files.All( f => f.Race != i.Key ) ).Select( i => (i.Key, ( string )null) ) ).Select( f => (
                f.Item1, f.Item2, Main: f.Item2 == null ? null : game.Read( f.Item2 ), Intro: intros.TryGetValue( f.Item1, out var intro ) ? game.Read( intro ) : null, IntroPath: intro,
                Skeleton: game.Skeleton( f.Item1 ) ?? throw new ArgumentException( $"没有 {f.Item1} 的骨架 / no skeleton for {f.Item1}" )) ).ToList();
            var done = 0;
            var gate = new object();
            var made = new (Fit Fit, byte[] Main, byte[] Intro, int Old, int IntroOld, List<string> Clips, List<string> IntroClips, string IntroClip, int Bones, float Gap)[work.Count];
            void Work( int i ) {
                var (race, path, main, intro, _, skeleton) = work[i];
                var fitted = MotionRetarget.Fit( motion, skeleton, options.MoveHips && !target.UpperBody );
                cancel.ThrowIfCancellationRequested();
                var (slides, left, under, drop) = target.UpperBody ? default : Pin( skeleton, fitted.Poses, options.PinFeet );
                cancel.ThrowIfCancellationRequested();
                (byte[] Data, int Old, string Clip, List<string> Clips) Into( byte[] data, string name, BoneTransform[][] poses, List<string> order ) {
                    var pap = new PapEdit( data, name );
                    var clip = Choose( pap, order );
                    var old = ( int )MathF.Round( pap.Animation( clip ).Duration * 30 );
                    MotionRetarget.Put( pap, clip, skeleton, poses, fitted.Bones, !target.UpperBody );
                    return (pap.ToBytes(), old, pap.Clips[clip].Name, [.. pap.Clips.Where( ( c, k ) => !c.IsFace && !pap.Animation( k ).Additive ).Select( c => c.Name )]);
                }
                var put = main == null ? default : Into( main, path, fitted.Poses, played );
                var begin = intro == null ? default : Into( intro, "start", [.. Enumerable.Repeat( fitted.Poses[0], IntroFrames + 1 )], introPlayed );
                var hips = skeleton.IndexOf( "j_kosi" );
                var gap = Vector3.Distance( skeleton.WorldMatrices( fitted.Poses[0] )[hips].Translation, skeleton.WorldMatrices( fitted.Poses[^1] )[hips].Translation );
                made[i] = (main == null ? null : new Fit( race, path, put.Clip, slides, left, under, drop ), put.Data, begin.Data, put.Old, begin.Old, put.Clips, begin.Clips, begin.Clip, fitted.Bones.Count, gap);
                lock( gate ) progress?.Invoke( ++done / ( float )work.Count );
            }
            try { Parallel.For( 0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp( Environment.ProcessorCount - 1, 1, 4 ), CancellationToken = cancel }, Work ); }
            catch( AggregateException e ) { ExceptionDispatchInfo.Capture( e.InnerExceptions[0] ).Throw(); }

            for( var i = 0; i < work.Count; i++ ) {
                if( made[i].Fit != null ) { result.Files[work[i].Item2] = made[i].Main; result.Races.Add( made[i].Fit ); }
                if( made[i].Intro != null ) result.Files[work[i].IntroPath] = made[i].Intro;
            }
            var first = made.First( m => m.Fit != null );
            result.Frames = Math.Max( 2, ( int )MathF.Round( ( motion.Frames.Count - 1 ) * motion.FrameTime * 30 ) + 1 );
            (result.OldFrames, result.Bones) = (first.Old + 1, first.Bones);

            // The timelines, which every race shares
            void Retimed( string path, byte[] data, string clip, List<string> clips, int old, int length, bool loops ) {
                if( data != null && Retime( data, clip, clips, old, length, loops ) is { } changed ) result.Files[path] = changed;
            }
            Retimed( target.Timeline, timeline, first.Fit.Clip, first.Clips, first.Old, result.Frames - 1, target.Loops );
            if( made.FirstOrDefault( m => m.Intro != null ) is { Intro: not null } start ) Retimed( target.Intro, introTimeline, start.IntroClip, start.IntroClips, start.IntroOld, IntroFrames, true );

            if( target.Timeline != null && target.Timeline.Contains( "/action/" ) && SkillCatalog.PlayedBy( target.Timeline ).Select( s => s.Name ).Distinct().Where( n => n != target.Name ).ToList() is { Count: > 0 } sharers )
                result.Notes.Add( $"这些技能用同一个动作，会一起变：{string.Join( "、", sharers.Take( 8 ) )}¦These skills play the same animation and change too: {string.Join( ", ", sharers.Take( 8 ) )}" );
            if( options.Race.Length > 0 && every.Count > 1 && target.Timeline != null && result.Files.ContainsKey( target.Timeline ) )
                result.Notes.Add( "只换了一个种族，但动作的长度各种族共用：别的种族做这个动作时长度也会变¦Only one race was changed, but all races share the length: it changes for the others too" );
            if( target.Loops && options.MoveHips && first.Gap > 0.3f )
                result.Notes.Add( $"这个表情会循环播放，而动作结束时离开头的位置有 {first.Gap:0.0} 米，每次循环会跳回去¦It plays in a loop, but the motion ends {first.Gap:0.0} m from where it began and will jump back each time" );
            if( first.Bones < 12 ) result.Notes.Add( $"动作文件里只有 {first.Bones} 根骨骼对得上，其余部位保持原来的动作¦Only {first.Bones} bones of the file are known; the rest of the body keeps the old movement" );
            return result;
        }

        /// <summary>Writes the files as a mod of their own.</summary>
        public static ModExport.Result Export( Result made, string output, ModExport.Info info, bool overwrite = false ) =>
            ModExport.Export( output, info, made.Files.Select( f => new ModExport.Item( f.Key, f.Value ) ), intoOpenMod: false, overwrite );

        /// <summary>Checks the feet and, when asked, holds the sliding ones; works on the poses themselves.</summary>
        private static (int Slides, int Left, int Under, float Drop) Pin( HavokSkeleton skeleton, BoneTransform[][] poses, bool pin ) {
            if( poses.Length < 2 ) return default;
            List<PoseBalance.Finding> Check( out Matrix4x4[][] world ) {
                var all = world = [.. poses.Select( skeleton.WorldMatrices )];
                return PoseBalance.Check( skeleton, f => all[f], Matrix4x4.Identity, 0, poses.Length - 1 );
            }
            static int Count( List<PoseBalance.Finding> found, PoseBalance.Problem kind ) => found.Count( f => f.Kind == kind );
            var found = Check( out var placed );
            var slides = Count( found, PoseBalance.Problem.Slide );
            if( !pin || slides == 0 ) return (slides, slides, Count( found, PoseBalance.Problem.Through ), 0);
            var plan = FootPlant.Work( skeleton, f => placed[f], Matrix4x4.Identity, poses.Length - 1, found );
            FootPlant.Bake( plan, skeleton, poses );
            found = Check( out _ );
            return (slides, Count( found, PoseBalance.Problem.Slide ), Count( found, PoseBalance.Problem.Through ), plan.Drop);
        }

        // ===== Clips and timelines =====

        private static TmbFile Open( byte[] timeline ) => new( new BinaryReader( new MemoryStream( timeline ) ), false );
        private static IEnumerable<C010> Motions( TmbFile tmb ) => tmb.Actors.SelectMany( a => a.Tracks ).SelectMany( t => t.Entries ).OfType<C010>();

        /// <summary>The clips a timeline plays, first to last.</summary>
        private static List<string> Played( byte[] timeline ) => [.. Motions( Open( timeline ) ).OrderBy( m => m.Time.Value ).Select( SkillReplace.ClipOf ).Distinct()];

        /// <summary>The clip to replace: the body's first one the timeline plays, else the longest.</summary>
        private static int Choose( PapEdit pap, List<string> played ) {
            var body = Enumerable.Range( 0, pap.Clips.Count ).Where( i => !pap.Clips[i].IsFace ).ToList();
            if( body.Count == 0 ) throw new ArgumentException( "这个文件里只有表情动画，没有身体动作 / the file only moves the face" );
            return body.OrderBy( i => pap.Animation( i ).Additive ).ThenBy( i => played.IndexOf( pap.Clips[i].Name ) is >= 0 and var at ? at : int.MaxValue ).ThenByDescending( i => pap.Animation( i ).Duration ).First();
        }

        /// <summary>
        /// Makes a timeline play the clip in its new length, alone: what it played of the same file after it goes. Null when
        /// nothing had to change.
        /// </summary>
        /// <param name="old">The clip's length before, in frames.</param>
        /// <param name="loops">A loop ends with its movement; anything else keeps the time its effects need.</param>
        internal static byte[] Retime( byte[] timeline, string clip, List<string> clips, int old, int length, bool loops ) {
            var tmb = Open( timeline );
            var entry = Motions( tmb ).Where( m => SkillReplace.ClipOf( m ) == clip ).MinBy( m => m.Time.Value );
            if( entry == null ) return null;
            var others = Motions( tmb ).Where( m => m != entry && clips.Contains( SkillReplace.ClipOf( m ) ) ).ToList();
            if( old == length && others.Count == 0 ) return null;
            var end = Math.Max( entry.Time.Value + old, others.Select( m => m.Time.Value + SkillTimeline.Value<int>( m, "Duration" ) ).DefaultIfEmpty( 0 ).Max() );
            foreach( var track in tmb.Actors.SelectMany( a => a.Tracks ) ) foreach( var other in track.Entries.OfType<C010>().Where( others.Contains ).ToList() ) {
                track.Entries.Remove( other );
                tmb.AllEntries.Remove( other );
            }
            SkillTimeline.SetValue( entry, "Duration", length );
            if( ( SkillTimeline.Value<int>( entry, "Flags" ) & ( int )AnimationFlags.Time_Control_Enabled ) != 0 ) {
                SkillTimeline.SetValue( entry, "AnimationStart", 0 );
                SkillTimeline.SetValue( entry, "AnimationEnd", length );
            }
            // What the timeline ran on after the movement, it still does
            var was = SkillTimeline.Value<int>( tmb.HeaderTmdh, "Length" );
            var now = entry.Time.Value + length + Math.Max( 0, was - end );
            SkillTimeline.SetValue( tmb.HeaderTmdh, "Length", loops ? now : Math.Max( now, was ) );
            return tmb.ToBytes();
        }
    }
}
