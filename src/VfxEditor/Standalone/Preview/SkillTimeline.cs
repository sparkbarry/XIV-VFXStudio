using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using VfxEditor.Standalone.Core;
using VfxEditor.TmbFormat;
using VfxEditor.TmbFormat.Entries;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// A skill as the game plays it: the action timeline (chara/action/….tmb) starts animations by clip name, and each
    /// animation's own embedded timeline starts more effects. Flattened into one list of events at 30 frames per second.
    /// </summary>
    public sealed class SkillTimeline {
        public const int FramesPerSecond = 30;

        public sealed record Motion( float Start, float Length, PapClips.Clip Clip, float From, float Speed, HavokSkeleton Tracks, bool OwnRace );
        public sealed record Effect( float Start, float Length, string Path, BindUser Origin, BindUser Goal, BindType Part, short BindPoint, Vector3 Scale, Vector3 Rotation, Vector3 Position, Vector4 Color, string From, int Actor );

        public string Source { get; private init; } = "";
        public readonly List<Motion> Motions = [];
        public readonly List<Effect> Effects = [];
        public readonly List<(float Start, string Path, int Index)> Sounds = [];
        /// <summary>Who performs it, when that is not the preview character.</summary>
        public Creature Actor { get; private set; }
        /// <summary>Facial animations, numbered by the preview character's face skeleton.</summary>
        public readonly List<Motion> Faces = [];
        public sealed record Summon( float Start, float Length, string Model, int State ) { public (float Start, HavokAnimation Animation)? Movement; }
        /// <summary>Weapons that only appear for the skill.</summary>
        public readonly List<Summon> Summons = [];
        private readonly List<(float Start, int State)> SummonPlaces = [];
        private readonly List<(float Start, string Clip)> SummonMoves = [];
        public readonly List<string> Notes = [];
        /// <summary>Where each event of the skill's own timeline is in it (actor, track, entry), so it can be moved there.</summary>
        private readonly Dictionary<object, (int Actor, int Track, int Entry)> Places = new( ReferenceEqualityComparer.Instance );
        private readonly Dictionary<int, (int Actor, int Track, int Entry)> SoundPlaces = [];

        /// <summary>Where an event of the skill's own timeline is in it, or null for events of the animations' timelines.</summary>
        public (int Actor, int Track, int Entry)? PlaceOf( object item ) =>
            item is ValueTuple<float, string, int> sound ? Sounds.IndexOf( sound ) is var i && SoundPlaces.TryGetValue( i, out var heard ) ? heard : null
            : Places.TryGetValue( item, out var place ) ? place : null;

        /// <summary>The event at a place in the skill's own timeline, so a choice survives the skill being read again.</summary>
        public object ItemAt( (int Actor, int Track, int Entry) place ) {
            foreach( var (item, at) in Places ) if( at == place ) return item;
            foreach( var (i, at) in SoundPlaces ) if( at == place ) return Sounds[i];
            return null;
        }

        /// <summary>A field of a timeline entry by name, to be changed with an undoable command; null when it has none of that kind.</summary>
        public static Parsing.ParsedSimpleBase<T> Field<T>( object entry, string field ) {
            for( var type = entry.GetType(); type != null; type = type.BaseType )
                if( type.GetField( field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public )?.GetValue( entry ) is Parsing.ParsedSimpleBase<T> parsed ) return parsed;
            return null;
        }

        public float Length { get; private set; }
        /// <summary>Animation folder of the weapon it is performed with (bt_2kt_emp, …), or null.</summary>
        public string Weapon => WeaponMounts.FolderOf( Key );

        private string Race, Key = "";
        private readonly Dictionary<string, PapClips> Paps = [];
        private Dictionary<string, (PapClips.Clip Clip, string Race)> ModClips;

        /// <summary>Action timelines worth offering: the open mod's, or the game's matching a search.</summary>
        public static bool IsSkill( string path ) => path.StartsWith( "chara/action/", StringComparison.OrdinalIgnoreCase ) && path.EndsWith( ".tmb", StringComparison.OrdinalIgnoreCase );

        public static SkillTimeline Load( string tmbPath, string race ) {
            var data = Editing?.Invoke( tmbPath ) ?? FormatRegistry.ReadBytes( tmbPath, out _ );
            var tmb = new TmbFile( new BinaryReader( new MemoryStream( data ) ), false );
            var key = tmbPath.Replace( '\\', '/' );
            var at = key.IndexOf( "chara/action/", StringComparison.OrdinalIgnoreCase );
            var skill = new SkillTimeline { Source = tmbPath, Race = race, Key = at < 0 ? Path.GetFileNameWithoutExtension( key ) : key[( at + 13 )..^4].ToLowerInvariant() };
            skill.Add( tmb, 0, 0, float.MaxValue, 1, "tmb", 0 );
            try { skill.FindStance(); }
            catch( Exception e ) { skill.Notes.Add( "idle: " + e.Message ); }
            skill.Arrange();
            skill.Length = Math.Max( Value<int>( tmb.HeaderTmdh, "Length", 0 ),
                skill.Motions.Select( m => m.Start + m.Length ).Concat( skill.Effects.Select( e => e.Start + e.Length ) ).DefaultIfEmpty( 0 ).Max() );
            return skill;
        }

        /// <summary>Nothing happening for a while: the character stands, to be posed.</summary>
        public static SkillTimeline Still( string source, float frames, Creature actor = null ) => new() { Source = source, Key = "", Length = frames, Actor = actor };

        /// <summary>One animation out of a .pap, with the timeline embedded for it.</summary>
        /// <param name="path">Its game path, where it has one, so that it can be opened and written into.</param>
        public static SkillTimeline OfClip( byte[] pap, int index, string race, string source, string path = null ) {
            var clips = new PapClips( pap, source );
            var clip = clips.Clips[index];
            var frames = clip.Animation.Duration * FramesPerSecond;
            var skill = new SkillTimeline { Source = source, Race = race, Key = "" };
            if( path != null ) skill.Paps[path] = clips;
            var from = Creature.CodeOf( pap );
            if( !Creature.IsHuman( from ) ) {
                skill.Actor = Creature.Load( from );
                race = from;
            }
            skill.Motions.Add( new Motion( 0, frames, clip, 0, 1, CharacterSetup.TracksOf( from, clip.Animation ), from == race ) );
            skill.Add( clip.Timeline, 0, 0, float.MaxValue, 1, clip.Name, 1 );
            skill.Arrange();
            skill.Length = skill.Effects.Select( e => e.Start + e.Length ).Append( frames ).Max();
            return skill;
        }

        /// <summary>Upstream keeps entry fields private for its editor.</summary>
        public static T Value<T>( object entry, string field, T fallback = default ) {
            for( var type = entry.GetType(); type != null; type = type.BaseType ) {
                var parsed = type.GetField( field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public )?.GetValue( entry );
                if( parsed == null ) continue;
                var value = ( parsed.GetType().GetProperty( "Value" )?.GetValue( parsed ) ) ?? parsed.GetType().GetField( "Value" )?.GetValue( parsed );
                return value is T t ? t : value is IConvertible && typeof( T ).IsPrimitive ? ( T )Convert.ChangeType( value, typeof( T ) ) : fallback;
            }
            return fallback;
        }

        public static void SetValue( object entry, string field, int value ) {
            for( var type = entry.GetType(); type != null; type = type.BaseType ) {
                var parsed = type.GetField( field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public )?.GetValue( entry );
                if( parsed == null ) continue;
                parsed.GetType().GetField( "Value" )!.SetValue( parsed, value );
                return;
            }
            throw new ArgumentException( field );
        }

        /// <summary>Adds a timeline's events: frames [from, to) of it, starting at a skill frame and running at a speed.</summary>
        private void Add( TmbFile tmb, float start, float from, float to, float speed, string source, int depth ) {
            for( var a = 0; a < tmb.Actors.Count; a++ ) for( var t = 0; t < tmb.Actors[a].Tracks.Count; t++ ) for( var e = 0; e < tmb.Actors[a].Tracks[t].Entries.Count; e++ ) {
                    var entry = tmb.Actors[a].Tracks[t].Entries[e];
                    float time = Value<short>( entry, "Time" );
                    if( time < from || time >= to ) continue;
                    var at = start + ( time - from ) / speed;
                    var (motions, effects, sounds, summons, faces) = (Motions.Count, Effects.Count, Sounds.Count, Summons.Count, Faces.Count);
                    switch( entry ) {
                        case C010: AddMotion( entry, at, depth ); break;
                        case C012:
                            Effects.Add( new Effect( at, Math.Max( 1, Value<int>( entry, "Duration", 30 ) ), Value<string>( entry, "Path", "" ).TrimEnd( ( char )0 ),
                                Value<BindUser>( entry, "BindOrigin1" ), Value<BindUser>( entry, "BindOrigin2" ), Value<BindType>( entry, "BindType1" ), Value<short>( entry, "BindId1" ),
                                Value( entry, "Scale", Vector3.One ), Value<Vector3>( entry, "Rotation" ), Value<Vector3>( entry, "Position" ), Value( entry, "RGBA", Vector4.One ), source, a ) );
                            break;
                        case C043:
                            int weapon = Value<short>( entry, "WeaponId" ) & 0xffff, body = Value<short>( entry, "BodyId" );
                            if( weapon > 0 ) Summons.Add( new( at, Math.Max( 1, Value<int>( entry, "Duration", 30 ) / speed ), $"chara/weapon/w{weapon:0000}/obj/body/b{body:0000}/model/w{weapon:0000}b{body:0000}.mdl", 0 ) );
                            break;
                        case C174 when Value<ObjectControl>( entry, "ObjectControl" ) >= ObjectControl.Summon_or_Lemure_0:
                            SummonPlaces.Add( (at, Value<ObjectControlPosition>( entry, "ObjectPosition" ) switch { ObjectControlPosition.Drawn_State0 => 0, ObjectControlPosition.Stowed_State1 => 1, var p => ( int )p }) );
                            break;
                        case C031 when Value<ObjectControl>( entry, "TargetType" ) >= ObjectControl.Summon_or_Lemure_0:
                            if( Dalamud.DataManager?.GetExcelSheet<Lumina.Excel.Sheets.WeaponTimeline>().GetRowOrDefault( Value<ushort>( entry, "Animation" ) ) is { } row && Read( $"chara/action/{row.File}.tmb" ) is { } moves )
                                foreach( var move in new TmbFile( new BinaryReader( new MemoryStream( moves ) ), false ).AllEntries.OfType<C010>() ) SummonMoves.Add( (at, Value<string>( move, "Path", "" ).TrimEnd( ( char )0 )) );
                            break;
                        case C063:
                            Sounds.Add( (at, Value<string>( entry, "Path", "" ).TrimEnd( ( char )0 ), Value<int>( entry, "SoundIndex" )) );
                            break;
                        case C173:
                            Effects.Add( new Effect( at, 30, Value<string>( entry, "Path", "" ).TrimEnd( ( char )0 ),
                                Value<BindUser>( entry, "BindOrigin1" ), BindUser.Default, Value<BindType>( entry, "BindType1" ), Value<short>( entry, "BindId1" ),
                                Vector3.One, Vector3.Zero, Vector3.Zero, Vector4.One, source, a ) );
                            break;
                    }
                    if( depth > 0 ) continue;
                    var place = (a, t, e);
                    if( Motions.Count > motions ) Places.TryAdd( Motions[^1], place );
                    if( Effects.Count > effects ) Places.TryAdd( Effects[^1], place );
                    if( Sounds.Count > sounds ) SoundPlaces[Sounds.Count - 1] = place;
                    if( Summons.Count > summons ) Places.TryAdd( Summons[^1], place );
                    if( Faces.Count > faces ) Places.TryAdd( Faces[^1], place );
            }
        }

        private void AddMotion( TmbEntry entry, float at, int depth ) {
            var name = Value<string>( entry, "Path", "" ).TrimEnd( ( char )0 );
            if( name.StartsWith( "cfx" ) ) AddFace( name, at, Value<int>( entry, "Duration", 50 ) );
            if( name.StartsWith( "cfx" ) || depth > 0 ) return;
            if( FindClip( name ) is not { } found ) { Notes.Add( $"动作未找到 animation not found: {name}" ); return; }
            var frames = found.Clip.Animation.Duration * FramesPerSecond;
            float from = 0, speed = 1, length = frames;
            if( ( Value<AnimationFlags>( entry, "Flags" ) & AnimationFlags.Time_Control_Enabled ) != 0 ) {
                // Plays a stretch of the animation over the entry's duration.
                var end = Value<float>( entry, "AnimationEnd" );
                from = Value<float>( entry, "AnimationStart" );
                length = Math.Max( 1, Value<int>( entry, "Duration", 50 ) );
                if( end > from ) speed = ( end - from ) / length;
            }
            Motions.Add( new Motion( at, length, found.Clip, from, speed, CharacterSetup.TracksOf( found.Race, found.Clip.Animation ), found.Race == Race ) );
            Add( found.Clip.Timeline, at, from, from + length * speed, speed, name, depth + 1 );
        }

        private void AddFace( string name, float at, float length ) {
            var skeleton = CharacterSetup.FaceSkeleton;
            if( skeleton == null || Path.GetFileNameWithoutExtension( skeleton.Source ) is not { Length: >= 14 } file ) return;
            string face = file[^5..], race = file.Substring( 4, 5 ); // skl_c0101f0002
            foreach( var pack in new[] { "resident/face", $"nonresident/{name[( name.IndexOf( '_' ) + 1 )..]}" } ) {
                if( Pap( $"chara/human/{race}/animation/{face}/{pack}.pap" )?.Clips.FirstOrDefault( c => c.Name == name ) is not { } clip ) continue;
                Faces.Add( new Motion( at, length, clip, 0, 1, skeleton, true ) );
                return;
            }
        }

        /// <summary>Gives each summoned weapon its place and movement, which are events of their own.</summary>
        private void Arrange() {
            for( var i = 0; i < Summons.Count; i++ ) {
                var s = Summons[i];
                bool During( float at ) => at >= s.Start - 8 && at < s.Start + s.Length;
                if( SummonPlaces.Any( p => During( p.Start ) ) ) s = s with { State = SummonPlaces.First( p => During( p.Start ) ).State };
                if( SummonMoves.FirstOrDefault( m => During( m.Start ) ) is { Clip: not null } move && Pap( $"{s.Model[..18]}/animation/a0001/wp_common/resident/weapon.pap" )?.Clips.FirstOrDefault( c => c.Name == move.Clip ) is { } clip )
                    s.Movement = (Math.Max( move.Start, s.Start ), clip.Animation);
                if( !ReferenceEquals( s, Summons[i] ) && Places.Remove( Summons[i], out var place ) ) Places[s] = place;
                Summons[i] = s;
            }
        }

        // ===== Animations =====

        /// <summary>Animation folders of the weapon the skill belongs to: named in its key (ws/bt_2kt_emp/…) or implied (ability/2kt_samrai/…).</summary>
        private IEnumerable<string> WeaponFolders() {
            if( WeaponMounts.FolderOf( Key ) is { } folder ) yield return folder;
        }

        /// <summary>The stance the skill starts from and returns to: the weapon's battle idle.</summary>
        public Motion Stance { get; private set; }

        private void FindStance() {
            foreach( var folder in WeaponFolders() ) foreach( var race in CharacterSetup.Ancestry( Race ) ) {
                var clip = Pap( $"chara/human/{race}/animation/a0001/{folder}/resident/idle.pap" )?.Clips.FirstOrDefault( c => !c.IsFace && c.Name == "cbbm_id0" );
                if( clip == null ) continue;
                Stance = new Motion( 0, clip.Animation.Duration * FramesPerSecond, clip, 0, 1, CharacterSetup.LoadSkeleton( race, vanilla: true ), race == Race );
                return;
            }
        }

        /// <summary>A .pap open in the editor, by game path, so that a skill shows its edits.</summary>
        public static Func<string, byte[]> Editing;

        private static byte[] Read( string path ) => Editing?.Invoke( path ) ?? ( EffectMod.Resolve( path ) is { } file ? File.ReadAllBytes( file )
            : Dalamud.GameFileExists( path ) ? Dalamud.DataManager.GetFile( path ).Data : null );

        /// <summary>The .pap a motion of this skill comes from.</summary>
        public string PapOf( Motion motion ) => Paps.FirstOrDefault( p => p.Value?.Clips.Contains( motion.Clip ) == true ).Key;

        private PapClips Pap( string path ) {
            if( Paps.TryGetValue( path, out var pap ) ) return pap;
            try { pap = Read( path ) is { } data ? new PapClips( data, path ) : null; }
            catch( Exception e ) { Notes.Add( $"{Path.GetFileName( path )}: {e.Message}" ); }
            return Paps[path] = pap;
        }

        /// <summary>
        /// A body clip by name: from the skill's own .pap (shared or weapon-specific folder) or another one in the open mod,
        /// for this race or the nearest one it borrows animations from.
        /// </summary>
        private (PapClips.Clip Clip, string Race)? FindClip( string name ) {
            var races = CharacterSetup.Ancestry( Race ).ToList();
            var folders = WeaponFolders().Append( "bt_common" ).ToList();
            foreach( var pack in new[] { Key, "resident/sub", "resident/action" } ) foreach( var race in races ) foreach( var folder in folders ) {
                var clip = Pap( $"chara/human/{race}/animation/a0001/{folder}/{pack}.pap" )?.Clips.FirstOrDefault( c => c.Name == name && !c.IsFace );
                if( clip != null ) return (clip, race);
            }
            if( ModClips == null ) {
                ModClips = [];
                foreach( var entry in EffectMod.Files( "pap" ).OrderByDescending( e => e.Default ) ) {
                    var race = races.FirstOrDefault( r => entry.GamePath.Contains( $"/{r}/" ) );
                    if( race == null ) continue;
                    try {
                        foreach( var clip in new PapClips( File.ReadAllBytes( EffectMod.Extract( entry ) ), entry.GamePath ).Clips.Where( c => !c.IsFace ) )
                            if( !ModClips.TryGetValue( clip.Name, out var other ) || races.IndexOf( race ) < races.IndexOf( other.Race ) ) ModClips[clip.Name] = (clip, race);
                    }
                    catch( Exception e ) { Notes.Add( $"{Path.GetFileName( entry.GamePath )}: {e.Message}" ); }
                }
            }
            return ModClips.TryGetValue( name, out var found ) ? found : null;
        }
    }
}
