using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpDX.WIC;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Standalone.Core {
    /// <summary>
    /// Screenshots of the game beside the preview of the same effects, with a number for how far apart they are. Run again
    /// after a change to the renderer, it says which effects came closer to the game and which went further away.
    /// </summary>
    public static class PreviewCompare {
        private const string ListName = "compare.json", BaselineName = "baseline.json", ReportName = "report.html";
        private const int Columns = 32;
        /// <summary>Smaller changes of the number (0-255) count as the same.</summary>
        private const double Same = 0.5;

        private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        public sealed record Result( string Name, double? Difference, double? Before, string Problem ) {
            public string Verdict => Problem.Length > 0 ? "failed" : Difference is not { } now ? "no screenshot" : Before is not { } then ? "new" : now < then - Same ? "better" : now > then + Same ? "worse" : "same";
        }

        /// <summary>Starts a folder: the list of effects to fill in, and where the screenshots go.</summary>
        public static string Start( string folder, IReadOnlyList<string> effects ) {
            var list = Path.Combine( folder, ListName );
            if( File.Exists( list ) ) throw new IOException( $"已经有了 / already there: {list}" );
            Directory.CreateDirectory( Path.Combine( folder, "game" ) );
            var names = new HashSet<string>();
            var items = new JsonArray();
            foreach( var effect in effects ) {
                var name = Path.GetFileNameWithoutExtension( effect );
                for( var n = 2; !names.Add( name ); n++ ) name = $"{Path.GetFileNameWithoutExtension( effect )}_{n}";
                items.Add( new JsonObject { ["name"] = name, ["effect"] = effect, ["shot"] = $"game/{name}.png", ["frame"] = 30, ["view"] = "caster", ["light"] = "night" } );
            }
            File.WriteAllText( list, new JsonObject { ["format"] = "vfx-compare", ["version"] = 1, ["items"] = items }.ToJsonString( Pretty ) );
            return list;
        }

        /// <summary>
        /// Renders every effect of the folder's list, compares it with its screenshot and writes the report.
        /// <paramref name="accept"/> keeps the numbers as the ones to compare later runs with; the first run does so anyway.
        /// </summary>
        public static (string Report, List<Result> Results) Run( EditorSession session, string folder, bool accept ) {
            var spec = JsonNode.Parse( File.ReadAllText( Path.Combine( folder, ListName ) ) );
            if( spec?["format"]?.ToString() != "vfx-compare" || spec["version"]?.GetValue<int>() != 1 || spec["items"] is not JsonArray items ) throw new InvalidDataException( $"{ListName}: format vfx-compare, version 1" );
            var baselinePath = Path.Combine( folder, BaselineName );
            var baseline = File.Exists( baselinePath ) ? JsonNode.Parse( File.ReadAllText( baselinePath ) ) as JsonObject ?? [] : [];
            var output = Path.Combine( folder, "preview" );
            Directory.CreateDirectory( output );

            var results = new List<Result>();
            var rows = new StringBuilder();
            var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
            foreach( var item in items.OfType<JsonObject>() ) {
                var name = item["name"]?.ToString() ?? "";
                var shot = item["shot"]?.ToString() ?? "";
                double? before = baseline[name]?.GetValue<double>(), difference = null;
                var problem = "";
                try {
                    if( name.Length == 0 || name.IndexOfAny( Path.GetInvalidFileNameChars() ) >= 0 || !seen.Add( name ) ) throw new InvalidDataException( $"name: “{name}” 不能用作文件名或重复 / not a file name, or used twice" );
                    difference = Compare( session, folder, item, shot, Path.Combine( output, name + ".png" ) );
                }
                catch( Exception e ) { problem = e.GetBaseException().Message; }
                var result = new Result( name, difference, before, problem );
                results.Add( result );
                rows.Append( Row( result, shot, difference != null ) );
            }

            if( accept || !File.Exists( baselinePath ) ) {
                foreach( var r in results ) if( r.Difference is { } value && ( accept || r.Before == null ) ) baseline[r.Name] = Math.Round( value, 2 );
                if( baseline.Count > 0 ) File.WriteAllText( baselinePath, baseline.ToJsonString( Pretty ) );
            }
            var report = Path.Combine( folder, ReportName );
            File.WriteAllText( report, Page( rows.ToString(), results ) );
            return (report, results);
        }

        private static double? Compare( EditorSession session, string folder, JsonObject item, string shot, string output ) {
            float? Number( string key ) => item[key] is JsonValue value ? ( float )value.GetValue<double>() : null;
            var picture = shot.Length > 0 && File.Exists( Path.Combine( folder, shot ) ) ? Path.Combine( folder, shot ) : null;
            var (width, height) = picture == null ? (960, 540) : Fit( Size( picture ) );
            EditorSession.RenderRequest Request( int frame ) => new() {
                Frame = frame, View = item["view"]?.ToString() ?? "side", Width = width, Height = height, Light = item["light"]?.ToString(),
                Yaw = Number( "yaw" ), Pitch = Number( "pitch" ), Distance = Number( "distance" ), LookAt = Number( "lookAt" ), TargetDistance = Number( "targetDistance" ) ?? 6,
                ShowGrid = false, ShowGround = true, ShowActors = item["actors"]?.GetValue<bool>() ?? true,
            };
            var effect = item["effect"]?.ToString() ?? throw new InvalidDataException( "缺少 effect / effect is missing" );
            var local = Path.Combine( folder, effect ); // a file beside the list, or a game path
            var opened = session.Open( File.Exists( local ) ? local : effect );
            if( opened["ok"]?.GetValue<bool>() != true ) throw new InvalidDataException( opened["error"]?["message"]?.ToString() ?? effect );
            var id = opened["data"]!["id"]!.GetValue<string>();
            try {
                File.WriteAllBytes( output, session.RenderFrame( id, Request( item["frame"]?.GetValue<int>() ?? 30 ) ).Png );
                if( picture == null ) return null;
                var rows = Math.Max( 1, ( int )MathF.Round( Columns * height / ( float )width ) );
                float[] game = Cells( picture, rows ), preview = Cells( output, rows );
                // With a screenshot of the same place without the effect, only what the effect adds is compared
                if( item["plain"]?.ToString() is { Length: > 0 } plain ) {
                    var without = output[..^4] + ".plain.png";
                    File.WriteAllBytes( without, session.RenderFrame( id, Request( 0 ) ).Png );
                    game = Minus( game, Cells( Path.Combine( folder, plain ), rows ) );
                    preview = Minus( preview, Cells( without, rows ) );
                }
                return game.Zip( preview ).Average( p => Math.Abs( p.First - p.Second ) );
            }
            finally { session.Close( id ); }
        }

        private static float[] Minus( float[] a, float[] b ) => [.. a.Zip( b, ( x, y ) => x - y )];

        private static (int Width, int Height) Fit( (int Width, int Height) size ) {
            var scale = Math.Min( 960f / size.Width, 960f / size.Height );
            return (Math.Max( 64, ( int )( size.Width * scale ) ), Math.Max( 64, ( int )( size.Height * scale ) ));
        }

        private static (int Width, int Height) Size( string path ) {
            using var factory = new ImagingFactory();
            using var decoder = new BitmapDecoder( factory, path, DecodeOptions.CacheOnDemand );
            using var frame = decoder.GetFrame( 0 );
            return (frame.Size.Width, frame.Size.Height);
        }

        /// <summary>The mean colour of each cell of a coarse grid: small shifts between the two pictures hardly count.</summary>
        private static float[] Cells( string path, int rows ) {
            using var factory = new ImagingFactory();
            using var decoder = new BitmapDecoder( factory, path, DecodeOptions.CacheOnLoad );
            using var frame = decoder.GetFrame( 0 );
            using var converter = new FormatConverter( factory );
            converter.Initialize( frame, PixelFormat.Format24bppRGB, BitmapDitherType.None, null, 0, BitmapPaletteType.Custom );
            var (width, height) = (frame.Size.Width, frame.Size.Height);
            var stride = width * 3;
            var pixels = new byte[stride * height];
            converter.CopyPixels( pixels, stride );
            var sums = new double[Columns * rows * 3];
            var counts = new int[Columns * rows];
            for( var y = 0; y < height; y++ ) for( var x = 0; x < width; x++ ) {
                var cell = y * rows / height * Columns + x * Columns / width;
                counts[cell]++;
                for( var c = 0; c < 3; c++ ) sums[cell * 3 + c] += pixels[y * stride + x * 3 + c];
            }
            return [.. sums.Select( ( s, i ) => ( float )( s / Math.Max( 1, counts[i / 3] ) ) )];
        }

        private static string Text( string s ) => WebUtility.HtmlEncode( s );
        private static string Address( string path ) => Text( string.Join( '/', path.Replace( '\\', '/' ).Split( '/' ).Select( Uri.EscapeDataString ) ) );
        private static string Word( string verdict ) => verdict switch { "better" => "更接近游戏", "worse" => "离游戏更远", "same" => "没有变化", "new" => "首次记录", "no screenshot" => "还没有游戏截图", _ => "出错" };

        private static string Row( Result r, string shot, bool hasShot ) {
            var numbers = r.Difference is { } now ? $"相差 {now:0.0}" + ( r.Before is { } then ? $"（上次 {then:0.0}）" : "" ) : "";
            var game = hasShot ? $"<img src=\"{Address( shot )}\" alt=\"游戏\">" : $"<div class=\"none\">{Text( shot )}</div>";
            var preview = r.Problem.Length > 0 ? $"<div class=\"none\">{Text( r.Problem )}</div>" : $"<img src=\"preview/{Address( r.Name + ".png" )}\" alt=\"预览\">";
            return $"<section><h2>{Text( r.Name )} <span class=\"{r.Verdict.Replace( ' ', '-' )}\">{Word( r.Verdict )}</span> <small>{numbers}</small></h2><div class=\"pair\"><figure>{game}<figcaption>游戏</figcaption></figure><figure>{preview}<figcaption>预览</figcaption></figure></div></section>\n";
        }

        private static string Page( string rows, List<Result> results ) => $$"""
            <!DOCTYPE html>
            <html lang="zh-CN"><head><meta charset="utf-8"><title>预览和游戏对照</title><style>
            body{background:#1b1c20;color:#e6e6e8;font:15px/1.6 "Microsoft YaHei",system-ui,sans-serif;margin:24px auto;max-width:1400px;padding:0 20px}
            h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 8px}small,p{color:#a4a6ad;font-weight:normal}
            .pair{display:grid;grid-template-columns:1fr 1fr;gap:12px}figure{margin:0}img{width:100%;display:block}figcaption{color:#a4a6ad;font-size:13px;margin-top:4px}
            .none{background:#26272c;aspect-ratio:16/9;display:grid;place-items:center;color:#a4a6ad;padding:12px;overflow-wrap:anywhere}
            span{font-size:13px;padding:2px 8px;border-radius:4px;background:#33353c}.better{background:#235c3a}.worse,.failed{background:#7a2e2e}
            </style></head><body><h1>预览和游戏对照</h1>
            <p>{{string.Join( "，", results.GroupBy( r => r.Verdict ).Select( g => $"{Word( g.Key )} {g.Count()} 个" ) )}}。数字是两张图每个小格平均颜色的差距（0–255），越小越接近；背景和镜头不同也会算进去，所以主要看同一个特效前后的变化。</p>
            {{rows}}</body></html>
            """;
    }
}
