using System.Diagnostics;
using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Puts the Blender add-on in and keeps it up to date: every Blender found, the folder it would go into, and one button.</summary>
internal sealed class BlenderWindow( nint owner, BlenderLink? link ) {
    public const string Title = "Blender 插件¦Blender add-on###BlenderAddon";
    public bool IsOpen;

    private static float S => ImGuiHelpers.GlobalScale;

    private Task<List<string>>? Finding;
    private readonly List<(string Exe, Task<BlenderAddon.Place> Told)> Places = [];
    private (string Exe, bool Install, Task<BlenderAddon.Place> Work)? Working;
    private string Failed = "", FailedFor = "", Removing = "";
    private readonly HashSet<string> Open = new( StringComparer.OrdinalIgnoreCase );
    private DateTime OpenAsked;

    public void Show() {
        IsOpen = true;
        if( Finding == null ) Look();
        Gui.ToFront( Title );
    }

    private void Look() {
        if( Working != null ) return;
        (Failed, Removing) = ("", "");
        Places.Clear();
        Finding = Task.Run( () => BlenderAddon.Find( BlenderPath.Chosen ) );
    }

    private void Choose() {
        if( NativeDialogs.OpenFile( owner, "选择 blender.exe¦Find blender.exe", "blender.exe" ) is not { Length: > 0 } exe ) return;
        BlenderPath.Chosen = exe; // FBX files go through it too
        Look();
    }

    private void Start( BlenderAddon.Place place, bool install ) {
        (Failed, Removing) = ("", "");
        Working = (place.Exe, install, Task.Run( () => install ? BlenderAddon.Install( place.Exe ) : BlenderAddon.Remove( place.Exe ) ));
    }

    private void Finish() {
        if( Finding is { IsCompleted: true } found && Places.Count == 0 && found.IsCompletedSuccessfully )
            foreach( var exe in found.Result ) Places.Add( (exe, Task.Run( () => BlenderAddon.Look( exe ) )) );
        if( Working is { Work.IsCompleted: true } done ) {
            Working = null;
            var at = Places.FindIndex( p => p.Exe == done.Exe );
            if( done.Work.IsCompletedSuccessfully ) {
                if( at >= 0 ) Places[at] = (done.Exe, done.Work);
                var version = done.Work.Result.Version;
                Toasts.Show( Gui.T( done.Install ? $"插件已装进 Blender {version}¦The add-on is in Blender {version}" : $"已从 Blender {version} 移除插件¦The add-on is out of Blender {version}" ) );
            }
            else {
                var why = done.Work.Exception!.InnerException!;
                (Failed, FailedFor) = (why.Message, done.Exe);
                Dalamud.Error( why, "Blender add-on" );
                if( at >= 0 ) Places[at] = (done.Exe, Task.Run( () => BlenderAddon.Look( done.Exe ) ));
            }
        }
        // Looking at every process takes a moment, so not every frame. The Blenders asked in the background are not the user's
        if( Working != null || Places.Any( p => !p.Told.IsCompleted ) || DateTime.UtcNow - OpenAsked < TimeSpan.FromSeconds( 1.5 ) ) return;
        OpenAsked = DateTime.UtcNow;
        Open.Clear();
        foreach( var (exe, _) in Places ) if( BlenderAddon.IsOpen( exe ) ) Open.Add( exe );
    }

    public void Draw() {
        if( !IsOpen ) return;
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize( new Vector2( 600, 700 ) * S, ImGuiCond.FirstUseEver );
        ImGui.SetNextWindowPos( view.WorkPos + view.WorkSize * 0.5f, ImGuiCond.FirstUseEver, new Vector2( 0.5f ) );
        if( Gui.Begin( Title, ref IsOpen, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoDocking ) ) DrawBody();
        ImGui.End();
    }

    private void DrawBody() {
        Finish();
        if( link?.Connected != true ) Modern.Hint( FontAwesomeIcon.Unlink, "没有连上 Blender。装好插件后打开 Blender，会自动连上¦Blender is not connected. With the add-on in, it links up by itself once it is open", Modern.Grey );
        else if( link.AddonOutdated ) Modern.Hint( FontAwesomeIcon.ArrowCircleUp, $"已连上 Blender，但里面的插件是旧的{( link.AddonVersion.Length > 0 ? $"（{link.AddonVersion}）" : "" )}，在下面更新到 {BlenderAddon.Offered}¦Blender is connected, but its add-on is an old one{( link.AddonVersion.Length > 0 ? $" ({link.AddonVersion})" : "" )}: update it to {BlenderAddon.Offered} below", Modern.Amber );
        else Modern.Hint( FontAwesomeIcon.Link, $"已连上 Blender，插件 {link.AddonVersion}¦Blender is connected, add-on {link.AddonVersion}", Modern.Green );
        ImGui.Spacing();

        if( BlenderAddon.Offered.Length == 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, "插件的安装包不见了，请重新安装本工具¦The add-on's package is missing; install this program again", Modern.Amber );
        if( Finding?.IsFaulted == true ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, Finding.Exception!.InnerException!.Message, Modern.Amber );
        else if( Finding?.IsCompleted != true ) Modern.Hint( FontAwesomeIcon.HourglassHalf, "正在找这台电脑上的 Blender…¦Looking for Blender on this computer…" );
        else if( Places.Count == 0 ) Modern.Hint( FontAwesomeIcon.InfoCircle, "没有找到 Blender。装了的话，请在下面选它的 blender.exe（需要 4.2 或更新的版本）¦No Blender found. If you have one, choose its blender.exe below (4.2 or later)" );
        foreach( var (exe, told) in Places.ToList() ) {
            Modern.Card( exe, () => Card( exe, told ) );
            ImGui.Spacing();
        }

        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "选择别的 blender.exe…¦Choose another blender.exe…", Working == null ) ) Choose();
        Modern.Flow( "重新查找¦Look again", true );
        if( Modern.Secondary( FontAwesomeIcon.Sync, "重新查找¦Look again", Working == null && Finding?.IsCompleted == true ) ) Look();
        ImGui.Spacing();
        Gui.SeparatorText( "装好以后¦Once it is in" );
        Modern.Hint( "在 Blender 的 3D 视图里按 N 打开侧栏，选 FFXIV 页。选中做好的衣服，点“发送新模型”，这里就会打开“替换模型”，选好要换的装备即可。之后每次再发，都会更新同一个模型。¦In Blender's 3D view press N for the sidebar and pick the FFXIV tab. Select the garment you made and click Send new model: Replace model opens here, where you pick the gear it is for. Each time you send it again, the same model is updated." );
    }

    private void Card( string exe, Task<BlenderAddon.Place> told ) {
        var place = told.IsCompletedSuccessfully ? told.Result : null;
        Modern.Title( place?.Version.Length > 0 ? $"Blender {place.Version}" : "Blender", 1.15f );
        if( place is { Version.Length: > 0, Folder.Length: > 0 } ) {
            ImGui.SameLine( 0, 10 * S );
            if( place.Installed.Length == 0 ) Modern.Chip( "没有插件¦No add-on", Modern.Grey );
            else if( BlenderAddon.Outdated( place.Installed ) ) Modern.Chip( $"插件 {place.Installed}，可更新¦Add-on {place.Installed}, update available", Modern.Amber, FontAwesomeIcon.ArrowUp );
            else if( !place.Enabled ) Modern.Chip( $"插件 {place.Installed}，没有启用¦Add-on {place.Installed}, disabled", Modern.Amber );
            else Modern.Chip( $"插件 {place.Installed}¦Add-on {place.Installed}", Modern.Green, FontAwesomeIcon.Check );
        }
        Row( "程序¦Program", exe );
        if( place == null ) {
            Modern.Hint( FontAwesomeIcon.HourglassHalf, "正在问它插件装在哪里，要几秒钟…¦Asking it where add-ons go; this takes a few seconds…" );
            return;
        }
        if( place.Folder.Length > 0 ) {
            Row( place.Installed.Length == 0 ? "装到¦Goes into" : "装在¦Is in", place.Folder );
            if( Directory.Exists( place.Folder ) ) {
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.FolderOpen, "打开这个文件夹¦Open this folder", "folder" ) ) Launch( place.Folder );
            }
        }
        ImGui.Spacing();
        if( Failed.Length > 0 && FailedFor == exe ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, Failed, Modern.Red );
        if( !place.Ready ) { Modern.Hint( FontAwesomeIcon.ExclamationTriangle, place.Problem, Modern.Amber ); return; }
        if( place.Older.Length > 0 ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, $"还有一份用旧方式装的同名插件，两份会冲突。请先在 Blender 的 偏好设置 > 插件 里卸载它：{place.Older}¦There is also a copy put in the old way, and the two would clash. Uninstall it first in Blender under Preferences > Add-ons: {place.Older}", Modern.Amber );
        if( Working is { } work && work.Exe == exe ) {
            Modern.Hint( FontAwesomeIcon.HourglassHalf, work.Install ? "Blender 正在后台安装…¦Blender is putting it in, in the background…" : "Blender 正在后台移除…¦Blender is taking it out, in the background…" );
            return;
        }

        var open = Open.Contains( exe );
        var free = Working == null && !open;
        if( !place.Current ) {
            Modern.Hint( $"只写入上面这个文件夹（{BlenderAddon.Files().Count} 个文件），并在 Blender 的设置里记下“已启用”。别的插件和设置不变。¦Only the folder above is written ({BlenderAddon.Files().Count} files), and Blender's settings note that it is enabled. Other add-ons and settings stay as they are." );
            if( place.Fresh ) Modern.Hint( FontAwesomeIcon.InfoCircle, "这个 Blender 还没保存过设置。如果想从旧版本带设置过来，请先打开它一次，选好再回来安装¦This Blender has no settings yet. To bring them over from an older version, open it once and do that before installing", Modern.Blue );
        }
        if( open && !place.Current ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, "这个 Blender 正开着。请保存并关掉它，再来安装¦This Blender is open. Save your work and close it, then install", Modern.Amber );
        ImGui.Spacing();
        if( !place.Current ) {
            var words = place.Installed.Length == 0 ? $"安装插件 {BlenderAddon.Offered}¦Install add-on {BlenderAddon.Offered}"
                : BlenderAddon.Outdated( place.Installed ) ? $"更新到 {BlenderAddon.Offered}¦Update to {BlenderAddon.Offered}" : "启用¦Enable";
            if( Modern.Primary( FontAwesomeIcon.Download, words, Modern.Blue, free && place.Older.Length == 0 && BlenderAddon.Offered.Length > 0 ) ) Start( place, true );
        }
        else if( Modern.Primary( FontAwesomeIcon.Play, "打开 Blender¦Open Blender", Modern.Blue, free ) ) Launch( exe );
        if( place.Installed.Length == 0 ) return;
        var remove = Removing == exe ? "确定移除¦Yes, remove it" : "移除插件¦Remove add-on";
        Modern.Flow( remove, true );
        if( Modern.Secondary( FontAwesomeIcon.TrashAlt, remove, free ) ) {
            if( Removing == exe ) Start( place, false );
            else Removing = exe;
        }
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( open ? "先关掉这个 Blender¦Close this Blender first" : $"删除 {place.Folder}¦Deletes {place.Folder}" );
    }

    private static void Row( string label, string path ) {
        Gui.TextDisabled( label );
        ImGui.SameLine( 58 * S );
        ImGui.PushTextWrapPos( ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 34 * S );
        ImGui.TextUnformatted( path );
        ImGui.PopTextWrapPos();
    }

    private void Launch( string path ) {
        try { using var _ = Process.Start( new ProcessStartInfo( path ) { UseShellExecute = true } ); }
        catch( Exception e ) when( e is System.ComponentModel.Win32Exception or IOException ) { (Failed, FailedFor) = ($"没能打开：{e.Message}¦It did not open: {e.Message}", path); }
    }
}
