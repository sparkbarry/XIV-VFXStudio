using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// How the game's own materials are set up: for each shader which constants, keys and textures are used, and for each kind of preset
    /// one of the game's materials that is set up like most of its kind. Made once from a game install by "vfx material survey"; the
    /// result comes with the program as Files/material-survey.json, so nothing in it is made up.
    /// </summary>
    public sealed class MaterialSurvey {
        public sealed record Kind( string Id, string Name, string Help );

        /// <summary>The kinds of preset, in the order they are shown.</summary>
        public static readonly Kind[] Kinds = [
            new( "cloth", "布料¦Cloth", "裁衣匠做的装备最常用的设置¦As most gear made by weavers" ),
            new( "leather", "皮革¦Leather", "制革匠做的装备最常用的设置¦As most gear made by leatherworkers" ),
            new( "metal", "金属¦Metal", "铸甲匠做的装备最常用的设置¦As most gear made by armorers" ),
            new( "glow", "发光¦Glowing", "颜色表里有发光颜色的装备最常用的设置¦As most gear with light in its colour table" ),
            new( "veil", "半透明¦See-through", "打开了半透明的装备最常用的设置¦As most gear with transparency on" ),
            new( "glass", "玻璃¦Glass", "使用 characterglass.shpk 的材质最常用的设置¦As most materials with characterglass.shpk" ),
            new( "stockings", "丝袜¦Stockings", "使用 characterstockings.shpk 的材质最常用的设置¦As most materials with characterstockings.shpk" ),
            new( "skin", "皮肤¦Skin", "身体皮肤最常用的设置¦As most skin of the body" ),
            new( "hair", "头发¦Hair", "头发最常用的设置¦As most hair" ),
        ];

        public sealed class ConstantUse { public int Written { get; set; } public int Changed { get; set; } public Dictionary<string, int> Values { get; set; } = []; }
        public sealed class SamplerUse { public string Name { get; set; } = ""; public int Files { get; set; } public bool Expected { get; set; } public string Shared { get; set; } = ""; public int SharedFiles { get; set; } }
        public sealed class ShaderUse {
            public int Files { get; set; }
            public Dictionary<string, ConstantUse> Constants { get; set; } = [];
            public Dictionary<string, Dictionary<string, int>> Keys { get; set; } = [];
            public Dictionary<string, SamplerUse> Samplers { get; set; } = [];
            public Dictionary<string, int> ColourRows { get; set; } = [];
        }
        /// <summary>What the materials of a kind have in common, to judge its preset by.</summary>
        public sealed class KindUse {
            public int Files { get; set; }
            public Dictionary<string, int> Setups { get; set; } = [];
            public float Roughness { get; set; }
            public float Metalness { get; set; }
            public List<string> Examples { get; set; } = [];
        }

        public string Game { get; set; } = "";
        public int Files { get; set; }
        public Dictionary<string, ShaderUse> Shaders { get; set; } = [];
        public Dictionary<string, KindUse> KindUses { get; set; } = [];
        public List<MaterialPreset> Presets = [];

        // ===== The one that is used =====

        private static MaterialSurvey current;
        /// <summary>The one in the settings folder, for trying a new one, else the one that comes with the program; empty when there is neither.</summary>
        public static MaterialSurvey Current {
            get {
                if( current != null ) return current;
                foreach( var folder in new[] { Dalamud.PluginInterface?.ConfigDirectory?.ToString(), Path.Combine( Plugin.RootLocation, "Files" ) } ) {
                    var path = folder == null ? null : Path.Combine( folder, "material-survey.json" );
                    if( !File.Exists( path ) ) continue;
                    try { return current = Load( path ); }
                    catch( Exception e ) { Dalamud.Error( e, $"Could not read {path}" ); }
                }
                return current = new();
            }
            internal set => current = value;
        }

        /// <summary>Used by a twentieth of the game's materials with this shader to say something other than the default.</summary>
        public bool Common( string shader, uint constant ) => Shaders.TryGetValue( shader, out var use ) && use.Constants.TryGetValue( Hex( constant ), out var c ) && c.Changed * 20 >= use.Files;
        public bool Knows( string shader ) => Shaders.ContainsKey( shader );

        private static string Hex( uint v ) => $"0x{v:X8}";
        private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public void Save( string path ) {
            var json = JsonSerializer.SerializeToNode( this, Pretty )!.AsObject();
            json["Presets"] = new JsonArray( [.. Presets.Select( p => ( JsonNode )p.ToJson() )] );
            File.WriteAllText( path, json.ToJsonString( Pretty ) );
        }
        public static MaterialSurvey Load( string path ) {
            var json = JsonNode.Parse( File.ReadAllText( path ) )!.AsObject();
            var survey = json.Deserialize<MaterialSurvey>() ?? new();
            survey.Presets = [.. json["Presets"]?.AsArray().Select( MaterialPreset.FromJson ) ?? []];
            return survey;
        }

        // ===== Counting =====

        /// <param name="Tags">Of <see cref="Kinds"/>, those it is an example of by what wears it; the rest is read from the material.</param>
        public sealed record Sample( string Path, MaterialData Data, HashSet<string> Tags );

        /// <summary>Which kinds a material is one of.</summary>
        private static IEnumerable<string> KindsOf( Sample s ) {
            var shader = s.Data.Shader.ToLowerInvariant();
            if( shader == "characterglass.shpk" ) { yield return "glass"; yield break; }
            if( shader == "characterstockings.shpk" ) { yield return "stockings"; yield break; }
            if( s.Tags.Contains( "skin" ) ) { if( shader == "skin.shpk" ) yield return "skin"; yield break; }
            if( s.Tags.Contains( "hair" ) ) { if( shader == "hair.shpk" ) yield return "hair"; yield break; }
            if( !s.Tags.Contains( "gear" ) || shader is "skin.shpk" or "hair.shpk" or "iris.shpk" ) yield break;
            if( ( s.Data.Flags & 0x10 ) != 0 ) { yield return "veil"; yield break; }
            if( s.Data.Glow > 0 ) { yield return "glow"; yield break; }
            // Plain gear by who makes it; what two of them make says nothing
            var made = s.Tags.Intersect( ["cloth", "leather", "metal"] ).ToList();
            if( made.Count == 1 ) yield return made[0];
        }

        public static MaterialSurvey Make( IEnumerable<Sample> samples, Func<string, ShaderFacts> factsOf, string game = "" ) {
            var survey = new MaterialSurvey { Game = game };
            var kinds = Kinds.ToDictionary( k => k.Id, _ => new List<Sample>() );
            foreach( var group in samples.GroupBy( s => s.Data.Shader ) ) {
                var (use, facts) = (survey.Shaders[group.Key] = new(), factsOf( group.Key ));
                var shared = new Dictionary<uint, Dictionary<string, int>>();
                foreach( var sample in group ) {
                    survey.Files++;
                    use.Files++;
                    Count( use.ColourRows, sample.Data.ColourRows.ToString() );
                    foreach( var (id, values) in sample.Data.Constants.DistinctBy( c => c.Id ) ) {
                        if( !use.Constants.TryGetValue( Hex( id ), out var c ) ) use.Constants[Hex( id )] = c = new();
                        c.Written++;
                        if( facts?.ConstantOf( id )?.Default is not { } usual || !MaterialSettings.Same( usual, values ) ) c.Changed++;
                        Count( c.Values, string.Join( ",", values.Select( v => v.ToString( "R", System.Globalization.CultureInfo.InvariantCulture ) ) ) );
                    }
                    foreach( var (id, value) in sample.Data.Keys ) {
                        if( !use.Keys.TryGetValue( Hex( id ), out var k ) ) use.Keys[Hex( id )] = k = [];
                        Count( k, Hex( value ) );
                    }
                    foreach( var (id, _, texture) in sample.Data.Samplers.DistinctBy( s => s.Id ) ) {
                        if( !use.Samplers.TryGetValue( Hex( id ), out var s ) ) {
                            var known = facts?.SamplerOf( id );
                            use.Samplers[Hex( id )] = s = new() { Name = known?.Name ?? "", Expected = known?.Material == true };
                            shared[id] = [];
                        }
                        s.Files++;
                        if( MaterialPreset.Shared( texture ) is { Length: > 0 } common ) Count( shared[id], common );
                    }
                    foreach( var kind in KindsOf( sample ) ) kinds[kind].Add( sample );
                }
                foreach( var (id, textures) in shared ) if( textures.Count > 0 ) {
                    var most = textures.OrderByDescending( t => t.Value ).ThenBy( t => t.Key, StringComparer.Ordinal ).First();
                    (use.Samplers[Hex( id )].Shared, use.Samplers[Hex( id )].SharedFiles) = (most.Key, most.Value);
                }
                foreach( var c in use.Constants.Values ) c.Values = c.Values.OrderByDescending( v => v.Value ).ThenBy( v => v.Key, StringComparer.Ordinal ).Take( 8 ).ToDictionary();
            }
            foreach( var kind in Kinds ) if( kinds[kind.Id] is { Count: > 0 } of ) survey.Choose( kind, of );
            return survey;
        }

        private static void Count( Dictionary<string, int> counts, string what ) => counts[what] = counts.GetValueOrDefault( what ) + 1;

        /// <summary>Shader, flags, keys and textures: materials with the same are drawn by the same program.</summary>
        private static string Setup( MaterialData m ) => $"{m.Shader} 0x{m.Flags:X} rows {m.ColourRows} keys {string.Join( " ", m.Keys.OrderBy( k => k.Id ).Select( k => $"{Hex( k.Id )}={Hex( k.Value )}" ) )} samplers {string.Join( " ", m.Samplers.Select( s => Hex( s.Id ) ).Order() )}";

        /// <summary>Of the most common setup, the material whose constants are nearest to what most of them have.</summary>
        private void Choose( Kind kind, List<Sample> of ) {
            var setups = of.GroupBy( s => Setup( s.Data ) ).OrderByDescending( g => g.Count() ).ThenBy( g => g.Key, StringComparer.Ordinal ).ToList();
            var alike = setups[0].OrderBy( s => s.Path, StringComparer.Ordinal ).ToList();
            static string Text( float[] v ) => v == null ? "" : string.Join( ",", v.Select( BitConverter.SingleToUInt32Bits ) );
            static float[] Value( MaterialData m, uint id ) => m.Constants.Find( c => c.Id == id ).Values;
            var usual = alike.SelectMany( s => s.Data.Constants.Select( c => c.Id ) ).Distinct().ToDictionary( id => id,
                id => alike.GroupBy( s => Text( Value( s.Data, id ) ) ).OrderByDescending( g => g.Count() ).ThenBy( g => g.Key, StringComparer.Ordinal ).First().Key );
            var chosen = alike.MinBy( s => usual.Count( u => Text( Value( s.Data, u.Key ) ) != u.Value ) );
            var use = Shaders[chosen.Data.Shader];
            Presets.Add( new() {
                Id = kind.Id, Name = kind.Name, Source = chosen.Path, Of = of.Count, Like = alike.Count, Shader = chosen.Data.Shader, Flags = chosen.Data.Flags, ColourRows = chosen.Data.ColourRows,
                Keys = [.. chosen.Data.Keys], Constants = [.. chosen.Data.Constants],
                Samplers = [.. chosen.Data.Samplers.Select( s => new MaterialPreset.Sampling( s.Id, use.Samplers[Hex( s.Id )].Name is { Length: > 0 } n ? n : Hex( s.Id ), s.Flags, use.Samplers[Hex( s.Id )].Shared ) )],
            } );
            var surfaces = of.Select( s => s.Data.Surface ).OfType<(float Rough, float Metal)>().ToList();
            KindUses[kind.Id] = new() {
                Files = of.Count, Setups = setups.Take( 5 ).ToDictionary( g => g.Key, g => g.Count() ), Examples = [.. alike.Where( s => s != chosen ).Take( 5 ).Select( s => s.Path )],
                Roughness = surfaces.Count == 0 ? 0 : surfaces.Select( s => s.Rough ).Order().ElementAt( surfaces.Count / 2 ), Metalness = surfaces.Count == 0 ? 0 : surfaces.Select( s => s.Metal ).Order().ElementAt( surfaces.Count / 2 ),
            };
        }

        // ===== The game's materials =====

        // Rows of the CraftType table
        private static readonly Dictionary<uint, string> Makers = new() { [2] = "metal", [4] = "leather", [5] = "cloth" };

        /// <summary>Every material of the game's gear, weapons, creatures and bodies.</summary>
        public static IEnumerable<Sample> OfGame( Action<string> say ) {
            var made = new Dictionary<uint, HashSet<string>>();
            foreach( var recipe in Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Recipe>() )
                if( recipe.ItemResult.RowId > 0 && Makers.TryGetValue( recipe.CraftType.RowId, out var by ) ) ( made.TryGetValue( recipe.ItemResult.RowId, out var list ) ? list : made[recipe.ItemResult.RowId] = [] ).Add( by );
            say( $"{made.Count} 件装备由裁衣匠、制革匠、铸甲匠制作 / pieces made by weavers, leatherworkers and armorers" );

            var files = ModelSwap.AllMaterials().ToDictionary( f => f.Key, f => {
                var tags = new HashSet<string>();
                foreach( var thing in f.Value ) {
                    if( thing.Type is not ('e' or 'a') ) continue;
                    tags.Add( "gear" );
                    if( made.TryGetValue( thing.Id, out var by ) ) tags.UnionWith( by );
                }
                return tags;
            } );
            foreach( var (path, tag) in Bodies() ) files.TryAdd( path, [tag] );
            say( $"{files.Count} 个材质 / materials" );

            var (done, bad) = (0, 0);
            foreach( var (path, tags) in files ) {
                MaterialData data = null;
                try { data = MaterialData.Read( Dalamud.DataManager.GetFile( path ).Data ); }
                catch( Exception e ) { if( ++bad <= 10 ) say( $"{path}: {e.Message}" ); }
                if( ++done % 5000 == 0 ) say( $"{done}/{files.Count}" );
                if( data != null ) yield return new( path, data, tags );
            }
            if( bad > 0 ) say( $"{bad} 个读不出来 / could not be read" );
        }

        /// <summary>Skin and hair of every race.</summary>
        private static IEnumerable<(string Path, string Tag)> Bodies() {
            foreach( var (race, _, _) in GameTables.Races ) foreach( var (folder, letter, suffix, tag, most) in new[] { ("body", 'b', "", "skin", 200), ("hair", 'h', "_hir", "hair", 400) } )
                for( var n = 1; n <= most; n++ ) foreach( var end in "ab" ) foreach( var version in new[] { "v0001/", "" } ) {
                    var path = $"chara/human/{race}/obj/{folder}/{letter}{n:0000}/material/{version}mt_{race}{letter}{n:0000}{suffix}_{end}.mtrl";
                    if( Dalamud.GameFileExists( path ) ) yield return (path, tag);
                }
        }
    }
}
