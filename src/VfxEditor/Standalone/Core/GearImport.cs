using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// A glTF or FBX model on its way to standing in for a piece of gear: whose body it is for, which of the game's materials each of its
    /// materials becomes, the pictures those get, and which of the game's bones its bones are. <see cref="Read"/> looks the file over and fills
    /// in what it can tell, <see cref="Make"/> makes the swap. <see cref="ModelBuild"/> does the turning into a .mdl.
    /// </summary>
    public sealed class GearImport {
        /// <summary>A picture packed into the model file, not one lying on the disk.</summary>
        public const string Packed = "*";

        public sealed class Material {
            /// <summary>What the file calls it.</summary>
            public string Name = "";
            /// <summary>The game's material it goes by: a file name, or the full path of a .mtrl of one's own.</summary>
            public string Uses = "";
            /// <summary>A copy of that one, under a name of its own and with pictures of its own.</summary>
            public bool Own;
            public string OwnName = "";
            /// <summary>base, normal, mask, id or specular, and the file for it, or <see cref="Packed"/>.</summary>
            public Dictionary<string, string> Pictures = [];

            /// <summary>The character's own skin, which looks as the character does.</summary>
            public bool Skin;
            /// <summary>Named after a material of the game's in the file, so nothing needs saying.</summary>
            public bool Known;
            public List<string> Objects = [];
            public int Triangles;
            public Dictionary<string, (string Name, byte[] Data)> InFile = [];
        }

        public readonly ModelSwap.Thing Target;
        public readonly string File;
        /// <summary>Whose body it was made on; "" for everyone's. Null for what is not worn.</summary>
        public string Race;
        /// <summary>The bone for objects bound to none.</summary>
        public string Bone;
        /// <summary>Bones of the file that are named otherwise, and the game's they stand for.</summary>
        public Dictionary<string, string> Bones = [];
        public List<Material> Materials = [];
        public string Blender;

        // ===== What Read found =====

        public ModelBuild.Result Result { get; private set; }
        /// <summary>Why there is no model yet.</summary>
        public string Error { get; private set; }
        public bool NeedsBone { get; private set; }
        public bool NeedsBlender { get; private set; }
        /// <summary>The file's bones that are not the game's, with where their weights go for now.</summary>
        public Dictionary<string, string> Strangers { get; private set; } = [];
        /// <summary>The race whose bones rest where the file's do, when the one chosen's do not.</summary>
        public string BetterRace { get; private set; }
        /// <summary>The materials of the gear it stands in for.</summary>
        public Dictionary<string, byte[]> Gear { get; private set; } = [];
        /// <summary>The game's bones to choose from.</summary>
        public List<string> GameBones { get; private set; } = [];

        private bool raceSaid;
        private string gamePath, glb;
        private DateTime glbTime;
        private byte[] like;
        private readonly Dictionary<string, (DateTime Time, byte[] Data)> local = [];

        /// <summary>A race's skeleton, null when there is none to be had. The checks put their own here.</summary>
        public static Func<string, HavokSkeleton> SkeletonOf = code => Dalamud.DataManager == null ? null : CharacterSetup.LoadSkeleton( code, vanilla: true );

        public static bool Is( string file ) => Path.GetExtension( file ).ToLowerInvariant() is ".glb" or ".gltf" or ".fbx";
        public const string Patterns = "*.glb;*.gltf;*.fbx";

        private bool Worn => Target.Type is 'e' or 'a';

        public GearImport( ModelSwap.Thing target, string file, JObject saved = null ) {
            if( target.Type == 'd' ) throw new ArgumentException( "陆行鸟这类分件穿戴的模型还不能换成单个文件¦Creatures made of worn pieces cannot take a single file yet" );
            (Target, File) = (target, Path.GetFullPath( file ));
            var named = Worn ? NameRules.Race( Path.GetFileName( file ) ) : null;
            (Race, raceSaid) = (Worn ? named ?? "" : null, named != null);
            if( saved == null ) return;
            if( Worn && saved["race"]?.ToString() is { } race ) (Race, raceSaid) = (race, true);
            Bone = saved["bone"]?.ToString();
            Bones = Strings( saved["bones"] );
            foreach( var m in saved["materials"] as JArray ?? [] )
                Materials.Add( new() { Name = m["name"]?.ToString() ?? "", Uses = m["uses"]?.ToString() ?? "", Own = ( bool? )m["own"] ?? false, OwnName = m["ownName"]?.ToString() ?? "", Pictures = Strings( m["pictures"] ) } );
        }
        private static Dictionary<string, string> Strings( JToken of ) => ( of as JObject )?.Properties().ToDictionary( p => p.Name, p => p.Value.ToString() ) ?? [];

        /// <summary>The import a swap was made by, with the pictures given or taken away since in the list of its files.</summary>
        public static GearImport Of( ModelSwap.Swap swap ) {
            var import = new GearImport( swap.Target, swap.File, swap.Import );
            foreach( var m in import.Materials.Where( m => m.Own ) ) foreach( var role in Roles ) {
                if( swap.Local.TryGetValue( import.PicturePath( m, role ), out var there ) ) m.Pictures[role] = there.File;
                else if( m.Pictures.GetValueOrDefault( role ) is { } was && was != Packed ) m.Pictures.Remove( role );
            }
            return import;
        }

        /// <summary>The paths the pictures of a swap's own materials have, given or not.</summary>
        public static HashSet<string> PicturesOf( ModelSwap.Swap swap ) {
            if( swap.Import == null ) return [];
            var import = new GearImport( swap.Target, swap.File, swap.Import );
            return [.. import.Materials.Where( m => m.OwnName.Length > 0 ).SelectMany( m => Roles.Select( r => import.PicturePath( m, r ) ) )];
        }

        private JObject Save() => new() {
            ["race"] = Race, ["bone"] = Bone, ["bones"] = JObject.FromObject( Bones ),
            ["materials"] = new JArray( Materials.Select( m => new JObject { ["name"] = m.Name, ["uses"] = m.Uses, ["own"] = m.Own, ["ownName"] = m.OwnName, ["pictures"] = JObject.FromObject( m.Pictures ) } ) ),
        };

        public void ChooseRace( string race ) => (Race, raceSaid) = (race, true);

        // ===== Looking it over =====

        /// <summary>Reads the file with what is chosen so far. What is wrong with it is in <see cref="Error"/> and <see cref="Problems"/>, not thrown.</summary>
        public void Read() {
            (Result, Error, NeedsBone, NeedsBlender, Strangers, BetterRace) = (null, null, false, false, [], null);
            lock( local ) local.Clear();
            try {
                Look();
                if( BetterRace != null && !raceSaid ) { Race = BetterRace; BetterRace = null; Look(); }
            }
            catch( ModelBuild.BonesException e ) {
                Error = e.Message;
                Strangers = e.Bones.ToDictionary( b => b, _ => "" );
            }
            catch( ModelBuild.UnboundException e ) { (Error, NeedsBone) = (e.Message, true); }
            catch( Exception e ) when( e is ArgumentException or IOException or InvalidDataException or InvalidOperationException or TimeoutException ) { Error = e.Message; }
        }

        private string Body => Race is null or "" ? "c0101" : Race;

        private HavokSkeleton Skeleton( string code ) {
            try { return SkeletonOf( code ); }
            catch( Exception ) { return null; }
        }

        private void Look() {
            (gamePath, like) = ModelSwap.OwnModel( Target, Body, File );
            Gear = ModelSwap.GearMaterials( Target, like, File );
            var skeleton = Skeleton( Worn ? Body : Target.Code );
            GameBones = [.. ( skeleton?.Names ?? [] ).Concat( ModelSwap.BonesOf( like ) ).Distinct()];
            if( GameBones.Count == 0 && Worn ) GameBones = [.. BvhImport.GameBones];
            GameBones.Sort( StringComparer.Ordinal );
            ModelBuild.Result result;
            try { result = Build( skeleton ); }
            catch( ModelBuild.UnboundException ) when( Bone == null && Usual() is { } bone ) { Bone = bone; result = Build( skeleton ); }
            Strangers = result.Strangers;
            if( skeleton != null && Worn && Off( result, skeleton ) is > 0 and var off )
                BetterRace = GameTables.Races.Select( r => r.Code ).Where( r => r != Body ).Select( r => (Race: r, Bones: Skeleton( r )) ).Where( r => r.Bones != null ).Select( r => (r.Race, Off: Off( result, r.Bones )) )
                    .Where( r => r.Off * 4 < off ).OrderBy( r => r.Off ).FirstOrDefault().Race;
            // What was said of a material stays with it
            var kept = Materials;
            Materials = [];
            foreach( var source in result.Sources ) {
                var m = kept.Find( k => k.Name == source.Name );
                var fresh = m == null;
                m ??= new() { Name = source.Name };
                (m.Objects, m.Triangles, m.InFile) = (source.Objects, source.Triangles, source.Pictures);
                Materials.Add( m );
                Place( m, fresh );
            }
            Result = result;
        }

        private static int Off( ModelBuild.Result result, HavokSkeleton skeleton ) {
            var rest = skeleton.WorldMatrices();
            return result.Rest.Count( b => skeleton.IndexOf( b.Key ) is >= 0 and var i && Vector3.Distance( rest[i].Translation, b.Value ) > 0.02f );
        }

        // What is worn on the head turns with it, and so on; a body or legs have no one bone
        private string Usual() => Target.Kind switch {
            "head" or "ears" => "j_kao", "neck" => "j_kubi",
            _ when !Worn => ModelSwap.BonesOf( like ).FirstOrDefault() ?? GameBones.FirstOrDefault(),
            _ => null,
        };

        private ModelBuild.Result Build( HavokSkeleton skeleton, Dictionary<string, string> materials = null ) =>
            ModelBuild.Build( Readable(), new() { For = gamePath, Like = like, Bone = Bone, Skeleton = skeleton, Bones = Bones, Materials = materials ?? [] } );

        private string Readable() {
            if( !ModelFbx.Is( File ) ) return File;
            var time = ModelSwap.TimeOf( File );
            if( glb != null && glbTime == time && System.IO.File.Exists( glb ) ) return glb;
            var blender = FbxImport.FindBlender( Blender );
            NeedsBlender = blender == null;
            Clean();
            var made = Path.Combine( StudioPaths.FbxTempDir, $"{Guid.NewGuid():N}.glb" );
            ModelFbx.ToGlb( File, made, blender );
            (glb, glbTime) = (made, time);
            return glb;
        }

        /// <summary>Removes the file an FBX was turned into on the way.</summary>
        public void Clean() {
            try { if( glb != null ) System.IO.File.Delete( glb ); } catch( Exception ) { }
            glb = null;
        }

        // ===== Materials =====

        public static readonly string[] Roles = ["base", "normal", "mask", "id", "specular"];

        /// <summary>The first guess at what a material of the file becomes.</summary>
        private void Place( Material m, bool fresh ) {
            var name = Path.GetFileName( m.Name.Trim().Replace( '\\', '/' ) ).ToLowerInvariant();
            if( !name.EndsWith( ".mtrl" ) ) name += ".mtrl";
            m.Skin = ModelSwap.IsSkin( name );
            m.Known = m.Skin || name.StartsWith( "mt_" ) && ( Gear.ContainsKey( name ) || ModelSwap.GameMaterial( Target, name ) != null || ModelSwap.Beside( File, name ) != null );
            if( !fresh ) return;
            if( m.Known ) { m.Uses = name; return; }
            m.Uses = Gear.Keys.FirstOrDefault( g => !Materials.Any( o => o != m && o.Uses == g ) ) ?? "";
            if( m.Uses.Length == 0 && Gear.Count > 0 ) (m.Uses, m.Own) = (Gear.Keys.First(), true); // more materials than the gear has
            foreach( var (role, file) in Near( m ) ) Give( m, role, file );
            foreach( var role in m.InFile.Keys ) if( Slots( m ).ContainsKey( role ) && !m.Pictures.ContainsKey( role ) ) Give( m, role, Packed );
        }

        // Pictures beside the model, named after the material: Cloth_n.png
        private IEnumerable<(string Role, string File)> Near( Material m ) {
            var folder = Path.GetDirectoryName( File )!;
            foreach( var file in new[] { folder, Path.Combine( folder, "texture" ), Path.Combine( folder, "textures" ) }.Where( Directory.Exists ).SelectMany( Directory.GetFiles ).Where( TexImport.Is ).Order() )
                if( Meant( m, file ) is { } role && Slots( m ).ContainsKey( role ) && !m.Pictures.ContainsKey( role ) ) yield return (role, file);
        }

        private static string Meant( Material m, string file ) {
            var stem = Path.GetFileNameWithoutExtension( file );
            return m.Name.Length > 0 && stem.Length > m.Name.Length && stem.StartsWith( m.Name, StringComparison.OrdinalIgnoreCase ) && !char.IsLetterOrDigit( stem[m.Name.Length] ) && NameRules.Texture( file ) is not "other" and var role ? role : null;
        }

        /// <summary>The material as the game or the user's file has it; null when it is nowhere.</summary>
        public byte[] Template( Material m ) {
            if( Path.IsPathRooted( m.Uses ) ) return Local( m.Uses );
            if( m.Uses.Length == 0 || Gear.ContainsKey( m.Uses ) ) return Gear.GetValueOrDefault( m.Uses );
            lock( local ) {
                if( !local.TryGetValue( m.Uses, out var game ) ) local[m.Uses] = game = (default, ModelSwap.GameMaterial( Target, m.Uses ));
                if( game.Data != null ) return game.Data;
            }
            return Local( ModelSwap.Beside( File, m.Uses ) );
        }

        // Asked for every frame, so read once for each time it is saved
        private byte[] Local( string file ) {
            if( file == null || !System.IO.File.Exists( file ) ) return null;
            var time = ModelSwap.TimeOf( file );
            lock( local ) {
                if( local.TryGetValue( file, out var there ) && there.Time == time ) return there.Data;
                byte[] data = null;
                try { data = System.IO.File.ReadAllBytes( file ); MdlMaterials.Textures( data ); }
                catch( Exception ) { data = null; }
                local[file] = (time, data);
                return data;
            }
        }

        /// <summary>The kinds of pictures a material has a place for, and what is there now.</summary>
        public Dictionary<string, string> Slots( Material m ) {
            var found = new Dictionary<string, string>();
            if( Template( m ) is { } data ) foreach( var path in MdlMaterials.Textures( data ) ) if( ModelSwap.Role( path ) is not "other" and var role ) found.TryAdd( role, path );
            return found;
        }

        /// <summary>A texture as the game has it; the same bytes each time it is asked for.</summary>
        public byte[] Untouched( string texture ) {
            lock( local ) {
                if( !local.TryGetValue( texture, out var there ) ) local[texture] = there = (default, ModelSwap.Untouched( texture ));
                return there.Data;
            }
        }

        /// <summary>Which of the game's materials it goes by; pictures there is no place for any more are let go.</summary>
        public void Use( Material m, string uses, bool own ) {
            (m.Uses, m.Own) = (uses, own || Path.IsPathRooted( uses ));
            var slots = Slots( m );
            if( !m.Own ) m.Pictures.Clear();
            else foreach( var role in m.Pictures.Keys.Where( r => !slots.ContainsKey( r ) ).ToList() ) m.Pictures.Remove( role );
        }

        /// <summary>A picture for a material, which then is one of its own; null takes it away again.</summary>
        public void Give( Material m, string role, string file ) {
            if( file == null ) { m.Pictures.Remove( role ); return; }
            m.Pictures[role] = file == Packed ? file : Path.GetFullPath( file );
            m.Own = true;
        }

        /// <summary>Puts pictures and materials where their names say. What it could not place is returned.</summary>
        public List<string> Take( IEnumerable<string> files ) {
            var left = new List<string>();
            var open = Materials.Where( m => !m.Skin ).ToList();
            foreach( var file in files.OrderBy( TexImport.Is ) ) { // materials say which pictures there are places for
                var stem = Path.GetFileNameWithoutExtension( file );
                if( Path.GetExtension( file ).Equals( ".mtrl", StringComparison.OrdinalIgnoreCase ) ) {
                    if( ( open.Find( m => m.Name.Equals( stem, StringComparison.OrdinalIgnoreCase ) ) ?? ( open.Count == 1 ? open[0] : null ) ) is { } material && Local( file ) != null ) Use( material, Path.GetFullPath( file ), true );
                    else left.Add( file );
                    continue;
                }
                var role = NameRules.Texture( file );
                var to = open.Where( m => Meant( m, file ) != null ).MaxBy( m => m.Name.Length ) ?? ( open.Count == 1 ? open[0] : null );
                if( TexImport.Is( file ) && to != null && Slots( to ).ContainsKey( role ) ) Give( to, role, file );
                else left.Add( file );
            }
            return left;
        }

        private string Stem => $"{Path.GetFileNameWithoutExtension( gamePath ?? ModelSwap.OwnModel( Target, Body, File ).Path )}";

        private string PicturePath( Material m, string role ) =>
            $"{ModelSwap.TextureFolder( Target )}/v01_{Path.GetFileNameWithoutExtension( m.OwnName )[3..]}_{role switch { "normal" => "norm", "specular" => "s", _ => role }}.tex".ToLowerInvariant();

        // The first letter that neither the gear nor another material has; it stays once given, since pictures are named after it
        private void Christen( Material m ) {
            if( m.OwnName.Length > 0 ) return;
            var taken = Materials.SelectMany( o => new[] { o.OwnName, Path.GetFileName( o.Uses ) } ).ToHashSet( StringComparer.OrdinalIgnoreCase );
            m.OwnName = Enumerable.Range( 0, 26 * 27 ).Select( i => $"mt_{Stem}_{( i < 26 ? "" : ( char )( 'a' + i / 26 - 1 ) )}{( char )( 'a' + i % 26 )}.mtrl".ToLowerInvariant() ).First( n => !taken.Contains( n ) && !ModelSwap.HasMaterial( Target, n ) );
        }

        // ===== What is wrong =====

        public static string RoleName( string role ) => NameRules.All.Find( r => r.Id == role )?.Name ?? role;
        public static string RaceName( string race ) => race is null or "" ? "所有种族¦every race" : NameRules.All.Find( r => r.Id == race )?.Name ?? race;
        private static string Zh( string s ) => s.Split( '¦' )[0];
        private static string En( string s ) => s.Split( '¦' )[^1];

        /// <summary>What does not come over as it is in the file, the weightiest first, and what can be done.</summary>
        public List<ModelBuild.Problem> Problems() {
            var all = new List<ModelBuild.Problem>();
            foreach( var m in Materials.Where( m => !m.Skin ) ) {
                var called = m.Name.Length > 0 ? m.Name : "—";
                if( Template( m ) == null ) all.Add( new( m.Uses.Length == 0 ? $"“{called}”还没有材质¦\"{called}\" has no material yet" : $"“{called}”的材质 {Path.GetFileName( m.Uses )} 找不到或读不了¦The material {Path.GetFileName( m.Uses )} of \"{called}\" is missing or cannot be read", "在下面给它选一个，或选一个本地 .mtrl¦Pick one below, or a .mtrl of your own" ) );
                else if( !m.Known && m.InFile.ContainsKey( "base" ) && !Slots( m ).ContainsKey( "base" ) ) all.Add( new( $"“{called}”的颜色贴图用不上：{Path.GetFileName( m.Uses )} 没有颜色贴图，颜色来自颜色表¦The colour picture of \"{called}\" has no place: {Path.GetFileName( m.Uses )} takes its colours from the colour table", "换一份有颜色贴图的材质，或者做好后在材质编辑器里改颜色表¦Use a material that has a colour texture, or change the colour table in the material editor afterwards" ) );
                foreach( var (role, file) in m.Pictures ) if( m.Own && file != Packed && !System.IO.File.Exists( file ) ) all.Add( new( $"“{called}”的贴图 {Path.GetFileName( file )} 不见了¦The picture {Path.GetFileName( file )} of \"{called}\" is gone", "重新选一张，或去掉它¦Pick another, or take it off" ) );
                foreach( var role in m.Pictures.Where( p => p.Value == Packed && !m.InFile.ContainsKey( p.Key ) ).Select( p => p.Key ) ) all.Add( new( $"模型文件里不再有“{called}”的{Zh( RoleName( role ) )}贴图¦The model file no longer has a {En( RoleName( role ) ).ToLowerInvariant()} picture for \"{called}\"", "重新选一张，或去掉它¦Pick another, or take it off" ) );
            }
            foreach( var p in Result?.Problems ?? [] ) {
                if( p.What.StartsWith( "材质“" ) ) continue; // the list of materials says it
                all.Add( p.Fix == ModelBuild.Misplaced && BetterRace != null ? p with { Fix = $"它和{Zh( RaceName( BetterRace ) )}的骨架对得上，把“给谁做的”改成{Zh( RaceName( BetterRace ) )}¦It fits the skeleton of {En( RaceName( BetterRace ) )}: choose that under \"Made for\"" } : p );
            }
            return [.. all.OrderBy( p => p.Minor )];
        }

        /// <summary>Whether everything it takes is there.</summary>
        public bool Ready => Result != null && Error == null && Materials.All( m => m.Skin || Template( m ) != null && m.Pictures.All( p => !m.Own || ( p.Value == Packed ? m.InFile.ContainsKey( p.Key ) : System.IO.File.Exists( p.Value ) ) ) );

        // ===== Bones =====

        /// <summary>The game's bone one of another program's names most likely stands for; null when nothing says.</summary>
        public string Likely( string bone ) => BvhImport.GameBone( bone, GameBones );

        // ===== Making it =====

        /// <summary>The swap, not yet in place. Pictures are entered as local files, so that each can be replaced and is read again when it is saved.</summary>
        public ModelSwap.Swap Make() {
            Read();
            if( Error != null ) throw new ArgumentException( Error );
            foreach( var m in Materials.Where( m => m.Own && !m.Skin ) ) Christen( m );
            var names = new Dictionary<string, string>();
            var files = new Dictionary<string, byte[]>();
            var pictures = new List<(string Path, string File, byte[] Data, byte[] Under)>();
            var missing = new List<string>();
            foreach( var m in Materials.Where( m => !m.Skin ) ) {
                if( Template( m ) is not { } template ) throw new ArgumentException( Problems()[0].What );
                if( !m.Own ) { if( !m.Uses.Equals( Path.GetFileName( Became( m ) ), StringComparison.OrdinalIgnoreCase ) ) names[m.Name] = "/" + m.Uses; continue; }
                names[m.Name] = "/" + m.OwnName;
                var given = new Dictionary<string, string>();
                foreach( var (role, was) in Slots( m ) ) {
                    if( m.Pictures.GetValueOrDefault( role ) is not { } picture ) continue;
                    var path = PicturePath( m, role );
                    var under = ModelSwap.Untouched( was );
                    pictures.Add( (path, picture == Packed ? null : picture, Picture( m, role, picture, path, under ), under) );
                    given[was] = path;
                }
                // What a .mtrl of one's own asks for lies beside it
                foreach( var texture in MdlMaterials.Textures( template ).Where( t => t.Contains( '/' ) && !given.ContainsKey( t ) && ModelSwap.Untouched( t ) == null ) ) {
                    if( Path.IsPathRooted( m.Uses ) && ModelSwap.Beside( m.Uses, Path.GetFileName( texture ) ) is { } near ) pictures.Add( (texture.ToLowerInvariant(), null, System.IO.File.ReadAllBytes( near ), null) );
                    else if( Dalamud.DataManager != null ) missing.Add( $"没有找到贴图 {Path.GetFileName( texture )}。把它放在材质旁边再试¦Texture not found: {Path.GetFileName( texture )}. Put it beside the material and try again" );
                }
                files[m.OwnName] = WithTextures( template, given );
            }
            var made = Build( Skeleton( Worn ? Body : Target.Code ), names );
            var swap = ModelSwap.FromMade( Target, File, Race, made.Data, files );
            foreach( var (path, file, data, under) in pictures ) {
                swap.Files[path] = data;
                if( file != null ) (swap.Local[path], swap.Under[path]) = ((file, ModelSwap.TimeOf( file )), under);
            }
            swap.Notes.InsertRange( 0, Problems().Where( p => !p.Minor ).Select( p => p.Fix.Length == 0 ? p.What : $"{Zh( p.What )}。{Zh( p.Fix )}¦{En( p.What )}. {En( p.Fix )}" ).Concat( missing ) );
            swap.Import = Save();
            return swap;

            string Became( Material m ) => Result.Sources.Find( s => s.Name == m.Name )?.Material ?? "";
        }

        private static byte[] Picture( Material m, string role, string file, string path, byte[] like ) {
            if( file != Packed ) return TexImport.Convert( file, path, like );
            if( !m.InFile.TryGetValue( role, out var packed ) ) throw new ArgumentException( $"模型文件里没有“{m.Name}”的贴图了¦The model file no longer has the picture for \"{m.Name}\"" );
            var temp = Path.Combine( StudioPaths.WorkTempDir, $"{Guid.NewGuid():N}{Path.GetExtension( packed.Name )}" );
            System.IO.File.WriteAllBytes( temp, packed.Data );
            try { return TexImport.Convert( temp, path, like ); }
            finally { System.IO.File.Delete( temp ); }
        }

        /// <summary>A .mtrl with other textures; everything else in it stays as it is, byte for byte.</summary>
        public static byte[] WithTextures( byte[] mtrl, Dictionary<string, string> others ) {
            // version 4, file size 2, data size 2, strings' size 2, shader's name 2, then the counts of textures, UV sets and colour sets
            int length = BitConverter.ToUInt16( mtrl, 8 ), shader = BitConverter.ToUInt16( mtrl, 10 ), textures = mtrl[12], entries = textures + mtrl[13] + mtrl[14];
            var strings = 16 + entries * 4;
            string At( int offset ) { var end = Array.IndexOf( mtrl, ( byte )0, strings + offset ); return Encoding.UTF8.GetString( mtrl, strings + offset, end - strings - offset ); }
            var head = mtrl[..strings];
            using var text = new MemoryStream();
            var places = new Dictionary<string, ushort>();
            ushort Put( string s ) {
                if( places.TryGetValue( s, out var at ) ) return at;
                at = checked( ( ushort )text.Length );
                text.Write( Encoding.UTF8.GetBytes( s + "\0" ) );
                return places[s] = at;
            }
            for( var i = 0; i < entries; i++ ) {
                var name = At( BitConverter.ToUInt16( mtrl, 16 + i * 4 ) );
                if( i < textures && others.TryGetValue( name, out var other ) ) {
                    name = other;
                    head[16 + i * 4 + 3] &= 0x7F; // says that the game is to look for "--name" as well, which the new one has not
                }
                BitConverter.TryWriteBytes( head.AsSpan( 16 + i * 4 ), Put( name ) );
            }
            BitConverter.TryWriteBytes( head.AsSpan( 10 ), Put( At( shader ) ) );
            while( text.Length % 4 != 0 ) text.WriteByte( 0 );
            BitConverter.TryWriteBytes( head.AsSpan( 8 ), checked( ( ushort )text.Length ) );
            byte[] all = [.. head, .. text.ToArray(), .. mtrl[( strings + length )..]];
            BitConverter.TryWriteBytes( all.AsSpan( 4 ), checked( ( ushort )all.Length ) );
            return all;
        }
    }
}
