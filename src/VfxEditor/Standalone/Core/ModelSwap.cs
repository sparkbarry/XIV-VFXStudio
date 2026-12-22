using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Makes one piece of gear, minion, mount or monster look like another: the other's files stand at its paths, and what the game
    /// keeps in tables (materials, effect, hidden parts, extra skeletons) goes along as Penumbra settings.
    /// </summary>
    public static partial class ModelSwap {
        /// <summary>Something with a model. <paramref name="Type"/> is the letter in its paths: e, a, w, m or d.</summary>
        public sealed record Thing( string Kind, uint Id, string Name, char Type, int Model, int Body, int Variant, string About = "", uint Icon = 0, int Size = 100 ) {
            /// <summary>What the other hand holds.</summary>
            public Thing Off;
            public string Code => $"{Type}{Model:0000}";
            public string Number => Type is 'e' or 'a' ? $"{Model}/{Variant}" : $"{Model}/{Body}/{Variant}";
            public bool Creature => Type is 'm' or 'd';
            /// <summary>Things with the same key show the same model.</summary>
            public string Key => $"{( Creature ? "creature" : Kind )}:{Code}:{Body}";
        }

        public sealed class Swap {
            public Thing Target, Source;
            /// <summary>The model file it was made from, when that is not something of the game's.</summary>
            public string File = "";
            public readonly Dictionary<string, byte[]> Files = [];
            public readonly List<JObject> Settings = [];
            public readonly List<string> Notes = [];
            /// <summary>Local files standing in for single parts, with the time each had when it was read; what was there before them is in <see cref="Under"/>.</summary>
            public readonly Dictionary<string, (string File, DateTime Time)> Local = [];
            public readonly Dictionary<string, byte[]> Under = [];
            public DateTime FileTime;
            /// <summary>Whose model the file is, when it was said rather than read off its name.</summary>
            public string FileRace;
            /// <summary>How the file was turned into a model, when it was not one already; see <see cref="GearImport"/>.</summary>
            public JObject Import;
            public bool OnlyLocal => Source == null && File.Length == 0;
            public string SourceName => File.Length > 0 ? Path.GetFileName( File ) : Source?.Name ?? ( Local.Count == 0 ? "" : Path.GetFileName( Local.First().Value.File ) + ( Local.Values.Select( l => l.File ).Distinct().Count() is > 1 and var count ? $" +{count - 1}" : "" ) );
        }

        public static readonly List<Swap> Swaps = [];

        public static readonly (string Id, string Name)[] Kinds = [
            ("head", "头部¦Head"), ("body", "身体¦Body"), ("hands", "手部¦Hands"), ("legs", "腿部¦Legs"), ("feet", "脚部¦Feet"), ("ears", "耳饰¦Earrings"), ("neck", "项链¦Necklace"),
            ("wrists", "手镯¦Bracelets"), ("ring", "戒指¦Ring"), ("weapon", "武器¦Weapon"), ("offHand", "副手、盾牌¦Off hand, shield"),
            ("minion", "宠物¦Minion"), ("mount", "坐骑¦Mount"), ("ornament", "时尚配饰¦Fashion accessory"), ("monster", "召唤兽、怪物和 NPC¦Pets, monsters and NPCs"),
        ];

        // The .imc part, file suffix and Penumbra's name of each slot
        private static readonly Dictionary<string, (int Part, string Suffix, string Slot)[]> Slots = new() {
            ["head"] = [(0, "met", "Head")], ["body"] = [(1, "top", "Body")], ["hands"] = [(2, "glv", "Hands")], ["legs"] = [(3, "dwn", "Legs")], ["feet"] = [(4, "sho", "Feet")],
            ["ears"] = [(0, "ear", "Ears")], ["neck"] = [(1, "nek", "Neck")], ["wrists"] = [(2, "wrs", "Wrists")], ["ring"] = [(3, "rir", "RFinger"), (4, "ril", "LFinger")],
        };
        private static readonly (int Part, string Suffix, string Slot)[] Worn = [(0, "met", "Head"), (1, "top", "Body"), (2, "glv", "Hands"), (3, "dwn", "Legs"), (4, "sho", "Feet")];

        // ===== What there is =====

        private static List<Thing> things;
        private static readonly object Listing = new();

        /// <summary>Everything with a name and a model. The first call reads the game's tables.</summary>
        public static List<Thing> All() {
            lock( Listing ) return things ??= Dalamud.DataManager == null ? [] : [.. Gear(), .. Creatures()];
        }

        private static IEnumerable<Thing> Gear() {
            foreach( var item in Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>() ) {
                if( item.EquipSlotCategory.ValueNullable is not { } at || item.ModelMain == 0 || item.Name.ToString() is not { Length: > 0 } name ) continue;
                var about = item.ItemUICategory.ValueNullable?.Name.ToString() ?? "";
                Thing Weapon( string kind, ulong model ) => new( kind, item.RowId, name, 'w', ( int )( model & 0xFFFF ), ( int )( model >> 16 & 0xFFFF ), ( int )( model >> 32 & 0xFFFF ), about, item.Icon );
                if( at.MainHand == 1 ) { yield return Weapon( "weapon", item.ModelMain ) with { Off = item.ModelSub == 0 ? null : Weapon( "offHand", item.ModelSub ) }; continue; }
                if( at.OffHand == 1 ) { yield return Weapon( "offHand", item.ModelMain ); continue; }
                foreach( var (on, kind) in new[] { (at.Head, "head"), (at.Body, "body"), (at.Gloves, "hands"), (at.Legs, "legs"), (at.Feet, "feet"), (at.Ears, "ears"), (at.Neck, "neck"), (at.Wrists, "wrists"), (( sbyte )( at.FingerR == 1 || at.FingerL == 1 ? 1 : 0 ), "ring") } ) {
                    if( on != 1 ) continue;
                    yield return new( kind, item.RowId, name, kind is "ears" or "neck" or "wrists" or "ring" ? 'a' : 'e', ( int )( item.ModelMain & 0xFFFF ), 0, ( int )( item.ModelMain >> 16 & 0xFFFF ), about, item.Icon );
                    break;
                }
            }
        }

        private static IEnumerable<Thing> Creatures() {
            var data = Dalamud.DataManager;
            var models = data.GetExcelSheet<Lumina.Excel.Sheets.ModelChara>();
            static Thing Make( string kind, uint id, string name, Lumina.Excel.Sheets.ModelChara m, uint icon = 0, int size = 100 ) =>
                name.Length > 0 && m.Type is 2 or 3 && m.Model > 0 ? new( kind, id, name, m.Type == 2 ? 'd' : 'm', m.Model, m.Base, m.Variant, "", icon, size ) : null;
            foreach( var x in data.GetExcelSheet<Lumina.Excel.Sheets.Companion>() ) if( Make( "minion", x.RowId, x.Singular.ToString(), x.Model.Value, x.Icon, x.Scale ) is { } t ) yield return t;
            foreach( var x in data.GetExcelSheet<Lumina.Excel.Sheets.Mount>() ) if( Make( "mount", x.RowId, x.Singular.ToString(), x.ModelChara.Value, x.Icon ) is { } t ) yield return t;
            foreach( var x in data.GetExcelSheet<Lumina.Excel.Sheets.Ornament>() ) if( models.GetRowOrDefault( x.Model ) is { } m && Make( "ornament", x.RowId, x.Singular.ToString(), m, x.Icon ) is { } t ) yield return t;
            // Which name a monster goes by is not in the game's files; the list comes with VFXEditor
            var names = data.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>();
            var monsters = data.GetExcelSheet<Lumina.Excel.Sheets.BNpcBase>();
            var seen = new HashSet<(string, uint)>();
            Dictionary<string, uint> list = [];
            try { list = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, uint>>( System.IO.File.ReadAllText( Select.SelectDataUtils.BnpcPath ) ); }
            catch( Exception e ) { Dalamud.Error( e, "Monster names" ); }
            foreach( var (row, called) in list ) {
                if( names.GetRowOrDefault( called )?.Singular.ToString() is not { Length: > 0 } name || monsters.GetRowOrDefault( uint.Parse( row ) ) is not { } monster || monster.ModelChara.ValueNullable is not { } m ) continue;
                if( seen.Add( (name, m.RowId) ) && Make( "monster", uint.Parse( row ), name, m ) is { } t ) yield return t;
            }
        }

        public static Thing Find( string kind, string name ) {
            var all = All().Where( t => t.Kind == kind ).ToList();
            return all.Find( t => t.Name == name ) ?? all.Find( t => t.Id.ToString() == name ) ?? all.Find( t => t.Name.Contains( name, StringComparison.OrdinalIgnoreCase ) ) ?? Coded( kind, name )
                ?? throw new ArgumentException( $"没有找到 {name} / not found" );
        }

        // By the number in its paths (e6016, w0201b0001), for what no item has and for where there is no game to ask
        private static Thing Coded( string kind, string code ) => Regex.Match( code, @"^([eaw])(\d{4})(?:b(\d{4}))?$" ) is { Success: true } m
            && m.Groups[1].Value[0] == ( kind is "weapon" or "offHand" ? 'w' : kind is "ears" or "neck" or "wrists" or "ring" ? 'a' : 'e' ) && Slots.ContainsKey( kind ) | kind is "weapon" or "offHand"
            ? new( kind, 0, code, m.Groups[1].Value[0], int.Parse( m.Groups[2].Value ), m.Groups[3].Success ? int.Parse( m.Groups[3].Value ) : kind is "weapon" or "offHand" ? 1 : 0, 1 ) : null;

        /// <summary>Whether one can stand in for the other, or why not.</summary>
        public static string Problem( Thing target, Thing source ) =>
            target.Creature != source.Creature || !target.Creature && target.Kind != source.Kind ? "只能换成同一个部位的装备¦Only gear for the same slot can stand in"
            : target.Type != source.Type ? "这两个的模型构造不一样（一个是整体模型，一个像人一样分件穿戴，例如陆行鸟），不能互换¦Their models are built differently (one whole, one in worn pieces, like chocobos), so they cannot trade"
            : target.Code == source.Code && target.Body == source.Body && target.Variant == source.Variant ? "两个本来就是同一个模型¦Both have the same model already" : "";

        /// <summary>Makes previews show this one's own look: several share a model and differ in material.</summary>
        public static void Show( Thing t ) {
            if( Table( t ) is { } table ) MdlMaterials.Looks[Root( t )] = table[t.Variant, Slots.TryGetValue( t.Kind, out var slot ) ? slot[0].Part : table.All.FirstOrDefault()].Material;
            if( t.Creature ) Creature.Wear( t.Code, t.Body );
            MdlMaterials.Forget();
        }

        /// <summary>The models of a piece of gear as a race wears it, one for each hand's ring; swapped ones count.</summary>
        public static List<string> ModelsFor( Thing t, string race ) => [.. Slots.GetValueOrDefault( t.Kind, [(0, "", "")] ).Select( slot => t.Type == 'w' ? ModelPath( t, "" )
            : CharacterSetup.Ancestry( race ).Select( r => ModelPath( t, slot.Suffix, r ) ).FirstOrDefault( p => EffectMod.Shown != null ? EffectMod.Resolve( p ) != null || Dalamud.GameFileExists( p ) : Made( t ) is { OnlyLocal: false } swap && swap.Files.Keys.Any( k => k.EndsWith( ".mdl" ) ) ? swap.Files.ContainsKey( p ) : Read( p ) != null ) )
            .Where( p => p != null )];

        /// <summary>Who to show it on: the given race, or the one a replacement was made for when that race does not wear it.</summary>
        public static string RaceFor( Thing t, string race ) => ModelsFor( t, race ).Count > 0 || t.Type is not ('e' or 'a') ? race
            : GameTables.Races.Select( r => r.Code ).FirstOrDefault( r => ModelsFor( t, r ).Count > 0 ) ?? race;

        /// <summary>An everyday animation of a creature, to see it move.</summary>
        public static string IdleOf( Thing t ) => new[] { t.Kind, "monster", "mount", "ornament" }.Select( n => $"{Home( t )}/animation/a0001/bt_common/resident/{n}.pap" ).FirstOrDefault( Dalamud.GameFileExists );

        // ===== The swaps made =====

        public static Swap Apply( Thing target, Thing source ) => Add( Make( target, source ) );
        public static Swap Apply( Thing target, string model ) => Add( FromFile( target, model ) );

        /// <summary>Works a swap out without putting it in place, which may take a second or two.</summary>
        public static Swap Prepare( Thing target, Thing source ) => Make( target, source );
        /// <param name="race">Whose model it is; "" for everyone's, null to go by the name.</param>
        public static Swap Prepare( Thing target, string model, string race = null ) => FromFile( target, model, race );

        public static Swap Add( Swap swap ) {
            Remove( swap.Target );
            Swaps.Add( swap );
            foreach( var path in swap.Files.Keys ) SkillReplace.Rewrite( path );
            Changed();
            return swap;
        }

        public static void Remove( Thing target ) {
            foreach( var old in Swaps.Where( s => s.Target.Key == target.Key ).ToList() ) {
                Swaps.Remove( old );
                foreach( var path in old.Files.Keys ) SkillReplace.Rewrite( path );
            }
            Changed();
        }

        internal static void Changed() {
            MdlMaterials.Forget();
            Creature.Forget();
        }

        /// <summary>What a swap has for a path; the last one made counts.</summary>
        internal static byte[] FileOf( string path ) => Swaps.LastOrDefault( s => s.Files.ContainsKey( path ) )?.Files[path];

        /// <summary>The swap a file belongs to.</summary>
        public static Swap Of( string path ) => Swaps.LastOrDefault( s => s.Files.ContainsKey( path ) );

        /// <summary>Whether a table setting is about what this swap changes, so an older one of the same makes way.</summary>
        public static bool About( Swap swap, JToken setting ) {
            if( setting["Manipulation"] is not JObject what ) return false;
            return new[] { swap.Target, swap.Target.Off }.Any( t => {
                if( t == null ) return false;
                var slots = t.Type == 'd' ? Worn : Slots.GetValueOrDefault( t.Kind, [] );
                var slot = ( what["EquipSlot"] ?? what["Slot"] )?.ToString();
                return setting["Type"]?.ToString() switch {
                    "Imc" => ( int? )what["PrimaryId"] == t.Model && string.Equals( what["ObjectType"]?.ToString(), t.Type switch { 'e' => "Equipment", 'a' => "Accessory", 'w' => "Weapon", 'm' => "Monster", _ => "DemiHuman" }, StringComparison.OrdinalIgnoreCase )
                        && ( t.Type is 'e' or 'a' ? slots.Any( s => s.Slot == slot ) : ( int? )what["SecondaryId"] == t.Body ),
                    "Eqdp" or "Est" or "Eqp" => t.Type is 'e' or 'a' && ( int? )what["SetId"] == t.Model && slots.Any( s => s.Slot == slot ),
                    "Gmp" => t.Kind == "head" && ( int? )what["SetId"] == t.Model,
                    _ => false,
                };
            } );
        }

        /// <summary>The table settings of the swaps these files belong to.</summary>
        public static IEnumerable<JObject> SettingsFor( IEnumerable<string> paths ) {
            var set = paths.ToHashSet( StringComparer.OrdinalIgnoreCase );
            return Swaps.Where( s => s.Files.Keys.Any( set.Contains ) ).SelectMany( s => s.Settings );
        }

        // ===== Making one =====

        // Always the untouched files, so that two can trade places; an open mod counts as the game
        private static byte[] Read( string path ) => EffectMod.Original( path ) is { } file ? System.IO.File.ReadAllBytes( file )
            : Dalamud.GameFileExists( path ) ? Dalamud.DataManager.GetFile( path ).Data : null;

        private static string Root( Thing t ) => t.Type switch {
            'e' => $"chara/equipment/e{t.Model:0000}",
            'a' => $"chara/accessory/a{t.Model:0000}",
            'w' => $"chara/weapon/w{t.Model:0000}/obj/body/b{t.Body:0000}",
            'm' => $"chara/monster/m{t.Model:0000}/obj/body/b{t.Body:0000}",
            _ => $"chara/demihuman/d{t.Model:0000}/obj/equipment/e{t.Body:0000}",
        };
        /// <summary>The folder all of its own files are in.</summary>
        public static string Folder( Thing t ) => Root( t ) + "/";
        private static string Home( Thing t ) => $"chara/{t.Type switch { 'w' => "weapon", 'm' => "monster", _ => "demihuman" }}/{t.Code}";
        private static string TablePath( Thing t ) => $"{Root( t )}/{Root( t ).Split( '/' )[^1]}.imc";
        private static string EffectPath( Thing t, int number ) => $"{Root( t )}/vfx/eff/v{( t.Type == 'd' ? 'e' : t.Type )}{number:0000}.avfx";

        private static ImcTable Table( Thing t ) => Dalamud.GameFileExists( TablePath( t ) ) && Dalamud.DataManager.GetFile( TablePath( t ) ).Data is { Length: >= 10 } data ? new( data ) : null;

        /// <summary>The model paths of a thing for one part; gear has one for each race that has its own.</summary>
        private static string ModelPath( Thing t, string suffix, string race = null ) => t.Type switch {
            'e' or 'a' => $"{Root( t )}/model/{race}{t.Code}_{suffix}.mdl",
            'd' => $"{Root( t )}/model/{t.Code}e{t.Body:0000}_{suffix}.mdl",
            _ => $"{Root( t )}/model/{t.Code}b{t.Body:0000}.mdl",
        };

        /// <summary>Every name in a model: attributes, bones, materials, shapes.</summary>
        public static List<string> Names( byte[] mdl ) {
            var at = 0x44 + BitConverter.ToInt32( mdl, 4 );
            if( at < 0x44 || at + 8 > mdl.Length ) return [];
            var size = Math.Min( BitConverter.ToInt32( mdl, at + 4 ), mdl.Length - at - 8 );
            return [.. Encoding.UTF8.GetString( mdl, at + 8, Math.Max( 0, size ) ).Split( '\0' ).Where( n => n.Length > 0 )];
        }
        private static IEnumerable<string> Materials( byte[] mdl ) => Names( mdl ).Where( n => n.EndsWith( ".mtrl", StringComparison.OrdinalIgnoreCase ) );
        private static IEnumerable<string> Bones( byte[] mdl ) => Names( mdl ).Where( n => !n.Contains( '/' ) && !n.StartsWith( "atr" ) && !n.StartsWith( "shp" ) && ( n.StartsWith( "n_" ) || n.StartsWith( "j_" ) || n.StartsWith( "iv_" ) ) );

        private static JObject Setting( string type, JObject what ) => new() { ["Type"] = type, ["Manipulation"] = what };

        private static JObject Imc( Thing t, string slot, int variant, ImcEntry e ) {
            var what = new JObject { ["ObjectType"] = t.Type switch { 'e' => "Equipment", 'a' => "Accessory", 'w' => "Weapon", 'm' => "Monster", _ => "DemiHuman" }, ["PrimaryId"] = t.Model };
            if( t.Type is not ( 'e' or 'a' ) ) what["SecondaryId"] = t.Body;
            what["Variant"] = variant;
            if( t.Type is 'w' or 'm' ) what["BodySlot"] = "Body";
            else what["EquipSlot"] = slot;
            what["Entry"] = new JObject { ["MaterialId"] = e.Material, ["DecalId"] = e.Decal, ["VfxId"] = e.Effect, ["MaterialAnimationId"] = e.Animation, ["AttributeMask"] = e.Attributes & 0x3FF, ["SoundId"] = e.Attributes >> 10 };
            return Setting( "Imc", what );
        }

        private static Swap Make( Thing target, Thing source ) {
            if( Problem( target, source ) is { Length: > 0 } problem ) throw new ArgumentException( problem );
            var swap = new Swap { Target = target, Source = source };
            if( target.Creature ) Body( swap, target, source );
            else {
                foreach( var slot in Slots.GetValueOrDefault( target.Kind, [(0, "", "")] ) ) Piece( swap, target, source, slot );
                if( target.Off is { } off ) {
                    if( source.Off is { } other ) { if( off.Code != other.Code || off.Body != other.Body || off.Variant != other.Variant ) Piece( swap, off, other, (0, "", "") ); }
                    else swap.Notes.Add( $"{source.Name} 没有副手模型，{target.Name} 的副手保持原样¦{source.Name} has nothing in the other hand; that of {target.Name} stays" );
                }
                else if( source.Off != null ) swap.Notes.Add( $"{source.Name} 的副手模型带不过来：{target.Name} 只有一只手有模型¦{target.Name} has no other hand to show that of {source.Name}" );
            }
            if( swap.Files.Count == 0 ) throw new ArgumentException( "这两个的外观没有区别¦They look the same" );
            Sharing( swap );
            return swap;
        }

        /// <summary>Which other things change along.</summary>
        private static void Sharing( Swap swap ) {
            var target = swap.Target;
            var only = swap.Source is { } s && s.Code == target.Code && s.Body == target.Body; // just this variant
            string List( IEnumerable<Thing> found ) {
                var names = found.Select( t => t.Name ).Where( n => n != target.Name ).Distinct().ToList();
                return names.Count == 0 ? null : string.Join( "、", names.Take( 6 ) ) + ( names.Count > 6 ? $"…（{names.Count}）" : "" );
            }
            if( List( All().Where( t => t.Key == target.Key && ( !only || t.Variant == target.Variant ) ) ) is { } same ) swap.Notes.Add( $"用同一个模型的也会一起变：{same}¦These share the model and change too: {same}" );
            if( target.Creature && ( swap.Source == null || swap.Source.Code != target.Code ) && swap.Files.Keys.Any( f => f.Contains( "/skeleton/" ) )
                && List( All().Where( t => t.Code == target.Code && t.Body != target.Body ) ) is { } bones )
                swap.Notes.Add( $"这些和它共用骨架和动作，外形会变形，不要一起使用：{bones}¦These share its skeleton and will be deformed: {bones}" );
        }

        /// <summary>One piece: its models, the materials they name, its effect and its entries in the tables.</summary>
        private static void Piece( Swap swap, Thing target, Thing source, (int Part, string Suffix, string Slot) slot ) {
            var sameModel = target.Code == source.Code && target.Body == source.Body;
            var worn = target.Type is 'e' or 'a';
            List<byte[]> models = [];
            if( worn ) {
                foreach( var (race, name, gender) in GameTables.Races ) {
                    var (from, to) = (ModelPath( source, slot.Suffix, race ), ModelPath( target, slot.Suffix, race ));
                    int theirs = GameTables.Models( race, source.Type == 'a', source.Model ) >> slot.Part * 2 & 3, ours = GameTables.Models( race, target.Type == 'a', target.Model ) >> slot.Part * 2 & 3;
                    if( Read( from ) is { } data ) {
                        models.Add( data );
                        if( !sameModel && ( theirs & 2 ) != 0 ) swap.Files[to] = data;
                    }
                    if( theirs != ours ) swap.Settings.Add( Setting( "Eqdp", new() { ["Gender"] = gender, ["Race"] = name, ["SetId"] = target.Model, ["Slot"] = slot.Slot, ["Entry"] = theirs << slot.Part * 2 } ) );
                }
            }
            else if( Read( ModelPath( source, slot.Suffix ) ) is { } data ) {
                models.Add( data );
                if( !sameModel ) swap.Files[ModelPath( target, slot.Suffix )] = data;
            }
            if( models.Count == 0 ) throw new ArgumentException( $"游戏里没有 {source.Name} 的模型文件¦The game has no model file for {source.Name}" );

            var (own, other) = (Table( target ), Table( source ));
            var look = other?[source.Variant, slot.Part] ?? new ImcEntry( 1, 0, 0x3FF, 0, 0 );
            var variants = own == null ? [1] : sameModel ? new[] { target.Variant } : [.. Enumerable.Range( 0, own.Count + 1 )];
            int MaterialOf( int variant ) => own == null ? 1 : own[variant, slot.Part].Material;
            CopyMaterials( swap, target, source, models, look.Material, variants.Select( MaterialOf ).Append( MaterialOf( target.Variant ) ).Distinct().Where( m => m > 0 ) );

            // The effect: under its own number, or a free one when another slot of the set uses that
            byte effect = 0;
            if( look.Effect > 0 && Read( EffectPath( source, look.Effect ) ) is { } glow ) {
                var taken = own == null ? [] : own.All.Where( p => p != slot.Part ).SelectMany( p => Enumerable.Range( 0, own.Count + 1 ).Select( v => own[v, p].Effect ) ).ToHashSet();
                if( sameModel ) effect = look.Effect;
                else {
                    effect = !taken.Contains( look.Effect ) ? look.Effect : ( byte )Enumerable.Range( 1, 255 ).First( n => !taken.Contains( ( byte )n ) && Read( EffectPath( target, n ) ) == null );
                    swap.Files[EffectPath( target, effect )] = glow;
                }
            }
            if( own != null ) foreach( var v in variants ) {
                var now = own[v, slot.Part];
                var then = look with { Material = now.Material, Effect = effect };
                if( then != now ) swap.Settings.Add( Imc( target, slot.Slot, v, then ) );
            }

            if( target.Type == 'e' && !sameModel ) {
                if( slot.Part < 2 ) foreach( var (race, name, gender) in GameTables.Races )
                    if( GameTables.Skeleton( slot.Part == 0, race, source.Model ) is var extra && extra != GameTables.Skeleton( slot.Part == 0, race, target.Model ) )
                        swap.Settings.Add( Setting( "Est", new() { ["Gender"] = gender, ["Race"] = name, ["SetId"] = target.Model, ["Slot"] = slot.Slot, ["Entry"] = extra } ) );
                var mask = GameTables.HidesMask( slot.Part );
                if( ( GameTables.Hides( source.Model ) & mask ) is var hides && hides != ( GameTables.Hides( target.Model ) & mask ) )
                    swap.Settings.Add( Setting( "Eqp", new() { ["SetId"] = target.Model, ["Slot"] = slot.Slot, ["Entry"] = hides } ) );
                if( slot.Part == 0 && GameTables.Visor( source.Model ) is var visor && visor != GameTables.Visor( target.Model ) ) {
                    ulong Bits( int from, int count ) => visor >> from & ( 1ul << count ) - 1;
                    swap.Settings.Add( Setting( "Gmp", new() { ["SetId"] = target.Model, ["Entry"] = new JObject {
                        ["Enabled"] = Bits( 0, 1 ) != 0, ["Animated"] = Bits( 1, 1 ) != 0, ["RotationA"] = Bits( 2, 10 ), ["RotationB"] = Bits( 12, 10 ), ["RotationC"] = Bits( 22, 10 ), ["UnknownA"] = Bits( 32, 4 ), ["UnknownB"] = Bits( 36, 4 ),
                    } } ) );
                }
            }
            if( target.Type == 'w' && !sameModel && target.Model != source.Model ) CheckBones( swap, target, models );
        }

        private static void CheckBones( Swap swap, Thing target, IEnumerable<byte[]> models ) {
            var path = $"{Home( target )}/skeleton/base/b0001/skl_{target.Code}b0001.sklb";
            if( Read( path ) is not { } data ) return;
            var has = HavokSkeleton.FromSklb( data, path ).Names.ToHashSet();
            var missing = models.SelectMany( Bones ).Distinct().Where( b => !has.Contains( b ) ).ToList();
            if( missing.Count > 0 ) swap.Notes.Add( $"有 {missing.Count} 根骨骼 {target.Name} 的骨架里没有，这些部分可能会错位：{string.Join( ", ", missing.Take( 5 ) )}¦The skeleton of {target.Name} lacks {missing.Count} bones, so parts may sit wrong: {string.Join( ", ", missing.Take( 5 ) )}" );
        }

        // A character's own skin, face and so on, which is not the gear's to bring
        private static readonly Regex Skin = new( @"^/?mt_c\d{4}[bfhtz]\d{4}", RegexOptions.IgnoreCase );

        /// <summary>The game looks for a model's materials by name in the folder of whatever wears it, one folder a look.</summary>
        private static void CopyMaterials( Swap swap, Thing target, Thing source, IEnumerable<byte[]> models, int look, IEnumerable<int> folders ) {
            var to = folders.ToList();
            var names = models.SelectMany( Materials ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
            foreach( var name in names ) {
                if( name.TrimStart( '/' ).Contains( '/' ) ) continue; // a full path stays right
                var file = name.TrimStart( '/' );
                byte[] Material( string f ) => Read( $"{Root( source )}/material/v{look:0000}/{f}" ) ?? Read( $"{Root( source )}/material/v0001/{f}" );
                // Some races have a material of their own for the same model
                var all = file.StartsWith( "mt_c", StringComparison.OrdinalIgnoreCase ) && !Skin.IsMatch( file ) ? GameTables.Races.Select( r => $"mt_{r.Code}{file[8..]}" ).Append( file ).Distinct() : [file];
                var found = false;
                foreach( var f in all ) {
                    if( Material( f ) is not { } data ) continue;
                    found = true;
                    foreach( var folder in to ) {
                        var path = $"{Root( target )}/material/v{folder:0000}/{f}".ToLowerInvariant();
                        if( Read( path ) is not { } there || !there.AsSpan().SequenceEqual( data ) ) swap.Files[path] = data;
                    }
                    // An open mod's textures do not come by themselves when the game has files of the same name
                    foreach( var texture in MdlMaterials.Textures( data ) ) if( EffectMod.Original( texture ) is { } modded ) swap.Files[texture.ToLowerInvariant()] = System.IO.File.ReadAllBytes( modded );
                }
                if( !found && !Skin.IsMatch( file ) ) swap.Notes.Add( $"没有找到材质 {file}¦Material not found: {file}" );
            }
        }

        // ===== Creatures =====

        private static void Body( Swap swap, Thing target, Thing source ) {
            var parts = target.Type == 'd' ? Worn : [(0, "", "")];
            var any = false;
            foreach( var part in parts ) {
                var (from, to) = (Read( ModelPath( source, part.Suffix ) ) != null, Read( ModelPath( target, part.Suffix ) ) != null);
                if( from ) { Piece( swap, target, source, part ); any = true; }
                else if( to ) swap.Notes.Add( $"{source.Name} 没有对应的部件（{part.Suffix}），{target.Name} 的这一件会留着¦{source.Name} has no {part.Suffix} piece; that of {target.Name} stays" );
            }
            if( !any ) throw new ArgumentException( $"游戏里没有 {source.Name} 的模型文件¦The game has no model file for {source.Name}" );
            if( target.Code == source.Code ) return; // the same bones and animations

            // Bones, bind points, physics
            foreach( var (name, extension) in new[] { ("skl", "sklb"), ("eid", "eid"), ("phy", "phyb"), ("skl", "skp"), ("kdi", "kdb"), ("bnm", "bnmb") } ) {
                string At( Thing t ) => $"{Home( t )}/skeleton/base/b0001/{name}_{t.Code}b0001.{extension}";
                if( Read( At( source ) ) is { } data ) swap.Files[At( target )] = extension == "skp" && !Readable( data, At( source ) ) ? NoLookAt( data ) : data;
                else if( Read( At( target ) ) is { } left ) {
                    // One made for other bones would pull at the wrong ones
                    if( extension == "phyb" ) swap.Files[At( target )] = NoPhysics;
                    else if( extension == "skp" ) swap.Files[At( target )] = NoLookAt( left );
                }
            }
            foreach( var path in Animations( target ) ) {
                if( Animation( target, source, path, out var note ) is { } data ) swap.Files[path] = data;
                if( note != null && !swap.Notes.Contains( note ) ) swap.Notes.Add( note );
            }
            if( target.Kind == "mount" ) {
                if( source.Kind == "mount" ) Riders( swap, target, source );
                else swap.Notes.Add( $"{source.Name} 不是坐骑：人物的骑乘姿势和位置沿用 {target.Name} 的，可能对不准¦{source.Name} is no mount: the rider sits as on {target.Name}, which may not fit" );
            }
            if( Height( target ) is > 0 and var before && Height( source ) is > 0 and var after ) {
                after *= target.Size / 100f;
                before *= target.Size / 100f;
                if( after / before is > 1.6f or < 0.6f ) swap.Notes.Add( $"大小会变：原来高约 {before:0.0} 米，换后约 {after:0.0} 米¦It changes size: about {before:0.0} m tall before, {after:0.0} m after" );
            }
        }

        // As the game writes a physics file with nothing in it
        private static readonly byte[] NoPhysics = [0, 0, 0, 0, 12, 0, 0, 0, 12, 0, 0, 0];

        /// <summary>A few of the game's own look-at files are of a kind the editor cannot read, and an export would refuse them.</summary>
        private static bool Readable( byte[] data, string path ) {
            try { FormatRegistry.Parse( data, path, verify: false ).Dispose(); return true; }
            catch( Exception ) { return false; }
        }

        private static byte[] NoLookAt( byte[] skp ) {
            var isNew = skp.AsSpan( 4, 4 ).ToArray().Reverse().Select( b => b - '0' ).Aggregate( 0, ( a, d ) => a * 10 + d ) > 1000;
            var blank = new byte[isNew ? 0x20 : 0x1C];
            skp.AsSpan( 0, 8 ).CopyTo( blank );
            BitConverter.TryWriteBytes( blank.AsSpan( 12 ), blank.Length );
            return blank;
        }

        /// <summary>How tall the model stands, in metres.</summary>
        public static float Height( Thing t ) {
            try {
                float low = float.MaxValue, high = float.MinValue;
                foreach( var part in t.Type == 'd' ? Worn : [(0, "", "")] ) {
                    if( Read( ModelPath( t, part.Suffix ) ) is not { } data ) continue;
                    var model = MdlGeometry.FromBytes( data, ModelPath( t, part.Suffix ) );
                    foreach( var (p, _) in model.Triangles ) (low, high) = (Math.Min( low, p.Y ), Math.Max( high, p.Y ));
                }
                return high > low ? high - low : 0;
            }
            catch( Exception e ) { Dalamud.Error( e, "Model height" ); return 0; }
        }

        private static Dictionary<string, List<string>> listed;

        /// <summary>The animation files of a creature: those it always has, and the ones a list knows of.</summary>
        private static List<string> Animations( Thing t ) {
            if( listed == null ) {
                listed = [];
                try {
                    foreach( var (code, files) in JObject.Parse( System.IO.File.ReadAllText( Select.SelectDataUtils.NpcFilesPath ) ) ) listed[code] = [.. ( files["pap"] as JArray ?? [] ).Select( p => p.ToString() )];
                }
                catch( Exception e ) { Dalamud.Error( e, "Creature animations" ); }
            }
            return [.. new[] { "monster", "mount", "ornament" }.Select( n => $"{Home( t )}/animation/a0001/bt_common/resident/{n}.pap" ).Concat( listed.GetValueOrDefault( t.Code, [] ) ).Distinct().Where( Dalamud.GameFileExists )];
        }

        /// <summary>The source's animation for a file of the target's, with every clip the game may ask that file for.</summary>
        private static byte[] Animation( Thing target, Thing source, string path, out string note ) {
            note = null;
            var there = path.Replace( target.Code, source.Code );
            var data = Read( there );
            var needed = new PapClips( Read( path ), path ).Clips.Where( c => !c.IsFace ).Select( c => c.Name ).ToList();
            if( data == null ) {
                // It has no such file: its everyday animations do the job
                foreach( var name in path.EndsWith( "/mount.pap" ) ? new[] { "mount", "monster", "ornament" } : ["monster", "mount", "ornament"] )
                    if( data == null ) data = Read( there = $"{Home( source )}/animation/a0001/bt_common/resident/{name}.pap" );
                if( data == null ) return null;
                if( path.Contains( "/resident/" ) ) note = $"{source.Name} 缺少的动作用它自己的待机和跑步代替¦Movements {source.Name} lacks are filled in with its own idle and run";
            }
            PapEdit pap;
            try { pap = new PapEdit( data, there ); }
            catch( InvalidDataException ) { return data; }
            pap.ModelId = target.Model;
            foreach( var name in needed.Distinct() ) {
                if( pap.Clips.Any( c => c.Name == name ) || Substitute( name, [.. pap.Clips.Where( c => !c.IsFace ).Select( c => c.Name )] ) is not { } like ) continue;
                pap.Duplicate( pap.IndexOf( like ), name );
            }
            return pap.ToBytes();
        }

        /// <summary>The clip that comes closest to one that is missing. cbnm is out of battle, cbbm in battle; ones that are added to others are left out.</summary>
        public static string Substitute( string name, IReadOnlyList<string> has ) {
            if( name.Length < 6 || name.StartsWith( "cbfa" ) || name.Contains( "_add_" ) || has.Count == 0 ) return null;
            var rest = name[5..].Replace( "fmt_", "" );
            var tries = new List<string> { rest };
            if( rest.Contains( "02" ) && rest.Contains( "_lp" ) ) tries.AddRange( ["02f_lp0", "01f_lp0"] );
            else if( rest.Length > 2 && rest[0] == '0' && rest.Contains( "_lp" ) ) tries.AddRange( ["01f_lp0", "02f_lp0"] );
            tries.AddRange( ["id0", "idle", "id0_lp"] );
            var flying = name.Contains( "fmt_" );
            foreach( var t in tries ) foreach( var kind in new[] { name[..5], "cbnm_", "cbbm_" } ) foreach( var middle in flying ? new[] { "fmt_", "" } : ["", "fmt_"] )
                if( has.Contains( kind + middle + t ) ) return kind + middle + t;
            return has.FirstOrDefault( h => h.Contains( "_id" ) ) ?? has.FirstOrDefault( h => !h.StartsWith( "cbfa" ) && !h.Contains( "_add_" ) );
        }

        /// <summary>How people sit on a mount is in a file for each race and seat.</summary>
        private static void Riders( Swap swap, Thing target, Thing source ) {
            string At( string race, Thing t, string name ) => $"chara/human/{race}/animation/a0001/mt_{t.Code}/resident/{name}.pap";
            var seats = new[] { "mount" }.Concat( Enumerable.Range( 1, 8 ).Select( n => $"mount{n:00}" ) ).ToList();
            var ( Has, Found ) = (0, 0);
            foreach( var (race, _, _) in GameTables.Races ) foreach( var seat in seats ) {
                if( !Dalamud.GameFileExists( At( race, target, seat ) ) ) continue;
                Has++;
                byte[] data = null;
                string from = null;
                foreach( var r in CharacterSetup.Ancestry( race ) ) {
                    foreach( var name in new[] { seat, "mount", "mount01" } ) if( data == null && ( data = Read( At( r, source, name ) ) ) != null ) from = r;
                    if( data != null ) break;
                }
                if( data == null ) continue;
                Found++;
                swap.Files[At( race, target, seat )] = from == race ? data : SkillReplace.Retarget( data, At( from, source, seat ), from, race );
            }
            if( Has > Found ) swap.Notes.Add( $"有些种族的骑乘姿势沿用 {target.Name} 的¦Some races sit as on {target.Name}" );
        }

        // ===== A model of one's own =====

        private static Swap FromFile( Thing target, string model, string race = null, byte[] mdl = null, Dictionary<string, byte[]> brought = null ) {
            mdl ??= System.IO.File.ReadAllBytes( model );
            CheckModel( mdl );
            var swap = new Swap { Target = target, File = Path.GetFullPath( model ), FileTime = TimeOf( model ), FileRace = race };
            var worn = target.Type is 'e' or 'a';
            if( target.Type == 'd' ) throw new ArgumentException( "陆行鸟这类分件穿戴的模型还不能换成单个文件¦Creatures made of worn pieces cannot take a single file yet" );
            var slots = Slots.GetValueOrDefault( target.Kind, [(0, "", "")] );
            // A file for one hand's ring goes on that hand
            if( slots.Length > 1 && slots.Where( s => Path.GetFileNameWithoutExtension( model ).EndsWith( s.Suffix, StringComparison.OrdinalIgnoreCase ) ).ToArray() is { Length: 1 } hand ) slots = hand;
            foreach( var slot in slots ) {
                if( !worn ) swap.Files[ModelPath( target, slot.Suffix )] = mdl;
                else {
                    // Races that borrow from the one it was made for get it reshaped by the game, as long as they have none of their own
                    var made = race ?? NameRules.Race( Path.GetFileName( model ) );
                    if( made == "" ) made = null;
                    var bases = made != null ? new[] { made } : ["c0101", "c0201"];
                    foreach( var (wearer, name, gender) in GameTables.Races ) {
                        var from = CharacterSetup.Ancestry( wearer ).FirstOrDefault( bases.Contains );
                        if( from == null ) continue;
                        var own = GameTables.Models( wearer, target.Type == 'a', target.Model ) >> slot.Part * 2 & 3;
                        var then = wearer == from ? 3 : 0;
                        if( then == 3 ) swap.Files[ModelPath( target, slot.Suffix, wearer )] = mdl;
                        if( own != then ) swap.Settings.Add( Setting( "Eqdp", new() { ["Gender"] = gender, ["Race"] = name, ["SetId"] = target.Model, ["Slot"] = slot.Slot, ["Entry"] = then << slot.Part * 2 } ) );
                    }
                    if( made is not null and not "c0101" ) swap.Notes.Add( $"模型是给 {made} 做的，只有这个种族和借用它的种族会变¦The model is for {made}; only that race and those that borrow from it change" );
                }
                OwnMaterials( swap, target, model, mdl, Folders( target, slot ), brought );
            }
            if( target.Creature || target.Type == 'w' ) CheckBones( swap, target, [mdl] );
            Sharing( swap );
            return swap;
        }

        /// <summary>Materials and textures lying beside a model come along; ones named after other gear are taken from there.</summary>
        private static void OwnMaterials( Swap swap, Thing target, string model, byte[] mdl, List<int> folders, Dictionary<string, byte[]> brought = null ) {
            string Near( string name ) => Beside( model, name );
            foreach( var name in Materials( mdl ).Distinct( StringComparer.OrdinalIgnoreCase ) ) {
                var file = Path.GetFileName( name );
                if( name.TrimStart( '/' ).Contains( '/' ) || Skin.IsMatch( file ) ) continue;
                if( brought?.GetValueOrDefault( file.ToLowerInvariant() ) is { } given ) {
                    foreach( var f in folders ) swap.Files[$"{Root( target )}/material/v{f:0000}/{file}".ToLowerInvariant()] = given;
                    continue;
                }
                byte[] data = Near( file ) is { } local ? System.IO.File.ReadAllBytes( local ) : null;
                if( data == null && folders.All( f => Read( $"{Root( target )}/material/v{f:0000}/{file}" ) != null ) ) continue; // the target's own
                data ??= Borrowed( file );
                if( data == null ) { swap.Notes.Add( $"没有找到材质 {file}。把它放在模型旁边再试¦Material not found: {file}. Put it beside the model and try again" ); continue; }
                foreach( var f in folders ) swap.Files[$"{Root( target )}/material/v{f:0000}/{file}".ToLowerInvariant()] = data;
                foreach( var texture in MdlMaterials.Textures( data ) ) {
                    if( Near( Path.GetFileName( texture ) ) is { } picture ) swap.Files[texture.ToLowerInvariant()] = System.IO.File.ReadAllBytes( picture );
                    else if( Read( texture ) == null ) swap.Notes.Add( $"没有找到贴图 {Path.GetFileName( texture )}。把它放在模型旁边再试¦Texture not found: {Path.GetFileName( texture )}. Put it beside the model and try again" );
                }
            }
        }

        private static readonly Regex Owner = new( @"^mt_(?:c\d{4})?([eamwd])(\d{4})(?:([be])(\d{4}))?", RegexOptions.IgnoreCase );
        private static byte[] Borrowed( string file ) {
            if( Owner.Match( file ) is not { Success: true } m ) return null;
            var owner = new Thing( "", 0, "", char.ToLowerInvariant( m.Groups[1].Value[0] ), int.Parse( m.Groups[2].Value ), m.Groups[4].Success ? int.Parse( m.Groups[4].Value ) : 1, 1 );
            return Read( $"{Root( owner )}/material/v0001/{file}" );
        }

        // ===== Projects =====

        public static JObject ToJson( Thing t ) => t == null ? null : new() {
            ["kind"] = t.Kind, ["id"] = t.Id, ["name"] = t.Name, ["type"] = t.Type.ToString(), ["model"] = t.Model, ["body"] = t.Body, ["variant"] = t.Variant, ["about"] = t.About, ["icon"] = t.Icon, ["size"] = t.Size, ["off"] = ToJson( t.Off ),
        };
        public static Thing FromJson( JToken j ) => j is not JObject ? null : new( j["kind"]!.ToString(), ( uint )j["id"], j["name"]!.ToString(), j["type"]!.ToString()[0], ( int )j["model"], ( int )j["body"], ( int )j["variant"], j["about"]?.ToString() ?? "", ( uint? )j["icon"] ?? 0, ( int? )j["size"] ?? 100 ) { Off = FromJson( j["off"] ) };
    }
}
