using System.Diagnostics;
using VfxEditor.Standalone.Core;

namespace VfxEditor.Cli;

/// <summary>vfx material collect [--out vfx-materials.json.gz]: the settings of the game's materials in one file, to count elsewhere. Changes nothing of the game.</summary>
internal static class MaterialCollect {
    public static int Run( string output ) {
        if( Dalamud.DataManager == null ) {
            Console.Error.WriteLine( "找不到游戏文件，请用 --game 指定游戏目录 / the game was not found; give its folder with --game" );
            return 2;
        }
        output = Path.GetFullPath( output ?? "vfx-materials.json.gz" );
        var watch = Stopwatch.StartNew();
        Console.WriteLine( "正在读取游戏里的材质设置，只读，不改动游戏 / reading the game's material settings; nothing of the game is changed" );
        var (materials, packages, bad) = GameMaterials.Collect( GameMaterials.OfGame( Console.WriteLine ), s => Dalamud.DataManager.GetFile( $"shader/sm5/shpk/{s}" ).Data, GameLocator.GameVersion( Dalamud.DataManager.GamePath ), output, Console.WriteLine );
        Console.WriteLine( $"{materials} 个材质，{packages} 个着色器包（{bad} 个读不出），用时 {watch.Elapsed.TotalSeconds:0} 秒 / materials, shader packages (unreadable), seconds" );
        Console.WriteLine( $"wrote {output} ({new FileInfo( output ).Length / 1024} KB)" );
        return materials > 0 ? 0 : 1;
    }
}
