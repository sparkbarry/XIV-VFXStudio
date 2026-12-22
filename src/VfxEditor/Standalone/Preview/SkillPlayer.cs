using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.TmbFormat.Entries;

namespace VfxEditor.Standalone.Preview {
    /// <summary>Plays a whole skill on the preview character: its animations, and every effect at its moment.</summary>
    public sealed class SkillPlayer {
        private const float BlendFrames = 5;

        public readonly SkillTimeline Skill;
        public readonly PreviewScene Scene;
        public readonly List<AvfxRuntime> Effects = [];
        /// <summary>Frames played so far (30 per second).</summary>
        public float Time { get; private set; }
        /// <summary>Optional user-defined playback upper limit (in frames). Null uses Skill.Length.</summary>
        public int? CustomLength { get; set; }
        public bool Finished => CustomLength is { } cap
            ? Time >= cap
            : Time >= Skill.Length + 90 || Time >= Skill.Length && Effects.All( e => e.Particles.Count == 0 );

        /// <summary>Lets an editor supply the file it has open for an effect path, so edits show while the skill plays.</summary>
        public Func<string, AvfxFile> OpenFile;

        private readonly Dictionary<string, AvfxFile> Files = [];
        private readonly List<SkillTimeline.Effect> Order;
        private readonly List<(float Start, string Path, int Index)> Sounds;
        /// <summary>Called with every sound the skill or its effects start.</summary>
        public Action<string, int> Heard;
        private int Next, NextSound;
        public PhysicsSway Sway { get; private set; }
        /// <summary>Starts over without a break, so that hair keeps moving.</summary>
        public bool Endless;
        /// <summary>How much the body is swung about, to see physics at work.</summary>
        public float Shake;
        private float Swung;
        private readonly Dictionary<AvfxRuntime, float> Ends = [];
        private readonly List<(SkillTimeline.Summon Event, WeaponMount Mount)> Summoned = [];

        public SkillPlayer( SkillTimeline skill, float targetDistance = 6 ) {
            Skill = skill;
            CharacterSetup.HoldWeapon( skill.Weapon );
            Scene = new PreviewScene { TargetDistance = targetDistance };
            Dress();
            Order = [.. skill.Effects.OrderBy( e => e.Start )];
            Sounds = [.. skill.Sounds.OrderBy( s => s.Start )];
            foreach( var summon in skill.Summons ) {
                try { Summoned.Add( (summon, WeaponMounts.Mount( MdlGeometry.FromBytes( FormatRegistry.ReadBytes( summon.Model, out _ ), summon.Model ), summon.Model, CharacterSetup.Current.Race, false, summon.State )) ); }
                catch( Exception e ) { skill.Notes.Add( $"{System.IO.Path.GetFileName( summon.Model )}: {e.Message}" ); }
            }
            // Parse every effect up front, so playback does not stop for files.
            foreach( var path in Order.Select( e => e.Path ).Distinct() ) Load( path );
            Settle();
        }

        private void Dress() {
            Scene.Refresh();
            if( Skill.Actor is not { } actor || Scene.Caster.Model == actor.Model ) return;
            Scene.Caster.SetModel( actor.Model, actor.Skeleton, actor.Skeleton.WorldMatrices() );
            if( Dalamud.GameFileExists( actor.EidPath ) ) Scene.Caster.BindPoints = ActorRig.LoadBindPoints( actor.EidPath );
        }

        public void Reset() {
            Time = 0;
            Next = NextSound = 0;
            Effects.Clear();
            Ends.Clear();
            Settle();
        }

        /// <summary>Hair and clothes hang still before the skill starts.</summary>
        private void Settle() {
            Sway = Scene.Caster.Skeleton == null ? null : new PhysicsSway( Scene.Caster.Skeleton );
            if( Sway != null && PhysicsSway.Enabled ) for( var i = 0; i < 60; i++ ) Pose( 0, true );
            Pose( 0 );
        }

        /// <summary>Advances one frame.</summary>
        public void Step() {
            Dress();
            Pose( Time, true );
            for( ; Next < Order.Count && Order[Next].Start <= Time; Next++ ) Start( Order[Next] );
            for( ; NextSound < Sounds.Count && Sounds[NextSound].Start <= Time; NextSound++ ) Heard?.Invoke( Sounds[NextSound].Path, Sounds[NextSound].Index );
            // An effect that would go on forever is told to stop when its event ends.
            foreach( var (effect, end) in Ends.ToList() ) if( Time >= end && Ends.Remove( effect ) && effect.Endless ) effect.Fire( 0 );
            foreach( var effect in Effects ) effect.Step();
            Effects.RemoveAll( e => e.Finished );
            Time += 1;
            var limit = CustomLength is { } cap ? ( float )cap : Skill.Length;
            if( Endless && limit > 0 && Time >= limit ) Time -= limit;
        }

        private void Start( SkillTimeline.Effect e ) {
            var file = OpenFile?.Invoke( e.Path ) ?? Load( e.Path );
            if( file == null ) return;
            ActorRig Actor( BindUser user, ActorRig fallback ) => user switch { BindUser.Caster => Scene.Caster, BindUser.Target => Scene.Target, _ => fallback };
            var origin = Actor( e.Origin, Scene.Caster );
            if( e.Part is BindType.Weapon or BindType.Offhand ) origin = origin.Weapon( e.Part == BindType.Offhand );
            var scene = new PreviewScene( origin, Actor( e.Goal, Scene.Target ), e.Scale.X, e.Rotation, e.Position );
            var started = new AvfxRuntime( file, 1234 + Next, scene ) { Tint = e.Color, Heard = ( path, index ) => Heard?.Invoke( path, index ) };
            Effects.Add( started );
            Ends[started] = e.Start + e.Length;
        }

        private AvfxFile Load( string path ) {
            if( Files.TryGetValue( path, out var file ) ) return file;
            try { file = FormatRegistry.Parse( FormatRegistry.ReadBytes( path, out _ ), path, verify: false ) as AvfxFile; }
            catch( Exception e ) { Skill.Notes.Add( $"{path}: {e.Message}" ); }
            return Files[path] = file;
        }

        /// <summary>Poses the caster for a moment of the skill, easing between its stance and the animations.</summary>
        /// <param name="still">Paused: the physics carries on (to be pulled at and to settle) while the body and its swing hold still.</param>
        public void Pose( float time, bool advance = false, bool still = false ) {
            if( Skill.Actor != null ) Dress();
            var skeleton = Scene.Caster.Skeleton;
            if( skeleton == null ) return;
            var pose = Animated( skeleton, time );
            if( Shake > 0 && pose.Length > 0 ) {
                if( advance && !still ) Swung += MathF.Tau / 45; // once in a second and a half
                pose[0].Translation += new Vector3( MathF.Sin( Swung ) * 0.3f * Shake, 0, 0 );
                pose[0].Rotation = Quaternion.Normalize( Quaternion.CreateFromAxisAngle( Vector3.UnitY, MathF.Sin( Swung + 1 ) * Shake ) * pose[0].Rotation );
            }
            PoseLayer.Apply( pose, skeleton, time ); // posed by hand
            Finish( skeleton, pose, time, advance );
        }

        /// <summary>
        /// Bakes the hair, skirt and tail sway between two frames into a new animation layer on top: the physics run from a
        /// settled start, each frame's sway keyed as a turn of its bone, then the keys the curves do not need taken out. The
        /// live sway is switched off after, as the layer now holds it (mute the layer and switch it on again to go back).
        /// </summary>
        /// <param name="only">Only these bones; the others go on swaying live, and so do these again when the layer is muted or removed.</param>
        /// <returns>Frames run, bones keyed and keys kept; null when nothing that was asked for sways.</returns>
        public (int Frames, int Bones, int Keys)? BakeSway( int from, int to, string layerName, float tolerance = 0.3f, IReadOnlyCollection<string> only = null ) {
            var skeleton = Scene.Caster.Skeleton;
            if( skeleton == null || Sway == null || Sway.Chains == 0 || to <= from ) return null;
            var turns = new Dictionary<int, List<(int Frame, Quaternion Turn)>>();
            // What a playing layer holds already would sway twice
            var held = PoseLayer.Swaying;
            var asked = only?.ToHashSet();
            Sway.Reset();
            BoneTransform[] Before( int frame ) {
                var pose = Animated( skeleton, frame );
                PoseLayer.Apply( pose, skeleton, frame );
                return pose;
            }
            // Settled first, as when a skill starts
            var first = Before( from );
            if( PoseWind.Enabled ) PhysicsSway.Wind = PoseWind.Sample( from / 30f );
            for( var i = 0; i < 60; i++ ) Sway.Advance( ( BoneTransform[] )first.Clone() );
            for( var frame = from; frame <= to; frame++ ) {
                var pose = Before( frame );
                if( PoseWind.Enabled ) PhysicsSway.Wind = PoseWind.Sample( frame / 30f );
                Sway.Advance( pose );
                foreach( var (bone, sway) in Sway.Turns ) {
                    if( held.Contains( skeleton.Names[bone] ) || asked?.Contains( skeleton.Names[bone] ) == false ) continue;
                    // The layer's turn goes before the bone's (turn * rotation); the sway after it (rotation * sway)
                    var rotation = pose[bone].Rotation;
                    var turn = Quaternion.Normalize( rotation * sway * Quaternion.Inverse( rotation ) );
                    if( !turns.TryGetValue( bone, out var list ) ) turns[bone] = list = [];
                    list.Add( (frame, turn) );
                }
            }
            if( turns.Count == 0 ) { Sway.Reset(); return null; }
            PoseLayer.Choose( PoseLayer.Layers.Count - 1 );
            PoseLayer.AddLayer( layerName );
            var names = new List<string>();
            foreach( var (bone, list) in turns ) {
                var name = skeleton.Names[bone];
                names.Add( name );
                // Frames before the bone first swayed hold still
                if( list[0].Frame > from ) PoseLayer.Set( name, from, Vector3.Zero, Vector3.Zero, true, channels: PoseLayer.TurnKey );
                foreach( var (frame, turn) in list ) PoseLayer.Set( name, frame, PoseLayer.Degrees( turn ), Vector3.Zero, true, channels: PoseLayer.TurnKey );
            }
            PoseLayer.Reduce( names, tolerance );
            if( asked == null ) PhysicsSway.Enabled = false;
            else PoseLayer.Layers[PoseLayer.Active].Sways = [.. names];
            Sway.Reset();
            return (to - from + 1, names.Count, names.Sum( n => PoseLayer.Bones.TryGetValue( n, out var k ) ? k.Count : 0 ));
        }

        /// <summary>Bakes enabled rigid-body chains (with live wind) between two frames into a new PoseLayer.</summary>
        public (int Frames, int Bones, int Keys)? BakeRigidBodies( int from, int to, string layerName, float tolerance = 0.3f ) {
            var skeleton = Scene.Caster.Skeleton;
            if( skeleton == null ) return null;
            return PoseRigidBody.BakeToLayer( skeleton, frame => {
                var pose = Animated( skeleton, frame );
                PoseLayer.Apply( pose, skeleton, frame );
                return pose;
            }, from, to, layerName, tolerance );
        }

        /// <summary>
        /// The caster's pose at a moment, worked out without moving anything (no physics, no shake): for onion skins and
        /// motion paths. Null without a skeleton.
        /// </summary>
        public System.Numerics.Matrix4x4[] PoseAt( float time ) {
            var skeleton = Scene.Caster.Skeleton;
            if( skeleton == null ) return null;
            var pose = Animated( skeleton, time );
            PoseLayer.Apply( pose, skeleton, time );
            return skeleton.WorldMatrices( pose );
        }

        /// <summary>The stance and the animations of the skill at a moment, eased into each other.</summary>
        private BoneTransform[] Animated( HavokSkeleton skeleton, float time ) {
            var pose = Local( skeleton, Skill.Stance, Skill.Stance == null ? 0 : time % Skill.Stance.Length );
            foreach( var motion in Skill.Motions.OrderBy( m => m.Start ) ) {
                var age = time - motion.Start;
                if( age < 0 || age > motion.Length + BlendFrames ) continue;
                var next = Local( skeleton, motion, Math.Min( age, motion.Length ), pose );
                var weight = Math.Clamp( Math.Min( motion.Start == 0 ? 1 : ( age + 1 ) / BlendFrames, 1 - ( age - motion.Length ) / BlendFrames ), 0, 1 );
                for( var i = 0; i < pose.Length; i++ ) pose[i] = BoneTransform.Blend( pose[i], next[i], weight );
            }
            foreach( var face in Skill.Faces.OrderBy( m => m.Start ) ) {
                var age = time - face.Start;
                if( age < 0 || age > face.Length + BlendFrames ) continue;
                var next = ( BoneTransform[] )pose.Clone();
                CharacterSetup.ApplyAnimation( next, skeleton, face.Clip.Animation, Math.Min( age, face.Length ) / SkillTimeline.FramesPerSecond, face.Tracks, true );
                var weight = Math.Clamp( Math.Min( ( age + 1 ) / BlendFrames, 1 - ( age - face.Length ) / BlendFrames ), 0, 1 );
                for( var i = 0; i < pose.Length; i++ ) pose[i] = BoneTransform.Blend( pose[i], next[i], weight );
            }
            return pose;
        }

        private void Finish( HavokSkeleton skeleton, BoneTransform[] pose, float time, bool advance ) {
            var timeSec = time / SkillTimeline.FramesPerSecond;
            if( PoseWind.Enabled ) PhysicsSway.Wind = PoseWind.Sample( timeSec );
            else PhysicsSway.Wind = PhysicsSway.Steady;

            if( Sway != null && !ReferenceEquals( Sway.Skeleton, skeleton ) ) {
                Sway = new PhysicsSway( skeleton );
                PoseRigidBody.Reset();
            }
            if( PhysicsSway.Enabled && Sway != null ) {
                if( advance ) Sway.Advance( pose );
                Sway.Apply( pose );
            }
            if( PoseRigidBody.Enabled && PoseRigidBody.Bodies.Count > 0 ) {
                if( advance ) PoseRigidBody.Advance( pose, skeleton, timeSec );
                PoseRigidBody.Apply( pose );
            }
            var bones = skeleton.WorldMatrices( pose );
            Scene.Caster.SetPose( bones );
            Scene.Props.Clear();
            foreach( var (summon, mount) in Summoned ) {
                if( time < summon.Start || time >= summon.Start + summon.Length ) continue;
                if( summon.Movement is { } move && mount.Skeleton != null ) {
                    var local = ( BoneTransform[] )mount.Skeleton.ReferencePose.Clone();
                    CharacterSetup.ApplyAnimation( local, mount.Skeleton, move.Animation, Math.Max( 0, time - move.Start ) / SkillTimeline.FramesPerSecond, mount.Skeleton, true );
                    mount.Pose = mount.Skeleton.WorldMatrices( local );
                }
                var hand = skeleton.IndexOf( mount.Bone );
                Scene.Props.Add( (mount.Model, [.. mount.Rig( 0 ).Select( r => r.Item1 * ( hand < 0 ? Matrix4x4.Identity : bones[hand] ) )]) );
            }
        }

        private BoneTransform[] Local( HavokSkeleton skeleton, SkillTimeline.Motion motion, float frame, BoneTransform[] under = null ) {
            var local = ( BoneTransform[] )( motion == null ? Skill.Actor == null && PreviewScene.ActorIdle != null ? PreviewScene.ActorIdle : skeleton.ReferencePose : motion.Clip.Animation.Additive && under != null ? under : skeleton.ReferencePose ).Clone();
            if( motion != null ) CharacterSetup.ApplyAnimation( local, skeleton, motion.Clip.Animation, ( motion.From + frame * motion.Speed ) / SkillTimeline.FramesPerSecond, motion.Tracks, motion.OwnRace );
            return local;
        }
    }
}
