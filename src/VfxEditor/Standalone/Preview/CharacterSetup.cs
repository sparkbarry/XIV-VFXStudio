using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Standalone.Preview {
    public enum EquipSlot { Head, Body, Hands, Legs, Feet, Face, Hair, Ears, Neck, Wrists, RingRight, RingLeft, MainHand, OffHand, Tail }

    /// <summary>
    /// The preview's reference character, assembled per equipment slot the way the game does: an optional base
    /// body for a race (body, face, hair from the install), with any slot replaced by a game model, a model inside a
    /// Penumbra mod, or an exported FBX/glTF. Equipment effects bind to the slot they belong to (its model's EIDs).
    /// Saved to the config directory so the desktop preview and offscreen AI renders use the same character.
    /// </summary>
    public sealed partial class CharacterSetup {
        public sealed class PartSource {
            public string Kind = "game";   // game | mod | file
            public string Path = "";       // game path (game / mod entry) or local file path
            public string Mod = "";        // mod .pmp / folder for Kind = mod
            public override string ToString() => Kind switch {
                "mod" => $"{System.IO.Path.GetFileName( Mod )}: {Path}",
                "file" => System.IO.Path.GetFileName( Path ),
                _ => Path,
            };
        }

        public string Race = "c0101";
        public bool BaseBody = true;
        public Dictionary<EquipSlot, PartSource> Parts = [];
        /// <summary>Mods underneath everything (custom skeletons such as IVCS, body replacements): their files stand in
        /// for the game's. Earlier ones win.</summary>
        public List<string> BaseMods = [];
        public EquipSlot? AttachSlot;      // equipment effects bind to this slot's bind points
        public bool FlipFacing;
        /// <summary>Appearance preset (FFXIV_CHARA_NN.dat) giving race, face, hair and tail when a slot is not filled.
        /// <see cref="DefaultPreset"/> is the bundled one, "" none.</summary>
        public string Preset = DefaultPreset;
        /// <summary>Stand in the race's idle pose (first frame); off = the skeleton's bind pose.</summary>
        public bool StandingPose = true;
        /// <summary>Presets picked before, newest first, for switching back.</summary>
        public List<string> RecentPresets = [];
        /// <summary>A Mare character file (.mcdf) whose mods dress the character, or "".</summary>
        public string Mcdf = "";

        public const string DefaultPreset = "<default>";
        public static string DefaultPresetFile => System.IO.Path.Combine( Plugin.RootLocation ?? AppContext.BaseDirectory, "Files", "DefaultCharacter.dat" );
        public static string ResolvePreset( string preset ) => preset == DefaultPreset ? DefaultPresetFile : preset;

        /// <summary>Every preset to offer: the bundled default, recent picks, the install's saved presets.</summary>
        public List<string> PresetChoices() {
            var result = new List<string> { DefaultPreset };
            result.AddRange( RecentPresets.Where( File.Exists ) );
            result.AddRange( CharaDat.FindPresets( Dalamud.DataManager?.GamePath ) );
            return result.Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
        }

        [JsonIgnore] public static CharacterSetup Current { get; private set; } = new();
        [JsonIgnore] public static string LastError { get; private set; }
        [JsonIgnore] public static Dictionary<EquipSlot, CharacterModel> LoadedParts { get; private set; } = [];
        [JsonIgnore] public static CharaDat LoadedPreset { get; private set; }

        private static string ConfigPath => System.IO.Path.Combine( Dalamud.PluginInterface?.ConfigDirectory ?? ".", "preview-character.json" );

        // ===== Slots from game paths =====

        private static readonly Regex Equipment = new( @"chara/equipment/e\d{4}/model/(c\d{4})e\d{4}_(met|top|glv|dwn|sho)\.mdl$", RegexOptions.IgnoreCase );
        private static readonly Regex Accessory = new( @"chara/accessory/a\d{4}/model/(c\d{4})a\d{4}_(ear|nek|wrs|rir|ril)\.mdl$", RegexOptions.IgnoreCase );
        private static readonly Regex Human = new( @"chara/human/(c\d{4})/obj/\w+/\w\d{4}/model/c\d{4}\w\d{4}_(top|glv|dwn|sho|fac|hir|met|til|zer)\.mdl$", RegexOptions.IgnoreCase );
        private static readonly Regex Weapon = new( @"chara/weapon/w\d{4}/obj/body/b\d{4}/model/w\d{4}b\d{4}\.mdl$", RegexOptions.IgnoreCase );

        private static readonly Dictionary<string, EquipSlot> SlotSuffix = new( StringComparer.OrdinalIgnoreCase ) {
            ["met"] = EquipSlot.Head, ["top"] = EquipSlot.Body, ["glv"] = EquipSlot.Hands, ["dwn"] = EquipSlot.Legs, ["sho"] = EquipSlot.Feet,
            ["fac"] = EquipSlot.Face, ["hir"] = EquipSlot.Hair, ["ear"] = EquipSlot.Ears, ["nek"] = EquipSlot.Neck, ["wrs"] = EquipSlot.Wrists,
            ["rir"] = EquipSlot.RingRight, ["ril"] = EquipSlot.RingLeft, ["til"] = EquipSlot.Tail, ["zer"] = EquipSlot.Tail,
        };

        /// <summary>Slot and race (cXXXX, null for weapons) a model game path belongs to.</summary>
        public static (EquipSlot Slot, string Race)? SlotOf( string gamePath ) {
            gamePath = gamePath.Replace( '\\', '/' );
            foreach( var regex in new[] { Equipment, Accessory, Human } ) {
                var m = regex.Match( gamePath );
                if( m.Success && SlotSuffix.TryGetValue( m.Groups[2].Value, out var slot ) ) return (slot, m.Groups[1].Value.ToLowerInvariant());
            }
            if( Weapon.IsMatch( gamePath ) ) return (EquipSlot.MainHand, null);
            return null;
        }

        // Races without their own model borrow an ancestor's, reshaped by the game's racial deformer (human.pbd).
        private static RacialDeformer deformer;
        private static RacialDeformer Deformer => deformer ??= Exists( RacialDeformer.GamePath ) ? new( ReadGame( RacialDeformer.GamePath ) ) : null;

        // ===== Game files, with the base mods on top =====

        private static readonly Dictionary<string, byte[]> Overlay = new( StringComparer.OrdinalIgnoreCase );
        private static string overlayKey = "";

        private void LoadBaseMods( List<string> errors ) {
            var key = string.Join( "|", BaseMods );
            if( key == overlayKey ) return;
            Overlay.Clear();
            deformer = null;
            Brought.Clear();
            overlayKey = key;
            foreach( var path in BaseMods ) {
                try {
                    using var mod = ModPackage.Open( path );
                    foreach( var entry in mod.Entries.Where( e => e.Default && e.GamePath.EndsWith( ".mdl" ) || e.Default && e.GamePath.EndsWith( ".sklb" ) || e.Default && e.GamePath.EndsWith( ".pbd" ) ) ) {
                        var skeleton = BasePath.IsMatch( entry.GamePath );
                        if( !skeleton && Overlay.ContainsKey( entry.GamePath ) ) continue;
                        var data = mod.Read( entry );
                        Overlay.TryAdd( entry.GamePath, data );
                        if( skeleton ) Bring( path, entry, data );
                    }
                }
                catch( Exception e ) {
                    errors.Add( $"{System.IO.Path.GetFileName( path )}: {e.Message}" );
                    overlayKey = null; // try again next time
                }
            }
        }

        private static bool Exists( string path ) => EffectMod.Changed( path ) != null || Overlay.ContainsKey( path ) || GameOverlay.Resolve( path ) != null || Dalamud.GameFileExists( path );
        private static byte[] ReadGame( string path ) => EffectMod.Changed( path ) is { } swapped ? File.ReadAllBytes( swapped ) : GameOverlay.Resolve( path ) is { } local ? File.ReadAllBytes( local ) : Overlay.TryGetValue( path, out var data ) ? data : Dalamud.DataManager?.GetFile( path )?.Data;

        /// <summary>A character file as the base mods have it, else the game; null when there is none.</summary>
        public static byte[] ReadCharacterFile( string path ) => SkillReplace.Resolve( path ) is { } file ? System.IO.File.ReadAllBytes( file ) : Exists( path ) ? ReadGame( path ) : null;

        /// <summary>A race and the ones it borrows from, nearest first.</summary>
        public static IEnumerable<string> Ancestry( string race ) {
            for( var r = race; r != null; r = Deformer?.Parent( r ) ) yield return r;
        }

        private static string FirstExisting( IEnumerable<string> paths ) => paths.FirstOrDefault( Exists );

        /// <summary>Game path of a bare body part (smallclothes e0000, else body b0001), following the ancestor chain.</summary>
        public static string BodyPartPath( string race, string suffix ) {
            for( var r = race; r != null; r = Deformer?.Parent( r ) ) {
                var path = FirstExisting( [$"chara/equipment/e0000/model/{r}e0000_{suffix}.mdl", $"chara/human/{r}/obj/body/b0001/model/{r}b0001_{suffix}.mdl"] );
                if( path != null ) return path;
            }
            return null;
        }

        /// <summary>Game paths of a race's bare body, face, hair and tail; from the preset when it is for this race.</summary>
        public static Dictionary<EquipSlot, string> BaseBodyPaths( string race, CharaDat preset = null ) {
            if( preset != null && preset.RaceCode != race ) preset = null;
            var result = new Dictionary<EquipSlot, string>();
            foreach( var (slot, suffix) in new[] { (EquipSlot.Body, "top"), (EquipSlot.Hands, "glv"), (EquipSlot.Legs, "dwn"), (EquipSlot.Feet, "sho") } ) {
                var path = BodyPartPath( race, suffix );
                if( path != null ) result[slot] = path;
            }
            var faces = preset?.FaceIds ?? [1];
            var face = FirstExisting( faces.Select( f => $"chara/human/{race}/obj/face/f{f:0000}/model/{race}f{f:0000}_fac.mdl" ) );
            if( face != null ) result[EquipSlot.Face] = face;
            var hairs = preset != null ? new[] { preset.Hair, 1 } : [1];
            var hair = FirstExisting( hairs.Select( h => $"chara/human/{race}/obj/hair/h{h:0000}/model/{race}h{h:0000}_hir.mdl" ) );
            if( hair != null ) result[EquipSlot.Hair] = hair;
            if( preset?.TailOrEarModel is { } tail ) {
                var (folder, letter, suffix) = tail.Kind == "zear" ? ("zear", "z", "zer") : ("tail", "t", "til");
                var path = FirstExisting( new[] { tail.Id, 1 }.Select( t => $"chara/human/{race}/obj/{folder}/{letter}{t:0000}/model/{race}{letter}{t:0000}_{suffix}.mdl" ) );
                if( path != null ) result[EquipSlot.Tail] = path;
            }
            return result;
        }

        /// <summary>Reads the preset and adopts its race.</summary>
        public CharaDat UsePreset( string path ) {
            if( path.Equals( "default", StringComparison.OrdinalIgnoreCase ) ) path = DefaultPreset;
            var dat = CharaDat.Read( ResolvePreset( path ) );
            if( path != DefaultPreset ) {
                path = System.IO.Path.GetFullPath( path );
                RecentPresets.RemoveAll( p => p.Equals( path, StringComparison.OrdinalIgnoreCase ) );
                RecentPresets.Insert( 0, path );
                if( RecentPresets.Count > 10 ) RecentPresets.RemoveRange( 10, RecentPresets.Count - 10 );
            }
            Preset = path;
            Race = dat.RaceCode;
            return dat;
        }

        // ===== Mods =====

        /// <summary>The model entries of a mod, with their slot and race, for picking parts.</summary>
        public static List<(ModPackage.Entry Entry, EquipSlot Slot, string Race)> ModModels( ModPackage mod ) =>
            mod.Entries.Where( e => e.GamePath.EndsWith( ".mdl" ) )
                .Select( e => (e, SlotOf( e.GamePath )) )
                .Where( x => x.Item2 != null )
                .GroupBy( x => x.e.GamePath ).Select( g => g.First() )
                .Select( x => (x.e, x.Item2!.Value.Slot, x.Item2!.Value.Race) ).ToList();

        /// <summary>Puts every model of a mod that fits the current race into its slot (weapons always fit).</summary>
        public int ApplyMod( string modPath ) {
            using var mod = ModPackage.Open( modPath );
            var models = ModModels( mod );
            var forRace = models.Where( m => m.Race == null || m.Race == Race ).ToList();
            if( forRace.Count == 0 && models.Count > 0 ) {
                Race = models.GroupBy( m => m.Race ).Where( g => g.Key != null ).OrderByDescending( g => g.Count() ).First().Key; // adopt the mod's main race
                forRace = models.Where( m => m.Race == null || m.Race == Race ).ToList();
            }
            foreach( var (entry, slot, _) in forRace ) Parts[slot] = new PartSource { Kind = "mod", Mod = modPath, Path = entry.GamePath };
            return forRace.Count;
        }

        // ===== Mare character files =====

        private static string mcdfLoaded = "";
        [JsonIgnore] public static McdfFile LoadedMcdf { get; private set; }

        /// <summary>Where a character file is unpacked: once per file and version.</summary>
        public static string McdfFolder( string path ) {
            var info = new FileInfo( path );
            var key = $"{info.FullName.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            var hash = Convert.ToHexString( System.Security.Cryptography.SHA1.HashData( System.Text.Encoding.UTF8.GetBytes( key ) ) )[..16];
            return System.IO.Path.Combine( VfxEditor.Standalone.Core.StudioPaths.McdfCacheDir, hash );
        }

        /// <summary>Opens the character file named by <see cref="Mcdf"/> and lets its files stand in for the game's.</summary>
        private void LoadMcdf( List<string> errors ) {
            if( string.IsNullOrEmpty( Mcdf ) ) {
                if( mcdfLoaded.Length > 0 ) { GameOverlay.Clear(); LoadedMcdf = null; mcdfLoaded = ""; deformer = null; }
                return;
            }
            if( mcdfLoaded == Mcdf && LoadedMcdf != null ) return;
            try {
                LoadedMcdf = McdfFile.Open( Mcdf, McdfFolder( Mcdf ) );
                var files = new Dictionary<string, string>( LoadedMcdf.Extracted, StringComparer.OrdinalIgnoreCase );
                // A file swap points a game path at another one; the other may itself be in the file
                foreach( var (paths, swap) in LoadedMcdf.Swaps ) foreach( var p in paths )
                        if( files.TryGetValue( swap, out var local ) ) files.TryAdd( p, local );
                GameOverlay.Set( files, System.IO.Path.GetFileName( Mcdf ) );
                mcdfLoaded = Mcdf;
                deformer = null;
            }
            catch( Exception e ) {
                errors.Add( $"{System.IO.Path.GetFileName( Mcdf )}: {e.Message}" );
                LoadedMcdf = null; mcdfLoaded = "";
                GameOverlay.Clear();
            }
        }

        private static readonly (string Glamourer, EquipSlot Slot, string Suffix, bool Accessory)[] GearSlots = [
            ("Head", EquipSlot.Head, "met", false), ("Body", EquipSlot.Body, "top", false), ("Hands", EquipSlot.Hands, "glv", false), ("Legs", EquipSlot.Legs, "dwn", false), ("Feet", EquipSlot.Feet, "sho", false),
            ("Ears", EquipSlot.Ears, "ear", true), ("Neck", EquipSlot.Neck, "nek", true), ("Wrists", EquipSlot.Wrists, "wrs", true), ("RFinger", EquipSlot.RingRight, "rir", true), ("LFinger", EquipSlot.RingLeft, "ril", true)];

        /// <summary>
        /// Dresses the character as a Mare character file has them: its race, face, hair and tail, the gear it wore (its own
        /// modded models where it has them, the game's otherwise) and its mods' materials and textures.
        /// </summary>
        public List<string> UseMcdf( string path ) {
            var notes = new List<string>();
            Mcdf = System.IO.Path.GetFullPath( path );
            mcdfLoaded = "";
            LoadMcdf( notes );
            if( LoadedMcdf is not { } mcdf ) return notes;
            Parts.Clear();
            Preset = "";
            BaseBody = true;
            var look = mcdf.ReadLook();
            // The race: from the look, else from the skeleton or models the file carries
            var race = look != null ? McdfFile.RaceCode( look.Race, look.Clan, look.Gender ) : null;
            var paths = mcdf.Extracted.Keys.ToList();
            race ??= paths.Select( p => Regex.Match( p, @"chara/human/(c\d{4})/" ) ).Where( m => m.Success ).GroupBy( m => m.Groups[1].Value ).OrderByDescending( g => g.Count() ).FirstOrDefault()?.Key ?? Race;
            Race = race;
            // Its own models go where they belong; a model for another race the game would borrow fits too
            var races = Ancestry( race ).ToHashSet();
            foreach( var p in paths.Where( p => p.EndsWith( ".mdl" ) ) ) {
                if( SlotOf( p ) is not { } slot ) continue;
                if( slot.Race != null && !races.Contains( slot.Race ) && slot.Slot is not ( EquipSlot.Face or EquipSlot.Hair or EquipSlot.Tail ) ) continue;
                if( Parts.TryGetValue( slot.Slot, out var had ) && SlotOf( had.Path )?.Race == race ) continue; // the race's own wins
                Parts[slot.Slot] = new PartSource { Kind = "game", Path = p };
            }
            if( look != null ) {
                // Face, hair and tail of the look when the file has no model for them
                string First( params string[] candidates ) => candidates.FirstOrDefault( c => c != null && Exists( c ) );
                foreach( var r in Ancestry( race ) ) {
                    if( !Parts.ContainsKey( EquipSlot.Face ) && First( $"chara/human/{r}/obj/face/f{look.Face:0000}/model/{r}f{look.Face:0000}_fac.mdl" ) is { } face ) Parts[EquipSlot.Face] = new PartSource { Path = face };
                    if( !Parts.ContainsKey( EquipSlot.Hair ) && First( $"chara/human/{r}/obj/hair/h{look.Hair:0000}/model/{r}h{look.Hair:0000}_hir.mdl" ) is { } hair ) Parts[EquipSlot.Hair] = new PartSource { Path = hair };
                    if( !Parts.ContainsKey( EquipSlot.Tail ) && look.Tail > 0 && First( $"chara/human/{r}/obj/tail/t{look.Tail:0000}/model/{r}t{look.Tail:0000}_til.mdl", $"chara/human/{r}/obj/zear/z{look.Tail:0000}/model/{r}z{look.Tail:0000}_zer.mdl" ) is { } tail ) Parts[EquipSlot.Tail] = new PartSource { Path = tail };
                }
                // Gear it wore that no mod changed: the item's model from the game
                var items = Dalamud.DataManager?.GetExcelSheet<Lumina.Excel.Sheets.Item>();
                foreach( var (name, slot, suffix, accessory) in GearSlots ) {
                    if( Parts.ContainsKey( slot ) || !look.Gear.TryGetValue( name, out var worn ) ) continue;
                    var set = worn.Set;
                    if( worn.Item != 0 && items?.GetRowOrDefault( worn.Item ) is { } item ) set = ( int )( item.ModelMain & 0xFFFF );
                    if( set == 0 ) continue; // nothing worn there
                    var folder = accessory ? $"chara/accessory/a{set:0000}/model" : $"chara/equipment/e{set:0000}/model";
                    var model = Ancestry( race ).Select( r => $"{folder}/{r}{( accessory ? 'a' : 'e' )}{set:0000}_{suffix}.mdl" ).FirstOrDefault( Exists );
                    if( model != null ) Parts[slot] = new PartSource { Path = model };
                    else notes.Add( $"{name}: e/a{set:0000} 没有 {race} 的模型 / no model for {race}" );
                }
            }
            return notes;
        }

        // ===== Trying a mod on =====

        /// <summary>What the open mod has for this race to wear: its models by the slot they go in, the race's own first.</summary>
        public Dictionary<EquipSlot, string> ModGear() {
            var result = new Dictionary<EquipSlot, string>();
            if( EffectMod.Current is not { } mod ) return result;
            var paths = mod.Entries.Select( e => e.GamePath ).Where( p => p.EndsWith( ".mdl" ) && ( p.StartsWith( "chara/equipment/" ) || p.StartsWith( "chara/accessory/" ) || p.StartsWith( "chara/weapon/" ) ) ).ToHashSet();
            foreach( var race in Ancestry( Race ).Append( null ) ) foreach( var path in paths ) if( SlotOf( path ) is { } slot && slot.Race == race ) result.TryAdd( slot.Slot, path );
            return result;
        }

        private Dictionary<EquipSlot, PartSource> beforeMod;
        [JsonIgnore] public bool WearsMod => beforeMod != null;

        /// <summary>Puts the open mod's gear on the character in the preview; what it wore comes back with <see cref="TakeOffMod"/>.</summary>
        public int WearMod() {
            TakeOffMod( false );
            var gear = ModGear();
            if( gear.Count == 0 ) return 0;
            beforeMod = new( Parts );
            foreach( var (slot, path) in gear ) Parts[slot] = new PartSource { Kind = "mod", Mod = EffectMod.Current.Source, Path = path };
            Apply();
            return gear.Count;
        }

        public void TakeOffMod( bool apply = true ) {
            if( beforeMod == null ) return;
            Parts.Clear();
            foreach( var (slot, part) in beforeMod ) Parts[slot] = part;
            beforeMod = null;
            if( apply ) Apply();
        }

        // ===== Building =====

        private static CharacterModel LoadPart( PartSource part, Func<IEnumerable<string>, bool> shows ) {
            switch( part.Kind ) {
                case "file":
                    return System.IO.Path.GetExtension( part.Path ).Equals( ".mdl", StringComparison.OrdinalIgnoreCase )
                        ? MdlGeometry.FromBytes( File.ReadAllBytes( part.Path ), part.Path, shows )
                        : CharacterModel.Load( part.Path );
                case "mod" when EffectMod.Current is { } open && open.Source == part.Mod: // the one being looked at, with the options chosen there
                    return MdlGeometry.FromBytes( open.Read( open.Find( part.Path ) ?? throw new FileNotFoundException( "Model not in mod / 模组中没有该模型", part.Path ) ), part.Path, shows );
                case "mod": {
                    using var mod = ModPackage.Open( part.Mod );
                    var entry = mod.Find( part.Path ) ?? throw new FileNotFoundException( "Model not in mod / 模组中没有该模型", part.Path );
                    return MdlGeometry.FromBytes( mod.Read( entry ), part.ToString(), shows );
                }
                default: {
                    var data = ReadGame( part.Path ) ?? throw new FileNotFoundException( "Model not in game data / 游戏数据中没有该模型", part.Path );
                    return MdlGeometry.FromBytes( data, part.Path, shows );
                }
            }
        }

        /// <summary>Animation folder (bt_2kt_emp, …) whose weapons the character holds while a skill plays; null for none.</summary>
        [JsonIgnore] public static string SkillWeapon { get; private set; }
        [JsonIgnore] public static Dictionary<EquipSlot, WeaponMount> Mounts { get; private set; } = [];

        public static void HoldWeapon( string folder ) {
            if( folder == SkillWeapon ) return;
            SkillWeapon = folder;
            Current.Apply();
        }

        /// <summary>Loads every slot and publishes the merged model to the preview scene.</summary>
        public void Apply() {
            LastError = null;
            var modErrors = new List<string>();
            LoadMcdf( modErrors );
            LoadBaseMods( modErrors );
            var loaded = new Dictionary<EquipSlot, CharacterModel>();
            var sources = new Dictionary<EquipSlot, PartSource>();
            LoadedPreset = null;
            if( !string.IsNullOrEmpty( Preset ) ) {
                try { LoadedPreset = CharaDat.Read( ResolvePreset( Preset ) ); }
                catch( Exception e ) { LastError = $"Preset: {e.Message}"; }
            }
            CharacterLook.Current = LoadedMcdf?.ReadLook() is { } worn ? CharacterLook.Of( worn.Clan, worn.Gender, worn.HairColour, worn.Highlight, worn.Highlighted, worn.FeatureColour, worn.Features ).With( worn.Clan, worn.Gender, worn.SkinColour, worn.EyeColour )
                : LoadedPreset is { } chosen ? CharacterLook.Of( chosen.Tribe, chosen.Gender, chosen["hair_color"], chosen["highlight_color"], ( chosen["highlight_flags"] & 0x80 ) != 0, chosen["facial_feature_color"], chosen["facial_features"] ).With( chosen.Tribe, chosen.Gender, chosen["skin_color"], chosen["right_eye_color"] )
                : CharacterLook.Default with { Features = 0 };
            if( BaseBody && Dalamud.DataManager != null ) {
                foreach( var (slot, path) in BaseBodyPaths( Race, LoadedPreset ) ) sources[slot] = new PartSource { Kind = "game", Path = path };
            }
            var weapons = WeaponMounts.WeaponsFor( SkillWeapon );
            for( var i = 0; i < Math.Min( 2, weapons.Count ); i++ ) sources[i == 0 ? EquipSlot.MainHand : EquipSlot.OffHand] = new PartSource { Kind = "game", Path = weapons[i] };
            if( Parts.ContainsKey( EquipSlot.MainHand ) ) sources.Remove( EquipSlot.OffHand ); // a chosen weapon brings its own off hand
            foreach( var (slot, part) in Parts ) sources[slot] = part;

            var errors = modErrors;
            if( LastError != null ) errors.Add( LastError );
            foreach( var (slot, part) in sources ) {
                try {
                    loaded[slot] = LoadPart( part, slot == EquipSlot.Face ? CharacterLook.Current.Shows : null );
                }
                catch( Exception e ) {
                    Dalamud.Error( e, $"Character part {slot}: {part}" );
                    errors.Add( $"{slot}: {e.Message}" );
                }
            }
            LoadedParts = loaded;
            if( errors.Count > 0 ) LastError = string.Join( "; ", errors );

            // The race's real skeleton, extended with the face / hair / gear bones its models use, and its pose.
            Skeleton = null;
            SkeletonProblem = null;
            Matrix4x4[] bind = null, pose = null;
            BoneTransform[] idle = null;
            if( Dalamud.DataManager != null ) {
                try {
                    var opened = Opened().ToList();
                    Skeleton = AsEdited( LoadSkeleton( Race ), opened );
                    if( Skeleton != null ) {
                        FaceSkeleton = null;
                        foreach( var (slot, part) in sources ) if( AsEdited( PartialSkeleton( Race, slot, part.Path ), opened ) is { } partial ) {
                            Skeleton = Skeleton.Merge( partial );
                            if( slot == EquipSlot.Face ) FaceSkeleton = partial;
                        }
                        // Skeletons open in the editor (a mod's cape or tail bones) join in, so their physics can be watched
                        foreach( var extra in opened.Where( o => !o.Source.Replace( '\\', '/' ).Contains( "/skeleton/base/" ) ) ) {
                            try { Skeleton = Skeleton.Merge( extra ); }
                            catch( Exception e ) { errors.Add( $"{System.IO.Path.GetFileName( extra.Source )}: {e.Message}" ); }
                        }
                        bind = pose = Skeleton.WorldMatrices();
                        // Parts exported by other tools have no weights here and stay in bind pose, so the rest does too.
                        var rigged = loaded.All( x => x.Key is EquipSlot.MainHand or EquipSlot.OffHand || x.Value.Skin.Count > 0 );
                        if( StandingPose && rigged ) pose = Skeleton.WorldMatrices( idle = IdlePose( Race, Skeleton ) );
                    }
                }
                catch( Exception e ) { errors.Add( $"Skeleton: {e.Message}" ); LastError = string.Join( "; ", errors ); }
            }
            else if( StandInBody.On ) {
                Skeleton = LoadSkeleton( Race );
                pose = ( Skeleton = AsEdited( new HavokSkeleton { Source = $"skl_{Race}b0001.sklb", Names = Skeleton.Names, Parents = Skeleton.Parents, ReferencePose = Skeleton.ReferencePose }, [.. Opened()] ) ).WorldMatrices();
            }
            PreviewScene.ActorSkeleton = Skeleton;
            PreviewScene.ActorPose = pose;
            PreviewScene.ActorIdle = idle;
            var eid = ActorRig.EidPath( Race );
            PreviewScene.ActorEidPath = Dalamud.GameFileExists( eid ) ? eid : ActorRig.DefaultEidPath;

            if( loaded.Count == 0 ) {
                PreviewScene.ActorModel = null;
                PreviewScene.Generation++;
                return;
            }

            var parts = new List<(CharacterModel, (Matrix4x4, int)[])>();
            var mounts = new Dictionary<EquipSlot, WeaponMount>();
            foreach( var (slot, model) in loaded ) {
                if( slot is EquipSlot.MainHand or EquipSlot.OffHand ) {
                    var mount = mounts[slot] = WeaponMounts.Mount( model, sources[slot].Path, Race, slot == EquipSlot.OffHand );
                    parts.Add( (model, mount.Rig( Skeleton?.IndexOf( mount.Bone ) ?? -1 )) );
                }
                else if( Skeleton != null && model.Skin.Count > 0 ) parts.Add( (model, Rig( model, slot, sources[slot].Path, bind )) );
                else parts.Add( (model, [(FlipFacing ? Matrix4x4.CreateRotationY( MathF.PI ) : Matrix4x4.Identity, -1)]) );
            }
            Mounts = mounts;
            PreviewScene.ActorModel = CharacterModel.Assemble( parts, pose, [.. mounts.Values.Select( m => m.Model )] );
            PreviewScene.Generation++;
        }

        /// <summary>The character's skeleton (bind pose), or null when there is no game data.</summary>
        [JsonIgnore] public static HavokSkeleton Skeleton { get; private set; }

        /// <summary>Partial skeletons open in the skeleton editor (not a race's base one).</summary>
        public static Func<IEnumerable<HavokSkeleton>> Opened = () => [];

        /// <summary>The same skeleton as it is in the editor, when its file is open there.</summary>
        private static HavokSkeleton AsEdited( HavokSkeleton skeleton, List<HavokSkeleton> opened ) {
            static string Name( HavokSkeleton s ) => System.IO.Path.GetFileName( s.Source.Replace( " (mod)", "" ).Replace( '\\', '/' ) );
            return skeleton == null ? null : opened.Find( o => Name( o ).Equals( Name( skeleton ), StringComparison.OrdinalIgnoreCase ) ) ?? skeleton;
        }

        /// <summary>Base skeleton of a race, following the body ancestor chain when a race has none of its own.</summary>
        public static HavokSkeleton LoadSkeleton( string race, bool vanilla = false ) {
            if( !vanilla && OwnSkeleton( race ) is { } own ) return own;
            if( StandInBody.On && Creature.IsHuman( race ) ) return StandInBody.Make( race );
            // Told to have the game's bones, it has them although a mod underneath brings others
            if( Current?.PlainSkeleton == true && Creature.IsHuman( race ) ) vanilla = true;
            if( !Creature.IsHuman( race ) ) return Creature.LoadSkeleton( race );
            for( var r = race; r != null; r = Deformer?.Parent( r ) ) {
                var path = $"chara/human/{r}/skeleton/base/b0001/skl_{r}b0001.sklb";
                if( vanilla ? Dalamud.GameFileExists( path ) : Exists( path ) )
                    return HavokSkeleton.FromSklb( vanilla ? Dalamud.DataManager.GetFile( path ).Data : ReadGame( path ), Overlay.ContainsKey( path ) && !vanilla ? path + " (mod)" : path );
            }
            return null;
        }

        /// <summary>Local transforms of the idle animation's first frame; bones it does not move keep their reference pose.</summary>
        private static BoneTransform[] IdlePose( string race, HavokSkeleton skeleton ) {
            var source = race;
            while( source != null && !Dalamud.GameFileExists( IdlePath( source ) ) ) source = Deformer?.Parent( source );
            var local = ( BoneTransform[] )skeleton.ReferencePose.Clone();
            if( source == null ) return local;
            var tracks = LoadSkeleton( source, vanilla: true ); // the animation counts the game skeleton's bones
            var clip = new PapClips( Dalamud.DataManager.GetFile( IdlePath( source ) ).Data, "idle" ).Clips.First( c => !c.IsFace && !c.Animation.Additive );
            ApplyAnimation( local, skeleton, clip.Animation, 0, tracks, source == race );
            return local;
        }

        private static string IdlePath( string race ) => $"chara/human/{race}/animation/a0001/bt_common/resident/idle.pap";

        /// <summary>Writes an animation's bones into a local pose. Bones it does not move keep what they had.</summary>
        public static void ApplyAnimation( BoneTransform[] local, HavokSkeleton skeleton, HavokAnimation animation, float seconds, HavokSkeleton tracks, bool ownRace ) {
            var sample = animation.Sample( seconds );
            for( var n = 0; n < sample.Length; n++ ) {
                var bone = animation.Bones[n];
                var i = bone < tracks.Count ? skeleton.IndexOf( tracks.Names[bone] ) : -1;
                if( i < 0 ) continue;
                // Another race's animation lends its rotations and movement; bone lengths stay this race's.
                if( animation.Additive ) { local[i] = BoneTransform.Add( local[i], sample[n] ); continue; }
                if( !ownRace ) sample[n].Translation += skeleton.ReferencePose[i].Translation - tracks.ReferencePose[bone].Translation;
                local[i] = sample[n];
            }
        }

        /// <summary>The preview character's face bones, which facial animations are numbered by; its source names the face.</summary>
        public static HavokSkeleton FaceSkeleton { get; private set; }

        private static readonly Regex PartId = new( @"c\d{4}([fhe])(\d{4})_\w+\.mdl$", RegexOptions.IgnoreCase );

        /// <summary>Extra bones a face, hair, headgear or body model brings (looked up in the game's .est tables), or null.</summary>
        private static HavokSkeleton PartialSkeleton( string race, EquipSlot slot, string modelPath ) {
            var m = PartId.Match( modelPath );
            if( !m.Success ) return null;
            var (table, folder, prefix) = (m.Groups[1].Value.ToLowerInvariant(), slot) switch {
                ("f", _) => ("faceskeletontemplate", "face", "f"),
                ("h", _) => ("hairskeletontemplate", "hair", "h"),
                ("e", EquipSlot.Head) => ("extra_met", "met", "m"),
                ("e", EquipSlot.Body) => ("extra_top", "top", "t"),
                _ => default,
            };
            if( table == null ) return null;
            var set = int.Parse( m.Groups[2].Value );
            foreach( var (_, _, id) in Extra( table ).Where( e => e.Set == set && e.Race == race ) ) {
                var path = $"chara/human/{race}/skeleton/{folder}/{prefix}{id:0000}/skl_{race}{prefix}{id:0000}.sklb";
                return Exists( path ) ? HavokSkeleton.FromSklb( ReadGame( path ), path ) : null;
            }
            return null;
        }

        /// <summary>The game's table of which models bring bones of their own.</summary>
        public static IEnumerable<(int Set, string Race, int Skeleton)> Extra( string table ) {
            if( !Dalamud.GameFileExists( $"chara/xls/charadb/{table}.est" ) ) yield break;
            var est = Dalamud.DataManager.GetFile( $"chara/xls/charadb/{table}.est" ).Data;
            var count = BitConverter.ToInt32( est, 0 );
            for( var i = 0; i < count; i++ ) yield return (BitConverter.ToUInt16( est, 4 + i * 4 ), $"c{BitConverter.ToUInt16( est, 6 + i * 4 ):0000}", BitConverter.ToUInt16( est, 4 + count * 4 + i * 2 ));
        }

        // Where bones the skeleton lacks (gear physics bones without a table entry) are attached.
        private static string FallbackBone( EquipSlot slot ) => slot switch {
            EquipSlot.Head or EquipSlot.Face or EquipSlot.Hair or EquipSlot.Ears => "j_kao",
            EquipSlot.Neck => "j_kubi",
            EquipSlot.Body => "j_sebo_c",
            _ => "j_kosi",
        };

        /// <summary>
        /// Mods rigged to extended skeletons (IVCS: finger tips, muscle and physics bones) use bones the game's lacks.
        /// Each follows the known bone that shares the most vertex weight with it.
        /// </summary>
        public static int StandIn( CharacterModel model, int bone ) {
            var shared = new Dictionary<int, float>();
            foreach( var corner in model.Skin ) {
                var weight = 0f;
                foreach( var (b, w) in corner ) if( b == bone ) weight = w;
                if( weight == 0 ) continue;
                foreach( var (b, w) in corner ) if( b != bone ) shared[b] = shared.GetValueOrDefault( b ) + w * weight;
            }
            return shared.OrderByDescending( x => x.Value ).Select( x => Skeleton.IndexOf( model.SkinBones[x.Key] ) ).FirstOrDefault( i => i >= 0, -1 );
        }

        /// <summary>How each of a part's bones maps onto the character: reshaped from the race it was made for, then into its bone's space.</summary>
        private (Matrix4x4, int)[] Rig( CharacterModel model, EquipSlot slot, string path, Matrix4x4[] bind ) {
            var source = SlotOf( path )?.Race ?? Race;
            var edges = source == Race ? [] : Deformer?.Chain( source, Race ) ?? [];
            return model.SkinBones.Select( ( name, index ) => {
                var i = Skeleton.IndexOf( name );
                if( i < 0 ) i = StandIn( model, index );
                if( i < 0 ) i = Skeleton.IndexOf( FallbackBone( slot ) );
                if( i < 0 ) return (Matrix4x4.Identity, -1);
                var matrix = Matrix4x4.Identity;
                foreach( var edge in edges ) {
                    // Bones the deformer does not list follow their nearest listed ancestor.
                    if( edge.TryGetValue( name, out var own ) ) { matrix *= own; continue; }
                    for( var b = i; b >= 0; b = Skeleton.Parents[b] ) {
                        if( edge.TryGetValue( Skeleton.Names[b], out var inherited ) ) { matrix *= inherited; break; }
                    }
                }
                return Matrix4x4.Invert( bind[i], out var inverse ) ? (matrix * inverse, i) : (matrix, -1);
            } ).ToArray();
        }

        /// <summary>Bind points of the attach slot's model (mdl EIDs) in actor space, or null.</summary>
        public static Dictionary<int, Matrix4x4> SlotBindPoints( Func<string, Matrix4x4> boneMatrix ) {
            var slot = Current.AttachSlot;
            if( slot == null || !LoadedParts.TryGetValue( slot.Value, out var model ) || model.Eids.Count == 0 ) return null;
            var result = new Dictionary<int, Matrix4x4>();
            Mounts.TryGetValue( slot.Value, out var mount );
            foreach( var (id, eid) in model.Eids )
                result[( int )id] = mount != null ? mount.BindPoint( ( int )id ) * mount.Attach * boneMatrix( mount.Bone ) : ActorRig.Attachment( eid.Translation, eid.Rotation * ( MathF.PI / 180 ) ) * boneMatrix( eid.Bone );
            return result;
        }

        // ===== Persistence =====

        public static void Load() {
            try {
                if( File.Exists( ConfigPath ) ) Current = JsonConvert.DeserializeObject<CharacterSetup>( File.ReadAllText( ConfigPath ) ) ?? new();
                else {
                    // First run: the bundled default preset.
                    Current = new();
                    if( File.Exists( DefaultPresetFile ) ) Current.UsePreset( DefaultPreset );
                    else Current.Preset = "";
                }
            }
            catch( Exception e ) {
                Dalamud.Error( e, "Could not read the preview character setup" );
                Current = new();
            }
            Current.Apply();
        }

        public static void Save() {
            try {
                File.WriteAllText( ConfigPath, JsonConvert.SerializeObject( Own ?? Current, Formatting.Indented ) );
            }
            catch( Exception e ) {
                Dalamud.Error( e, "Could not save the preview character setup" );
            }
        }

        private static CharacterSetup Own; // the user's, while another is shown

        /// <summary>Shows another character for a while; the user's is kept and is the one that gets saved.</summary>
        public static void Borrow( CharacterSetup shown ) {
            Own ??= Current;
            Current = shown;
            Current.Apply();
        }

        public static void GiveBack() {
            if( Own == null ) return;
            (Current, Own) = (Own, null);
            Current.Apply();
        }

        public static void Set( CharacterSetup setup ) {
            Current = setup;
            Current.Apply();
            Save();
        }
    }
}
