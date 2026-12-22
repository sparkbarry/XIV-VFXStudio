using VfxEditor.FileManager;

namespace VfxEditor.App;

/// <summary>
/// The objects worked on, one after another, so that Alt+Left goes back to the one before, in whichever workspace it was, and
/// Alt+Right forward again. It watches the open file of the editor in front and what the workspace says can be selected in it.
/// </summary>
internal sealed class Trail( HostUi ui ) {
    /// <summary>Something that can be selected in a workspace.</summary>
    /// <param name="Id">Tells the sources of one workspace apart.</param>
    /// <param name="Now">What is selected now; null for nothing (which is not a place to go back to).</param>
    /// <param name="Go">Selects it again; false when it no longer exists.</param>
    public sealed record Source( string Id, Func<object?> Now, Func<object, bool> Go );

    private sealed record Stop( int Workspace, string Source, object Thing );
    private sealed record OpenFile( FileManagerBase Editor, object Document );

    private const int Most = 200;
    private const int Settling = 10; // frames in which going somewhere may still change what is shown
    private readonly List<Stop> Stops = [];
    private readonly Dictionary<(int, string), object?> Seen = [];
    private int At = -1, Quiet, Last = -1;

    private IEnumerable<Source> Sources( int workspace ) => Workspace.At( workspace ).Selections( ui ).Prepend( new( "file", NowOpen, file => ui.GoToFile( ( ( OpenFile )file ).Editor, ( ( OpenFile )file ).Document ) ) );

    private object? NowOpen() => Gui.ShownEditor is { } editor && ui.DocumentOf( editor ) is { } document ? new OpenFile( editor, document ) : null;

    /// <summary>Once a frame.</summary>
    public void Update( int workspace ) {
        // Opening a workspace brings several editors forward one after another: what counts is what is there afterwards
        if( workspace != Last ) (Last, Quiet) = (workspace, Settling);
        if( Quiet > 0 ) { Quiet--; return; }
        foreach( var source in Sources( workspace ) ) {
            var now = source.Now();
            var key = (workspace, source.Id);
            if( now == null || Equals( Seen.GetValueOrDefault( key ), now ) && ( At < 0 || Stops[At].Workspace == workspace || source.Id != "file" ) ) continue;
            Seen[key] = now;
            var stop = new Stop( workspace, source.Id, now );
            if( At >= 0 && Stops[At] == stop ) continue;
            Stops.RemoveRange( At + 1, Stops.Count - At - 1 );
            Stops.Add( stop );
            if( Stops.Count > Most ) Stops.RemoveAt( 0 );
            At = Stops.Count - 1;
        }
    }

    public bool CanBack => At > 0;
    public bool CanForward => At < Stops.Count - 1;
    public bool Back() => Step( -1 );
    public bool Forward() => Step( 1 );

    private bool Step( int by ) {
        for( var to = At + by; to >= 0 && to < Stops.Count; ) {
            var stop = Stops[to];
            var here = ui.WorkspaceNow == stop.Workspace;
            if( Sources( stop.Workspace ).FirstOrDefault( s => s.Id == stop.Source ) is { } source && source.Go( stop.Thing ) ) {
                if( !here ) ui.UseWorkspace( stop.Workspace, stop.Thing is OpenFile file ? file.Editor : null );
                (At, Quiet) = (to, Settling);
                return true;
            }
            // Deleted or closed since: it is not a place any more
            Stops.RemoveAt( to );
            if( by < 0 ) { At--; to--; }
        }
        return false;
    }
}
