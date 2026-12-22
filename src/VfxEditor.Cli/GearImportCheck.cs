using System.Numerics;
using System.Text;
using SharpGLTF.Schema2;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using Scene = VfxEditor.Cli.ModelCheck.Scene;

namespace VfxEditor.Cli {
    /// <summary>
    /// A model from Blender in place of a piece of gear, all the way to the option of a mod and back out of a project. The gear is made up and
    /// comes in a mod, which counts as the game's files, so that no game is needed. How it looks in the game is not checked here.
    /// </summary>
    internal static class GearImportCheck {
        private const string Root = "chara/equipment/e9100";

        /// <summary>A plain material: so many textures, one set of UVs and of colours, a shader and nothing else.</summary>
        private static byte[] Mtrl( string shader, params string[] textures ) {
            using var text = new MemoryStream();
            var places = new List<ushort>();
            foreach( var s in textures.Append( "map1" ).Append( "colorSet1" ).Append( shader ) ) { places.Add( ( ushort )text.Length ); text.Write( Encoding.UTF8.GetBytes( s + "\0" ) ); }
            while( text.Length % 4 != 0 ) text.WriteByte( 0 );
            using var stream = new MemoryStream();
            using var w = new BinaryWriter( stream );
            w.Write( 0x01030000u );
            w.Write( ( ushort )0 ); w.Write( ( ushort )0 ); w.Write( ( ushort )text.Length ); w.Write( places[^1] );
            w.Write( ( byte )textures.Length ); w.Write( ( byte )1 ); w.Write( ( byte )1 ); w.Write( ( byte )4 );
            for( var i = 0; i < places.Count - 1; i++ ) { w.Write( places[i] ); w.Write( ( ushort )( i < textures.Length ? 0x8000 : 0 ) ); }
            w.Write( text.ToArray() );
            w.Write( 0u ); // no colour table
            w.Write( new byte[8] ); // no values, keys, constants or samplers
            w.Write( 1u );
            var data = stream.ToArray();
            BitConverter.TryWriteBytes( data.AsSpan( 4 ), ( ushort )data.Length );
            return data;
        }

        /// <summary>A small chequered picture, of one colour and a darker one.</summary>
        private static byte[] Png( byte r, byte g, byte b, int size = 16 ) => FrameCapture.EncodePng( size, size, [.. Enumerable.Range( 0, size * size ).SelectMany( i =>
            ( i % size / 4 + i / size / 4 ) % 2 == 0 ? new byte[] { r, g, b, 255 } : [( byte )( r * 3 / 4 ), ( byte )( g * 3 / 4 ), ( byte )( b * 3 / 4 ), 255] )] );

        private static byte[] Model( params string[] materials ) {
            var writer = new ModelWriter();
            foreach( var m in materials ) writer.Meshes.Add( new() {
                Material = m, Bones = ["j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c"],
                Vertices = [.. Enumerable.Range( 0, 3 ).Select( i => new ModelWriter.Vertex { Position = new( i, i * i, 0 ), Normal = Vector3.UnitZ, Binormal = Vector3.UnitY, Handedness = 1, Skin = [(( byte )i, 255)] } )],
                Parts = [new() { Indices = [0, 1, 2] }],
            } );
            return writer.ToBytes();
        }

        /// <summary>The gear as a mod folder: c0101's model with two materials, the second without a colour texture.</summary>
        private static void Gear( string folder ) {
            var files = new Dictionary<string, byte[]>();
            var white = Path.Combine( folder, "white.png" );
            Directory.CreateDirectory( folder );
            File.WriteAllBytes( white, Png( 200, 200, 200 ) );
            byte[] Tex( string path ) => TexImport.Convert( white, path, null );
            string T( string name ) => $"{Root}/texture/v01_c0101e9100_top_{name}.tex";
            files[$"{Root}/model/c0101e9100_top.mdl"] = Model( "/mt_c0101e9100_top_a.mtrl", "/mt_c0101e9100_top_b.mtrl" );
            files[$"{Root}/material/v0001/mt_c0101e9100_top_a.mtrl"] = Mtrl( "characterlegacy.shpk", T( "a_base" ), T( "a_norm" ), T( "a_mask" ) );
            files[$"{Root}/material/v0001/mt_c0101e9100_top_b.mtrl"] = Mtrl( "character.shpk", T( "b_norm" ), T( "b_mask" ), T( "b_id" ), "chara/common/texture/sphere_d_array.tex" );
            foreach( var t in new[] { "a_base", "a_norm", "a_mask", "b_norm", "b_mask", "b_id" } ) files[T( t )] = Tex( T( t ) );
            foreach( var (path, data) in files ) {
                var to = Path.Combine( folder, path );
                Directory.CreateDirectory( Path.GetDirectoryName( to )! );
                File.WriteAllBytes( to, data );
            }
            File.Delete( white );
            File.WriteAllText( Path.Combine( folder, "meta.json" ), """{"FileVersion":3,"Name":"Made-up gear","Author":"","Description":"","Version":"1","Website":""}""" );
            File.WriteAllText( Path.Combine( folder, "default_mod.json" ), new Newtonsoft.Json.Linq.JObject { ["Name"] = "", ["Files"] = Newtonsoft.Json.Linq.JObject.FromObject( files.Keys.ToDictionary( f => f, f => f.Replace( '/', '\\' ) ) ), ["FileSwaps"] = new Newtonsoft.Json.Linq.JObject(), ["Manipulations"] = new Newtonsoft.Json.Linq.JArray() }.ToString() );
        }

        private static HavokSkeleton Skeleton( float legs ) => new() {
            Names = [.. ModelCheck.Spine.Select( j => j.Name )], Parents = [.. ModelCheck.Spine.Select( j => j.Parent )],
            ReferencePose = [.. ModelCheck.Spine.Select( ( j, i ) => new BoneTransform { Translation = i == 1 ? j.At * legs : j.At, Rotation = Quaternion.CreateFromYawPitchRoll( 0.3f * i, 0.2f, 0.1f * i ), Scale = Vector3.One } )],
        };

        private static void Paint( Scene scene, string material, params (string Channel, byte[] Png)[] pictures ) {
            var m = scene.Model.LogicalMaterials.First( x => x.Name == material );
            m.InitializePBRMetallicRoughness();
            foreach( var (channel, png) in pictures ) m.FindChannel( channel )!.Value.SetTexture( 0, scene.Model.UseImage( new SharpGLTF.Memory.MemoryImage( png ) ) );
        }

        public static int Run( string keep ) {
            var work = Directory.CreateDirectory( keep ?? Path.Combine( Path.GetTempPath(), $"vfx-gear-{Guid.NewGuid():N}" ) ).FullName;
            var failures = 0;
            void Check( string what, bool good, string more = "" ) { if( !good ) failures++; Console.WriteLine( $"{( good ? "PASS" : "FAIL" )}  {what}{( more.Length > 0 ? $"  ({more})" : "" )}" ); }
            string At( string name ) => Path.Combine( work, name );
            var skeletons = GearImport.SkeletonOf;
            try {
                Gear( At( "gear" ) );
                EffectMod.Use( At( "gear" ) );
                GearImport.SkeletonOf = race => race switch { "c0101" => Skeleton( 1 ), "c0201" => Skeleton( 0.9f ), _ => null };
                var thing = ModelSwap.Find( "body", "e9100" );
                GearImport Open( string file ) { var import = new GearImport( thing, At( file ) ); import.Read(); return import; }
                string Texture( ModelSwap.Swap swap, string material, string role ) =>
                    MdlMaterials.Textures( swap.Files[$"{Root}/material/v0001/{material}"] ).FirstOrDefault( t => t.EndsWith( $"_{role}.tex" ) );
                static Vector3 Colour( byte[] tex ) { var (w, h, rgba) = TexImport.Picture( tex ); return new( rgba[0], rgba[1], rgba[2] ); }

                // 1. Three materials for gear with two: one with pictures in the file, one with some beside it, one with none
                var scene = new Scene( ModelCheck.Spine );
                scene.Tube( "Cloth", 24, 20, 4 );
                scene.Tube( "Metal", 12, 6, 4 );
                scene.Tube( "Trim", 12, 6, 4 );
                scene.Tube( "mt_c0101b0001_a", 12, 6, 4 );
                Paint( scene, "Cloth", ("BaseColor", Png( 200, 40, 40 )), ("Normal", Png( 128, 128, 255 )) );
                Paint( scene, "Metal", ("BaseColor", Png( 40, 40, 200 )) );
                scene.Model.SaveGLB( At( "dress.glb" ) );
                File.WriteAllBytes( At( "Metal_N.png" ), Png( 120, 130, 255 ) );
                var import = Open( "dress.glb" );
                GearImport.Material Of( string name ) => import.Materials.First( m => m.Name == name );
                Check( "read without a hitch", import.Ready, import.Error ?? "" );
                Check( "materials: the gear's go round in order, then a copy", Of( "Cloth" ).Uses.EndsWith( "top_a.mtrl" ) && Of( "Metal" ).Uses.EndsWith( "top_b.mtrl" ) && Of( "Trim" ) is { Own: true } t && t.Uses.EndsWith( "top_a.mtrl" ), string.Join( " ", import.Materials.Select( m => $"{m.Name}={m.Uses}" ) ) );
                Check( "pictures: from the file and from beside it", Of( "Cloth" ).Pictures is { Count: 2 } p && p["base"] == GearImport.Packed && Of( "Metal" ).Pictures is { Count: 1 } q && q["normal"].EndsWith( "Metal_N.png" ) );
                Check( "the skin is left alone", Of( "mt_c0101b0001_a" ) is { Skin: true, Own: false } );
                Check( "a colour picture with no place for it is said", import.Problems().Any( x => x.What.Contains( "Metal" ) && x.What.Contains( "colour table" ) && x.Fix.Length > 0 ) );
                var swap = ModelSwap.Add( import.Make() );
                var meshes = ModelCheck.Read( swap.Files[$"{Root}/model/c0101e9100_top.mdl"] );
                Check( "the model names what was made for it", meshes.Select( m => m.Material ).SequenceEqual( ["/mt_c0101e9100_top_c.mtrl", "/mt_c0101e9100_top_d.mtrl", "/mt_c0101e9100_top_e.mtrl", "/mt_c0101b0001_a.mtrl"] ), string.Join( " ", meshes.Select( m => m.Material ) ) );
                Check( "every material and picture is there", new[] { "c", "d", "e" }.All( l => MdlMaterials.Textures( swap.Files[$"{Root}/material/v0001/mt_c0101e9100_top_{l}.mtrl"] ).Where( x => !x.Contains( "/common/" ) ).All( x => swap.Files.ContainsKey( x ) || EffectMod.Original( x ) != null ) ) );
                Check( "pictures show the right colours", Vector3.Distance( Colour( swap.Files[Texture( swap, "mt_c0101e9100_top_c.mtrl", "base" )] ), new( 200, 40, 40 ) ) < 12 );
                Check( "what no picture was given for stays the gear's", Texture( swap, "mt_c0101e9100_top_c.mtrl", "mask" ) == $"{Root}/texture/v01_c0101e9100_top_a_mask.tex" );
                Check( "women get it too, as nothing says whose it is", swap.Files.ContainsKey( $"{Root}/model/c0201e9100_top.mdl" ) );
                foreach( var letter in new[] { "c", "d" } ) {
                    var made = swap.Files[$"{Root}/material/v0001/mt_c0101e9100_top_{letter}.mtrl"];
                    var file = ( Formats.MtrlFormat.MtrlFile )FormatRegistry.Parse( made, $"mt_{letter}.mtrl", verify: false );
                    Check( $"material {letter}: the editor writes the same bytes, and the shader stays", file.ToBytes().AsSpan().SequenceEqual( made ) && file.Shader.Value == ( letter == "c" ? "characterlegacy.shpk" : "character.shpk" ) );
                    file.Dispose();
                }
                var untouched = Mtrl( "a.shpk", "x/a_base.tex", "x/a_norm.tex" );
                Check( "a material with nothing changed is the same", GearImport.WithTextures( untouched, [] ).AsSpan().SequenceEqual( untouched ) );

                // 2. In a project, and changed afterwards
                var parts = ModelSwap.Parts( thing );
                Check( "the list of files has them all", parts.All( x => x.Data != null ) && parts.Count( x => x.Role == "material" ) == 3, string.Join( " ", parts.Where( x => x.Data == null ).Select( x => x.Name ) ) );
                var session = new EditorSession();
                if( File.Exists( At( "a.vfxproj" ) ) ) File.Delete( At( "a.vfxproj" ) );
                session.SaveProject( At( "a.vfxproj" ), false );
                var opened = session.OpenProject( At( "a.vfxproj" ) );
                EffectMod.Use( At( "gear" ) );
                var back = ModelSwap.Swaps.FirstOrDefault();
                Check( "a project keeps it, and how it was made", back?.Import != null && back.Files.Count == swap.Files.Count && !ReferenceEquals( back, swap ), opened["ok"]?.ToString() ?? "" );
                back ??= swap;
                File.WriteAllBytes( At( "blue.png" ), Png( 30, 60, 220 ) );
                var trim = parts.First( x => x.Path == Texture( back, "mt_c0101e9100_top_d.mtrl", "norm" ) );
                ModelSwap.Put( thing, trim.Path, At( "blue.png" ), ModelSwap.Convert( trim, At( "blue.png" ) ) );
                import = GearImport.Of( back );
                import.Read();
                Check( "changed from the list of files: known when it is made again", Of( "Metal" ).Pictures["normal"].EndsWith( "blue.png" ) && import.Materials.Count == 4 && Of( "Trim" ).OwnName.EndsWith( "top_e.mtrl" ) );
                var again = import.Make();
                Check( "made again: the same files under the same names", again.Files.Keys.Order().SequenceEqual( back.Files.Keys.Order() ) );
                ModelSwap.TakeBack( thing, trim.Path );
                Check( "taken back: the gear's own picture", back.Files[trim.Path].AsSpan().SequenceEqual( EffectMod.Original( $"{Root}/texture/v01_c0101e9100_top_b_norm.tex" ) is { } original ? File.ReadAllBytes( original ) : [] ) );
                var pmp = At( "out.pmp" );
                var exported = ModExport.Export( pmp, new( "gear" ), SkillReplace.Items( [] ), false, true );
                using( var mod = ModPackage.Open( pmp ) ) Check( "a mod has every file", back.Files.Keys.All( f => mod.Find( f ) != null ), $"{mod.Entries.Count} files; {string.Join( "; ", exported.Issues )}" );
                ModelSwap.Remove( thing );

                // 3. Files dropped on it
                import = Open( "dress.glb" );
                File.WriteAllBytes( At( "Trim_mask.png" ), Png( 9, 99, 9 ) );
                File.WriteAllBytes( At( "Trim.mtrl" ), Mtrl( "character.shpk", "x/own_norm.tex", "x/own_mask.tex" ) );
                File.WriteAllBytes( At( "holiday.png" ), Png( 1, 2, 3 ) );
                var left = import.Take( [At( "Trim_mask.png" ), At( "Trim.mtrl" ), At( "holiday.png" )] );
                Check( "dropped files go by their names", left is [var only] && only.EndsWith( "holiday.png" ) && Of( "Trim" ).Uses == At( "Trim.mtrl" ) && Of( "Trim" ).Pictures["mask"].EndsWith( "Trim_mask.png" ) );
                import.Use( Of( "Cloth" ), import.Gear.Keys.Last(), true );
                Check( "another material: a picture it has no place for is let go", !Of( "Cloth" ).Pictures.ContainsKey( "base" ) && Of( "Cloth" ).Pictures.ContainsKey( "normal" ) );
                File.Delete( At( "Trim.mtrl" ) );
                Check( "a file that is gone stops it, and says so", !import.Ready && import.Problems().Any( x => x.What.Contains( "Trim.mtrl" ) ) );
                File.Delete( At( "Trim_mask.png" ) );

                // 4. Bones
                ModelCheck.Joint[] mixamo = [new( "Armature_root", -1, default ), new( "mixamorig:Hips", 0, new( 0, 1, 0 ) ), new( "mixamorig:Spine", 1, new( 0, 0.15f, 0 ) ), new( "mixamorig:Spine2", 2, new( 0, 0.15f, 0.01f ) ), new( "Ribbon", 3, new( 0, 0.15f, 0 ) )];
                scene = new Scene( mixamo );
                scene.Tube( "Cloth", 12, 12, 4 );
                scene.Model.SaveGLB( At( "mixamo.glb" ) );
                import = Open( "mixamo.glb" );
                Check( "none of the game's bones: says which there are", import.Result == null && import.Error != null && import.Strangers.ContainsKey( "mixamorig:Hips" ) );
                Check( "and what they probably are", import.Likely( "mixamorig:Hips" ) == "j_kosi" && import.Likely( "mixamorig:Spine" ) == "j_sebo_a" && import.Likely( "j_sebo_c.001" ) == null && import.Likely( "J_Sebo_C" ) == "j_sebo_c" && import.Likely( "Ribbon" ) == null );
                foreach( var bone in import.Strangers.Keys.ToList() ) if( import.Likely( bone ) is { } likely ) import.Bones[bone] = likely;
                import.Read();
                Check( "with those said it works; the rest goes to the one above", import.Ready && import.Strangers.GetValueOrDefault( "Ribbon" ) == "j_sebo_b", string.Join( " ", import.Strangers.Select( x => $"{x.Key}→{x.Value}" ) ) );
                Check( "the model has the game's bones only", import.Ready && ModelCheck.Read( import.Make().Files[$"{Root}/model/c0101e9100_top.mdl"] )[0].Vertices.SelectMany( v => v.Skin.Keys ).All( b => b.StartsWith( "j_" ) ) );

                // 5. Whose body it was made on
                ModelCheck.Joint[] woman = [.. ModelCheck.Spine.Select( ( j, i ) => i == 1 ? j with { At = j.At * 0.9f } : j )];
                scene = new Scene( woman );
                scene.Tube( "Cloth", 12, 12, 4 );
                scene.Model.SaveGLB( At( "coat.glb" ) );
                import = Open( "coat.glb" );
                Check( "its bones tell whose it is", import.Race == "c0201" && !import.Problems().Any( x => x.What.Contains( "2 cm" ) ), import.Race );
                import.ChooseRace( "c0101" );
                import.Read();
                Check( "chosen otherwise: warned, and told whose it fits", import.Race == "c0101" && import.BetterRace == "c0201" && import.Problems().Any( x => x.What.Contains( "2 cm" ) && x.Fix.Contains( "Made for" ) ) );
                Check( "for one race only that one's model is made", ( import = Open( "coat.glb" ) ).Make().Files.Keys.Where( f => f.EndsWith( ".mdl" ) ).SequenceEqual( [$"{Root}/model/c0201e9100_top.mdl"] ) );

                // 6. Bound to nothing; too many bones on a vertex
                scene = new Scene( ModelCheck.Spine );
                scene.Tube( "Cloth", 12, 12, 4, true, null, scene.Root.CreateNode( "badge" ) );
                scene.Model.SaveGLB( At( "badge.glb" ) );
                import = Open( "badge.glb" );
                Check( "bound to nothing: asks for a bone", import.NeedsBone && import.Error!.Contains( "badge" ) );
                import.Bone = "j_sebo_c";
                import.Read();
                Check( "with one said it works", import.Ready );
                import = new( ModelSwap.Find( "head", "e9100" ), At( "badge.glb" ) );
                import.Read();
                Check( "on the head it hangs from the head by itself, and without gear to go by it asks for a material", import.Bone == "j_kao" && import.Result != null && !import.Ready && import.Problems()[0].What.Contains( "has no material yet" ), $"{import.Bone} {import.Error}" );

                if( keep != null ) Demo( At );
            }
            catch( Exception e ) { Check( "carries on to the end", false, e.ToString() ); }
            finally {
                GearImport.SkeletonOf = skeletons;
                ModelSwap.Swaps.Clear();
                EffectMod.Use( null );
                if( keep == null ) Directory.Delete( work, true );
            }
            Console.WriteLine( $"gear from Blender: {failures} problems" );
            return failures == 0 ? 0 : 1;
        }

        // One with something of everything to say, to look at the window with
        private static void Demo( Func<string, string> at ) {
            ModelCheck.Joint[] joints = [.. ModelCheck.Spine, new( "Bow:Left", 4, new( 0, 0.1f, 0 ) ), new( "Ribbon", 4, new( 0, 0.1f, 0 ) )];
            var scene = new Scene( joints );
            scene.Tube( "Cloth", 400, 200, 4 );
            scene.Tube( "Metal", 12, 6, 4 );
            scene.Tube( "Trim", 12, 6, 4 );
            Paint( scene, "Cloth", ("BaseColor", Png( 200, 40, 40, 64 )), ("Normal", Png( 128, 128, 255, 64 )) );
            Paint( scene, "Metal", ("BaseColor", Png( 40, 40, 200, 64 )) );
            scene.Model.SaveGLB( at( "demo.glb" ) );
        }
    }
}
