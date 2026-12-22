using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Saving and opening projects, and keeping copies by itself so that work survives a crash or a forgotten save.</summary>
internal sealed class Projects( EditorSession session, nint owner, Action<string> notify, Action<string>? onUsed = null ) {
    private const int Copies = 8;
    /// <summary>Self-test: keeps copies this often, in seconds, also while a screenshot is being made.</summary>
    public static readonly double? Testing = double.TryParse( Environment.GetEnvironmentVariable( "VFXSTUDIO_AUTOSAVE_SECONDS" ), out var asked ) && asked > 0 ? asked : null;
    private static readonly double Every = Testing ?? 60; // seconds

    private readonly string Folder = StudioPaths.AutosaveDir;
    private string Running => Path.Combine( Folder, "running" ); // holds the process id while the editor is open
    private string Current = "", Recover = "";
    private double Next;
    private int LastContent;
    private bool Keeping;
    private string KeepProblem = ""; // why the last automatic copy failed, said once

    /// <summary>How often the user has saved since the start.</summary>
    public int Saves { get; private set; }

    private bool Do( JsonObject result, string done ) {
        var ok = result["ok"]!.GetValue<bool>();
        notify( ok ? done : result["error"]!["message"]!.ToString() );
        return ok;
    }

    public void Save( bool ask ) {
        var path = !ask && Current.Length > 0 ? Current : NativeDialogs.SaveFile( owner, "特效工程¦VFX project", "vfxproj", Current.Length > 0 ? Path.GetFileNameWithoutExtension( Current ) : "我的特效" );
        if( path != null && Do( session.SaveProject( path, true ), $"工程已保存: {path}¦Saved: {path}" ) ) {
            Current = path;
            Saves++;
            onUsed?.Invoke( path );
        }
    }

    public void Open( string path ) {
        Keep( true ); // what was open is still in the automatic copies
        if( path.EndsWith( ".vfxworkspace", StringComparison.OrdinalIgnoreCase ) ) {
            try {
                Plugin.HostOpenWorkspace( path, true );
                Current = ""; // saved as a project of its own
                onUsed?.Invoke( path );
                notify( $"已打开 VFXEditor 工程: {path}¦Opened VFXEditor workspace: {path}" );
            }
            catch( Exception e ) { notify( $"打不开工程: {e.Message}¦Could not open: {e.Message}" ); }
            return;
        }
        var result = session.OpenProject( path );
        if( !Do( result, $"已打开工程: {path}¦Opened: {path}" ) ) return;
        Current = path.StartsWith( Folder, StringComparison.OrdinalIgnoreCase ) ? "" : path;
        if( Current.Length > 0 ) onUsed?.Invoke( Current );
        if( result["data"]!["problems"]!.AsArray() is { Count: > 0 } problems ) notify( string.Join( "；", problems.Select( p => p!.ToString() ) ) );
    }

    private List<FileInfo> Kept() => Directory.Exists( Folder ) ? [.. new DirectoryInfo( Folder ).GetFiles( "*.vfxproj" ).OrderByDescending( f => f.LastWriteTimeUtc )] : [];

    public void DrawMenu() {
        if( Gui.MenuItem( "打开工程…¦Open project" ) && NativeDialogs.OpenFile( owner, "特效工程¦VFX project", "*.vfxproj;*.vfxworkspace" ) is { } path ) Open( path );
        if( Gui.MenuItem( "保存工程¦Save project", "Ctrl+S" ) ) Save( false );
        if( Gui.MenuItem( "工程另存为…¦Save project as", "Ctrl+Shift+S" ) ) Save( true );
        if( Gui.BeginMenu( "自动保存的副本¦Automatic copies" ) ) {
            foreach( var file in Kept() ) if( Gui.MenuItem( $"{file.LastWriteTime:MM-dd HH:mm:ss}   {file.Length / 1024} KB" ) ) {
                Open( file.FullName );
                break;
            }
            ImGui.EndMenu();
        }
        if( Gui.BeginMenu( "旧版工作区¦Old workspace" ) ) {
            if( Gui.MenuItem( "打开¦Open" ) ) Plugin.HostOpenWorkspace();
            if( Gui.MenuItem( "保存¦Save" ) ) Plugin.HostSaveWorkspace();
            ImGui.EndMenu();
        }
    }

    /// <summary>Starts the automatic copies, and offers the last one if the editor did not close properly.</summary>
    public void StartKeeping() {
        Directory.CreateDirectory( Folder );
        var crashed = File.Exists( Running ) && !( int.TryParse( File.ReadAllText( Running ), out var id ) && Alive( id ) );
        if( crashed && Kept().FirstOrDefault() is { } last ) Recover = last.FullName;
        File.WriteAllText( Running, Environment.ProcessId.ToString() );
        Keeping = true;
        Next = Every;
    }

    private static bool Alive( int id ) {
        try {
            using Process process = Process.GetProcessById( id ), self = Process.GetCurrentProcess();
            return id != self.Id && process.ProcessName == self.ProcessName;
        }
        catch( ArgumentException ) { return false; }
    }

    private void Keep( bool now ) {
        if( !Keeping || !now && ImGui.GetTime() < Next ) return;
        Next = ImGui.GetTime() + Every;
        try {
            if( !session.HasWork( out var content ) || content == LastContent ) return;
            var result = session.SaveProject( Path.Combine( Folder, $"{DateTime.Now:yyyyMMdd-HHmmss}.vfxproj" ), true );
            if( !result["ok"]!.GetValue<bool>() ) { // tried again in a minute
                KeepFailed( result["error"]!["message"]!.ToString() );
                return;
            }
            KeepProblem = "";
            LastContent = content;
            foreach( var old in Kept().Skip( Copies ) ) old.Delete();
        }
        catch( Exception e ) { KeepFailed( e.Message ); } // never in the way of the work itself
    }

    private void KeepFailed( string why ) {
        if( why == KeepProblem ) return;
        KeepProblem = why;
        Dalamud.Error( $"Automatic copy failed: {why}" );
        notify( $"自动保存失败，请手动保存工程（Ctrl+S）：{why}¦Automatic copy failed, please save the project yourself (Ctrl+S): {why}" );
    }

    public void Draw() {
        if( Recover.Length == 0 ) {
            Keep( false );
            return;
        }
        ImGui.SetNextWindowPos( ImGui.GetMainViewport().WorkPos + ImGui.GetMainViewport().WorkSize / 2, ImGuiCond.Appearing, new Vector2( 0.5f ) );
        if( Gui.Begin( "恢复上次的工作¦Recover###Recover", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse ) ) {
            Gui.TextUnformatted( "编辑器上次没有正常关闭，自动保存了这份工作：¦The editor did not close properly last time. This was kept:" );
            Gui.TextColored( new Vector4( 1, 0.8f, 0.45f, 1 ), $"{File.GetLastWriteTime( Recover ):yyyy-MM-dd HH:mm:ss}" );
            ImGui.Dummy( new Vector2( 0, 6 * ImGuiHelpers.GlobalScale ) );
            if( Gui.Button( "恢复¦Recover" ) ) {
                var path = Recover;
                Recover = "";
                Open( path );
            }
            ImGui.SameLine();
            if( Gui.Button( "不用了¦Not now" ) ) Recover = "";
        }
        ImGui.End();
    }

    public void Close() {
        if( !Keeping ) return;
        Keep( true );
        File.Delete( Running );
    }
}
