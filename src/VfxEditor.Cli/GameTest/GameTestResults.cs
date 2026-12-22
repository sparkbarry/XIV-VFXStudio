using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VfxEditor.Cli.GameTest;

/// <summary>What a tester sends back: one zip, with nothing in it that says who they are or what else is on their computer.</summary>
public static class GameTestResults {
    private const string Answers = "勾选结果.txt";

    /// <param name="copied">The clipboard, where the sheet's button puts the answers. When it holds something else, answers taken earlier are used.</param>
    /// <param name="pictures">How many files the tester put in the folder for screenshots.</param>
    public static string Pack( GameTestFolder folder, string copied, out int pictures ) {
        var answers = folder.At( Answers );
        // The sheet writes the run's name into the first line, so answers of another run are not taken for this one's
        if( copied?.Contains( $"（{Path.GetFileName( folder.Root )}）" ) == true ) File.WriteAllText( answers, copied );
        else if( !File.Exists( answers ) ) throw new ArgumentException( "没有读到勾选结果。先在勾选表最下面点“复制结果”，再双击“打包结果”" );
        else Console.WriteLine( "剪贴板里不是这次的勾选结果，用的是上次打包时的。改过答案的话，点“复制结果”后再打包一次。" );

        var taken = Directory.GetFiles( folder.Pictures, "*", SearchOption.AllDirectories );
        pictures = taken.Length;
        var zip = folder.At( $"实测结果-{Path.GetFileName( folder.Root )}-{DateTime.Now:HHmmss}.zip" );
        using var archive = ZipFile.Open( zip, ZipArchiveMode.Create );
        foreach( var file in taken.Concat( Directory.GetFiles( folder.Records ).Where( f => !f.EndsWith( ".tmp" ) ) ).Append( answers ) )
            archive.CreateEntryFromFile( file, Path.GetRelativePath( folder.Root, file ).Replace( '\\', '/' ) );
        return zip;
    }

    /// <summary>The same record without characters' names and without paths on this computer, which hold the account's name and the tester's mods.</summary>
    public static JsonNode WithoutPrivate( JsonNode node ) => node switch {
        JsonObject o => new JsonObject( o.Where( p => !( p.Key == "name" && o.ContainsKey( "files" ) ) ).Select( p => KeyValuePair.Create( p.Key, WithoutPrivate( p.Value ) ) ) ),
        JsonArray a => new JsonArray( [.. a.Select( WithoutPrivate )] ),
        JsonValue v when v.TryGetValue<string>( out var text ) => WithoutPaths( text ),
        _ => node?.DeepClone(),
    };

    public static string WithoutPaths( string text ) => Regex.Replace( text, @"(?<![A-Za-z])[A-Za-z]:[\\/][^\r\n]*|\\\\[^\r\n]*", "（本机文件）" );
}
