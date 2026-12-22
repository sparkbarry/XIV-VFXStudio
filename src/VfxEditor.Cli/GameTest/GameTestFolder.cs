using System.Text;

namespace VfxEditor.Cli.GameTest;

/// <summary>The folder a test run lives in. Everything the run writes stays inside it.</summary>
public sealed class GameTestFolder {
    private const string Mark = "game-test.txt";

    public readonly string Root;
    public string Config => Path.Combine( Root, "程序数据", "设置" );
    public string Cache => Path.Combine( Root, "程序数据", "缓存" );
    public string Materials => Path.Combine( Root, "素材" );
    public string Ruler => Path.Combine( Root, "标尺" );
    public string Effects => Path.Combine( Root, "特效" );
    public string Records => Path.Combine( Root, "记录" );
    public string Pictures => Path.Combine( Root, "截图" );
    public string At( string name ) => Path.Combine( Root, name );

    private GameTestFolder( string root ) => Root = root;

    /// <summary>A new or empty folder that is in none of the places that must stay as they are.</summary>
    /// <param name="keepOut">Penumbra's mods, the game, the editor's real settings.</param>
    /// <param name="config">Where settings go now, and <paramref name="cache"/> caches: it has to be this folder.</param>
    public static GameTestFolder Create( string path, IEnumerable<string> keepOut, string config, string cache ) {
        var folder = new GameTestFolder( Full( path ) );
        if( string.IsNullOrEmpty( config ) || !Inside( Full( config ), folder.Root ) || !Inside( Full( cache ), folder.Root ) ) throw new ArgumentException( "设置和缓存没有指向测试文件夹。请用 game-test 文件夹里的 make.ps1 运行，不要直接运行这个命令" );
        foreach( var other in keepOut.Where( k => !string.IsNullOrWhiteSpace( k ) ).Select( Full ) )
            if( Inside( folder.Root, other ) || Inside( other, folder.Root ) ) throw new ArgumentException( $"测试文件夹不能和这里重叠：{other}" );
        // make.ps1 may have made the settings folders already
        if( Directory.Exists( folder.Root ) && Directory.EnumerateFileSystemEntries( folder.Root ).Any( e => Path.GetFileName( e ) != "程序数据" ) ) throw new ArgumentException( $"这个文件夹里已经有东西，请换一个新的：{folder.Root}" );
        foreach( var made in new[] { folder.Root, folder.Config, folder.Cache, folder.Materials, folder.Records, folder.Pictures } ) Directory.CreateDirectory( made );
        File.WriteAllText( folder.At( Mark ), "XIV-VFXStudio 实测文件夹，测完可以整个删掉。\n" );
        return folder;
    }

    public static GameTestFolder Open( string path ) {
        var folder = new GameTestFolder( Full( path ) );
        return File.Exists( folder.At( Mark ) ) ? folder : throw new ArgumentException( $"这不是实测文件夹：{folder.Root}" );
    }

    /// <summary>A .cmd that runs vfx.exe or the editor with this folder's settings.</summary>
    public void Launcher( string name, params string[] lines ) =>
        // The console reads the file in its own code page until told otherwise, so that comes first
        File.WriteAllText( At( name + ".cmd" ), string.Join( "\r\n", ["@echo off", "chcp 65001 >nul", "set \"VFX_CONFIG_DIR=%~dp0程序数据\\设置\"", "set \"VFXSTUDIO_CACHE_DIR=%~dp0程序数据\\缓存\"", .. lines, ""] ), new UTF8Encoding( false ) );

    private static string Full( string path ) => Path.TrimEndingDirectorySeparator( Path.GetFullPath( path ) );
    private static bool Inside( string path, string folder ) => ( path + Path.DirectorySeparatorChar ).StartsWith( folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase );
}
