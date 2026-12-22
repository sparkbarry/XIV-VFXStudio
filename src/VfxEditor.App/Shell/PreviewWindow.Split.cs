using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using global::Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The preview from several sides at once. Everything is worked out once and drawn once more for each picture; the one the
/// mouse is in takes the mouse and keys, the others only show.
/// </summary>
internal sealed unsafe partial class PreviewWindow {
    /// <summary>What there is to show of a picture: kept, so one that is not drawn this time still shows its last.</summary>
    private sealed class Pane {
        public readonly PreviewRenderer.Targets Targets = new();
        /// <summary>The view it was drawn from, for what is drawn over it.</summary>
        public readonly OrbitCamera Camera = new();
        public Vector2 Corner, Size, DrawnSize;
        public nint Output;
        public List<(AvfxNode Node, Vector2[] Hull)> Outlines = [];
    }

    private readonly SplitView Split = new();
    private readonly Pane[] Pictures = [new(), new(), new(), new()];

    /// <summary>A picture is being drawn over that the mouse is not in: show things there, but take no mouse or keys.</summary>
    public bool Passive { get; private set; }
    private int Drawing;
    /// <summary>The camera of the picture being drawn over, otherwise of the one in use.</summary>
    private OrbitCamera Eye => Passive ? Pictures[Drawing].Camera : Camera;

    /// <summary>Where the bone chosen in the pose window is, for pictures that follow it.</summary>
    public Func<Vector3?>? ChosenBone;
    private Vector3? BonePlace => ChosenBone?.Invoke() ?? ( Gui.Modern && Gui.ShownEditor?.Group == ( object? )Plugin.SklbManager && Caster is { Skeleton: { } skeleton } caster
        && Plugin.SklbManager.Managers.Select( m => m.ActiveDocument?.File?.Bones?.SelectedName ).FirstOrDefault( n => n != null ) is { } name && skeleton.IndexOf( name ) >= 0 ? caster.Bone( name ) : null );

    private float LabelHeight => Split.Split ? ImGui.GetFrameHeight() + 4 * ImGuiHelpers.GlobalScale : 0;

    private void UpdateSplit( float seconds ) {
        Split.Update( seconds, BonePlace, BeforeTrack != null );
        KeepSplit();
    }

    // ===== Drawing =====

    /// <summary>Draws the scene for each picture: always for the one in use, for the others as often as the computer can.</summary>
    private void RenderPictures( Vector2 corner, Vector2 size ) {
        var gap = MathF.Round( 4 * ImGuiHelpers.GlobalScale );
        var shown = Split.Shown.ToList();
        for( var i = 0; i < Pictures.Length; i++ ) {
            if( !shown.Contains( i ) ) { Renderer.Free( Pictures[i].Targets ); Pictures[i].DrawnSize = default; continue; }
            var (at, extent) = Split.Place( i, size, gap );
            (Pictures[i].Corner, Pictures[i].Size) = (corner + at, Vector2.Max( extent, new( 16 ) ));
        }
        ChooseByMouse( shown );

        var others = shown.Where( i => i != Split.Active ).ToList();
        foreach( var i in Look.Pace.Next( others, i => Pictures[i].DrawnSize != Pictures[i].Size ) ) Render( i, draw => Look.RenderBeside( Pictures[i].Size, draw ) );
        Render( Split.Active, draw => Look.Render( Pictures[Split.Active].Size, others.Count > 0, draw ) ); // last: picking and pictures taken use it
    }

    private void Render( int index, Action<Action> within ) {
        var picture = Pictures[index];
        var camera = Split.Cells[index].Camera;
        Renderer.Use( picture.Targets );
        within( () => {
            if( Skill != null ) Renderer.Render( Skill.Effects, Skill.Scene, camera );
            else if( Others.Count > 0 && Runtime != null ) Renderer.Render( [Runtime, .. Others], Runtime.Scene, camera );
            else Renderer.Render( Runtime, camera );
        } );
        picture.Camera.Now = camera.Now;
        (picture.DrawnSize, picture.Output, picture.Outlines) = (picture.Size, Renderer.Output, [.. Renderer.Outlines]);
    }

    /// <summary>The picture under the mouse is the one in use, unless something begun in another still goes on.</summary>
    private void ChooseByMouse( List<int> shown ) {
        if( shown.Count < 2 || Tools.Busy || Physics.Busy || Grabbing?.Invoke() == true ) return;
        if( ImGui.IsPopupOpen( "", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel ) || !ImGui.IsWindowHovered( ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) ) return;
        // Held down since before, or just let go: still the picture it was pressed in. What is dropped goes to the one under it
        if( ImGui.GetDragDropPayload().IsNull )
            foreach( var button in new[] { ImGuiMouseButton.Left, ImGuiMouseButton.Right, ImGuiMouseButton.Middle } )
                if( ImGui.IsMouseDown( button ) && !ImGui.IsMouseClicked( button ) || ImGui.IsMouseReleased( button ) ) return;
        foreach( var i in shown ) if( ImGui.IsMouseHoveringRect( Pictures[i].Corner, Pictures[i].Corner + Pictures[i].Size, false ) ) { Split.Choose( i ); return; }
    }

    private void DrawPictures( Dictionary<AvfxNode, bool> outlined ) {
        var start = ImGui.GetCursorScreenPos();
        var shown = Split.Shown.ToList();
        Tools.Below = Physics.Below = LabelHeight;
        foreach( var i in shown.Where( i => i != Split.Active ) ) {
            (Passive, Drawing) = (true, i);
            DrawPicture( i, outlined );
        }
        Passive = false;
        DrawPicture( Split.Active, outlined ); // last, so what remembers where things are has this one
        if( shown.Count > 1 ) DrawDividers( start );
        ImGui.SetCursorScreenPos( start );
        ImGui.Dummy( ImGui.GetContentRegionAvail() with { Y = shown.Max( i => Pictures[i].Corner.Y + Pictures[i].Size.Y ) - start.Y } );
    }

    private void DrawPicture( int index, Dictionary<AvfxNode, bool> outlined ) {
        var (corner, size) = (Pictures[index].Corner, Pictures[index].Size);
        (LastCorner, LastSize) = (corner, size);
        ImGui.PushID( index );
        ImGui.SetCursorScreenPos( corner );
        ImGui.Image( new ImTextureRef( null, new ImTextureID( Pictures[index].Output ) ), size );
        // An invisible button over the image owns the mouse, so dragging orbits the camera instead of moving the window.
        ImGui.SetCursorScreenPos( corner );
        if( Split.Split ) ImGui.SetNextItemAllowOverlap(); // its name and the dividing lines lie over it
        ImGui.InvisibleButton( "##viewport", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle );
        var hovered = !Passive && ImGui.IsItemHovered();
        if( !Passive ) {
            HandleCameraInput( corner, size );
            Material.Mouse( ModelShown ?? WornGear, corner, size, hovered );
            if( Gui.Modern ) DropTarget( corner, size );
        }
        ImGui.PopID();

        var focused = !Passive && ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows );
        if( focused && !Tools.Busy && !ImGui.GetIO().WantTextInput ) HandleKeys();
        if( Skill != null && Physics.Path.Length > 0 && UnderPose == null ) Physics.Draw( Eye, corner, size, hovered, focused, Passive ); // while posing, the bones are the pose's
        if( Skill == null && Runtime != null && !PoseMode ) {
            if( Passive ) Tools.Show( Runtime, Eye, corner, size );
            else Tools.Update( Runtime, corner, size, hovered, focused );
        }
        DrawOutlines( corner, size, outlined, Pictures[index].Outlines );
        var list = ImGui.GetWindowDrawList();
        list.PushClipRect( corner, corner + size, true );
        Above?.Invoke( list, hovered );
        DrawSkeleton( list, hovered );
        list.PopClipRect();

        if( !Split.Split ) return;
        if( !Passive && Split.Whole < 0 ) list.AddRect( corner, corner + size, ImGui.GetColorU32( Gui.Accent ), 0, 0, 2 * ImGuiHelpers.GlobalScale );
        ImGui.PushID( index );
        DrawLabel( index, corner, size );
        ImGui.PopID();
    }

    /// <summary>The lines between the pictures: drag to give one more room, double click for the usual sizes.</summary>
    private void DrawDividers( Vector2 start ) {
        var s = ImGuiHelpers.GlobalScale;
        var shown = Split.Shown.Select( i => Pictures[i] ).ToList();
        Vector2 end = shown.Select( p => p.Corner + p.Size ).Aggregate( Vector2.Max ), whole = end - start;
        var first = Pictures[0];
        var across = Split.Layout != SplitLayout.Down; // there is a line from top to bottom
        var down = Split.Layout != SplitLayout.Across;
        var split = new Vector2( first.Corner.X + first.Size.X, Split.Layout == SplitLayout.OneAndTwo ? Pictures[1].Corner.Y + Pictures[1].Size.Y : first.Corner.Y + first.Size.Y ) + new Vector2( 2 * s );
        var reach = 4 * s;
        void Line( string id, Vector2 from, Vector2 to, bool moveX, bool moveY ) {
            ImGui.SetCursorScreenPos( from );
            ImGui.SetNextItemAllowOverlap();
            ImGui.InvisibleButton( id, Vector2.Max( to - from, Vector2.One ) );
            if( !ImGui.IsItemHovered() && !ImGui.IsItemActive() ) return;
            ImGui.SetMouseCursor( moveX && moveY ? ImGuiMouseCursor.ResizeAll : moveX ? ImGuiMouseCursor.ResizeEw : ImGuiMouseCursor.ResizeNs );
            var draw = ImGui.GetWindowDrawList();
            if( moveX ) draw.AddRectFilled( new( split.X - 1.5f * s, start.Y ), new( split.X + 1.5f * s, end.Y ), ImGui.GetColorU32( Gui.Accent ) );
            if( moveY ) draw.AddRectFilled( new( Split.Layout == SplitLayout.OneAndTwo ? split.X : start.X, split.Y - 1.5f * s ), new( end.X, split.Y + 1.5f * s ), ImGui.GetColorU32( Gui.Accent ) );
            if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) { Split.ResetCut(); return; }
            if( !ImGui.IsItemActive() || !ImGui.IsMouseDragging( ImGuiMouseButton.Left, 2 ) ) return;
            var to01 = ( ImGui.GetMousePos() - start ) / whole;
            Split.Cut = new( moveX ? to01.X : Split.Cut.X, moveY ? to01.Y : Split.Cut.Y );
        }
        if( across ) Line( "##across", new( split.X - reach, start.Y ), new( split.X + reach, end.Y ), true, false );
        if( down ) Line( "##down", new( Split.Layout == SplitLayout.OneAndTwo ? split.X + reach : start.X, split.Y - reach ), new( end.X, split.Y + reach ), false, true );
        if( across && down ) Line( "##both", split - new Vector2( reach * 1.5f ), split + new Vector2( reach * 1.5f ), true, true );
    }

    // ===== A picture's name, view and lock =====

    private static bool Same( OrbitCamera.Bookmark a, OrbitCamera.Bookmark b ) => a.Orthographic == b.Orthographic && Vector3.Distance( a.Target, b.Target ) < 0.001f
        && MathF.Abs( a.Pitch - b.Pitch ) < 0.001f && MathF.Abs( MathF.IEEERemainder( a.Yaw - b.Yaw, MathF.Tau ) ) < 0.001f && MathF.Abs( a.Distance - b.Distance ) < 0.001f * b.Distance;

    /// <summary>What a picture shows, from its view itself: the name goes when the view is turned away.</summary>
    private string NameOf( int index ) {
        var cell = Split.Cells[index];
        if( index == 0 && BeforeTrack != null ) return Gui.T( "镜头动画¦Camera animation" );
        var goal = cell.Camera.Goal;
        var name = Bookmarks.FirstOrDefault( b => Same( b, goal ) )?.Name ?? Gui.T( CameraSide.Of( goal )?.Name ?? ( goal.Orthographic ? "正交¦Flat" : "透视¦Perspective" ) );
        return cell.Follow ? $"{name} · {Gui.T( "跟随骨骼¦follows bone" )}" : name;
    }

    private void DrawLabel( int index, Vector2 corner, Vector2 size ) {
        var s = ImGuiHelpers.GlobalScale;
        var cell = Split.Cells[index];
        var at = corner + new Vector2( 6 * s );
        var clip = ImGui.GetWindowDrawList();
        clip.PushClipRect( corner, corner + size, true );
        ImGui.SetCursorScreenPos( at );
        ImGui.PushStyleColor( ImGuiCol.Button, 0xD8181818 );
        ImGui.PushStyleColor( ImGuiCol.ButtonHovered, 0xF0383838 );
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * s );
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 7, 3 ) * s );
        var pressed = ImGui.Button( $"{NameOf( index )} {FontAwesomeIcon.CaretDown.ToIconString()}###name" );
        var twice = ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenBlockedByPopup ) && ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left );
        if( ImGui.IsItemHovered() && !ImGui.IsPopupOpen( "##view" ) ) Gui.SetTooltip( Split.Whole < 0 ? "点一下换视角，双击放到最大¦Click to change the view, double click to fill the preview" : "点一下换视角，双击还原¦Click to change the view, double click for all pictures" );
        var below = new Vector2( at.X, ImGui.GetItemRectMax().Y + 2 * s );
        ImGui.SameLine( 0, 3 * s );
        ImGui.PushStyleColor( ImGuiCol.Text, cell.Locked ? ImGui.GetColorU32( Modern.Amber ) : 0x90FFFFFF );
        if( ImGui.Button( $"{( cell.Locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen ).ToIconString()}##lock" ) ) cell.Locked = !cell.Locked;
        ImGui.PopStyleColor();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( cell.Locked ? "已锁定：视角和距离不变。点一下解锁¦Locked: its view and distance stay. Click to unlock" : "锁定这一格的视角和距离¦Lock this picture's view and distance" );
        ImGui.PopStyleVar( 2 );
        ImGui.PopStyleColor( 2 );
        clip.PopClipRect();

        if( twice ) Split.ToggleWhole( index );
        else if( pressed && ImGui.GetIO().MouseClickedLastCount[0] < 2 ) ImGui.OpenPopup( "##view" );
        ImGui.SetNextWindowPos( below, ImGuiCond.Appearing );
        if( ImGui.BeginPopup( "##view" ) ) {
            if( twice ) ImGui.CloseCurrentPopup();
            Split.Choose( index );
            DrawViewMenu( index );
            ImGui.EndPopup();
        }
    }

    private void DrawViewMenu( int index ) {
        var cell = Split.Cells[index];
        var goal = cell.Camera.Goal;
        var side = CameraSide.Of( goal );
        ImGui.BeginDisabled( cell.Locked );
        if( Gui.MenuItem( "透视¦Perspective", "", !goal.Orthographic ) && goal.Orthographic ) {
            var usual = new OrbitCamera();
            cell.Camera.GoTo( side == null ? goal with { Orthographic = false } : goal with { Yaw = usual.Yaw, Pitch = usual.Pitch, Orthographic = false } );
        }
        foreach( var each in CameraSide.All ) if( Gui.MenuItem( each.Name, "", side == each ) ) SetView( each.Yaw, each.Pitch );
        if( Bookmarks.Count > 0 ) {
            ImGui.Separator();
            for( var i = 0; i < Bookmarks.Count; i++ ) if( ImGui.MenuItem( $"{Bookmarks[i].Name}##mark{i}", i < 9 ? $"Alt+{i + 1}" : "", Same( Bookmarks[i], goal ) ) ) cell.Camera.GoTo( Bookmarks[i] );
        }
        ImGui.Separator();
        if( Gui.MenuItem( "跟着选中的骨骼¦Follow the chosen bone", "", cell.Follow ) ) cell.Follow = !cell.Follow;
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "选中的骨骼一直在这一格中间，平移画面就停止跟随¦Keeps the chosen bone in the middle of this picture, until it is moved by hand" );
        ImGui.EndDisabled();
        ImGui.Separator();
        if( Gui.MenuItem( "锁定¦Lock", "", cell.Locked ) ) cell.Locked = !cell.Locked;
        if( Gui.MenuItem( Split.Whole < 0 ? "放到最大¦Fill the preview" : "还原¦Show all pictures" ) ) Split.ToggleWhole( index );
    }

    /// <summary>In the view menu above the preview: which picture it is for. On the way there the mouse crosses others.</summary>
    private void PickPicture() {
        if( Split.Shown.Count() < 2 ) return;
        ImGui.SeparatorText( Gui.T( "改哪一格¦Which picture" ) );
        foreach( var i in Split.Shown.ToList() ) {
            if( i != Split.Shown.First() ) ImGui.SameLine();
            if( ImGui.RadioButton( $"{NameOf( i )}{( Split.Cells[i].Locked ? " " + FontAwesomeIcon.Lock.ToIconString() : "" )}##picture{i}", i == Split.Active ) ) Split.Choose( i );
        }
    }

    /// <summary>Back to the view the preview opens with; a straight view stays on its side.</summary>
    private void ResetView() {
        if( Split.Split && CameraSide.Of( Camera.Goal ) is { } side ) {
            var usual = new OrbitCamera();
            Camera.GoTo( usual.Mark( "" ) with { Yaw = side.Yaw, Pitch = side.Pitch, Orthographic = true } );
            Camera.FlatByView = true;
        }
        else Camera.Reset();
    }

    // ===== The split menu =====

    private void DrawSplitMenu() {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SeparatorText( Gui.T( "画面¦Pictures" ) );
        foreach( var (layout, name) in new[] { (SplitLayout.One, "单画面¦One"), (SplitLayout.Across, "左右两格¦Side by side"), (SplitLayout.Down, "上下两格¦One above the other"), (SplitLayout.OneAndTwo, "一大两小¦One large, two small"), (SplitLayout.Four, "四格¦Four") } ) {
            if( layout != SplitLayout.One ) ImGui.SameLine( 0, 6 * s );
            if( LayoutButton( layout ) ) Split.Arrange( layout );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( name );
        }
        ImGui.SeparatorText( Gui.T( "一起动¦Move together" ) );
        ImGui.BeginDisabled( !Split.Split );
        Gui.Checkbox( "同步缩放¦Zoom together", ref Split.SyncZoom );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "滚一格，其他格一起放大缩小¦Zooming one picture zooms the others" );
        var pan = Split.SyncPan;
        if( Gui.Checkbox( "同步平移¦Pan together", ref pan ) ) Split.PanTogether( pan );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "各格一直看着同一个点¦All pictures look at the same place" );
        Gui.Checkbox( "同步旋转¦Turn together", ref Split.SyncTurn );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "转一格，其他格转同样的角度¦Turning one picture turns the others as much" );
        ImGui.EndDisabled();
        if( !Split.Split ) return;
        ImGui.Separator();
        Gui.TextDisabled( "锁住的格不跟着动。双击某格的视角名放到最大¦Locked pictures stay as they are. Double click a picture's name to fill the preview" );
        if( Split.Shown.Any( i => Split.Cells[i].Locked ) && Gui.Button( "全部解锁¦Unlock all" ) ) foreach( var cell in Split.Cells ) cell.Locked = false;
    }

    /// <summary>A button with a small drawing of the layout.</summary>
    private bool LayoutButton( SplitLayout layout ) {
        var s = ImGuiHelpers.GlobalScale;
        var size = new Vector2( 46, 34 ) * s;
        var at = ImGui.GetCursorScreenPos();
        var hit = ImGui.InvisibleButton( $"##{layout}", size );
        var chosen = layout == Split.Layout;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( at, at + size, chosen ? ImGui.GetColorU32( Gui.Accent ) : ImGui.GetColorU32( ImGui.IsItemHovered() ? ImGuiCol.ButtonHovered : ImGuiCol.Button ), 4 * s );
        Vector2 from = at + new Vector2( 6 * s ), extent = size - new Vector2( 12 * s );
        for( var i = 0; i < SplitView.CountOf( layout ); i++ ) {
            var (corner, part) = SplitView.Place( layout, i, extent, 2 * s );
            draw.AddRectFilled( from + corner, from + corner + part, chosen ? 0xFFFFFFFF : 0xFFB0B0B0, 1 * s );
        }
        return hit;
    }

    // ===== Kept for the next time =====

    private static string SplitFile => Path.Combine( global::VfxEditor.Dalamud.PluginInterface?.ConfigDirectory?.ToString() ?? ".", "split.json" );
    private string SplitSaved = "";
    private double SplitChecked;

    private void LoadSplit() {
        SplitMenu = DrawSplitMenu;
        try { if( File.Exists( SplitFile ) && JsonNode.Parse( File.ReadAllText( SplitFile ) ) is JsonObject saved ) Split.Load( saved ); }
        catch( Exception e ) when( e is JsonException or IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "Split view settings" ); }
        SplitSaved = Split.Save().ToJsonString();
    }

    /// <summary>Saves what changed, once it has come to rest. A view that is only turned is not worth a file without a split.</summary>
    private void KeepSplit() {
        if( ImGui.GetTime() < SplitChecked || ImGui.IsMouseDown( ImGuiMouseButton.Left ) || ImGui.IsMouseDown( ImGuiMouseButton.Right ) || ImGui.IsMouseDown( ImGuiMouseButton.Middle ) || BeforeTrack != null ) return;
        SplitChecked = ImGui.GetTime() + 0.5;
        if( !Split.Split && JsonNode.Parse( SplitSaved )!["layout"]!.ToString() == nameof( SplitLayout.One ) ) return;
        var now = Split.Save().ToJsonString();
        if( now == SplitSaved ) return;
        SplitSaved = now;
        try { File.WriteAllText( SplitFile, now ); }
        catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "Split view settings" ); }
    }

    private void DisposeSplit() { foreach( var picture in Pictures ) picture.Targets.Dispose(); }
}
