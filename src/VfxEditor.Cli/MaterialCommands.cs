using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli;

/// <summary>
/// Materials: every setting their shader takes, and presets.
///   vfx material &lt;.mtrl&gt; [--show changed|file|common|all] [--find text] [changes…] [--out x.mtrl|x.pmp] [--overwrite] [--json]
///     changes: --shader x.shpk  --preset name [--fill]  --reset id|all  --set id=1,2,3  --key id=value  --texture sampler=game/path.tex
///     without --out nothing is written, only shown
///   vfx material presets                                the built-in ones and one's own, which vfx preset renames, deletes and shares
///   vfx material save &lt;.mtrl&gt; --name N [--replace]
///   vfx material collect [--out vfx-materials.json.gz]  takes the settings of the game's materials into one file
///   vfx material survey [--from vfx-materials.json.gz] [--out material-survey.json]    counts the game's materials; the built-in presets come from it
///   vfx material check [--files dir]                    self-check with made-up files; needs no game
/// </summary>
internal static class MaterialCommands {
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run( List<string> args, bool json ) {
        args = [.. args.Skip( 1 )];
        List<string> All( string name ) {
            var values = new List<string>();
            for( var i = args.IndexOf( name ); i >= 0; i = args.IndexOf( name ) ) {
                if( i + 1 >= args.Count ) throw new ArgumentException( $"{name}: 缺少值 / needs a value" );
                values.Add( args[i + 1] );
                args.RemoveRange( i, 2 );
            }
            return values;
        }
        string One( string name ) => All( name ).LastOrDefault();
        bool Flag( string name ) => args.Remove( name );
        try {
            var (output, overwrite, name, replace) = (One( "--out" ), Flag( "--overwrite" ), One( "--name" ), Flag( "--replace" ));
            var session = new EditorSession();
            switch( args.FirstOrDefault() ) {
                case "check": return MaterialCheck.Run( One( "--files" ) );
                case "collect": return MaterialCollect.Run( output );
                case "survey": return Survey( One( "--from" ), output ?? "material-survey.json", overwrite );
                case "presets": {
                    var known = Need( session.MaterialPresets() );
                    if( json ) Console.WriteLine( known.ToJsonString( Pretty ) );
                    else foreach( var p in known["presets"]!.AsArray() ) Console.WriteLine( $"{p!["id"],-34} {p["name"]}  {( p["available"]!.GetValue<bool>() ? $"{p["shader"]}  {p["takenFrom"]}  {p["alikeInGame"]}" : p["help"] )}" );
                    return 0;
                }
                case "save" when args.Count == 2: {
                    var from = Need( session.Open( args[1] ) )["id"]!.ToString();
                    Console.WriteLine( Need( session.SaveMaterialPreset( from, name ?? throw new ArgumentException( "--name" ), replace ) )["preset"]!.ToJsonString( Pretty ) );
                    return 0;
                }
            }

            var (show, find, shader, preset, fill) = (One( "--show" ), One( "--find" ), One( "--shader" ), One( "--preset" ), Flag( "--fill" ));
            var (reset, set, keys, textures) = (All( "--reset" ), Pairs( All( "--set" ) ), Pairs( All( "--key" ) ), Pairs( All( "--texture" ) ));
            if( args.Count != 1 || args[0].StartsWith( "--" ) ) throw new ArgumentException( "vfx material <.mtrl> … ; vfx material presets|save|survey|check" );
            var id = Need( session.Open( args[0] ) )["id"]!.ToString();
            if( preset != null ) {
                var plan = Need( session.ApplyMaterialPreset( id, preset, fill, false ) );
                if( json ) Console.WriteLine( plan.ToJsonString( Pretty ) );
                else {
                    Console.WriteLine( $"{plan["preset"]}  <- {plan["takenFrom"]}" );
                    foreach( var c in plan["changes"]!.AsArray() ) Console.WriteLine( $"  {c}" );
                    foreach( var w in plan["warnings"]!.AsArray() ) Console.WriteLine( $"  ! {w}" );
                }
            }
            if( shader != null || reset.Count + set.Count + keys.Count + textures.Count > 0 )
                Need( session.MaterialSet( id, shader, set.ToDictionary( s => s.Key, s => Numbers( s.Value ) ), keys, textures, reset ) );

            var info = Need( session.MaterialInfo( id, show ?? "file", find ) );
            if( json ) Console.WriteLine( info.ToJsonString( Pretty ) );
            else Print( info );
            if( output == null ) return 0;
            var written = output.EndsWith( ".pmp", StringComparison.OrdinalIgnoreCase )
                ? session.ExportMod( output, new ModExport.Info( name ?? Path.GetFileNameWithoutExtension( output ) ), [id], null, false, overwrite, false )
                : session.Save( id, output, overwrite );
            Need( written );
            Console.WriteLine( $"wrote {Path.GetFullPath( output )}" );
            return 0;
        }
        catch( ArgumentException e ) {
            Console.Error.WriteLine( e.Message );
            return 2;
        }
    }

    private static JsonObject Need( JsonObject result ) => result["ok"]!.GetValue<bool>() ? result["data"]!.AsObject() : throw new ArgumentException( result["error"]!["message"]!.ToString() + ( result["data"]?["issues"]?.ToJsonString( Pretty ) ?? "" ) );
    private static Dictionary<string, string> Pairs( List<string> texts ) {
        var pairs = new Dictionary<string, string>();
        foreach( var text in texts ) pairs[text.IndexOf( '=' ) is var at and > 0 ? text[..at] : throw new ArgumentException( $"要写成 编号=值 / write it as id=value: {text}" )] = text[( at + 1 )..];
        return pairs;
    }
    private static float[] Numbers( string text ) => [.. text.Split( ',' ).Select( v => float.TryParse( v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n ) ? n : throw new ArgumentException( $"不是数字 / not a number: {v}" ) )];

    private static void Print( JsonObject info ) {
        static string Values( JsonNode values ) => values == null ? "?" : string.Join( ", ", values.AsArray().Select( v => v!.GetValue<float>().ToString( "0.####", CultureInfo.InvariantCulture ) ) );
        Console.WriteLine( $"{info["shader"]}{( info["shaderFound"]!.GetValue<bool>() ? "" : "  ! 读不到着色器包 / package not found" )}  flags {info["flags"]}  colour rows {info["colourRows"]}" );
        Console.WriteLine( $"constants: {info["constants"]!.AsArray().Count} of {info["constantCount"]}" );
        foreach( var c in info["constants"]!.AsArray() ) Console.WriteLine( $"  {( c!["inFile"]!.GetValue<bool>() ? "*" : " " )} {c["id"]}  {Values( c["value"] ),-32} default {Values( c["default"] ),-32} {c["name"]}  {c["place"]}{( c["notOfThisShader"] != null ? "  ! 着色器不用 / not of this shader" : "" )}" );
        Console.WriteLine( "keys:" );
        foreach( var k in info["keys"]!.AsArray() ) Console.WriteLine( $"  {( k!["inFile"]!.GetValue<bool>() ? "*" : " " )} {k["id"]} {k["name"]} = {k["value"]!["name"]}  of {string.Join( " | ", k["values"]!.AsArray().Select( v => v!["name"] ) )}" );
        Console.WriteLine( "textures:" );
        foreach( var t in info["textures"]!.AsArray() ) Console.WriteLine( $"  {( t!["missing"]!.GetValue<bool>() ? "!" : " " )} {t["id"]} {t["name"]} = {( t["texture"] ?? "缺 / missing" )}" );
    }

    private static int Survey( string from, string output, bool overwrite ) {
        if( from == null && Dalamud.DataManager == null ) throw new ArgumentException( "要有游戏文件：在装了 FF14 的电脑上运行，或用 --from 指定 vfx material collect 写的文件 / needs the game's files, or --from a file of vfx material collect" );
        if( File.Exists( output ) && !overwrite ) throw new ArgumentException( $"{output} 已存在，加 --overwrite 覆盖 / exists" );
        MaterialSurvey survey;
        if( from != null ) {
            var (game, samples, packages) = GameMaterials.Read( from );
            survey = MaterialSurvey.Make( samples, s => packages.GetValueOrDefault( s ), game );
        }
        else survey = MaterialSurvey.Make( GameMaterials.OfGame( Console.WriteLine ), ShaderFacts.Of, GameLocator.GameVersion( Dalamud.DataManager.GamePath ) );
        survey.Save( output );
        Console.WriteLine( $"{survey.Files} 个材质，{survey.Shaders.Count} 个着色器 / materials, shaders" );
        var problems = 0;
        // What the game's materials bind should be what the packages say comes from a material
        foreach( var (shader, use) in survey.Shaders.OrderByDescending( s => s.Value.Files ) ) {
            Console.WriteLine( $"{shader}: {use.Files}, {use.Constants.Count} 个常量被写过，{use.Constants.Count( c => c.Value.Changed * 20 >= use.Files )} 个常用 / constants written, common" );
            foreach( var (id, s) in use.Samplers.Where( s => !s.Value.Expected ) ) { problems++; Console.WriteLine( $"  ! 采样器 {id} {s.Name} 有 {s.Files} 个材质在用，但没算进材质要的贴图 / used by materials but not counted as theirs" ); }
        }
        foreach( var kind in MaterialSurvey.Kinds ) {
            if( survey.Presets.Find( p => p.Id == kind.Id ) is not { } preset ) { problems++; Console.WriteLine( $"! {kind.Name}: 没有找到材质 / none found" ); continue; }
            var use = survey.KindUses[kind.Id];
            Console.WriteLine( $"{kind.Name}: {preset.Source} [{preset.Shader}] {preset.Like}/{preset.Of}  roughness {use.Roughness:0.##} metalness {use.Metalness:0.##}" );
            if( Dalamud.DataManager == null ) continue;
            // Put on the material it came from, a preset changes nothing and has nothing to warn of
            var file = ( Formats.MtrlFormat.MtrlFile )FormatRegistry.Parse( FormatRegistry.ReadBytes( preset.Source, out _ ), preset.Source, verify: false );
            var plan = preset.Look( file, false, preset.Source );
            foreach( var odd in plan.Changes.Concat( plan.Warnings ) ) { problems++; Console.WriteLine( $"  ! {odd}" ); }
            file.Dispose();
        }
        Console.WriteLine( $"wrote {Path.GetFullPath( output )}; {problems} 个问题 / problems" );
        return problems == 0 ? 0 : 1;
    }
}
