using System.Collections;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VfxEditor.Automation;
using VfxEditor.FileManager;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>
/// Lets AI clients work on the files open in this window: `vfx mcp` connects here when the editor is running. Their calls run
/// between frames on the editor's own thread.
/// </summary>
internal sealed class SharedSession : EditorSession.IHost, IDisposable {
    private readonly HostUi Ui;
    private readonly int Thread = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<Action> Waiting = new();
    private readonly CancellationTokenSource Stop = new();
    public readonly EditorSession Session;
    /// <summary>AI clients connected now.</summary>
    public int Clients;

    public SharedSession( HostUi ui ) {
        Ui = ui;
        Session = new EditorSession { Host = this };
        _ = Task.Run( Listen );
    }

    /// <summary>Answers calls; once a frame, before anything is drawn.</summary>
    public void Work() {
        while( Waiting.TryDequeue( out var action ) ) action();
    }

    public T Run<T>( Func<T> action ) {
        if( Environment.CurrentManagedThreadId == Thread ) return action();
        var done = new TaskCompletionSource<T>( TaskCreationOptions.RunContinuationsAsynchronously );
        Waiting.Enqueue( () => {
            try { done.SetResult( action() ); }
            catch( Exception e ) { done.SetException( e ); }
        } );
        return done.Task.GetAwaiter().GetResult();
    }

    // ===== The editor's documents =====

    private static IEnumerable<(object Manager, object Document)> All() {
        foreach( var group in Plugin.Groups.OfType<FileManagerGroupBase>() ) {
            if( group.GetType().GetField( "Managers" )?.GetValue( group ) is not IEnumerable managers ) continue;
            foreach( var manager in managers )
                if( manager.GetType().GetField( "Documents" )?.GetValue( manager ) is IEnumerable documents )
                    foreach( var document in documents ) yield return (manager, document);
        }
    }

    public IEnumerable<(string Source, string Target, FileManagerFile File)> Documents => All().Select( d => d.Document ).OfType<IAutomationEditableDocument>()
        .Where( d => d.AutomationFile is FileManagerFile ).Select( d => (d.AutomationSummary()["source"]?.ToString() ?? "", d.AutomationSummary()["replace"]?.ToString(), ( FileManagerFile )d.AutomationFile) );

    public FileManagerFile Open( string path ) {
        var before = Documents.Select( d => d.File ).ToHashSet();
        if( File.Exists( path ) ) Ui.OpenLocalFile( path, true );
        else Ui.OpenGameFile( path, true );
        return Documents.Select( d => d.File ).FirstOrDefault( f => !before.Contains( f ) );
    }

    public void Close( FileManagerFile file ) {
        foreach( var (manager, document) in All().Where( d => ReferenceEquals( ( d.Document as IAutomationEditableDocument )?.AutomationFile, file ) ).ToList() ) ( ( dynamic )manager ).RemoveDocument( ( dynamic )document );
    }

    public void CloseAll() {
        foreach( var file in Documents.Select( d => d.File ).ToList() ) Close( file );
    }

    public void Changed() => Ui.Touch();

    public JsonNode Layout( FileManagerFile file ) => Ui.GraphLayout( file );
    public void SetLayout( FileManagerFile file, JsonNode layout ) => Ui.SetGraphLayout( file, layout );
    public JsonObject View { get => Ui.View; set => Ui.View = value; }

    // ===== AI clients =====

    private async Task Listen() {
        while( !Stop.IsCancellationRequested ) {
            NamedPipeServerStream pipe;
            try {
                pipe = new( "ffxiv-vfx-editor", PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly );
                await pipe.WaitForConnectionAsync( Stop.Token );
            }
            catch( OperationCanceledException ) { return; }
            catch( Exception ) { await Task.Delay( 2000 ); continue; }
            _ = Task.Run( () => Serve( pipe ) );
        }
    }

    private async Task Serve( NamedPipeServerStream pipe ) {
        Interlocked.Increment( ref Clients );
        try {
            await using( pipe ) {
                var builder = Host.CreateApplicationBuilder();
                builder.Logging.ClearProviders();
                builder.Services.AddSingleton( Session );
                builder.Services.AddMcpServer( o => (o.ServerInfo, o.ServerInstructions) = (new() { Name = "vfx-editor", Version = "1.0.0" }, VfxEditor.Standalone.Core.EffectGuide.Instructions) ).WithStreamServerTransport( pipe, pipe ).WithTools<Cli.McpTools>();
                await builder.Build().RunAsync( Stop.Token );
            }
        }
        catch( Exception e ) when( e is IOException or OperationCanceledException or ObjectDisposedException ) { } // the client left
        finally { Interlocked.Decrement( ref Clients ); }
    }

    public void Dispose() => Stop.Cancel();
}
