using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Automation;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Parsing;

namespace VfxEditor.Standalone.Core {
    /// <summary>Materials: every setting the shader takes, and presets.</summary>
    public sealed partial class EditorSession {
        private (Document Doc, MtrlFile File) Material( string id ) {
            var doc = Get( id );
            return doc.File is MtrlFile file ? (doc, file) : throw new ArgumentException( $"{doc.Id} 不是材质（.mtrl）/ is not a material" );
        }

        /// <summary>The game path of a material: what it replaces, or where it was opened from.</summary>
        public static string MaterialPath( string target, string source ) => !string.IsNullOrEmpty( target ) ? target : File.Exists( source ) ? SkillReplace.GamePathOf( source ) ?? Path.GetFileName( source ) : source;
        private static string MaterialPath( Document doc ) => MaterialPath( doc.Target, doc.SourcePath );

        private static string Both( string text ) => text.Replace( "¦", " / " );
        private static string Hex( uint v ) => $"0x{v:X8}";
        private static JsonNode Floats( float[] values ) => values == null ? null : new JsonArray( [.. values.Select( v => ( JsonNode )v )] );
        private static JsonArray Texts( IEnumerable<string> texts ) => new( [.. texts.Select( t => ( JsonNode )Both( t ) )] );
        private static JsonObject KeyValue( uint v ) => new() { ["value"] = Hex( v ), ["name"] = ShaderFacts.KeyName( v ) };

        /// <param name="show">"changed", "file", "common" or "all" constants.</param>
        public JsonObject MaterialInfo( string id, string show, string query ) => Run( () => {
            var (doc, file) = Material( id );
            if( show is not ("changed" or "file" or "common" or "all") ) throw new ArgumentException( "show: changed, file, common, all" );
            var (facts, constants, survey) = (file.Facts(), MaterialSettings.Constants( file ), MaterialSurvey.Current);
            var shown = constants.Where( c => show switch { "changed" => c.Changed, "file" => c.InFile, "common" => c.InFile || survey.Common( file.Shader.Value, c.Id ), _ => true } )
                .Where( c => string.IsNullOrWhiteSpace( query ) || $"{Hex( c.Id )} {c.Name?.Title} {c.Name?.Help} {c.Place}".Contains( query.Trim(), StringComparison.OrdinalIgnoreCase ) ).ToList();
            return Wire.Success( new JsonObject {
                ["document"] = Summary( doc ),
                ["shader"] = file.Shader.Value,
                ["shaderFound"] = facts != null,
                ["flags"] = $"0x{file.AllFlags:X}",
                ["colourRows"] = file.ColourRows,
                ["constantCount"] = constants.Count,
                ["constants"] = new JsonArray( [.. shown.Select( c => {
                    var row = new JsonObject { ["id"] = Hex( c.Id ), ["name"] = c.Name == null ? "未确认 / not confirmed" : Both( c.Name.Title ), ["place"] = c.Place, ["value"] = Floats( c.Current ), ["default"] = Floats( c.Default ), ["inFile"] = c.InFile };
                    if( c.Name != null ) row["help"] = Both( c.Name.Help );
                    if( !c.Supported ) row["notOfThisShader"] = true;
                    return ( JsonNode )row;
                } )] ),
                ["keys"] = new JsonArray( [.. MaterialSettings.Keys( file ).Select( k => {
                    var row = new JsonObject { ["id"] = Hex( k.Id ), ["name"] = ShaderFacts.KeyName( k.Id ), ["value"] = KeyValue( k.Current ), ["default"] = k.Default is { } d ? KeyValue( d ) : null, ["inFile"] = k.InFile, ["values"] = new JsonArray( [.. k.Values.Select( v => ( JsonNode )KeyValue( v ) )] ) };
                    if( !k.Supported ) row["notOfThisShader"] = true;
                    return ( JsonNode )row;
                } )] ),
                ["textures"] = new JsonArray( [.. MaterialSettings.Samplers( file ).Select( s => {
                    var row = new JsonObject { ["id"] = Hex( s.Id ), ["name"] = s.Name, ["texture"] = s.Texture, ["missing"] = s.Missing };
                    if( !s.Supported ) row["notOfThisShader"] = true;
                    return ( JsonNode )row;
                } )] ),
            } );
        } );

        /// <summary>Changes and resets settings of a material, all as one undo step.</summary>
        /// <param name="reset">Ids of constants and keys to put back to the shader's default; "all" for all.</param>
        public JsonObject MaterialSet( string id, string shader, IReadOnlyDictionary<string, float[]> constants, IReadOnlyDictionary<string, string> keys, IReadOnlyDictionary<string, string> textures, IReadOnlyCollection<string> reset ) => Run( () => {
            var (doc, file) = Material( id );
            if( string.IsNullOrWhiteSpace( shader ) && constants is not { Count: > 0 } && keys is not { Count: > 0 } && textures is not { Count: > 0 } && reset is not { Count: > 0 } )
                throw new ArgumentException( "没有要改的 / nothing to change" );
            MaterialSettings.Together( file, () => {
                if( !string.IsNullOrWhiteSpace( shader ) && shader.Trim() != file.Shader.Value ) {
                    if( MtrlFile.PackagePath( shader.Trim() ).Path.Length == 0 ) throw new ArgumentException( $"没有着色器包 / no such shader package: {shader}" );
                    file.Command.AddAndExecute( new ParsedSimpleCommand<string>( file.Shader, shader.Trim(), file.Shader.OnChangeAction ) );
                }
                foreach( var each in reset ?? [] ) {
                    if( each.Trim().Equals( "all", StringComparison.OrdinalIgnoreCase ) ) { MaterialSettings.ResetAll( file ); continue; }
                    if( ConstantId( file, each, false ) is { } constant ) MaterialSettings.ResetConstant( file, constant );
                    else MaterialSettings.ResetKey( file, KeyId( file, each ) );
                }
                foreach( var (name, value) in constants ?? new Dictionary<string, float[]>() ) MaterialSettings.SetConstant( file, ConstantId( file, name, true ).Value, value ?? [] );
                foreach( var (name, value) in keys ?? new Dictionary<string, string>() ) MaterialSettings.SetKey( file, KeyId( file, name ), Named( value, CrcOf ) );
                foreach( var (name, value) in textures ?? new Dictionary<string, string>() ) MaterialSettings.SetTexture( file, SamplerId( file, name ), value );
            } );
            AutomationLog.Record( "material_set", doc.Id );
            return Wire.Success( new JsonObject {
                ["document"] = Summary( doc ), ["shader"] = file.Shader.Value,
                ["changedConstants"] = MaterialSettings.Constants( file ).Count( c => c.Changed ), ["constantsInFile"] = file.ConstantList.Count,
                ["missingTextures"] = Texts( MaterialSettings.Samplers( file ).Where( s => s.Missing ).Select( s => s.Name ) ),
            } );
        } );

        private static uint Named( string text, Func<string, uint?> find ) => find( text?.Trim() ?? "" ) ?? MaterialPreset.Number( text );
        private static uint? CrcOf( string name ) => Formats.ShpkFormat.Utils.CrcMaps.Keys.Where( k => k.Value.Equals( name, StringComparison.OrdinalIgnoreCase ) ).Select( k => ( uint? )k.Key ).FirstOrDefault();
        private static uint KeyId( MtrlFile file, string name ) => Named( name, CrcOf ) is var id && MaterialSettings.Keys( file ).Exists( k => k.Id == id ) ? id : throw new ArgumentException( $"这个材质没有常量或着色器键 {name} / no such constant or key" );
        private static uint SamplerId( MtrlFile file, string name ) => Named( name, n => MaterialSettings.Samplers( file ).Find( s => s.Name.Equals( n, StringComparison.OrdinalIgnoreCase ) || s.Name.Equals( "g_" + n, StringComparison.OrdinalIgnoreCase ) )?.Id );
        private static uint? ConstantId( MtrlFile file, string name, bool must ) {
            var all = MaterialSettings.Constants( file );
            if( all.Find( c => c.Name?.Title.Split( '¦' ).Contains( name.Trim(), StringComparer.OrdinalIgnoreCase ) == true ) is { } known ) return known.Id;
            if( !must && CrcOf( name.Trim() ) != null ) return null;
            var id = MaterialPreset.Number( name );
            return must || all.Exists( c => c.Id == id ) ? id : null;
        }

        // ===== Presets =====

        private static JsonObject Describe( MaterialPreset p, bool mine, string help = "" ) => new() {
            ["id"] = p.Id, ["name"] = Both( p.Name ), ["mine"] = mine, ["available"] = true, ["shader"] = p.Shader, ["takenFrom"] = p.Source, ["help"] = Both( help ),
            ["alikeInGame"] = p.Of > 0 ? $"{p.Like}/{p.Of}" : null,
        };

        public JsonObject MaterialPresets() => Run( () => {
            var known = MaterialSurvey.Current.Presets;
            return Wire.Success( new JsonObject {
                ["presets"] = new JsonArray( [
                    .. MaterialSurvey.Kinds.Select( k => ( JsonNode )( known.Find( p => p.Id == k.Id ) is { } p ? Describe( p, false, k.Help )
                        : new JsonObject { ["id"] = k.Id, ["name"] = Both( k.Name ), ["mine"] = false, ["available"] = false, ["help"] = "数值还没有从游戏里统计：vfx material survey / its values have not been counted from the game yet" } ) ),
                    .. MaterialLibrary.Mine().Select( p => ( JsonNode )Describe( p, true ) ),
                ] ),
            } );
        } );

        /// <param name="fill">Give the shader the game's shared textures where the material has none.</param>
        /// <param name="check">Only say what would change.</param>
        public JsonObject ApplyMaterialPreset( string id, string preset, bool fill, bool check ) => Run( () => {
            var (doc, file) = Material( id );
            var chosen = MaterialLibrary.Find( preset );
            var plan = chosen.Look( file, fill, MaterialPath( doc ) );
            if( !check && plan.Changes.Count > 0 ) {
                chosen.Apply( file, fill );
                AutomationLog.Record( "material_preset", $"{doc.Id} {chosen.Id}" );
            }
            return Wire.Success( new JsonObject {
                ["document"] = Summary( doc ), ["preset"] = Both( chosen.Name ), ["takenFrom"] = chosen.Source, ["written"] = !check && plan.Changes.Count > 0,
                ["changes"] = Texts( plan.Changes ), ["warnings"] = Texts( plan.Warnings ),
                ["missingTextures"] = new JsonArray( [.. plan.Missing.Select( s => ( JsonNode )new JsonObject { ["id"] = Hex( s.Id ), ["name"] = s.Name, ["default"] = s.Default, ["filled"] = fill && s.Default.Length > 0 } )] ),
            } );
        } );

        public JsonObject SaveMaterialPreset( string id, string name, bool replace ) => Run( () => {
            var (doc, file) = Material( id );
            return Wire.Success( new JsonObject { ["preset"] = Describe( MaterialLibrary.Save( MaterialPreset.From( file, name ?? "", MaterialPath( doc ) ), replace ), true ) } );
        } );
    }
}
