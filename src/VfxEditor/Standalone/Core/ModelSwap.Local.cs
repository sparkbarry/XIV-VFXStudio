using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    // Files of one's own in place of a thing's: its models, materials and textures one by one
    public static partial class ModelSwap {
        /// <summary>One file a thing is made of. <paramref name="Role"/>: model, material, base, normal, mask, id, specular or other.</summary>
        /// <param name="Race">Whose model it is, for gear.</param>
        /// <param name="Look">The number of the look the material belongs to.</param>
        /// <param name="Data">Null when something asks for it and it is nowhere.</param>
        public sealed record Part( string Role, string Path, string Race, int Look, byte[] Data ) {
            public string Name => System.IO.Path.GetFileName( Path );
            public bool Picture => Role is not ("model" or "material");
        }

        private static byte[] Now( string path ) => FileOf( path ) ?? Read( path );
        private static Swap Made( Thing t ) => Swaps.LastOrDefault( s => s.Target.Key == t.Key );

        /// <summary>What a thing is made of now, in the look it has.</summary>
        public static List<Part> Parts( Thing thing ) {
            var swap = Made( thing );
            var parts = new List<Part>();
            bool Has( string path ) => parts.Any( p => p.Path == path );
            foreach( var t in new[] { thing, thing.Off }.Where( t => t != null ) ) foreach( var slot in t.Type == 'd' ? Worn : Slots.GetValueOrDefault( t.Kind, [(0, "", "")] ) ) {
                var models = ( t.Type is 'e' or 'a' ? GameTables.Races.Select( r => (r.Code, Path: ModelPath( t, slot.Suffix, r.Code )) ) : [("", ModelPath( t, slot.Suffix ))] )
                    .Select( m => new Part( "model", m.Path, m.Item1, 0, Now( m.Path ) ) ).Where( m => m.Data != null && !Has( m.Path ) ).ToList();
                parts.AddRange( models );
                var look = LookOf( swap, t, slot );
                foreach( var model in models ) foreach( var name in Materials( model.Data ).Select( n => n.TrimStart( '/' ) ) ) {
                    if( name.Contains( '/' ) || Skin.IsMatch( name ) ) continue;
                    var path = $"{Root( t )}/material/v{look:0000}/{name}".ToLowerInvariant();
                    if( Has( path ) ) continue;
                    var data = Now( path );
                    // The game's own models name some that are not there; one's own model needs its materials
                    if( data == null && swap?.Files.ContainsKey( model.Path ) != true ) continue;
                    parts.Add( new( "material", path, "", look, data ) );
                    if( data == null ) continue;
                    foreach( var texture in MdlMaterials.Textures( data ).Select( x => x.ToLowerInvariant() ) ) {
                        if( texture.StartsWith( "chara/common/" ) || texture.StartsWith( "common/" ) || !texture.Contains( '/' ) || Has( texture ) ) continue;
                        var picture = Now( texture );
                        if( picture != null || swap?.Files.ContainsKey( path ) == true ) parts.Add( new( RoleOf( texture ), texture, "", look, picture ) );
                    }
                }
            }
            string[] order = ["base", "normal", "mask", "id", "specular", "other", "material", "model"];
            return [.. parts.OrderBy( p => Array.IndexOf( order, p.Role ) )];
        }

        // Where the look's materials are; a swap may have given it another
        private static int LookOf( Swap swap, Thing t, (int Part, string Suffix, string Slot) slot ) {
            var given = swap?.Settings.FirstOrDefault( s => s["Type"]?.ToString() == "Imc" && s["Manipulation"] is { } m && ( int? )m["PrimaryId"] == t.Model && ( int? )m["Variant"] == t.Variant
                && ( t.Type is 'w' or 'm' ? ( int? )m["SecondaryId"] == t.Body : m["EquipSlot"]?.ToString() == slot.Slot ) );
            var look = given != null ? ( int )given["Manipulation"]["Entry"]["MaterialId"] : Table( t )?[t.Variant, slot.Part].Material ?? 1;
            return look > 0 ? look : 1;
        }

        // The game's own endings, whatever the rules for other files are
        private static string RoleOf( string texture ) => Path.GetFileNameWithoutExtension( texture ).Split( '_' )[^1] switch {
            "base" or "d" => "base", "norm" or "n" => "normal", "mask" or "m" => "mask", "id" => "id", "s" => "specular", _ => "other",
        };

        public static bool Fits( Part part, string file ) => part.Picture ? TexImport.Is( file ) : Path.GetExtension( file ).Equals( Path.GetExtension( part.Path ), StringComparison.OrdinalIgnoreCase );

        /// <summary>Where a file goes: in place of <paramref name="Part"/>, or, for a model that is for more than one of them, as the whole model of <paramref name="Race"/> ("" for every race). Neither: its name does not say.</summary>
        public sealed record Place( string File, Part Part, string Race = null );

        /// <summary>What each file is meant for, by its name: the same name as a part, or what the naming rules make of it. No part is given twice.</summary>
        /// <param name="names">What a file was called, when that is not in its path.</param>
        public static List<Place> Match( List<Part> parts, IEnumerable<string> files, Func<string, string> names = null ) {
            var all = files.Select( f => (File: f, Name: Path.GetFileName( names?.Invoke( f ) ?? f )) ).ToList();
            var places = new Dictionary<string, Place>();
            bool Free( Part p ) => !places.Values.Any( x => x.Part?.Path == p.Path );
            foreach( var exact in new[] { true, false } ) foreach( var (file, name) in all.Where( f => !places.ContainsKey( f.File ) ) ) {
                var fit = parts.Where( p => Fits( p, name ) ).ToList();
                Part part = null;
                if( exact ) part = fit.Find( p => Path.GetFileNameWithoutExtension( p.Path ).Equals( Path.GetFileNameWithoutExtension( name ), StringComparison.OrdinalIgnoreCase ) );
                else if( TexImport.Is( name ) ) {
                    var role = NameRules.Texture( name );
                    if( role != "other" ) part = fit.Where( p => p.Role == role ).ToList() is [var only] ? only : null;
                }
                else if( name.EndsWith( ".mdl", StringComparison.OrdinalIgnoreCase ) ) {
                    var race = NameRules.Race( name );
                    if( fit is [{ Race: "" } whole] ) part = whole;
                    else if( ( part = fit.Find( p => p.Race == race && race != null ) ) == null && fit.Count > 0 ) { places[file] = new( file, null, race ?? "" ); continue; }
                }
                else if( fit is [var one] ) part = one;
                if( part != null && Free( part ) ) places[file] = new( file, part );
            }
            return [.. all.Select( f => places.GetValueOrDefault( f.File ) ?? new( f.File, null ) )];
        }

        /// <summary>A local file as the game wants it at a part's place.</summary>
        public static byte[] Convert( Part part, string file ) {
            if( part.Picture ) return TexImport.Convert( file, part.Path, part.Data );
            var data = System.IO.File.ReadAllBytes( file );
            if( part.Role == "model" ) CheckModel( data );
            else {
                try { if( BitConverter.ToUInt32( data ) >> 16 != 0x0103 || MdlMaterials.Textures( data ).Any( t => t.Contains( '\uFFFD' ) ) ) throw new InvalidDataException(); }
                catch( Exception ) { throw new ArgumentException( $"{Path.GetFileName( file )} 不是能用的 .mtrl 材质文件¦{Path.GetFileName( file )} is not a usable .mtrl material" ); }
            }
            return data;
        }

        private static void CheckModel( byte[] mdl ) {
            using var stream = new BinaryReader( new MemoryStream( mdl ) );
            try { new Formats.MdlFormat.MdlFile( stream, false ).Dispose(); }
            catch( Exception ) { throw new ArgumentException( "这不是能用的 .mdl 模型文件¦This is not a usable .mdl model" ); }
        }

        /// <summary>The materials and textures a model needs at a part's place that are not there: the ones beside it, or the game's own of the gear it was made from.</summary>
        public static (Dictionary<string, byte[]> Files, List<string> Notes) Along( Thing thing, Part part, string file ) {
            var found = new Swap { Target = thing };
            if( part.Role != "model" ) return (found.Files, found.Notes);
            foreach( var t in new[] { thing, thing.Off }.Where( t => t != null && part.Path.StartsWith( Root( t ) + "/", StringComparison.OrdinalIgnoreCase ) ).Take( 1 ) ) {
                var slots = t.Type == 'd' ? Worn : Slots.GetValueOrDefault( t.Kind, [(0, "", "")] );
                var slot = slots.FirstOrDefault( s => s.Suffix.Length > 0 && Path.GetFileNameWithoutExtension( part.Path ).EndsWith( s.Suffix, StringComparison.OrdinalIgnoreCase ), slots[0] );
                var table = Table( t );
                var folders = ( table == null ? [1] : Enumerable.Range( 0, table.Count + 1 ).Select( v => ( int )table[v, slot.Part].Material ) ).Append( LookOf( Made( thing ), t, slot ) ).Distinct().Where( f => f > 0 ).ToList();
                OwnMaterials( found, t, file, System.IO.File.ReadAllBytes( file ), folders );
            }
            return (found.Files, found.Notes);
        }

        /// <summary>Puts a local file, already converted, in place of a part; what comes along with a model leaves with it.</summary>
        public static void Put( Thing thing, string path, string file, byte[] data, Dictionary<string, byte[]> along ) {
            Put( thing, path, file, data );
            var (from, local) = (Path.GetFullPath( file ), Made( thing )!.Local);
            foreach( var (other, bytes) in along ) if( !local.TryGetValue( other, out var there ) || there.File == from ) Put( thing, other, file, bytes );
        }

        /// <summary>Puts a local file, already converted, in place of a part.</summary>
        public static void Put( Thing thing, string path, string file, byte[] data ) {
            path = path.ToLowerInvariant();
            var swap = Made( thing );
            if( swap == null ) {
                Swaps.Add( swap = new Swap { Target = thing } );
                Sharing( swap );
            }
            if( !swap.Local.ContainsKey( path ) ) swap.Under[path] = swap.Files.GetValueOrDefault( path );
            swap.Files[path] = data;
            swap.Local[path] = (Path.GetFullPath( file ), TimeOf( file ));
            SkillReplace.Rewrite( path );
            Forget();
        }

        public static void TakeBack( Thing thing, string path ) {
            if( Made( thing ) is not { } swap || !swap.Local.Remove( path, out var gone ) ) return;
            swap.Under.Remove( path, out var under );
            if( under == null ) swap.Files.Remove( path ); else swap.Files[path] = under;
            // The materials that came with a model go once no part uses that model
            if( path.EndsWith( ".mdl" ) && !swap.Local.Any( l => l.Key.EndsWith( ".mdl" ) && l.Value.File == gone.File ) )
                foreach( var other in swap.Local.Where( l => l.Value.File == gone.File ).Select( l => l.Key ).ToList() ) TakeBack( thing, other );
            if( swap.OnlyLocal && swap.Local.Count == 0 ) Swaps.Remove( swap );
            SkillReplace.Rewrite( path );
            Forget();
        }

        /// <summary>The local files of an earlier swap stay when only the model under them is another.</summary>
        public static void Carry( Swap from, Swap to ) {
            var gone = GearImport.PicturesOf( from ); // the settings of the new one say which of these there are
            foreach( var (path, local) in from.Local ) if( !gone.Contains( path ) && !to.Files.ContainsKey( path ) ) { Put( to.Target, path, local.File, from.Files[path] ); to.Local[path] = local; }
        }

        private static void Forget() {
            EffectMod.ForgetTextures();
            Changed();
        }

        public static DateTime TimeOf( string file ) => System.IO.File.Exists( file ) ? System.IO.File.GetLastWriteTimeUtc( file ) : default;

        /// <summary>Takes the parts out to a folder, textures as .png, so that they can be edited and dropped back.</summary>
        public static int Export( IEnumerable<Part> parts, string folder ) {
            var count = 0;
            foreach( var part in parts.Where( p => p.Data != null ) ) { ExportOne( part, Path.Combine( folder, ExportName( part ) ) ); count++; }
            return count;
        }
        public static string ExportName( Part part ) => part.Picture ? Path.ChangeExtension( part.Name, ".png" ) : part.Name;
        public static void ExportOne( Part part, string to ) {
            SlotFxMod.BeforeWrite( to );
            if( part.Picture && !TexImport.IsGame( to ) ) TexImport.SavePng( part.Path, part.Data, to );
            else System.IO.File.WriteAllBytes( to, part.Data );
        }

        /// <summary>Whether a file is just what the part is already.</summary>
        public static bool Same( Part part, string file ) => part.Data != null && ( part.Picture ? TexImport.Same( file, part.Data ) : System.IO.File.ReadAllBytes( file ).AsSpan().SequenceEqual( part.Data ) );

        // ===== What a file name says =====

        private static readonly Regex Named = new( @"^(?:v\d\d_)?(?:mt_)?(?:(?:c\d{4})?([ea])(\d{4})_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)|([wm])(\d{4})b(\d{4}))(?=[_.])", RegexOptions.IgnoreCase );

        /// <summary>The thing a file belongs to by its name, such as c0201e0002_top.mdl; null when it does not say.</summary>
        public static Thing Guess( string file ) {
            if( Named.Match( Path.GetFileName( file ) ) is not { Success: true } m ) return null;
            if( m.Groups[1].Success ) {
                var kind = Slots.First( s => s.Value.Any( x => x.Suffix == m.Groups[3].Value.ToLowerInvariant() ) ).Key;
                return All().Find( t => t.Kind == kind && t.Model == int.Parse( m.Groups[2].Value ) );
            }
            return All().Find( t => char.ToLowerInvariant( m.Groups[4].Value[0] ) == t.Type && t.Model == int.Parse( m.Groups[5].Value ) && t.Body == int.Parse( m.Groups[6].Value ) );
        }

        /// <summary>The game path a file's name stands for, "" when that is not certain. A picture stands for the texture of the same name.</summary>
        public static string PathOf( string file ) {
            if( Named.Match( Path.GetFileName( file ) ) is not { Success: true } m ) return "";
            var root = m.Groups[1].Success ? $"chara/{( char.ToLowerInvariant( m.Groups[1].Value[0] ) == 'e' ? "equipment/e" : "accessory/a" )}{m.Groups[2].Value}"
                : $"chara/{( char.ToLowerInvariant( m.Groups[4].Value[0] ) == 'w' ? "weapon/w" : "monster/m" )}{m.Groups[5].Value}/obj/body/b{m.Groups[6].Value}";
            var name = Path.GetFileName( file ).ToLowerInvariant();
            if( TexImport.Is( file ) ) return Known( $"{root}/texture/{Path.ChangeExtension( name, ".tex" )}" );
            if( name.EndsWith( ".mdl" ) ) return Known( $"{root}/model/{name}" );
            // Several looks have a material of the same name
            return name.EndsWith( ".mtrl" ) && Enumerable.Range( 1, 99 ).Select( v => Known( $"{root}/material/v{v:0000}/{name}" ) ).Where( p => p.Length > 0 ).ToList() is [var only] ? only : "";
            static string Known( string path ) => Dalamud.GameFileExists( path ) ? path : "";
        }
    }
}
