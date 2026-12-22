using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Formats.ShpkFormat;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// The settings of every material the game's gear, weapons, creatures and bodies wear, and what their shaders take. They can be collected
    /// into one file on a computer with the game, so that they can be counted elsewhere. Only reads the game's files; pictures, models and
    /// programs are not collected.
    /// </summary>
    public static class GameMaterials {
        /// <param name="Tags">What wears it: gear, who makes that (cloth, leather, metal), skin, hair.</param>
        public sealed record Sample( string Path, MaterialData Data, HashSet<string> Tags ) {
            /// <summary>Some of the items that show it.</summary>
            public uint[] Items { get; init; } = [];
        }

        // ===== Reading the game =====

        // Rows of the CraftType table
        private static readonly Dictionary<uint, string> Makers = new() { [2] = "metal", [4] = "leather", [5] = "cloth" };

        /// <summary>Every material of the game's gear, weapons, creatures and bodies.</summary>
        public static IEnumerable<Sample> OfGame( Action<string> say ) {
            var made = new Dictionary<uint, HashSet<string>>();
            try {
                foreach( var recipe in Dalamud.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Recipe>() )
                    if( recipe.ItemResult.RowId > 0 && Makers.TryGetValue( recipe.CraftType.RowId, out var by ) ) ( made.TryGetValue( recipe.ItemResult.RowId, out var list ) ? list : made[recipe.ItemResult.RowId] = [] ).Add( by );
            }
            catch( Exception e ) { say( $"Recipe: {e.Message}" ); }
            say( $"{made.Count} 件装备由裁衣匠、制革匠、铸甲匠制作 / pieces made by weavers, leatherworkers and armorers" );

            var worn = ModelSwap.AllMaterials( say );
            var files = worn.ToDictionary( f => f.Key, f => {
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
                if( data != null ) yield return new( path, data, tags ) { Items = worn.TryGetValue( path, out var by ) ? [.. by.Where( t => !t.Creature ).Select( t => t.Id ).Distinct().Take( 8 )] : [] };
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

        // ===== In a file =====

        private const string Format = "vfxstudio-materials";

        /// <summary>Writes a line of JSON for each material and each shader package. Numbers with a point are kept as their bits, so none is lost.</summary>
        /// <returns>How many materials and packages, and how many packages could not be read.</returns>
        public static (int Materials, int Packages, int Bad) Collect( IEnumerable<Sample> samples, Func<string, byte[]> package, string game, string output, Action<string> say ) {
            var (count, bad, shaders) = (0, 0, new HashSet<string>( StringComparer.OrdinalIgnoreCase ));
            var partial = output + ".tmp";
            using( var writer = new StreamWriter( new GZipStream( File.Create( partial ), CompressionLevel.Optimal ) ) ) {
                void Line( JsonObject line ) => writer.Write( line.ToJsonString() + "\n" );
                Line( new() { ["format"] = Format, ["version"] = 1, ["game"] = game } );
                foreach( var sample in samples ) {
                    var (path, data, tags) = sample;
                    Line( new() {
                        ["material"] = path, ["shader"] = data.Shader, ["flags"] = data.Flags, ["rows"] = data.ColourRows, ["glow"] = Bits( data.Glow ),
                        ["surface"] = data.Surface is { } s ? new JsonArray( Bits( s.Rough ), Bits( s.Metal ) ) : null,
                        ["keys"] = Array( data.Keys.Select( k => new JsonArray( k.Id, k.Value ) ) ),
                        ["constants"] = Array( data.Constants.Select( c => new JsonArray( [c.Id, .. c.Values.Select( v => ( JsonNode )Bits( v ) )] ) ) ),
                        ["samplers"] = Array( data.Samplers.Select( s => new JsonArray( s.Id, s.Flags, s.Texture ) ) ),
                        ["tags"] = Array( tags.Order( StringComparer.Ordinal ).Select( t => ( JsonNode )t ) ), ["items"] = Array( sample.Items.Select( i => ( JsonNode )i ) ),
                    } );
                    shaders.Add( data.Shader );
                    count++;
                }
                foreach( var shader in shaders.Order( StringComparer.Ordinal ) ) {
                    try {
                        using var reader = new BinaryReader( new MemoryStream( package( shader ) ) );
                        var file = new ShpkFile( reader, false );
                        Line( Describe( shader, file ) );
                        file.Dispose();
                    }
                    catch( Exception e ) { bad++; say( $"{shader}: {e.Message}" ); }
                }
            }
            File.Move( partial, output, true );
            return (count, shaders.Count, bad);
        }

        private static JsonNode Bits( float v ) => BitConverter.SingleToUInt32Bits( v );
        private static JsonArray Array( IEnumerable<JsonNode> items ) => new( [.. items] );

        /// <summary>What a package takes from a material.</summary>
        private static JsonObject Describe( string shader, ShpkFile file ) {
            var used = file.MaterialKeyValues();
            return new() {
                ["package"] = shader, ["defaults"] = file.HasDefaultMaterialValues.Value,
                ["constants"] = Array( file.MaterialParameters.Select( p => new JsonArray( [p.Id.Value, p.Offset.Value, ( int )p.Size.Value / 4, .. ( file.HasDefaultMaterialValues.Value ? p.Default ?? [] : [] ).Select( Bits )] ) ) ),
                ["keys"] = Array( file.MaterialKeys.Select( ( k, i ) => new JsonArray( [k.Id.Value, k.DefaultValue.Value, .. used[i].Order().Select( v => ( JsonNode )v )] ) ) ),
                ["samplers"] = Array( file.Samplers.Select( s => new JsonArray( s.Id, s.GetText(), s.Slot.Value ) ) ),
            };
        }

        /// <summary>What <see cref="Collect"/> wrote.</summary>
        public static (string Game, List<Sample> Samples, Dictionary<string, ShaderFacts> Packages) Read( string path ) {
            using var reader = new StreamReader( new GZipStream( File.OpenRead( path ), CompressionMode.Decompress ) );
            var head = JsonNode.Parse( reader.ReadLine() ?? "{}" );
            if( head?["format"]?.ToString() != Format || ( int? )head["version"] != 1 ) throw new ArgumentException( $"不是 vfx material collect 写的文件 / not a file of vfx material collect: {path}" );
            static float Number( JsonNode bits ) => BitConverter.UInt32BitsToSingle( ( uint )bits );
            var (samples, packages) = (new List<Sample>(), new Dictionary<string, ShaderFacts>( StringComparer.OrdinalIgnoreCase ));
            while( reader.ReadLine() is { } text ) {
                var line = JsonNode.Parse( text );
                IEnumerable<JsonArray> Rows( string name ) => line[name].AsArray().Select( r => r.AsArray() );
                if( line["package"] is { } package ) { packages[package.ToString()] = ShaderFacts.Of( ( bool )line["defaults"], Rows( "constants" ), Rows( "keys" ), Rows( "samplers" ), Number ); continue; }
                var data = new MaterialData {
                    Shader = line["shader"].ToString(), Flags = ( uint )line["flags"], ColourRows = ( int )line["rows"], Glow = Number( line["glow"] ),
                    Surface = line["surface"] is JsonArray s ? (Number( s[0] ), Number( s[1] )) : null,
                };
                data.Keys.AddRange( Rows( "keys" ).Select( k => (( uint )k[0], ( uint )k[1]) ) );
                data.Constants.AddRange( Rows( "constants" ).Select( c => (( uint )c[0], c.Skip( 1 ).Select( Number ).ToArray()) ) );
                data.Samplers.AddRange( Rows( "samplers" ).Select( m => (( uint )m[0], ( uint )m[1], m[2].ToString()) ) );
                samples.Add( new( line["material"].ToString(), data, [.. line["tags"].AsArray().Select( t => t.ToString() )] ) { Items = [.. line["items"].AsArray().Select( i => ( uint )i )] } );
            }
            return (head["game"]?.ToString() ?? "", samples, packages);
        }
    }
}
