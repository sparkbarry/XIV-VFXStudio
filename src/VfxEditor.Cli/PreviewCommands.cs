using System.Text.Json;
using System.Text.Json.Nodes;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli;

/// <summary>Commands about how close the preview is to the game, and how fast.</summary>
internal static class PreviewCommands {
    public static int Run( string command, List<string> rest, Func<string, string> option, Func<string, bool> flag, bool json ) {
        var device = Plugin.DirectXManager?.Device ?? throw new NotSupportedException( "No D3D11 device / 没有可用的 D3D11 设备" );
        switch( command ) {
            case "preview-check": {
                var wrong = PreviewCheck.Run( device, Console.WriteLine );
                Console.WriteLine( wrong == 0 ? "PREVIEW CHECK PASSED" : $"PREVIEW CHECK: {wrong} FAILED" );
                return wrong == 0 ? 0 : 1;
            }
            case "material-row-check": {
                if( option( "--mod" ) is { } mod ) { MaterialRowCheck.WriteMod( mod ); Console.WriteLine( $"wrote {mod}" ); return 0; }
                var wrong = MaterialRowCheck.Run( device, Console.WriteLine, option( "--out" ) );
                Console.WriteLine( wrong == 0 ? "MATERIAL ROW CHECK PASSED" : $"MATERIAL ROW CHECK: {wrong} FAILED" );
                return wrong == 0 ? 0 : 1;
            }
            case "preview-bench": {
                var frames = int.TryParse( option( "--frames" ), out var asked ) ? Math.Clamp( asked, 5, 1000 ) : 40;
                var effects = rest.Where( r => r.EndsWith( ".avfx" ) ).Select( path => (Path.GetFileName( path ), ( AvfxFile )FormatRegistry.Parse( FormatRegistry.ReadBytes( path, out _ ), path, verify: false )) ).ToList();
                var rows = new JsonArray();
                if( !json ) Console.WriteLine( $"{PreviewCheck.Adapter( device )}   (budget {PreviewQuality.Budget} ms)" );
                foreach( var t in PreviewCheck.Bench( device, effects, frames ) ) {
                    if( json ) rows.Add( new JsonObject { ["what"] = t.What, ["width"] = t.Width, ["height"] = t.Height, ["scale"] = t.Scale, ["gpu"] = Math.Round( t.GpuMedian, 2 ), ["gpuWorst"] = Math.Round( t.GpuWorst, 2 ), ["cpu"] = Math.Round( t.CpuMedian, 2 ) } );
                    else Console.WriteLine( $"{t.What,-44} {t.Width}x{t.Height} at {t.Scale * 100,3:0}%   gpu {t.GpuMedian,7:0.00} ms (worst {t.GpuWorst,7:0.00})   cpu {t.CpuMedian,6:0.00} ms" );
                }
                if( json ) Console.WriteLine( new JsonObject { ["adapter"] = PreviewCheck.Adapter( device ), ["budget"] = PreviewQuality.Budget, ["timings"] = rows }.ToJsonString( new JsonSerializerOptions { WriteIndented = true } ) );
                return 0;
            }
            case "game-compare": {
                var accept = flag( "--accept" );
                var words = rest.Where( r => r != "--accept" ).ToList();
                if( words.Count > 1 && words[0] == "start" ) {
                    Console.WriteLine( PreviewCompare.Start( words[1], [.. words.Skip( 2 )] ) );
                    return 0;
                }
                if( words.Count != 1 ) throw new ArgumentException( "vfx game-compare <folder> | vfx game-compare start <folder> <avfx>..." );
                var (report, results) = PreviewCompare.Run( new EditorSession(), words[0], accept );
                foreach( var r in results ) Console.WriteLine( $"{r.Verdict,-14} {r.Name,-28} {( r.Difference is { } now ? $"{now:0.0}" : "" )}{( r.Before is { } then ? $" (before {then:0.0})" : "" )}{r.Problem}" );
                Console.WriteLine( $"wrote {report}" );
                return results.Any( r => r.Problem.Length > 0 ) ? 2 : results.Any( r => r.Verdict == "worse" ) ? 1 : 0;
            }
        }
        throw new ArgumentException( command );
    }
}
