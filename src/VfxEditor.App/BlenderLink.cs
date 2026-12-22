using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace VfxEditor.App;

/// <summary>
/// The link with the Blender add-on (blender/ffxiv_vfx). Each side listens on a free port of this computer only and leaves
/// its port and a random password in a small file in <see cref="Folder"/>; the other side reads that file to call it. A web
/// page can't read the file, so it can't call either side. Calls are HTTP with JSON:
/// Blender answers GET /status and POST /import {"kind", "path", "id", "name"}: an effect description (.json), or an animation or
/// skeleton (.glb) to bring in; the editor answers GET /status and POST /back {"kind", "path", "id"}: what Blender exported for that id,
/// or, as kind "new-model", a model (.glb) made there from nothing, which has none.
/// </summary>
internal sealed class BlenderLink : IDisposable {
    public const int Protocol = 1;
    public const string TokenHeader = "X-FFXIV-VFX-Token";
    private const int MostBody = 1 << 20;

    /// <summary>Where both sides leave their files; FFXIV_VFX_BRIDGE moves it (tests).</summary>
    public static string Folder => Environment.GetEnvironmentVariable( "FFXIV_VFX_BRIDGE" ) is { Length: > 0 } folder ? folder
        : Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData ), "FFXIV-VFX-Studio", "bridge" );
    private static string Mine => Path.Combine( Folder, "editor.json" );
    private static string Theirs => Path.Combine( Folder, "blender.json" );

    /// <summary>What Blender sent back ({"kind", "path", "id"}): handled on the editor's thread.</summary>
    private readonly Action<JsonObject> Received;
    private readonly ConcurrentQueue<Action> Inbox = new();
    private readonly string Token = Convert.ToHexString( RandomNumberGenerator.GetBytes( 24 ) );
    private readonly TcpListener Listener;
    private readonly HttpClient Http = new( new SocketsHttpHandler { UseProxy = false } ) { Timeout = TimeSpan.FromSeconds( 30 ) };
    private volatile bool Closed;

    public int Port { get; }
    /// <summary>Blender answered the last time it was asked (every two seconds).</summary>
    public bool Connected { get; private set; }
    public string Problem { get; private set; } = "";
    /// <summary>The version of the add-on in the connected Blender; empty for those before 1.4.0, which do not say.</summary>
    public string AddonVersion { get; private set; } = "";
    /// <summary>The connected Blender has an older add-on than the one that comes along.</summary>
    public bool AddonOutdated => Connected && global::VfxEditor.Standalone.Core.BlenderAddon.Outdated( AddonVersion );
    private DateTime Asked = DateTime.MinValue;
    private bool Asking;

    public BlenderLink( Action<JsonObject> received ) {
        Received = received;
        Listener = new TcpListener( IPAddress.Loopback, 0 );
        Listener.Start();
        Port = ( ( IPEndPoint )Listener.LocalEndpoint ).Port;
        Directory.CreateDirectory( Folder );
        var file = new JsonObject { ["app"] = "ffxiv-vfx-studio", ["protocol"] = Protocol, ["port"] = Port, ["token"] = Token, ["pid"] = Environment.ProcessId };
        // So that the add-on can build mods without being told where the command line is: beside us, or the launcher above app/
        if( new[] { Path.Combine( AppContext.BaseDirectory, "..", "vfx.exe" ), Path.Combine( AppContext.BaseDirectory, "vfx.exe" ) }.FirstOrDefault( File.Exists ) is { } vfx ) file["vfx"] = Path.GetFullPath( vfx );
        File.WriteAllText( Mine + ".tmp", file.ToJsonString() );
        File.Move( Mine + ".tmp", Mine, true );
        new Thread( Listen ) { IsBackground = true, Name = "Blender link" }.Start();
    }

    /// <summary>Once a frame on the editor's thread: runs what arrived, and checks now and then that Blender is there.</summary>
    public void Work() {
        while( Inbox.TryDequeue( out var action ) ) action();
        if( Asking || DateTime.UtcNow - Asked < TimeSpan.FromSeconds( 2 ) ) return;
        Asking = true;
        Asked = DateTime.UtcNow;
        Task.Run( async () => {
            try {
                var reply = await Call( HttpMethod.Get, "/status", null, TimeSpan.FromSeconds( 1 ) );
                AddonVersion = reply?["addon"]?.ToString() ?? "";
                Connected = reply?["app"]?.ToString() == "blender";
            }
            catch( Exception ) { Connected = false; }
            finally { Asking = false; }
        } );
    }

    /// <summary>Has Blender bring something in; the answer (or what went wrong) comes to <paramref name="done"/> on the editor's thread.</summary>
    public void Send( string kind, string file, string id, string name, Action<string> done ) {
        Task.Run( async () => {
            string message;
            try {
                var request = new JsonObject { ["kind"] = kind, ["path"] = Path.GetFullPath( file ), ["id"] = id, ["name"] = name };
                var reply = await Call( HttpMethod.Post, "/import", request, TimeSpan.FromSeconds( 120 ) )
                    ?? throw new IOException( "Blender 没有开，或没有启用 FFXIV VFX 插件 / Blender is not running with the FFXIV VFX add-on" );
                message = reply["ok"]?.GetValue<bool>() == true ? $"已发送到 Blender：{reply["message"] ?? name}"
                    : $"Blender: {reply["error"]}";
                Connected = true;
            }
            catch( Exception e ) { message = e is HttpRequestException or TaskCanceledException ? "Blender 没有回应 / Blender did not answer" : e.Message; }
            Inbox.Enqueue( () => done( message ) );
        } );
    }

    /// <summary>Calls Blender; null when its file is missing (it isn't running).</summary>
    private async Task<JsonObject?> Call( HttpMethod method, string path, JsonObject? body, TimeSpan timeout ) {
        if( !File.Exists( Theirs ) ) return null;
        var peer = JsonNode.Parse( await File.ReadAllTextAsync( Theirs ) ) as JsonObject;
        if( peer?["port"]?.GetValue<int>() is not int port || peer["token"]?.ToString() is not { Length: > 0 } token ) return null;
        using var request = new HttpRequestMessage( method, $"http://127.0.0.1:{port}{path}" );
        request.Headers.Add( TokenHeader, token );
        if( body != null ) request.Content = new StringContent( body.ToJsonString(), Encoding.UTF8, "application/json" );
        using var cancel = new CancellationTokenSource( timeout );
        using var response = await Http.SendAsync( request, cancel.Token );
        var text = await response.Content.ReadAsStringAsync( cancel.Token );
        return JsonNode.Parse( text ) as JsonObject;
    }

    // ===== Answering Blender =====

    private void Listen() {
        while( !Closed ) {
            TcpClient client;
            try { client = Listener.AcceptTcpClient(); }
            catch( Exception ) { return; }
            Task.Run( () => Answer( client ) );
        }
    }

    private void Answer( TcpClient client ) {
        using var _ = client;
        client.ReceiveTimeout = client.SendTimeout = 5000;
        var stream = client.GetStream();
        int status;
        JsonObject reply;
        try {
            var (method, path, headers, body) = Read( stream );
            // A browser always says where the page came from; Blender doesn't.
            if( headers.ContainsKey( "origin" ) || headers.GetValueOrDefault( "x-ffxiv-vfx-token" ) != Token ) (status, reply) = (403, Error( "wrong password" ));
            else (status, reply) = Route( method, path, body );
        }
        catch( Exception e ) { (status, reply) = (400, Error( e.Message )); }
        try {
            var data = Encoding.UTF8.GetBytes( reply.ToJsonString() );
            var head = Encoding.ASCII.GetBytes( $"HTTP/1.1 {status} {( status == 200 ? "OK" : "Error" )}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n" );
            stream.Write( head );
            stream.Write( data );
        }
        catch( IOException ) { }
    }

    private (int, JsonObject) Route( string method, string path, string body ) {
        if( method == "GET" && path == "/status" ) return (200, new JsonObject { ["ok"] = true, ["app"] = "ffxiv-vfx-studio", ["protocol"] = Protocol });
        if( method == "POST" && path == "/back" ) {
            var back = JsonNode.Parse( body ) as JsonObject ?? throw new IOException( "JSON object expected" );
            var file = back["path"]?.ToString() ?? "";
            if( Path.GetExtension( file ).ToLowerInvariant() is not (".json" or ".glb" or ".gltf") || !File.Exists( file ) ) return (400, Error( $"没有这个文件 / no such file: {file}" ));
            back["path"] = Path.GetFullPath( file );
            Inbox.Enqueue( () => Received( back ) );
            return (200, new JsonObject { ["ok"] = true });
        }
        return (404, Error( $"{method} {path}?" ));
    }

    private static JsonObject Error( string message ) => new() { ["ok"] = false, ["error"] = message };

    private static (string Method, string Path, Dictionary<string, string> Headers, string Body) Read( Stream stream ) {
        var head = new List<byte>();
        while( head.Count < 16384 ) {
            var b = stream.ReadByte();
            if( b < 0 ) throw new IOException( "closed" );
            head.Add( ( byte )b );
            if( head.Count >= 4 && head[^1] == '\n' && head[^2] == '\r' && head[^3] == '\n' && head[^4] == '\r' ) break;
        }
        var lines = Encoding.ASCII.GetString( head.ToArray() ).Split( "\r\n" );
        var first = lines[0].Split( ' ' );
        if( first.Length < 2 ) throw new IOException( "not HTTP" );
        var headers = new Dictionary<string, string>();
        foreach( var line in lines.Skip( 1 ) ) if( line.IndexOf( ':' ) is > 0 and var colon ) headers[line[..colon].Trim().ToLowerInvariant()] = line[( colon + 1 )..].Trim();
        var length = int.TryParse( headers.GetValueOrDefault( "content-length" ), out var n ) ? n : 0;
        if( length < 0 || length > MostBody ) throw new IOException( "too large" );
        var body = new byte[length];
        stream.ReadExactly( body );
        return (first[0], first[1], headers, Encoding.UTF8.GetString( body ));
    }

    public void Dispose() {
        Closed = true;
        Listener.Stop();
        Http.Dispose();
        try {
            // Only our own file: another editor may have taken over.
            if( File.Exists( Mine ) && JsonNode.Parse( File.ReadAllText( Mine ) )?["pid"]?.GetValue<int>() == Environment.ProcessId ) File.Delete( Mine );
        }
        catch( Exception ) { }
    }
}
