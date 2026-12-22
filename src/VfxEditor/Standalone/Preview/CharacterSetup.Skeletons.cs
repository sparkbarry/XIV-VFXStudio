using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;

namespace VfxEditor.Standalone.Preview {
    /// <summary>
    /// Whose bones the character has: the game's for the race, a skeleton mod's (IVCS), or a local .sklb. Only the preview
    /// and the posing change; the files being edited stay as they are, and so do the keys made on bones it has not.
    /// </summary>
    public sealed partial class CharacterSetup {
        /// <summary>The game's own skeleton although a mod underneath brings another.</summary>
        public bool PlainSkeleton;
        /// <summary>Which of <see cref="BaseMods"/> gives the skeleton; "" for the first that has one.</summary>
        public string SkeletonMod = "";
        /// <summary>A local .sklb in place of the race's skeleton, or "".</summary>
        public string SkeletonFile = "";
        /// <summary>The race <see cref="SkeletonFile"/> is for: another race has its own bones, and going back brings the file back.</summary>
        public string SkeletonFileRace = "";
        /// <summary>The .sklb files used before, newest first.</summary>
        public List<string> SkeletonFiles = [];

        [JsonIgnore] public bool UsesSkeletonFile => SkeletonFile.Length > 0 && Race.Equals( SkeletonFileRace, StringComparison.OrdinalIgnoreCase );

        private static readonly Regex BasePath = new( @"^chara/human/(c\d{4})/skeleton/base/b0001/skl_c\d{4}b0001\.sklb$", RegexOptions.IgnoreCase );
        private static readonly Regex BaseName = new( @"(c\d{4})b0001", RegexOptions.IgnoreCase );

        /// <summary>The people's skeletons each of the base mods brings, by race, in the mods' order.</summary>
        private static readonly List<(string Mod, Dictionary<string, byte[]> Races)> Brought = [];

        /// <summary>Another value whenever the character got other bones.</summary>
        [JsonIgnore] public string SkeletonKey => string.Join( "|", Race, PlainSkeleton, SkeletonMod, UsesSkeletonFile ? SkeletonFile : "", string.Join( "|", BaseMods ) );

        private static void Bring( string mod, ModPackage.Entry entry, byte[] data ) {
            if( !BasePath.IsMatch( entry.GamePath ) ) return;
            var races = Brought.FirstOrDefault( b => b.Mod == mod ).Races;
            if( races == null ) Brought.Add( (mod, races = new( StringComparer.OrdinalIgnoreCase )) );
            races.TryAdd( BasePath.Match( entry.GamePath ).Groups[1].Value, data );
        }

        /// <summary>The mods underneath that bring a skeleton. Bones: how many this race gets that the game's has not; null when the mod has none for it.</summary>
        public static List<(string Mod, int? Bones)> SkeletonMods( string race ) => [.. Brought.Select( b => (b.Mod, Extra( b.Races, race )) )];

        private static int? Extra( Dictionary<string, byte[]> races, string race ) {
            if( !races.TryGetValue( race, out var data ) ) return null;
            try { return Beyond( HavokSkeleton.FromSklb( data ), LoadSkeleton( race, vanilla: true ) ).Count; }
            catch( Exception e ) {
                Dalamud.Error( e, "Skeleton of a mod" );
                return null;
            }
        }

        /// <summary>Bones the first skeleton has and the second has not.</summary>
        public static HashSet<string> Beyond( HavokSkeleton skeleton, HavokSkeleton game ) => [.. skeleton.Names.Where( n => game == null || game.IndexOf( n ) < 0 )];

        /// <summary>The mod whose skeleton the character has; null for the game's or a local file.</summary>
        [JsonIgnore] public string UsedSkeletonMod => UsesSkeletonFile || PlainSkeleton ? null : Chosen()?.Mod;

        private (string Mod, Dictionary<string, byte[]> Races)? Chosen() {
            foreach( var brought in Brought ) if( brought.Mod == SkeletonMod ) return brought;
            return Brought.Count > 0 ? Brought[0] : null;
        }

        /// <summary>The skeleton chosen in place of the game's for a race; null when it is the game's.</summary>
        private static HavokSkeleton OwnSkeleton( string race ) {
            if( Current is not { } setup ) return null;
            if( setup.UsesSkeletonFile && race.Equals( setup.Race, StringComparison.OrdinalIgnoreCase ) ) return Try( () => ReadSkeleton( setup.SkeletonFile ) );
            if( setup.UsedSkeletonMod == null || setup.Chosen() is not { } chosen ) return null;
            return chosen.Races.TryGetValue( race, out var data ) ? Try( () => HavokSkeleton.FromSklb( data, $"chara/human/{race}/skeleton/base/b0001/skl_{race}b0001.sklb (mod)" ) ) : null;
        }

        /// <summary>Why the chosen skeleton is not used and the game's is; null when all is well.</summary>
        public static string SkeletonProblem { get; private set; }

        private static HavokSkeleton Try( Func<HavokSkeleton> read ) {
            try {
                var skeleton = read();
                SkeletonProblem = null;
                return skeleton;
            }
            catch( Exception e ) {
                SkeletonProblem = e.Message;
                return null;
            }
        }

        /// <summary>A person's whole skeleton out of a local file.</summary>
        public static HavokSkeleton ReadSkeleton( string file ) {
            var skeleton = HavokSkeleton.FromSklb( File.ReadAllBytes( file ), file );
            return BoneLayout.IsPerson( skeleton ) ? skeleton
                : throw new InvalidDataException( "这不是人形的整套骨架（可能是脸、头发、装备的部件骨架，或者怪物的）¦This is not a person's whole skeleton (perhaps a part's: face, hair, gear, or a monster's)" );
        }

        // ===== Choosing =====

        /// <summary>The game's own bones.</summary>
        public void UseGameSkeleton() => (PlainSkeleton, SkeletonFile) = (true, "");

        /// <summary>The bones a mod brings; it joins the ones underneath when it is not there yet.</summary>
        public void UseSkeletonMod( string mod ) {
            if( !BaseMods.Contains( mod ) ) {
                using( var opened = ModPackage.Open( mod ) )
                    if( !opened.Entries.Any( e => e.Default && BasePath.IsMatch( e.GamePath ) ) ) throw new InvalidDataException( "这个模组里没有人形骨架（或者骨架在默认不选的选项里）¦The mod has no person's skeleton (or only in an option that is off by default)" );
                BaseMods.Add( mod );
            }
            (PlainSkeleton, SkeletonMod, SkeletonFile) = (false, mod, "");
        }

        /// <summary>A local .sklb. Named like the game's, it says which race it is for, and the character becomes that one.</summary>
        public void UseSkeletonFile( string file ) {
            ReadSkeleton( file );
            if( BaseName.Match( Path.GetFileName( file ) ) is { Success: true } named ) Race = named.Groups[1].Value.ToLowerInvariant();
            (SkeletonFile, SkeletonFileRace) = (file, Race);
            SkeletonFiles.RemoveAll( f => f.Equals( file, StringComparison.OrdinalIgnoreCase ) );
            SkeletonFiles.Insert( 0, file );
            if( SkeletonFiles.Count > 6 ) SkeletonFiles.RemoveRange( 6, SkeletonFiles.Count - 6 );
        }

        // ===== What an animation counts =====

        /// <summary>
        /// The skeleton an animation of a race numbers its bones by: the game's, unless it moves bones past the game's last
        /// and a skeleton mod has them.
        /// </summary>
        public static HavokSkeleton TracksOf( string race, HavokAnimation animation ) {
            var game = LoadSkeleton( race, vanilla: true );
            return game != null && animation.Bones.Any( b => b >= game.Count ) && LoadSkeleton( race ) is { } modded && animation.Bones.All( b => b < modded.Count ) ? modded : game;
        }
    }
}
