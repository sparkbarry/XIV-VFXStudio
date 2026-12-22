using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VfxEditor.Automation;
using VfxEditor.AvfxFormat;
using VfxEditor.AvfxFormat.Model;
using VfxEditor.Formats.AvfxFormat.Components.Enums;
using VfxEditor.Formats.AvfxFormat.Nodes;
using static VfxEditor.AvfxFormat.Enums;
using VfxEditor.Formats.TextureFormat.Textures;
using VfxEditor.Utils.Gltf;
using VFXEditor.Formats.AvfxFormat.Curve;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Builds an effect from a description: a JSON file that lists meshes (glTF) with their textures, colours, movement and
    /// timing in the game's terms. The Blender add-on writes it; so can an AI client. See Files/effect-format.md for the format.
    /// </summary>
    public sealed partial class EditorSession {
        // A small game effect with one bound emitter and one mesh particle: every setting the description leaves out stays as the game has it.
        public const string SpecTemplate = "vfx/monster/c0101/eff/c0101sp181c1w.avfx";

        /// <summary>A local .avfx to build on where there is no game, for the checks (see EffectStandIn); null everywhere else.</summary>
        public static string SpecStandIn { get; set; }

        private string LoadTemplate() => Data( Load( SpecStandIn != null && EffectMod.Resolve( SpecTemplate ) == null && !Dalamud.GameFileExists( SpecTemplate ) ? SpecStandIn : SpecTemplate ) )["id"]!.GetValue<string>();

        /// <summary>The result stands in for the path it replaces (previews and exports use it) and is opened as a document.</summary>
        public JsonObject ImportSpec( string path ) => Run( () => {
            var folder = Path.GetDirectoryName( Path.GetFullPath( path ) )!;
            var spec = JsonNode.Parse( File.ReadAllText( path ) ) as JsonObject ?? throw new ArgumentException( "特效描述应是 JSON 对象 / not a JSON object" );
            return BuildRecipe( spec, folder, Path.GetFileNameWithoutExtension( path ), false, false );
        } );

        /// <summary>
        /// Builds an effect from a description given directly. Files it names are looked for in <paramref name="folder"/> and among the
        /// templates' parts. A name used before replaces what was made with it.
        /// </summary>
        public JsonObject MakeEffect( JsonObject spec, string name = null, string replaces = null, string folder = null, bool checkOnly = false ) => Run( () => {
            spec = ( JsonObject )spec.DeepClone();
            if( !string.IsNullOrWhiteSpace( name ) ) spec["name"] = name;
            if( !string.IsNullOrWhiteSpace( replaces ) ) spec["replaces"] = replaces;
            return BuildRecipe( spec, string.IsNullOrWhiteSpace( folder ) ? null : Path.GetFullPath( folder ), "effect", checkOnly, true );
        } );

        private JsonObject BuildRecipe( JsonObject given, string folder, string fallbackName, bool checkOnly, bool strict ) {
            EffectRecipe.Maker = recipe => MakeTexture( recipe, out _ );
            var (spec, read) = EffectRecipe.Read( given, folder, strict );
            JsonArray Said( IEnumerable<string> lines ) => new( [.. lines.Select( l => ( JsonNode )l )] );
            if( read.Errors.Count > 0 ) {
                var failed = Wire.Error( "invalid_argument", $"特效描述有 {read.Errors.Count} 处错误，没有生成 / {read.Errors.Count} mistakes in the description, nothing was made: {string.Join( "; ", read.Errors.Take( 3 ) )}" );
                failed["data"] = new JsonObject { ["errors"] = Said( read.Errors ), ["warnings"] = Said( read.Warnings ) };
                return failed;
            }
            if( checkOnly ) return Wire.Success( new JsonObject { ["elements"] = spec["elements"]!.AsArray().Count, ["errors"] = new JsonArray(), ["warnings"] = Said( read.Warnings ) } );
            var earlier = Documents.Values.Where( d => !d.Private && d.Made ).ToList();
            var made = BuildSpec( spec, folder ?? EffectTemplates.Folder, fallbackName );
            if( made["data"] is not JsonObject data || made["ok"]?.GetValue<bool>() != true ) return made;
            foreach( var warning in read.Warnings ) data["warnings"]!.AsArray().Add( warning );
            var opened = Get( data["document"]!["id"]!.GetValue<string>() );
            opened.Made = true;
            foreach( var old in earlier.Where( d => d != opened && d.SourcePath == opened.SourcePath ) ) {
                if( old.File.Unsaved ) data["warnings"]!.AsArray().Add( "上一版在编辑器里改过，这些改动没有带到新的一版；要保留就换个 name / the version before had been changed in the editor, and those changes are not in this one; use another name to keep both" );
                opened.Looked ??= old.Looked; // so that "last" compares with the one before
                Data( Close( old.Id ) );
            }
            return made;
        }

        private JsonObject BuildSpec( JsonObject spec, string folder, string fallbackName ) {
            if( spec["format"]?.ToString() != "ffxiv-vfx-spec" || spec["version"]?.GetValue<int>() != 1 ) throw new ArgumentException( "不认识的特效描述格式 / expected format ffxiv-vfx-spec, version 1" );
            var name = Regex.Replace( ( spec["name"]?.ToString() ?? fallbackName ).ToLowerInvariant(), "[^a-z0-9_]+", "_" ).Trim( '_' );
            if( name.Length == 0 ) name = "effect";
            var target = spec["replaces"]?.ToString() is { Length: > 0 } replaces ? replaces.Trim().ToLowerInvariant() : $"vfx/custom/{name}/{name}.avfx";
            if( !target.EndsWith( ".avfx" ) ) throw new ArgumentException( "replaces 应是 .avfx 游戏路径 / must be an .avfx game path" );
            var elements = spec["elements"]?.AsArray().OfType<JsonObject>().ToList();
            if( elements is not { Count: > 0 } ) throw new ArgumentException( "没有任何元素 / no elements" );

            var id = LoadTemplate();
            var donor = LoadTemplate();
            var textures = new Dictionary<string, string>();
            var parts = new Dictionary<string, AvfxNode>(); // models and textures that are in already
            var looks = new Dictionary<string, string>(); // effects whose materials are used, and their documents
            try {
                var file = Effect( id );
                for( var i = 0; i < elements.Count; i++ ) {
                    try { AddElement( id, donor, looks, elements[i], i, folder, $"vfx/custom/{name}", textures, parts ); }
                    catch( Exception e ) { throw new ArgumentException( $"{elements[i]["name"] ?? $"#{i}"}: {e.GetBaseException().Message}" ); }
                }
                // The template's own parts come first in every list.
                Data( RemoveItem( id, "Main.Timelines[0].Items[0]" ) );
                foreach( var kind in new[] { "emitter", "particle" } ) Data( RemoveNode( id, kind, 0 ) );
                foreach( var kind in new[] { "model", "texture", "binder" } ) for( var i = NodesOf( file, kind ).Count - 1; i >= 0; i-- ) if( NodesOf( file, kind )[i].Parents.Count == 0 ) Data( RemoveNode( id, kind, i ) );
                Set( id, "Main.ClipBoxenabled", false ); // the template's box would hide effects that reach outside it
                Set( id, "Main.SoftKeyOffset", 0 );
                foreach( var field in new[] { "RevisedValuesScaleX", "RevisedValuesScaleY", "RevisedValuesScaleZ", "RevisedValuesR", "RevisedValuesG", "RevisedValuesB" } ) Set( id, $"Main.{field}", 1 );
                foreach( var field in new[] { "RevisedValuesPosX", "RevisedValuesPosY", "RevisedValuesPosZ", "RevisedValuesRotX", "RevisedValuesRotY", "RevisedValuesRotZ" } ) Set( id, $"Main.{field}", 0 );

                foreach( var particle in file.Main.Particles ) if( particle.GetData() is AvfxParticleDataModelSkin ) particle.TC1.MaskTextureIdx.SetAssigned( false ); // the game's own skins have no such list
                EffectRepair.RaiseLimits( file ); // the template's would cut bursts short in the game
                var data = file.ToBytes();
                var issues = ModChecks.Check( target, data, p => textures.ContainsValue( p ) || EffectMod.Resolve( p ) != null || Dalamud.GameFileExists( p ) );
                if( issues.FirstOrDefault( i => i.Error ) is { } bad ) throw new InvalidDataException( bad.Message );
                SkillReplace.Put( target, data );
                var opened = Data( Open( target ) );
                // One particle and one emitter for each element, in order.
                var main = Effect( opened["id"]!.GetValue<string>() ).Main;
                for( var i = 0; i < elements.Count; i++ ) if( elements[i]["name"]?.ToString() is { Length: > 0 } called )
                    foreach( var node in new AvfxNode[] { main.Particles.ElementAtOrDefault( i ), main.Emitters.ElementAtOrDefault( i ) } ) if( node != null ) node.Renamed = called;
                Begin( opened["id"]!.GetValue<string>() );
                return Wire.Success( new JsonObject {
                    ["document"] = opened.DeepClone(), ["effect"] = target, ["elements"] = elements.Count,
                    ["textures"] = new JsonArray( textures.Values.Select( t => ( JsonNode )t ).ToArray() ), ["warnings"] = new JsonArray( issues.Select( i => ( JsonNode )i.Message ).ToArray() ),
                } );
            }
            finally {
                Close( id );
                Close( donor );
                foreach( var look in looks.Values ) Close( look );
            }
        }

        private static void Retype<T>( AvfxNodeWithData<T> node, T type ) where T : Enum {
            ( ( AvfxDataEnum<T> )typeof( AvfxNodeWithData<T> ).GetField( "Type", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic )!.GetValue( node )! ).Value = type;
            node.UpdateData();
        }

        private static T Copy<T>( T from, T to ) where T : AvfxBase {
            using var stream = new MemoryStream();
            from.Write( new BinaryWriter( stream ) );
            stream.Position = 8; // past the name and size
            to.Read( new BinaryReader( stream ), ( int )stream.Length - 8 );
            return to;
        }

        private static JsonObject Data( JsonObject result ) => result["ok"]?.GetValue<bool>() == true ? result["data"] as JsonObject ?? [] : throw new ArgumentException( result["error"]?["message"]?.ToString() ?? result.ToJsonString() );

        private void Set( string id, string path, JsonNode value ) => Data( Set( id, new JsonObject { ["path"] = path + ".Value", ["value"] = value } ) );

        private const int PerTimeline = 24;

        // A game effect's particle that covers the character's own body ("skin"): colours and texture are replaced, the rest stays as the game has it.
        private const string SkinLook = "vfx/monster/c0101/eff/c0101_show_sp002_c0x.avfx#5";

        private void AddElement( string id, string donor, Dictionary<string, string> looks, JsonObject e, int index, string folder, string custom, Dictionary<string, string> textures, Dictionary<string, AvfxNode> parts ) {
            var file = Effect( id );
            float Number( string key, float fallback ) => e[key] is JsonValue v ? ( float )v.GetValue<double>() : fallback;
            int start = ( int )Number( "start", 0 ), end = ( int )Number( "end", 30 );
            if( start < 0 || end <= start ) throw new ArgumentException( $"时间不对 / bad times: {start}..{end}" );
            var life = end - start;
            if( e["skin"] != null ) {
                e = ( JsonObject )e.DeepClone();
                (e["look"], e["proxy"]) = (SkinLook, true);
            }

            // Emitter, particle, model and textures arrive together.
            var added = Data( AddNode( id, "emitter", 0, donor ) )["added"]!;
            string emitter = $"Main.Emitters[{added["emitter"]![0]}]", particle = $"Main.Particles[{added["particle"]![0]}]";

            if( e["look"]?.ToString() is { Length: > 0 } look ) ( added, particle ) = Look( id, donor, looks, look, emitter, added, e["proxy"]?.GetValue<bool>() == true );
            var own = e["look"]?.ToString() is not { Length: > 0 };
            var standIn = !own && e["proxy"]?.GetValue<bool>() == true; // sparks, ribbons and sprites stay what they are

            // Mesh
            AvfxModel Import( string glb, Func<AvfxModel> into ) {
            if( !File.Exists( glb ) ) throw new FileNotFoundException( $"找不到模型 / no such file: {glb}" );
            if( parts.TryGetValue( glb, out var known ) ) return ( AvfxModel )known;
            var primitives = SharpGLTF.Schema2.ModelRoot.Load( glb ).LogicalMeshes.SelectMany( m => m.Primitives ).ToList();
            foreach( var needed in new[] { "NORMAL", "TANGENT", "TEXCOORD_0" } ) if( primitives.Any( p => !p.VertexAccessors.ContainsKey( needed ) ) ) throw new ArgumentException( $"模型缺少 {needed}，导出时需要带法线、切线和 UV / the mesh needs normals, tangents and UVs" );
            if( !GltfModel.ImportModel( glb, out var vertexes, out var indexes ) ) throw new ArgumentException( "模型是空的 / empty mesh" );
            if( vertexes.Count > ushort.MaxValue || indexes.Count > 21845 ) throw new ArgumentException( $"模型太大：{vertexes.Count} 顶点、{indexes.Count} 面，上限 65535 和 21845 / mesh too large" );
            // The game measures texture coordinates from the texture's centre.
            foreach( var v in vertexes ) (v.Uv1, v.Uv2, v.Uv3, v.Uv4) = (v.Uv1 - new Vector2( 0.5f ), v.Uv2 - new Vector2( 0.5f ), v.Uv3 - new Vector2( 0.5f ), v.Uv4 - new Vector2( 0.5f ));
            var model = into();
            file.Command.AddAndExecute( new AvfxModelImportCommand( model, indexes, vertexes ) );
            parts[glb] = model;
            return model;
            }
            if( !standIn ) {
                var glb = Path.Combine( folder, e["model"]?.ToString() ?? throw new ArgumentException( "缺少 model / model is missing" ) );
                var shown = parts.ContainsKey( glb );
                var model = Import( glb, () => file.Main.Models[added["model"]![0]!.GetValue<int>()] );
                var particleNode = file.Main.Particles[added["particle"]![0]!.GetValue<int>()];
                if( shown ) new EffectLinks( file ).Slots( particleNode ).First( s => s.Accepts( model ) ).Connect( model );
                if( e["morph"] is JsonObject morph ) {
                    // More shapes of the same mesh, vertex for vertex, and a curve that says which one it is at: 0 the model itself, 1 the first of these …
                    if( particleNode.GetData() is not AvfxParticleDataModel morphing ) throw new ArgumentException( "morph 只能用在模型粒子上 / only model particles morph" );
                    var others = morph["shapes"] is JsonArray { Count: 1 or 2 } list ? list : throw new ArgumentException( "morph.shapes: 1 或 2 个模型（加上 model 共 3 个，游戏自带的特效最多这么多）/ 1 or 2 models: with the first, the game's own never have more than 3" );
                    foreach( var other in others ) {
                        var next = Import( Path.Combine( folder, other!.ToString() ), () => file.Main.Models[Data( AddNode( id, "model", 0, donor ) )["index"]!.GetValue<int>()] );
                        if( next.Vertexes.Vertexes.Count != model.Vertexes.Vertexes.Count || next.Indexes.Indexes.Count != model.Indexes.Indexes.Count )
                            throw new ArgumentException( $"morph: {other} 的顶点或面数和 {e["model"]} 不同（{next.Vertexes.Vertexes.Count}/{model.Vertexes.Vertexes.Count} 顶点）/ the shapes need the same vertices and faces" );
                        file.Command.AddAndExecute( new AvfxNodeSelectListAddCommand<AvfxModel>( morphing.ModelSelect ) );
                        file.Command.AddAndExecute( new AvfxNodeSelectListCommand<AvfxModel>( morphing.ModelSelect, next, morphing.ModelSelect.Selected.Count - 1 ) );
                    }
                    morphing.IsMorph.SetAssigned( true );
                    morphing.IsMorph.Value = true;
                    var curve = morphing.Morph;
                    curve.SetAssigned( true );
                    foreach( var part in new AvfxBase[] { curve.PreBehavior, curve.PostBehavior, curve.Random, curve.KeyList } ) part.SetAssigned( true );
                    curve.PostBehavior.Value = morph["loop"]?.GetValue<bool>() == true ? CurveBehavior.Repeat : CurveBehavior.Const;
                    curve.Keys.Clear();
                    foreach( var (time, value) in Thin( Keys( morph["curve"], 1, default ), "morph.curve" ) ) {
                        if( value.X < 0 || value.X > others.Count ) throw new ArgumentException( $"morph.curve: {value.X}，应在 0..{others.Count} 之间 / out of range" );
                        curve.Keys.Add( new AvfxCurveKey( curve, KeyType.Linear, time, 1, 1, value.X ) );
                    }
                }
            }

            // Look
            Set( id, $"{particle}.DrawModeType", e["blend"]?.ToString() ?? "Add" );
            Set( id, $"{particle}.CullingTypeType", e["doubleSided"]?.GetValue<bool>() == false ? "Front" : "None" );
            Set( id, $"{particle}.Life.Value", Math.Max( 1, ( int )Number( "life", life ) ) );
            if( e["priority"] != null ) Set( id, $"{particle}.DrawPriority", Number( "priority", 0 ) is >= 0 and <= 15 and var order ? ( int )order : throw new ArgumentException( "priority: 0..15" ) );
            Set( id, $"{particle}.RotationOrderType", "ZXY" );
            if( !standIn ) Set( id, $"{particle}.RotationDirectionBaseType", e["facing"]?.ToString() ?? "Z" );
            var node = file.Main.Particles[added["particle"]![0]!.GetValue<int>()];
            // Switched off, not taken out: the game crashes without most of them.
            if( own ) foreach( var (layer, part) in new (string, AvfxParticleAttribute)[] { ("TC2", node.TC2), ("TC3", node.TC3), ("TC4", node.TC4), ("TN", node.TN), ("TR", node.TR), ("TD", node.TD), ("TP", node.TP) } ) {
                if( !part.IsAssigned() ) continue;
                Set( id, $"{particle}.{layer}.Enabled", false );
                foreach( var select in part.NodeSelects.OfType<AvfxNodeSelect<AvfxTexture>>() ) if( select.Selected != null ) file.Command.AddAndExecute( new AvfxNodeSelectCommand<AvfxTexture>( select, null ) );
            }
            if( own ) Set( id, $"{particle}.TC1.UseScreenCopy", false );
            // Solid: hides what is behind it, itself included, and does not fade out where it comes near the body or the ground.
            if( e["solid"] != null ) {
                var solid = e["solid"]!.GetValue<bool>();
                Set( id, $"{particle}.IsDepthWrite", solid );
                if( solid ) Set( id, $"{particle}.IsSoftParticle", false );
            }
            // A colour by facing: "edge" where the surface turns away from the camera, "middle" where it faces it.
            // Written the way the game's own files have it, block for block; the game reads them without checking.
            if( e["fresnel"] is JsonObject fresnel && node.GetData() is AvfxParticleDataModel shaded ) {
                static void PutAll( AvfxCurveData curve, IEnumerable<(int Time, Vector3 Value)> keys ) {
                    curve.SetAssigned( true );
                    foreach( var part in new AvfxBase[] { curve.PreBehavior, curve.PostBehavior, curve.Random, curve.KeyList } ) part.SetAssigned( true );
                    curve.Keys.Clear();
                    foreach( var (time, value) in keys ) curve.Keys.Add( new AvfxCurveKey( curve, KeyType.Linear, time, value.X, value.Y, value.Z ) );
                }
                static void Put( AvfxCurveData curve, float x, float y, float z ) => PutAll( curve, [(0, new( x, y, z ))] );
                static void Only( AvfxBase owner, params AvfxBase[] kept ) {
                    owner.SetAssigned( true );
                    foreach( var part in EffectBatch.Children( owner ) ) if( part != owner && !kept.Contains( part ) && part is AvfxCurveData ) part.SetAssigned( false );
                }
                // One colour, or keys with four numbers each
                List<(int Time, Vector4 Value)> Colours( string key ) => fresnel[key] is JsonArray { Count: > 0 } k && k[0] is JsonObject ? Thin( Keys( k, 4, Vector4.One ), $"fresnel.{key}" ) : [(0, Colour( key ))];
                Vector4 Colour( string key ) => fresnel[key] is JsonArray c ? new( ( float )c[0]!.GetValue<double>(), ( float )c[1]!.GetValue<double>(), ( float )c[2]!.GetValue<double>(), c.Count > 3 ? ( float )c[3]!.GetValue<double>() : 1 ) : Vector4.One;
                var (edge, middle) = (Colours( "edge" ), Colours( "middle" ));
                var apart = fresnel["separateAlpha"]?.GetValue<bool>() == true;
                shaded.FresnelType.Value = FresnelType.Camera;
                shaded.FresnelType.SetAssigned( true );
                Put( shaded.FresnelCurve, 1, 1, fresnel["power"] is JsonValue power ? ( float )power.GetValue<double>() : 1 );
                shaded.FresnelCurveRandom.SetAssigned( false );
                Only( shaded.FresnelRotation, shaded.FresnelRotation.Z );
                foreach( var axis in new AvfxBase[] { shaded.FresnelRotation.AxisConnectType, shaded.FresnelRotation.AxisConnectRandomType } ) axis.SetAssigned( true );
                Put( shaded.FresnelRotation.Z, 1, 1, 0 );
                Only( shaded.ColorBegin, shaded.ColorBegin.RGB, shaded.ColorBegin.A );
                PutAll( shaded.ColorBegin.RGB, edge.Select( k => (k.Time, new Vector3( k.Value.X, k.Value.Y, k.Value.Z )) ) );
                PutAll( shaded.ColorBegin.A, edge.Select( k => (k.Time, new Vector3( 1, 1, k.Value.W )) ) );
                // The middle has no alpha of its own in most of the game's files: what it would leave out is left out of its colour.
                // "separateAlpha" writes it as an alpha, which some of them do have: the only way that thins a Blend element.
                Only( shaded.ColorEnd, apart ? [shaded.ColorEnd.RGB, shaded.ColorEnd.A] : [shaded.ColorEnd.RGB] );
                PutAll( shaded.ColorEnd.RGB, middle.Select( k => (k.Time, new Vector3( k.Value.X, k.Value.Y, k.Value.Z ) * ( apart ? 1 : k.Value.W )) ) );
                if( apart ) PutAll( shaded.ColorEnd.A, middle.Select( k => (k.Time, new Vector3( 1, 1, k.Value.W )) ) );
                shaded.ColorBegin.RGB.Random.SetAssigned( false );
                shaded.ColorEnd.RGB.Random.SetAssigned( false );
            }
            if( e["skin"] is JsonObject skin ) Skin( id, file, particle, node, skin, folder, $"{custom}/{index}.atex", textures );
            if( !own ) { }
            else if( e["texture"]?.ToString() is { Length: > 0 } image ) {
                if( !textures.TryGetValue( image, out var texture ) ) textures[image] = texture = Texture( image, folder, $"{custom}/{index}.atex" );
                var slot = added["texture"]![0]!.GetValue<int>();
                if( parts.TryGetValue( texture, out var there ) ) slot = there.GetIdx();
                else {
                    Set( id, $"Main.Textures[{slot}].Path", texture );
                    parts[texture] = file.Main.Textures[slot];
                }
                Set( id, $"{particle}.TC1.MaskTextureIdx[0]", slot ); // the first layer names its texture here
                Set( id, $"{particle}.TC1.Enabled", true );
                Set( id, $"{particle}.TC1.UvSetIdx", 0 );
                Set( id, $"{particle}.TC1.TextureCalculateColor", "Add" ); // on the first layer these two only switch its colour and alpha on
                Set( id, $"{particle}.TC1.TextureCalculateAlpha", "Max" );
                foreach( var border in "UV" ) Set( id, $"{particle}.TC1.TextureBorder{border}", e["border"]?.ToString() ?? "Repeat" );
            }
            else Set( id, $"{particle}.TC1.Enabled", false );

            // More textures over the first. "mask" is the short way to write one that thins it; "layers" lists up to three with how each
            // combines. Every one reads the mesh's next UVs and moves by itself.
            var covers = new List<(JsonObject From, string Image, string Colour, string Alpha, string Border, string Scroll, string Uv)>();
            if( own && e["mask"]?.ToString() is { Length: > 0 } mask ) covers.Add( (e, mask, "Multiply", "Multiply", e["maskBorder"]?.ToString() ?? "Repeat", "maskScroll", "maskUv") );
            if( own && e["layers"] is JsonArray more ) {
                if( covers.Count > 0 ) throw new ArgumentException( "mask 和 layers 只能写一个 / use either mask or layers" );
                if( more.Count > 3 ) throw new ArgumentException( "layers 最多 3 层 / at most 3 layers" );
                foreach( var l in more.OfType<JsonObject>() ) covers.Add( (l, l["texture"]?.ToString() ?? throw new ArgumentException( "layers: texture" ), l["color"]?.ToString() ?? "Multiply", l["alpha"]?.ToString() ?? "Multiply", l["border"]?.ToString() ?? "Repeat", "scroll", "uv") );
            }
            if( covers.Count > 0 && e["texture"] == null ) throw new ArgumentException( "mask、layers 需要 texture / they go over a texture" );
            AvfxNode Cover( string image, string suffix ) {
                if( !textures.TryGetValue( image, out var shade ) ) textures[image] = shade = Texture( image, folder, $"{custom}/{index}{suffix}.atex" );
                if( !parts.TryGetValue( shade, out var cover ) ) {
                    var slot = Data( AddNode( id, "texture", 0, donor ) )["index"]!.GetValue<int>();
                    Set( id, $"Main.Textures[{slot}].Path", shade );
                    parts[shade] = cover = file.Main.Textures[slot];
                }
                return cover;
            }
            // Every texture reads the mesh's next UVs, of which there are four, or with "uvOf" those of an earlier one (0: the first texture).
            var uvs = new List<(int Set, JsonObject From, string Scroll, string Uv)> { (0, e, "scroll", "uv") };
            var setOf = new List<int> { 0 };
            int NextUv( JsonObject from, string scroll, string moves, string what, bool counts ) {
                int set;
                if( from != e && from["uvOf"] is JsonValue shared ) {
                    var other = ( int )shared.GetValue<double>();
                    set = other >= 0 && other < setOf.Count ? setOf[other] : throw new ArgumentException( $"{what}: uvOf {other}" );
                }
                else {
                    set = uvs.Count;
                    if( set > 3 ) throw new ArgumentException( $"{what}: 模型只有 4 套 UV，用 uvOf 共用一套 / only four UV sets, share one with uvOf" );
                    uvs.Add( (set, from, scroll, moves) );
                    while( node.UvSets.Count < set + 1 ) {
                        node.UvSets.Add( Copy( node.UvSets[0], new AvfxParticleUvSet() ) );
                        node.UvView.UpdateIdx();
                    }
                }
                if( counts ) setOf.Add( set );
                return set;
            }
            for( var n = 0; n < covers.Count; n++ ) {
                var (from2, image2, colourBy, alphaBy, edge2, scroll2, moves2) = covers[n];
                var cover = Cover( image2, n == 0 ? "m" : $"m{n + 1}" );
                var uvSet = NextUv( from2, scroll2, moves2, "layers", true );
                var part = new[] { node.TC2, node.TC3, node.TC4 }[n];
                if( !part.IsAssigned() ) Data( Assign( id, $"{particle}.TC{n + 2}", true ) );
                // The game's own files always have a filter here
                if( !part.TextureFilter.IsAssigned() ) Set( id, $"{particle}.TC{n + 2}.TextureFilter", "Enable" );
                file.Command.AddAndExecute( new AvfxNodeSelectCommand<AvfxTexture>( part.NodeSelects.OfType<AvfxNodeSelect<AvfxTexture>>().First(), ( AvfxTexture )cover ) );
                foreach( var (field, value) in new (string, JsonNode)[] {
                    ("Enabled", true), ("ColorToAlpha", false), ("UseScreenCopy", false), ("PreviousFrameCopy", false), ("UvSetIdx", uvSet),
                    ("TextureCalculateColor", colourBy), ("TextureCalculateAlpha", alphaBy), ("TextureBorderU", edge2), ("TextureBorderV", edge2),
                } ) Set( id, $"{particle}.TC{n + 2}.{field}", value );
            }
            // A palette: each channel of the first texture, plus the offset, is the place along the palette's width its value is taken from.
            if( own && e["palette"] is JsonObject palette ) {
                if( e["texture"] == null ) throw new ArgumentException( "palette 需要 texture / it recolours a texture" );
                var ramp = Cover( palette["texture"]?.ToString() ?? throw new ArgumentException( "palette: texture" ), "p" );
                if( !node.TP.IsAssigned() ) Data( Assign( id, $"{particle}.TP", true ) );
                file.Command.AddAndExecute( new AvfxNodeSelectCommand<AvfxTexture>( node.TP.NodeSelects.OfType<AvfxNodeSelect<AvfxTexture>>().First(), ( AvfxTexture )ramp ) );
                Set( id, $"{particle}.TP.Enabled", true );
                Set( id, $"{particle}.TP.TextureBorder", palette["border"]?.ToString() ?? "Clamp" );
                Data( Curve( id, $"{particle}.TP.Offset", Reduce( Keys( palette["offset"], 1, default ), 0, 0.002f ), "Const", "Const", null ) );
                if( node.TP.OffsetRandom.IsAssigned() ) Data( Assign( id, $"{particle}.TP.OffsetRandom", false ) );
            }

            // A texture that bends the others' UVs: red moves them along U and green along V, by (value - 0.5) x power. Switched by UV set.
            void Extra( string part, AvfxParticleAttribute at, JsonObject from, string suffix, string power, float strength, params (string, JsonNode)[] fields ) {
                if( e["texture"] == null ) throw new ArgumentException( $"{suffix}: 需要 texture / needs a texture" );
                var image = Cover( from["texture"]?.ToString() ?? throw new ArgumentException( $"{suffix}: texture" ), suffix );
                var set = NextUv( from, "scroll", "uv", suffix, false );
                if( !at.IsAssigned() ) Data( Assign( id, $"{particle}.{part}", true ) );
                file.Command.AddAndExecute( new AvfxNodeSelectCommand<AvfxTexture>( at.NodeSelects.OfType<AvfxNodeSelect<AvfxTexture>>().First(), ( AvfxTexture )image ) );
                var edge2 = from["border"]?.ToString() ?? "Repeat";
                foreach( var (field, value) in fields.Concat( [("Enabled", true), ("UvSetIdx", set), ("TextureBorderU", edge2), ("TextureBorderV", edge2)] ) ) Set( id, $"{particle}.{part}.{field}", value );
                Data( Curve( id, $"{particle}.{part}.{power}", Reduce( Keys( from["power"], 1, new( strength ) ), 0, 0.0005f ), "Const", "Const", null ) );
            }
            if( own && e["distortion"] is JsonObject bend ) {
                var bent = ( bend["targets"] as JsonArray )?.Select( t => ( int )t!.GetValue<double>() ).ToList() ?? [0];
                if( bent.Any( t => t < 0 || t >= setOf.Count ) ) throw new ArgumentException( $"distortion: targets 0..{setOf.Count - 1}" );
                Extra( "TD", node.TD, bend, "distortion", "DPow", 0.1f, [.. Enumerable.Range( 0, 4 ).Select( n => ($"TargetUv{n + 1}", ( JsonNode )bent.Any( t => setOf[t] == n )) )] );
            }
            // A normal map, for what goes by the surface's direction: "fresnel".
            if( own && e["normal"] is JsonObject bumps ) Extra( "TN", node.TN, bumps, "normal", "NPow", 1 );

            void Constant( string path, float value ) => Data( Curve( id, path, [new JsonObject { ["time"] = 0, ["value"] = value }], "Const", "Const", null ) );
            // A UV set turns and stretches about the middle of the texture, then moves: "uv" keys all three, "scroll" is a steady speed.
            if( own ) foreach( var (set, from, key, moves) in uvs ) {
                var moving = from[moves] as JsonObject;
                var (stretch, shift) = (Keys( moving?["scale"], 2, Vector4.One ), moving?["scroll"] == null ? null : Keys( moving["scroll"], 2, default ));
                foreach( var axis in "XY" ) {
                    var at = axis == 'X' ? 0 : 1;
                    Data( Curve( id, $"{particle}.UvSets[{set}].Scale.{axis}", Reduce( stretch, at, 0.001f ), "Const", "Const", null ) );
                    var speed = from[key]?[at]?.GetValue<double>() ?? 0; // texture widths per second
                    if( shift != null && moving["step"]?.GetValue<bool>() == true ) // a sheet of pictures: each stays until the next
                        Data( Curve( id, $"{particle}.UvSets[{set}].Scroll.{axis}", Fits( [.. shift.Where( ( k, i ) => i == 0 || MathF.Abs( k.Value[at] - shift[i - 1].Value[at] ) > 1e-5f ).Select( k => ( JsonNode )new JsonObject { ["time"] = k.Time, ["value"] = k.Value[at], ["type"] = "Step" } )], $"{moves}.scroll" ), "Const", "Const", null ) );
                    else if( shift != null ) Data( Curve( id, $"{particle}.UvSets[{set}].Scroll.{axis}", Reduce( shift, at, 0.001f ), "Const", "Const", null ) );
                    else if( speed == 0 ) Constant( $"{particle}.UvSets[{set}].Scroll.{axis}", 0 );
                    else Data( Curve( id, $"{particle}.UvSets[{set}].Scroll.{axis}", [new JsonObject { ["time"] = 0, ["value"] = 0 }, new JsonObject { ["time"] = life, ["value"] = speed * life / 30 }], "Const", "Add", null ) );
                }
                // The template's own sets are turned and moved at random by what they were for: the game shows it, the preview does not.
                foreach( var (part, name) in new (AvfxBase, string)[] { (node.UvSets[set].RotRandom, "RotRandom"), (node.UvSets[set].Scale.RX, "Scale.RX"), (node.UvSets[set].Scale.RY, "Scale.RY"), (node.UvSets[set].Scroll.RX, "Scroll.RX"), (node.UvSets[set].Scroll.RY, "Scroll.RY") } )
                    if( part.IsAssigned() ) Data( Assign( id, $"{particle}.UvSets[{set}].{name}", false ) );
                if( set > 1 ) Set( id, $"{particle}.UvSets[{set}].CalculateUVType", "ByParameter" );
                if( set != 1 || moving != null ) Data( Curve( id, $"{particle}.UvSets[{set}].Rot", Reduce( Keys( moving?["rotation"], 1, default ), 0, 0.1f ), "Const", "Const", null ) );
            }

            // Colour, at frames counted from the element's start
            var colour = Thin( Keys( e["color"], 3, new( 1, 1, 1, 0 ) ), "color" );
            Data( Curve( id, $"{particle}.Color.RGB", [.. colour.Select( k => ( JsonNode )new JsonObject { ["time"] = k.Time, ["value"] = new JsonArray( k.Value.X, k.Value.Y, k.Value.Z ) } )], "Const", "Const", null ) );
            void Scalar( string path, string key, float fallback ) => Data( Curve( id, path, [.. Thin( Keys( e[key], 1, new( fallback ) ), key ).Select( k => ( JsonNode )new JsonObject { ["time"] = k.Time, ["value"] = k.Value.X } )], "Const", "Const", null ) );
            Scalar( $"{particle}.Color.A", "alpha", 1 );
            Scalar( $"{particle}.Color.Bri", "brightness", 1 );
            Constant( $"{particle}.Color.SclA", 1 );
            // The game's own skins have only a colour here; how much of them shows is in their two colours.
            if( e["skin"] != null ) {
                foreach( var part in new[] { "A", "Bri", "SclA" } ) Data( Assign( id, $"{particle}.Color.{part}", false ) );
            }

            // Movement: metres, Y up, +Z ahead of the character
            void Axes( string path, List<(int Time, Vector4 Value)> keys ) {
                Set( id, $"{path}.AxisConnectType", "None" );
                for( var axis = 0; axis < 3; axis++ ) Data( Curve( id, $"{path}.{"XYZ"[axis]}", Reduce( keys, axis, path.EndsWith( "Rotation" ) ? 0.1f : 0.0005f ), "Const", "Const", null ) );
            }
            if( e["skin"] == null ) { // a skin is wherever the body is
            Axes( $"{particle}.Position", Keys( e["position"], 3, default ) );
            Axes( $"{particle}.Scale", Keys( e["scale"], 3, Vector4.One ) );
            Axes( $"{particle}.Rotation", e["quaternion"] != null ? Euler( Keys( e["quaternion"], 4, new( 0, 0, 0, 1 ) ) ) : Keys( e["rotation"], 3, default ) );
            // How far each copy may differ from that, either way, drawn once for each axis at its birth
            void Spread( string path, string key, float limit ) {
                if( e[key] == null ) return;
                var keys = Keys( e[key], 3, default );
                for( var axis = 0; axis < 3; axis++ ) Data( Curve( id, $"{path}.R{"XYZ"[axis]}", Reduce( keys, axis, limit ), "Const", "Const", "FirstPlusMinus" ) );
            }
            Spread( $"{particle}.Position", "positionRandom", 0.0005f );
            Spread( $"{particle}.Rotation", "rotationRandom", 0.1f );
            }
            // "carry": the place and turn of what the copies leave from, which they go on following. The game's turning emitters are made so.
            var carry = e["carry"] as JsonObject;
            Axes( $"{emitter}.Position", Keys( carry?["position"], 3, default ) );
            Axes( $"{emitter}.Rotation", carry?["quaternion"] != null ? Euler( Keys( carry["quaternion"], 4, new( 0, 0, 0, 1 ) ) ) : Keys( carry?["rotation"], 3, default ) );
            if( carry != null ) {
                Set( id, $"{emitter}.RotationOrderType", "ZXY" );
                foreach( var field in new[] { "LoopStart", "LoopEnd" } ) Set( id, $"{emitter}.{field}", 0 );
                Set( id, $"{emitter}.Particles[0].ParentInfluenceCoord", "AllAlways" );
            }
            Axes( $"{emitter}.Scale", [(0, Vector4.One)] );
            if( e["emitFrom"]?.ToString() is { Length: > 0 } shape ) {
                // Copies appear at the vertices of a mesh and leave along their normals.
                var points = Path.Combine( folder, shape );
                if( !File.Exists( points ) || !GltfModel.ImportEmitterModel( points, out var corners, out _ ) ) throw new ArgumentException( $"emitFrom: {shape}" );
                var source = file.Main.Emitters[added["emitter"]![0]!.GetValue<int>()];
                Retype( source, EmitterType.Model );
                var spread = Number( "emitScale", 1 ); // how far apart the places are, as the mesh has them without it
                var from = $"emit {spread} {points}"; // elements that leave from the same mesh share it
                if( !parts.TryGetValue( from, out var ready ) ) {
                    var made = file.Main.Models[Data( AddNode( id, "model", 0, donor ) )["index"]!.GetValue<int>()];
                    // Meshes repeat a vertex for every face it belongs to.
                    var unique = corners.GroupBy( c => c.Position.Value ).Select( g => g.First() ).ToList();
                    foreach( var corner in unique ) corner.Position.Value *= spread;
                    made.AllEmitVertexes.Clear();
                    made.AllVertexNumbers.Clear();
                    made.AllEmitVertexes.AddRange( unique.Select( v => new UiEmitVertex( made, v ) ) );
                    made.AllVertexNumbers.AddRange( unique.Select( ( _, i ) => { var number = new AvfxVertexNumber(); number.Order.Value = i; return new UiVertexNumber( number ); } ) );
                    parts[from] = ready = made;
                }
                var at = ( AvfxModel )ready;
                new EffectLinks( file ).Slots( source ).First( s => s.Name.Contains( "Shape" ) ).Connect( at );
                Scalar( $"{particle}.AirResistance", "speedScale", 1 ); // what is left of its speed
                var data = ( AvfxEmitterDataModel )source.GetData();
                data.GenerateMethodType.Value = GenerateMethod.RandomOnVertex;
                data.GenerateMethodType.SetAssigned( true );
                data.RotationOrderType.SetAssigned( true );
                foreach( var (curve, value) in new[] { (data.InjectionSpeed, Number( "speed", 0 )) } ) {
                    curve.SetAssigned( true );
                    curve.Keys.Clear();
                    curve.Keys.Add( new AvfxCurveKey( curve, KeyType.Linear, 0, 1, 1, value ) );
                }
                EffectRepair.Tidy( data );
            }
            if( Number( "count", 1 ) > 1 || e["interval"] != null ) Set( id, $"{emitter}.Particles[0].CreateTime", 0 ); // by the emitter's count and interval, not once at its birth
            Constant( $"{emitter}.CreateCount", Math.Max( 1, Number( "count", 1 ) ) );
            Constant( $"{emitter}.CreateInterval", Number( "interval", 10000 ) );
            Set( id, $"{emitter}.Life.Value", life ); // the template's own ends after 60 frames, and repeating with it

            // Effects carry their own sound.
            if( e["sound"]?.ToString() is { Length: > 0 } sound ) {
                if( !Dalamud.GameFileExists( sound ) ) throw new ArgumentException( $"找不到声音 / no such sound: {sound}" );
                Data( Assign( id, $"{emitter}.Sound", true ) );
                Set( id, $"{emitter}.Sound", sound );
                Data( Assign( id, $"{emitter}.SoundNumber", true ) );
                Set( id, $"{emitter}.SoundNumber", ( int )Number( "soundNumber", 0 ) );
            }

            // Timing and what it hangs from
            // The game's effects never have more than 27 entries in one timeline: past that, more timelines, all started at once
            var timeline = parts.TryGetValue( "timeline", out var current ) ? current.GetIdx() : 0;
            if( file.Main.Timelines[timeline].Items.Count >= PerTimeline ) {
                timeline = Data( AddNode( id, "timeline", -1, null ) )["index"]!.GetValue<int>();
                while( file.Main.Timelines[timeline].Items.Count > 0 ) Data( RemoveItem( id, $"Main.Timelines[{timeline}].Items[0]" ) );
                var starts = Data( AddItem( id, "Main.Schedulers[0].Items" ) )["path"]!.GetValue<string>();
                Set( id, $"{starts}.Enabled", true );
                Set( id, $"{starts}.StartTime", 0 );
                Set( id, $"{starts}.TimelineIdx", timeline );
                parts["timeline"] = file.Main.Timelines[timeline];
            }
            var item = Data( AddItem( id, $"Main.Timelines[{timeline}].Items" ) )["path"]!.GetValue<string>();
            Set( id, $"{item}.Enabled", true );
            Set( id, $"{item}.StartTime", start );
            Set( id, $"{item}.EndTime", end );
            Set( id, $"{item}.EmitterIdx", added["emitter"]![0]!.GetValue<int>() );
            var bind = e["bind"] as JsonObject;
            // Elements that hang from the same place share a binder: the game's effects never have more than 13.
            var place = $"bind {bind?["to"]} {bind?["point"]} {bind?["follow"]} {bind?["travel"]}";
            if( parts.TryGetValue( place, out var shared ) ) { Set( id, $"{item}.BinderIdx", shared.GetIdx() ); return; }
            var binder = Data( AddNode( id, "binder", 0, donor ) )["index"]!.GetValue<int>();
            parts[place] = file.Main.Binders[binder];
            Set( id, $"Main.Binders[{binder}].PropStart.BindPointType", bind?["to"]?.ToString() is "target" ? "Target" : "Caster" );
            if( bind?["point"] is JsonValue point && point.TryGetValue<int>( out var number ) && number > 0 ) {
                Set( id, $"Main.Binders[{binder}].PropStart.BindTargetPointType", "ByName" );
                Set( id, $"Main.Binders[{binder}].PropStart.BindPointId", number );
            }
            else Set( id, $"Main.Binders[{binder}].PropStart.BindTargetPointType", bind?["point"]?.ToString() is "ground" ? "FitGround" : "Origin" );
            Set( id, $"Main.Binders[{binder}].Life", bind?["follow"]?.GetValue<bool>() == false ? 1 : -1 );
            // From the caster's point to the target's middle in so many frames, the way the game's own arrows fly
            if( bind?["travel"]?.GetValue<double>() is { } travel ) {
                var path = file.Main.Binders[binder];
                Retype( path, BinderType.Linear );
                if( path.GetData() is AvfxBinderDataLinear line ) foreach( var curve in new[] { line.CarryOverFactor, line.CarryOverFactorRandom } ) curve.SetAssigned( false ); // the game's have none
                Copy( path.PropStart, path.PropGoal ).SetAssigned( true );
                Set( id, $"Main.Binders[{binder}].PropGoal.BindPointType", "Target" );
                Set( id, $"Main.Binders[{binder}].PropGoal.BindTargetPointType", "ByName" );
                Set( id, $"Main.Binders[{binder}].PropGoal.BindPointId", 29 );
                Set( id, $"Main.Binders[{binder}].Life", Math.Max( 1, ( int )travel ) );
            }
            Set( id, $"{item}.BinderIdx", binder );
        }

        /// <summary>
        /// Colours the particle that covers the character's body: "edge" where it turns away from the camera, "middle" where it faces it,
        /// "amount" (0..1, keys) how much of it shows, "texture" multiplies it (colour and alpha), "tile" times over the body's own UVs.
        /// </summary>
        private void Skin( string id, AvfxFile file, string particle, AvfxParticle node, JsonObject skin, string folder, string gamePath, Dictionary<string, string> textures ) {
            if( node.GetData() is not AvfxParticleDataModelSkin data ) throw new ArgumentException( "skin" );
            void Put( AvfxCurveData curve, IEnumerable<(int Time, Vector3 Value)> keys ) {
                curve.SetAssigned( true );
                foreach( var part in new AvfxBase[] { curve.PreBehavior, curve.PostBehavior, curve.KeyList } ) part.SetAssigned( true );
                curve.Keys.Clear();
                foreach( var (time, v) in keys ) curve.Keys.Add( new AvfxCurveKey( curve, KeyType.Linear, time, v.X, v.Y, v.Z ) );
            }
            static Vector3 Last( float v ) => new( 1, 1, v );
            List<(int Time, Vector4 Value)> edge = Thin( Keys( skin["edge"], 3, Vector4.One ), "skin.edge" ), middle = Thin( Keys( skin["middle"], 3, Vector4.One ), "skin.middle" ), amount = Thin( Keys( skin["amount"], 1, Vector4.One ), "skin.amount" );
            foreach( var (colour, keys) in new[] { (data.ColorBegin, edge), (data.ColorEnd, middle) } ) {
                Put( colour.RGB, keys.Select( k => (k.Time, new Vector3( k.Value.X, k.Value.Y, k.Value.Z )) ) );
                Put( colour.A, amount.Select( k => (k.Time, Last( k.Value.X )) ) );
            }
            Put( data.FresnelCurve, [(0, Last( skin["power"] is JsonValue power ? ( float )power.GetValue<double>() : 1 ))] );
            foreach( var strength in new[] { data.SEM, data.EEM } ) Put( strength, [(0, Last( 1 ))] );
            if( skin["tile"] is JsonValue tile ) Put( node.UvSets[0].Scale.X, [(0, Last( ( float )tile.GetValue<double>() ))] );
            if( skin["texture"]?.ToString() is not { Length: > 0 } image ) {
                Set( id, $"{particle}.TC2.Enabled", false );
                return;
            }
            if( !textures.TryGetValue( image, out var texture ) ) textures[image] = texture = Texture( image, folder, gamePath );
            var slot = node.TC2.NodeSelects.OfType<AvfxNodeSelect<AvfxTexture>>().First().Selected ?? throw new ArgumentException( "skin.texture" );
            Set( id, $"Main.Textures[{file.Main.Textures.IndexOf( slot )}].Path", texture );
        }

        /// <summary>Gives an element a particle of another effect instead of the template's: its material stays, its own movement goes.</summary>
        private (JsonNode Added, string Particle) Look( string id, string donor, Dictionary<string, string> looks, string look, string emitter, JsonNode template, bool standIn ) {
            var hash = look.LastIndexOf( '#' );
            if( hash < 0 || !int.TryParse( look.AsSpan( hash + 1 ), out var index ) ) throw new ArgumentException( $"look 应写成 特效路径#粒子编号 / expected path#particle: {look}" );
            var path = look[..hash];
            if( !looks.TryGetValue( path, out var from ) ) looks[path] = from = Data( Load( path ) )["id"]!.GetValue<string>();
            var file = Effect( id );
            var copied = Data( AddNode( id, "particle", index, from ) );
            var added = copied["added"]!;
            var at = copied["index"]!.GetValue<int>();
            Set( id, $"{emitter}.Particles[0].TargetIdx", at );
            Data( RemoveNode( id, "particle", template["particle"]![0]!.GetValue<int>() ) );
            added["particle"] = new JsonArray( --at );
            added["emitter"] = template["emitter"]!.DeepClone();
            var (node, particle) = (file.Main.Particles[at], $"Main.Particles[{at}]");

            // Flat planes become meshes.
            if( !standIn && node.GetData() is not (AvfxParticleDataModel or AvfxParticleDataLightModel) ) {
                Retype( node, ParticleType.Model );
                added["model"] = new JsonArray( Data( AddNode( id, "model", 0, donor ) )["index"]!.GetValue<int>() );
                new EffectLinks( file ).Slots( node ).First().Connect( file.Main.Models[added["model"]![0]!.GetValue<int>()] );
            }
            foreach( var (name, part) in new (string, AvfxBase)[] {
                ("Gravity", node.Gravity), ("GravityRandom", node.GravityRandom), 
                ("RotVelX", node.RotVelX), ("RotVelXRandom", node.RotVelXRandom), ("RotVelY", node.RotVelY), ("RotVelYRandom", node.RotVelYRandom), ("RotVelZ", node.RotVelZ), ("RotVelZRandom", node.RotVelZRandom),
                ("Scale.RX", node.Scale.RX), ("Scale.RY", node.Scale.RY), ("Scale.RZ", node.Scale.RZ), ("Rotation.RX", node.Rotation.RX), ("Rotation.RY", node.Rotation.RY), ("Rotation.RZ", node.Rotation.RZ),
                ("Position.RX", node.Position.RX), ("Position.RY", node.Position.RY), ("Position.RZ", node.Position.RZ),
                ("Color.SclR", node.Color.SclR), ("Color.SclG", node.Color.SclG), ("Color.SclB", node.Color.SclB),
                ("Color.RanR", node.Color.RanR), ("Color.RanG", node.Color.RanG), ("Color.RanB", node.Color.RanB), ("Color.RanA", node.Color.RanA), ("Color.RBri", node.Color.RBri),
            } ) if( part.IsAssigned() ) Data( Assign( id, $"{particle}.{name}", false ) );
            foreach( var field in new[] { "LoopStart", "LoopEnd", "Life.ValRandom" } ) Set( id, $"{particle}.{field}", 0 );
            if( !standIn ) Set( id, $"{particle}.SimpleAnimEnable", false );
            Set( id, $"{particle}.CoordComputeOrderType", "Scale_Rot_Translate" );
            return (added, particle);
        }

        /// <summary>A game texture as it is, or an image converted to one.</summary>
        private static string Texture( string image, string folder, string gamePath ) {
            if( Path.GetExtension( image ) is ".atex" or ".tex" && Dalamud.GameFileExists( image.ToLowerInvariant() ) ) return image.ToLowerInvariant();
            var source = Path.Combine( folder, image );
            if( !File.Exists( source ) ) throw new FileNotFoundException( $"找不到贴图 / no such texture: {image}" );
            if( Path.GetExtension( source ).ToLowerInvariant() is not (".png" or ".dds" or ".atex" or ".tex") ) throw new ArgumentException( $"贴图要用 png、dds 或 atex / unsupported image: {image}" );
            var temp = Path.Combine( StudioPaths.WorkTempDir, $"vfx-{Guid.NewGuid():N}.atex" );
            try {
                new TextureReplace( gamePath, temp ).ImportFile( source );
                if( !File.Exists( temp ) || new FileInfo( temp ).Length < 80 ) throw new ArgumentException( $"贴图转换失败 / could not convert {image}" );
                SkillReplace.Put( gamePath, File.ReadAllBytes( temp ) );
            }
            finally { File.Delete( temp ); }
            return gamePath;
        }

        /// <summary>One value, or a list of {time, value}.</summary>
        private static List<(int Time, Vector4 Value)> Keys( JsonNode node, int size, Vector4 fallback ) {
            Vector4 Read( JsonNode value ) {
                if( value is JsonArray list && list.Count >= size ) return new( Number( list[0] ), size > 1 ? Number( list[1] ) : 0, size > 2 ? Number( list[2] ) : 0, size > 3 ? Number( list[3] ) : 0 );
                return size == 1 ? new( Number( value ) ) : throw new ArgumentException( $"需要 {size} 个数 / {size} numbers expected: {value?.ToJsonString()}" );
            }
            if( node == null ) return [(0, fallback)];
            if( node is JsonArray keys && keys.Count > 0 && keys[0] is JsonObject ) return [.. keys.OfType<JsonObject>().Select( k => (( int )MathF.Round( Number( k["time"] ) ), Read( k["value"] )) ).OrderBy( k => k.Item1 ).DistinctBy( k => k.Item1 )];
            return [(0, Read( node ))];
        }

        // The longest curve in the game's 4484 effects has 95 keys. One with 224 was not drawn, and the game stopped responding soon after.
        private const int MostKeys = 90;

        /// <summary>A curve with more keys than the game takes loses those a straight line between its neighbours replaces unseen; what is still too long is refused.</summary>
        private static List<(int Time, Vector4 Value)> Thin( List<(int Time, Vector4 Value)> keys, string what ) {
            if( keys.Count <= MostKeys ) return keys;
            var kept = new List<(int Time, Vector4 Value)> { keys[0] };
            for( var from = 0; from < keys.Count - 1; ) {
                bool Straight( int end ) => Enumerable.Range( from + 1, end - from - 1 ).All( i => {
                    var off = Vector4.Abs( Vector4.Lerp( keys[from].Value, keys[end].Value, ( keys[i].Time - keys[from].Time ) / ( float )( keys[end].Time - keys[from].Time ) ) - keys[i].Value );
                    return MathF.Max( MathF.Max( off.X, off.Y ), MathF.Max( off.Z, off.W ) ) <= 0.002f;
                } );
                var to = from + 1;
                while( to + 1 < keys.Count && Straight( to + 1 ) ) to++;
                kept.Add( keys[from = to] );
            }
            return kept.Count <= MostKeys ? kept : throw new ArgumentException( $"{what}: {keys.Count} 个关键帧，精简后还有 {kept.Count} 个，最多 {MostKeys} / too many keys" );
        }

        private static JsonArray Fits( JsonArray keys, string what ) => keys.Count <= MostKeys ? keys : throw new ArgumentException( $"{what}: {keys.Count} 个关键帧，最多 {MostKeys} / too many keys" );

        private static JsonArray Reduce( List<(int Time, Vector4 Value)> keys, int axis, float limit ) {
            for( ; ; limit = MathF.Max( limit, 1e-4f ) * 1.25f ) if( ReduceTo( keys, axis, limit ) is { Count: <= MostKeys } fits ) return fits;
        }

        private static JsonArray ReduceTo( List<(int Time, Vector4 Value)> keys, int axis, float limit ) {
            var kept = new List<int> { 0 };
            while( kept[^1] < keys.Count - 1 ) {
                int from = kept[^1], to = from + 1;
                bool Straight( int end ) => Enumerable.Range( from + 1, end - from - 1 ).All( i => MathF.Abs( float.Lerp( keys[from].Value[axis], keys[end].Value[axis], ( keys[i].Time - keys[from].Time ) / ( float )( keys[end].Time - keys[from].Time ) ) - keys[i].Value[axis] ) <= limit );
                while( to + 1 < keys.Count && Straight( to + 1 ) ) to++;
                kept.Add( to );
            }
            if( kept.Count == 2 && MathF.Abs( keys[kept[0]].Value[axis] - keys[kept[1]].Value[axis] ) <= limit ) kept.RemoveAt( 1 );
            return [.. kept.Select( i => ( JsonNode )new JsonObject { ["time"] = keys[i].Time, ["value"] = keys[i].Value[axis] } )];
        }

        /// <summary>Rotations as the game's ZXY angles in degrees, without jumps between frames.</summary>
        private static List<(int Time, Vector4 Value)> Euler( List<(int Time, Vector4 Value)> rotations ) {
            var result = new List<(int, Vector4)>();
            Vector3 last = default;
            foreach( var (time, q) in rotations ) {
                var m = Matrix4x4.CreateFromQuaternion( Quaternion.Normalize( new( q.X, q.Y, q.Z, q.W ) ) );
                var x = MathF.Asin( Math.Clamp( -m.M32, -1, 1 ) );
                var angles = MathF.Abs( m.M32 ) > 0.9999f ? new Vector3( x, MathF.Atan2( -m.M13, m.M11 ), 0 ) : new Vector3( x, MathF.Atan2( m.M31, m.M33 ), MathF.Atan2( m.M12, m.M22 ) );
                angles *= 180 / MathF.PI;
                // The same rotation, written the other way round.
                var other = new Vector3( 180 - angles.X, angles.Y + 180, angles.Z + 180 );
                Vector3 Near( Vector3 v ) => new( v.X - 360 * MathF.Round( ( v.X - last.X ) / 360 ), v.Y - 360 * MathF.Round( ( v.Y - last.Y ) / 360 ), v.Z - 360 * MathF.Round( ( v.Z - last.Z ) / 360 ) );
                last = result.Count > 0 && Vector3.Distance( Near( other ), last ) < Vector3.Distance( Near( angles ), last ) ? Near( other ) : Near( angles );
                result.Add( (time, new( last, 0 )) );
            }
            return result;
        }
    }
}
