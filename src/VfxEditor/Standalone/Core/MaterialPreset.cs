using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Formats.MtrlFormat;
using VfxEditor.Formats.MtrlFormat.Shader;
using VfxEditor.Parsing;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// How a material is drawn, without what it shows: its shader, keys, constants, samplers and flags, but not its textures or colours.
    /// Taken from a whole material, never put together by hand, so every one is known to belong together.
    /// </summary>
    public sealed class MaterialPreset {
        public const string Format = "vfxstudio-material";

        /// <param name="Default">A texture of the game's that can stand in when a material has none for it; empty when there is no such.</param>
        public sealed record Sampling( uint Id, string Name, uint Flags, string Default );

        public string Id = "", Name = "";
        /// <summary>The material it was taken from.</summary>
        public string Source = "";
        /// <summary>For the built-in ones: how many of the game's materials of this kind there are, and how many are set up like this one.</summary>
        public int Of, Like;
        public string Shader = "";
        public uint Flags;
        /// <summary>Rows of colours the material had.</summary>
        public int ColourRows;
        public List<(uint Id, uint Value)> Keys = [];
        public List<(uint Id, float[] Values)> Constants = [];
        public List<Sampling> Samplers = [];

        // ===== Taking =====

        public static MaterialPreset From( MtrlFile file, string name, string source ) => new() {
            Name = name, Source = source ?? "", Shader = file.Shader.Value, Flags = file.AllFlags, ColourRows = file.ColourRows,
            Keys = [.. file.KeyList.Select( k => (k.Id.Value, k.Value.Value) )],
            Constants = [.. file.ConstantList.Select( c => (c.Id.Value, c.Values.Select( v => v.Value ).ToArray()) )],
            Samplers = [.. MaterialSettings.Samplers( file ).Where( s => s.InFile ).Select( s => new Sampling( s.Id, s.Name, MaterialSettings.FlagsOf( file.SamplerList.Find( o => o.Id.Value == s.Id ) ), Shared( s.Texture ) ) )],
        };

        /// <summary>A texture many materials use, not one of the thing's own.</summary>
        public static string Shared( string texture ) => texture.StartsWith( "chara/common/", StringComparison.OrdinalIgnoreCase ) ? texture : "";

        // ===== Putting on =====

        /// <param name="Changes">What would be written, one line each.</param>
        /// <param name="Missing">Textures the preset's shader takes that the material has none for.</param>
        public sealed record Plan( List<string> Changes, List<string> Warnings, List<Sampling> Missing );

        /// <summary>What putting it on would change, before anything is.</summary>
        /// <param name="path">The material's game path, to look at the model that wears it as well.</param>
        public Plan Look( MtrlFile file, bool fill = false, string path = null ) {
            var (changes, warnings) = (new List<string>(), new List<string>());
            var facts = ShaderFacts.Of( Shader );
            if( file.Shader.Value != Shader ) changes.Add( $"着色器：{file.Shader.Value} → {Shader}¦Shader: {file.Shader.Value} → {Shader}" );
            var flipped = file.AllFlags ^ Flags;
            if( ( flipped & 0x01 ) != 0 ) changes.Add( ( Flags & 0x01 ) != 0 ? "隐藏背面¦Back sides hidden" : "显示背面¦Back sides shown" );
            if( ( flipped & 0x10 ) != 0 ) changes.Add( ( Flags & 0x10 ) != 0 ? "打开半透明¦Transparency on" : "关闭半透明¦Transparency off" );
            if( ( flipped & ~0x11u ) != 0 ) changes.Add( $"其余着色器标志：0x{file.AllFlags & ~0x11u:X} → 0x{Flags & ~0x11u:X}¦Other shader flags: 0x{file.AllFlags & ~0x11u:X} → 0x{Flags & ~0x11u:X}" );
            var keys = file.KeyList.Select( k => (k.Id.Value, k.Value.Value) ).ToList();
            foreach( var (id, value) in Keys ) if( !keys.Contains( (id, value) ) ) {
                var before = keys.Where( k => k.Item1 == id ).Select( k => ShaderFacts.KeyName( k.Item2 ) + " → " ).FirstOrDefault( "" );
                changes.Add( $"着色器键 {ShaderFacts.KeyName( id )}：{before}{ShaderFacts.KeyName( value )}¦Shader key {ShaderFacts.KeyName( id )}: {before}{ShaderFacts.KeyName( value )}" );
            }
            if( keys.Count( k => !Keys.Exists( p => p.Id == k.Item1 ) ) is > 0 and var fewer ) changes.Add( $"去掉 {fewer} 个着色器键¦{fewer} shader keys taken out" );
            var constants = file.ConstantList.Select( c => (Id: c.Id.Value, Values: c.Values.Select( v => v.Value ).ToArray()) ).ToList();
            var changed = Constants.Where( p => constants.Find( c => c.Id == p.Id ) is var own && ( own.Values == null || !MaterialSettings.Same( own.Values, p.Values ) ) ).ToList();
            foreach( var (id, values) in changed.Where( c => MaterialNames.Of( c.Id ) != null ) ) {
                var name = MaterialNames.Of( id ).Title.Split( '¦' );
                changes.Add( $"{name[0]}：{Text( values )}¦{name[^1]}: {Text( values )}" );
            }
            if( changed.Count( c => MaterialNames.Of( c.Id ) == null ) is > 0 and var more ) changes.Add( $"写入 {more} 个常量¦{more} constants written" );
            if( constants.Count( c => !Constants.Exists( p => p.Id == c.Id ) ) is > 0 and var gone ) changes.Add( $"{gone} 个常量恢复默认¦{gone} constants back to their defaults" );

            var (kept, missing) = Sort( file, facts );
            if( file.SamplerList.Count - kept.Count is > 0 and var dropped ) changes.Add( $"去掉 {dropped} 个新着色器不用的采样器（贴图路径留在文件里）¦{dropped} samplers the shader does not use taken out (their texture paths stay in the file)" );
            if( kept.Count( k => k.Flags != MaterialSettings.FlagsOf( k.Own ) ) is > 0 and var sampled ) changes.Add( $"{sampled} 个采样器的采样方式¦How {sampled} samplers read their texture" );
            if( fill ) foreach( var s in missing.Where( s => s.Default.Length > 0 ) ) changes.Add( $"补上贴图 {s.Name}：{s.Default}¦Texture added for {s.Name}: {s.Default}" );
            var lacking = missing.Where( s => !fill || s.Default.Length == 0 ).ToList();

            foreach( var s in lacking ) warnings.Add( $"缺贴图 {s.Name}{( s.Default.Length > 0 ? "（可以用游戏的通用贴图补上）" : "，要自己准备一张" )}¦No texture for {s.Name}{( s.Default.Length > 0 ? " (one of the game's shared ones can stand in)" : "; it needs one of its own" )}" );
            if( facts == null ) warnings.Add( $"读不到着色器包 {Shader}，没法核对这些设置¦The package {Shader} cannot be read, so the settings could not be checked" );
            else if( Keys.Exists( k => facts.KeyOf( k.Id ) is not { } key || !key.Values.Contains( k.Value ) ) || Constants.Exists( c => facts.ConstantOf( c.Id )?.Count != c.Values.Length ) )
                warnings.Add( $"着色器包 {Shader} 和预设对不上，可能是游戏更新过¦The package {Shader} does not match the preset; the game may have been updated" );
            if( file.ColourRows != ColourRows ) {
                static (string, string) Rows( int n ) => n == 0 ? ("没有颜色表", "no colour table") : ($"{n} 行颜色表", $"{n} rows of colours");
                var ((a, x), (b, y)) = (Rows( ColourRows ), Rows( file.ColourRows ));
                warnings.Add( $"参考的材质有{( ColourRows == 0 ? "" : " " )}{a}，这个文件是{( file.ColourRows == 0 ? "" : " " )}{b}；颜色可能对不上¦The material it was taken from has {x}, this file has {y}; colours may come out wrong" );
            }
            if( facts != null && MaterialModel.Lacking( facts, Keys, path ) is { Count: > 0 } lacks )
                warnings.Add( $"模型里没有这个着色器要的{string.Join( "、", lacks.Select( l => l.Split( '¦' )[0] ) )}，写入后可能显示不对¦The model has no {string.Join( ", ", lacks.Select( l => l.Split( '¦' )[^1] ) )}, which this shader reads; it may come out wrong" );
            return new( changes, warnings, missing );
        }

        private static string Text( float[] values ) => string.Join( ", ", values.Select( v => v.ToString( "0.###", CultureInfo.InvariantCulture ) ) );

        private (List<(MtrlSampler Own, uint Flags)> Kept, List<Sampling> Missing) Sort( MtrlFile file, ShaderFacts facts ) {
            var kept = new List<(MtrlSampler, uint)>();
            foreach( var own in file.SamplerList ) {
                if( Samplers.Find( s => s.Id == own.Id.Value ) is { } same ) kept.Add( (own, same.Flags) );
                else if( facts == null || facts.SamplerOf( own.Id.Value ) != null ) kept.Add( (own, MaterialSettings.FlagsOf( own )) );
            }
            return (kept, [.. Samplers.Where( s => !file.SamplerList.Exists( o => o.Id.Value == s.Id ) )]);
        }

        /// <summary>Writes it into a material as one undo step. Texture paths and the colour table stay as they are.</summary>
        /// <param name="fill">Also give the shader the game's shared textures where the material has none.</param>
        public void Apply( MtrlFile file, bool fill = false ) {
            var facts = ShaderFacts.Of( Shader );
            MaterialSettings.Edit( file, run => {
                if( file.Shader.Value != Shader ) run( new ParsedSimpleCommand<string>( file.Shader, Shader, file.Shader.OnChangeAction ) );
                if( file.AllFlags != Flags ) {
                    run( new ParsedSimpleCommand<uint>( file.OtherFlags, Flags & ~0x11u ) );
                    run( new ParsedSimpleCommand<ShaderFlagOptions>( file.OptionFlags, ( ShaderFlagOptions )( Flags & 0x11u ) ) );
                }
                if( !file.KeyList.Select( k => (k.Id.Value, k.Value.Value) ).SequenceEqual( Keys ) ) run( new ListSetCommand<MtrlKey>( file.KeyList, Keys.Select( k => new MtrlKey( k.Id, k.Value ) ) ) );
                if( file.ConstantList.Count != Constants.Count || file.ConstantList.Zip( Constants ).Any( p => p.First.Id.Value != p.Second.Id || !MaterialSettings.Same( [.. p.First.Values.Select( v => v.Value )], p.Second.Values ) ) )
                    run( new ListSetCommand<MtrlMaterialParameter>( file.ConstantList, Constants.Select( c => MaterialSettings.NewConstant( file, c.Id, c.Values ) ) ) );

                var (kept, missing) = Sort( file, facts );
                var samplers = kept.Select( k => MaterialSettings.FlagsOf( k.Own ) == k.Flags ? k.Own : MaterialSettings.NewSampler( file, k.Own.Id.Value, k.Flags, k.Own.TextureIndex.Value ) ).ToList();
                if( fill ) foreach( var s in missing.Where( s => s.Default.Length > 0 ) ) samplers.Add( MaterialSettings.NewSampler( file, s.Id, s.Flags, MaterialSettings.AddTexture( file, run, s.Default ) ) );
                if( !samplers.SequenceEqual( file.SamplerList ) ) run( new ListSetCommand<MtrlSampler>( file.SamplerList, samplers ) );
            } );
        }

        // ===== As text =====

        private static string Hex( uint v ) => $"0x{v:X8}";
        public static uint Number( string text ) {
            text = text?.Trim() ?? "";
            var hex = text.StartsWith( "0x", StringComparison.OrdinalIgnoreCase );
            return uint.TryParse( hex ? text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.None, CultureInfo.InvariantCulture, out var v ) ? v : throw new ArgumentException( $"不是编号：{text}（应像 0x29AC0223）/ not a number: {text}" );
        }

        public JsonObject ToJson() => new() {
            ["format"] = Format, ["version"] = 1, ["id"] = Id, ["name"] = Name, ["source"] = Source, ["of"] = Of, ["like"] = Like,
            ["shader"] = Shader, ["flags"] = Hex( Flags ), ["colourRows"] = ColourRows,
            ["keys"] = new JsonObject( Keys.DistinctBy( k => k.Id ).Select( k => new KeyValuePair<string, JsonNode>( Hex( k.Id ), Hex( k.Value ) ) ) ),
            ["constants"] = new JsonObject( Constants.DistinctBy( c => c.Id ).Select( c => new KeyValuePair<string, JsonNode>( Hex( c.Id ), new JsonArray( [.. c.Values.Select( v => ( JsonNode )v )] ) ) ) ),
            ["samplers"] = new JsonArray( [.. Samplers.Select( s => ( JsonNode )new JsonObject { ["id"] = Hex( s.Id ), ["name"] = s.Name, ["flags"] = Hex( s.Flags ), ["default"] = s.Default } )] ),
        };

        public static MaterialPreset FromJson( JsonNode json ) {
            if( json?["format"]?.ToString() != Format ) throw new ArgumentException( "不是材质预设 / not a material preset" );
            if( ( int?)json["version"] is not 1 ) throw new ArgumentException( "这个材质预设是更新的版本做的，请先更新程序 / the preset is from a newer version" );
            try {
                return new() {
                    Id = json["id"]?.ToString() ?? "", Name = json["name"]?.ToString() ?? "", Source = json["source"]?.ToString() ?? "", Of = ( int? )json["of"] ?? 0, Like = ( int? )json["like"] ?? 0,
                    Shader = json["shader"]!.ToString(), Flags = Number( json["flags"]!.ToString() ), ColourRows = ( int )json["colourRows"]!,
                    Keys = [.. json["keys"]!.AsObject().Select( k => (Number( k.Key ), Number( k.Value!.ToString() )) )],
                    Constants = [.. json["constants"]!.AsObject().Select( c => (Number( c.Key ), c.Value!.AsArray().Select( v => ( float )v! ).ToArray()) )],
                    Samplers = [.. json["samplers"]!.AsArray().Select( s => new Sampling( Number( s!["id"]!.ToString() ), s["name"]!.ToString(), Number( s["flags"]!.ToString() ), s["default"]?.ToString() ?? "" ) )],
                };
            }
            catch( Exception e ) when( e is NullReferenceException or InvalidOperationException or FormatException ) { throw new ArgumentException( $"材质预设读不出来 / the material preset cannot be read: {e.Message}" ); }
        }
    }
}
