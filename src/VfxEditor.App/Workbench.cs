using System.Numerics;
using System.Text.Json;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.FileManager;
using DalamudWindow = global::Dalamud.Interface.Windowing.Window;

namespace VfxEditor.App;

/// <summary>
/// The docked interface: outliner left, preview in the middle, editors and curves right, graph and timeline below. Also remembers which interface and
/// language are in use. The classic interface keeps its floating windows, and both keep their own layouts.
/// </summary>
internal sealed unsafe class Workbench {
    private sealed class Settings {
        public bool Modern { get; set; } = true;
        public Language ModernLanguage { get; set; } = Language.Chinese;
        public Language ClassicLanguage { get; set; } = Language.Both;
        public bool Separate { get; set; } = true;
        public uint Left { get; set; }
        public uint Center { get; set; }
        public uint Right { get; set; }
        public uint Bottom { get; set; }
        public int Workspace { get; set; }
        public bool Seconds { get; set; }
        public bool ShowStartPage { get; set; } = true;
        public bool LanguageChosen { get; set; }
        /// <summary>0: not chosen yet, 1: the layout from before 0.5, 2: the new one.</summary>
        public int Layout { get; set; }
        public uint LeftLow { get; set; }
        /// <summary>How much each place got when the panels were last laid out, before the user moved anything.</summary>
        public Kept? Built { get; set; }
        /// <summary>What the user moved, by workspace (its place in <see cref="Workspace.All"/>).</summary>
        public Dictionary<string, Kept> Kept { get; set; } = [];
    }

    /// <summary>A workspace as it was left: how much each place took, and the panels moved to another place.</summary>
    private sealed class Kept {
        public float Left { get; set; }
        public float LeftLow { get; set; }
        public float Right { get; set; }
        public float Bottom { get; set; }
        public Dictionary<string, Place> Places { get; set; } = [];
    }

    /// <summary>Brings a window's tab forward (set by the host).</summary>
    public Action<string> Front = _ => { };
    /// <summary>Called when the user switches one of the top task modes.</summary>
    public Action<int> OnModeChanged = _ => { };
    private string? FrontNext;

    private static readonly string FilePath = Path.Combine( Dalamud.PluginInterface.ConfigDirectory.ToString(), "interface.json" );
    private readonly Settings Now = Load();
    private readonly float Scale;
    private bool? Next;
    private bool Rebuild;

    /// <summary>Called after a change of interface, to open and place its windows.</summary>
    public Action Switched = () => { };

    /// <summary>Called when the layout goes back to the default, to open the panels that belong to it.</summary>
    public Action Restored = () => { };

    private static Settings Load() {
        try { return File.Exists( FilePath ) ? JsonSerializer.Deserialize<Settings>( File.ReadAllText( FilePath ) ) ?? new() : new(); }
        catch( Exception e ) when( e is JsonException or IOException or UnauthorizedAccessException ) { return new(); }
    }

    /// <summary>Where panels are is not worth stopping the work for: the file may be in use by a second window, or the folder read-only.</summary>
    private void Save() {
        try { File.WriteAllText( FilePath, JsonSerializer.Serialize( Now, new JsonSerializerOptions { WriteIndented = true } ) ); }
        catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "Interface settings not saved" ); }
    }

    public Workbench( float scale, bool? modern = null ) {
        Scale = scale;
        if( modern is { } asked ) Now.Modern = asked;
        // Whoever has arranged the panels before the layout changed is asked once; everyone else starts with the new one
        if( Now.Layout == 0 && Now.Center == 0 ) Now.Layout = 2;
        // Editor windows sit beside the preview; pickers and dialogs stay free.
        DalamudWindow.DockTo = window => window is FileManagerBase or global::VfxEditor.Formats.TextureFormat.TextureManager ? Exists( Now.Right ) : null;
        Gui.DockOf = DockOf;
        Gui.Docks = () => [.. new[] { ("左侧¦On the left", Now.Left), ("左下¦At the lower left", Now.LeftLow), ("中间¦In the middle", Now.Center), ("右侧¦On the right", Now.Right), ("下方¦Below", Now.Bottom) }.Where( d => Exists( d.Item2 ) != 0 )];
        Apply();
    }

    private void Apply() {
        Gui.Modern = Now.Modern;
        Gui.Separate = Now.Modern && Now.Separate;
        Gui.Language = Now.Modern ? Now.ModernLanguage : Now.ClassicLanguage;
        Style.Apply( Scale, Now.Modern );
        Playback.Seconds = Now.Seconds;
    }

    public Language Language {
        get => Gui.Language;
        set {
            Gui.Language = value;
            if( Now.Modern ) Now.ModernLanguage = value;
            else Now.ClassicLanguage = value;
            Save();
        }
    }

    public bool ShowStartPageOnLaunch {
        get => Now.ShowStartPage;
        set {
            if( Now.ShowStartPage == value ) return;
            Now.ShowStartPage = value;
            Save();
        }
    }

    public bool NeedsLanguageSetup => !Now.LanguageChosen;

    public void ConfirmLanguage( Language language ) {
        Now.ModernLanguage = language;
        Now.ClassicLanguage = language;
        Now.LanguageChosen = true;
        Gui.Language = language;
        Save();
    }

    /// <summary>Takes effect before the next frame is drawn.</summary>
    public void Switch( bool modern ) => Next = modern;
    public void ResetLayout() {
        Now.Kept.Remove( $"{Now.Workspace}" );
        Rebuild = true;
        Restored();
    }

    // ===== The layout of before =====

    /// <summary>The panels were arranged before the layout changed, and which layout to use has not been chosen.</summary>
    public bool AsksLayout => Now.Modern && Now.Layout == 0;
    public bool NewLayout => Now.Layout != 1;

    /// <summary>The new layout, or the one of before with everything where the user put it. Can be changed at any time.</summary>
    public void UseLayout( bool fresh ) {
        var first = Now.Layout == 0;
        Now.Layout = fresh ? 2 : 1;
        // Keeping what is on screen changes nothing
        if( fresh || !first ) {
            Now.Kept.Clear();
            Rebuild = true;
            Restored();
        }
        Save();
    }

    /// <summary>Where a window goes the first time it is seen; wherever the user puts it, it stays.</summary>
    private static uint Exists( uint node ) => node != 0 && ImGuiP.DockBuilderGetNode( node ).Handle != null ? node : 0;

    /// <summary>The workspace's own wish first, then where the panel usually is; null for windows that stay free.</summary>
    private Place? PlaceOf( string title ) => Workspace.At( Now.Workspace ).PlaceOf( title ) ?? title switch {
        OutlinerWindow.Title or PoseWindow.Title or SkillList.Title => Place.Left,
        EffectShelf.Title => Place.LeftLow,
        PreviewWindow.Title or TexViewer.Title or PackWindow.Title => Place.Center,
        PackWindow.TreeTitle => Place.Left,
        PackWindow.FilesTitle => Place.Bottom,
        PackWindow.PageTitle => Place.Right,
        NodeGraphWindow.Title or TimelineWindow.Title or ArrangeWindow.Title or CurvesWindow.Title or PoseTimeline.Title => Place.Bottom,
        SlotFxWindow.Title => Place.Right,
        _ when Beside.Any( id => title.EndsWith( "###" + id ) ) => Place.Right,
        _ => null,
    };

    /// <summary>Tools that open as a tab beside the editors.</summary>
    private static readonly string[] Beside = ["Lights", "ExportMod", "EffectMod", "Motions", "MotionWizard", "ReplaceSkill", "ModelSwap", "PoseProps", "SkillEvent"];

    /// <summary>The dock at a place; a workspace without that place has the nearest one instead.</summary>
    private uint NodeAt( Place place ) => place switch {
        Place.Left => Now.Left != 0 ? Now.Left : Now.Right,
        Place.LeftLow => Now.LeftLow != 0 ? Now.LeftLow : NodeAt( Place.Bottom ),
        Place.Right => Now.Right,
        Place.Bottom => Now.Bottom != 0 ? Now.Bottom : Now.Center,
        _ => Now.Center,
    };

    private uint DockOf( string title ) {
        // The pose timeline under the preview; when that panel has gone (nothing left in it), it is made again
        if( title == PoseTimeline.Title && Gui.Redock.Contains( title ) ) return Below();
        return PlaceOf( title ) is { } place ? Exists( NodeAt( place ) ) : 0;
    }

    /// <summary>The panel under the preview, split off the preview again if it closed.</summary>
    private uint Below() {
        if( Exists( Now.Bottom ) != 0 ) return Now.Bottom;
        if( Exists( Now.Center ) == 0 ) return 0;
        uint below, above;
        ImGuiP.DockBuilderSplitNode( Now.Center, ImGuiDir.Down, Math.Max( 0.3f, SharesNow.Bottom * 0.7f ), &below, &above );
        ImGuiP.DockBuilderGetNode( below ).LocalFlags |= ( ImGuiDockNodeFlags )( 1 << 14 | 1 << 15 );
        (Now.Bottom, Now.Center) = (below, above);
        ImGuiP.DockBuilderFinish( below );
        Save();
        return below;
    }

    /// <summary>Before anything else is drawn.</summary>
    public void Begin( float statusBar ) {
        Gui.Original = ImGui.IsKeyDown( ImGuiKey.F4 );
        if( Playback.Seconds != Now.Seconds ) {
            Now.Seconds = Playback.Seconds;
            Save();
        }
        if( Next is { } modern && modern != Now.Modern ) {
            Now.Modern = modern;
            Save();
            Apply();
            Switched();
        }
        Next = null;
        if( !Now.Modern ) return;

        var viewport = ImGui.GetMainViewport();
        var size = viewport.WorkSize - new Vector2( 0, statusBar );
        Size = size;
        ImGui.SetNextWindowViewport( viewport.ID );
        ImGui.SetNextWindowPos( viewport.WorkPos );
        ImGui.SetNextWindowSize( size );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, Vector2.Zero );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowBorderSize, 0 );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowRounding, 0 );
        ImGui.Begin( "##Workbench", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNavFocus | ImGuiWindowFlags.NoDocking );
        ImGui.PopStyleVar( 3 );
        var root = ImGui.GetID( "Workbench" );
        if( Rebuild || ImGuiP.DockBuilderGetNode( root ).Handle == null ) Build( root, size );
        Rebuild = false;
        ImGui.DockSpace( root, Vector2.Zero, ImGuiDockNodeFlags.None );
        ImGui.End();
        if( !string.IsNullOrEmpty( FrontNext ) ) { Front( FrontNext ); FrontNext = null; }
    }

    private Vector2 Size;
    private Shares SharesNow {
        get {
            var space = Workspace.At( Now.Workspace );
            var usual = NewLayout ? space.Layout : space.OldLayout;
            // A place the workspace did not have yet when it was kept (0) has its usual size
            static float Of( float usual, float kept ) => usual > 0 && kept > 0 ? kept : usual;
            return Now.Kept.GetValueOrDefault( $"{Now.Workspace}" ) is { } kept ? new( Of( usual.Left, kept.Left ), Of( usual.LeftLow, kept.LeftLow ), kept.Right, Of( usual.Bottom, kept.Bottom ), usual.WideBottom ) : usual;
        }
    }

    /// <summary>Every panel that has a place, as it is named.</summary>
    private static IEnumerable<string> Panels() => new[] { OutlinerWindow.Title, PoseWindow.Title, EffectShelf.Title, PreviewWindow.Title, TexViewer.Title, PackWindow.Title, PackWindow.TreeTitle, PackWindow.FilesTitle, PackWindow.PageTitle, SlotFxWindow.Title, NodeGraphWindow.Title, TimelineWindow.Title, CurvesWindow.Title, ArrangeWindow.Title, PoseTimeline.Title, SkillList.Title }
        .Concat( Beside.Select( id => "###" + id ) );
    private static IEnumerable<string> Editors() => HostUi.Managers().Select( m => m.WindowName ).Concat( Plugin.TextureManager is { } textures ? [textures.WindowName] : [] );

    private void Build( uint root, Vector2 size ) {
        ImGuiP.DockBuilderRemoveNode( root );
        ImGuiP.DockBuilderAddNode( root, ( ImGuiDockNodeFlags )( 1 << 10 ) ); // a dock space
        ImGuiP.DockBuilderSetNodeSize( root, size );
        uint left = 0, low = 0, right = 0, bottom = 0, rest = root;
        var shares = SharesNow;
        // On a small screen the columns keep the width their contents need, and the preview gives way
        float Column( float share, float least ) => share <= 0 ? 0 : Math.Clamp( share, Math.Min( least * Scale / size.X, 0.4f ), 0.6f );
        var (leftShare, rightShare) = (Column( shares.Left, 240 ), Column( shares.Right, 370 ));
        if( shares.WideBottom && shares.Bottom > 0 ) ImGuiP.DockBuilderSplitNode( rest, ImGuiDir.Down, shares.Bottom, &bottom, &rest );
        ImGuiP.DockBuilderSplitNode( rest, ImGuiDir.Right, rightShare, &right, &rest );
        if( leftShare > 0 ) ImGuiP.DockBuilderSplitNode( rest, ImGuiDir.Left, leftShare / ( 1 - rightShare ), &left, &rest );
        if( leftShare > 0 && shares.LeftLow > 0 ) ImGuiP.DockBuilderSplitNode( left, ImGuiDir.Down, shares.LeftLow, &low, &left );
        if( !shares.WideBottom && shares.Bottom > 0 ) ImGuiP.DockBuilderSplitNode( rest, ImGuiDir.Down, shares.Bottom, &bottom, &rest );
        Now.Built = new() { Left = leftShare, LeftLow = shares.LeftLow, Right = rightShare, Bottom = shares.Bottom };
        FrontNext = NewLayout ? Workspace.At( Now.Workspace ).Front : Workspace.At( Now.Workspace ).OldFront;
        (Now.Left, Now.LeftLow, Now.Center, Now.Right, Now.Bottom) = (left, low, rest, right, bottom);
        // Windows that were open before go back to their places too, or to where the user has them in this workspace
        var moved = Now.Kept.GetValueOrDefault( $"{Now.Workspace}" )?.Places ?? [];
        foreach( var title in Panels() ) ImGuiP.DockBuilderDockWindow( Gui.Window( title ), NodeAt( moved.TryGetValue( IdOf( title ), out var place ) ? place : PlaceOf( title )!.Value ) );
        foreach( var title in Editors() ) ImGuiP.DockBuilderDockWindow( Gui.Window( title ), NodeAt( moved.GetValueOrDefault( IdOf( title ), Place.Right ) ) );
        ImGuiP.DockBuilderFinish( root );
        // Tabs have their own close buttons.
        foreach( var id in new[] { left, low, rest, right, bottom } ) if( id != 0 ) ImGuiP.DockBuilderGetNode( id ).LocalFlags |= ( ImGuiDockNodeFlags )( 1 << 14 | 1 << 15 );
        Save();
    }

    private static string IdOf( string title ) => title[( title.LastIndexOf( "###" ) is var at and >= 0 ? at + 3 : 0 )..];

    /// <summary>Remembers how the user has arranged the workspace that is being left: how wide each place is, and panels put elsewhere.</summary>
    private void Keep() {
        if( Size.X <= 0 || Rebuild || Now.Built is not { } built || Exists( Now.Center ) == 0 || Exists( Now.Right ) == 0 ) return;
        Vector2 SizeOf( uint node ) => Exists( node ) != 0 ? ImGuiP.DockBuilderGetNode( node ).Size : Vector2.Zero;
        var usual = SharesNow;
        // Only what was dragged: dividers and least widths make a panel a little different from its share, and that must not add up
        float Share( uint node, float size, float whole, float before, float laid ) => Exists( node ) != 0 && size > 0 && whole > 0 && MathF.Abs( size / whole - laid ) > 0.01f ? Math.Clamp( size / whole, 0.05f, 0.8f ) : before;
        var (left, low, right, bottom) = (SizeOf( Now.Left ), SizeOf( Now.LeftLow ), SizeOf( Now.Right ), SizeOf( Now.Bottom ));
        var kept = new Kept {
            Left = Share( Now.Left, left.X, Size.X, usual.Left, built.Left ),
            LeftLow = Share( Now.LeftLow, low.Y, left.Y + low.Y, usual.LeftLow, built.LeftLow ),
            Right = Share( Now.Right, right.X, Size.X, usual.Right, built.Right ),
            Bottom = Share( Now.Bottom, bottom.Y, Size.Y, usual.Bottom, built.Bottom ),
        };
        foreach( var (title, home) in Panels().Select( t => (t, PlaceOf( t )!.Value) ).Concat( Editors().Select( t => (t, Place.Right) ) ) ) {
            var window = ImGuiP.FindWindowByName( Gui.Window( title ) );
            if( window.Handle == null || window.DockId == 0 || window.DockId == NodeAt( home ) ) continue;
            foreach( var place in Enum.GetValues<Place>() ) if( NodeAt( place ) == window.DockId ) { kept.Places[IdOf( title )] = place; break; }
        }
        Now.Kept[$"{Now.Workspace}"] = kept;
    }

    public int Current => Now.Workspace;

    /// <summary>Called with the workspace being left and the one that is coming.</summary>
    public Action<int, int> Leaving = ( _, _ ) => { };

    /// <summary>Lays the panels out for another workspace and switches to its dedicated UI panel set.</summary>
    public void UseWorkspace( int index ) {
        index = Math.Clamp( index, 0, Workspace.All.Length - 1 );
        if( index != Now.Workspace ) {
            Leaving( Now.Workspace, index );
            Keep();
            Now.Workspace = index;
            Rebuild = true;
        }
        Save();
        OnModeChanged( Now.Workspace );
    }

    // ===== The switcher in the top bar =====

    /// <summary>Names in full, short names, or only the name of the one in use.</summary>
    public enum Words { Full, Short, Icons }

    private string Text( int i, Words words ) => $"{Workspace.All[i].Icon.ToIconString()}" + ( words == Words.Full ? " " + Gui.T( Workspace.All[i].Name ) : words == Words.Short || i == Now.Workspace ? " " + Gui.T( Workspace.All[i].Short ) : "" );
    public float SwitcherWidth( Words words ) => Enumerable.Range( 0, Workspace.All.Length ).Sum( i => ImGui.CalcTextSize( Text( i, words ) ).X + 18 * Scale ) + 3 * Scale * ( Workspace.All.Length - 1 );

    public void DrawSwitcher( Words words = Words.Full ) {
        if( !Now.Modern ) return;
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * Scale );
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 9, 2 ) * Scale );
        for( var i = 0; i < Workspace.All.Length; i++ ) {
            var on = i == Now.Workspace;
            ImGui.PushStyleColor( ImGuiCol.Button, on ? Gui.Accent : Gui.AeViewportBg );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, on ? Gui.AeBlueActive : Gui.AeCardBg );
            ImGui.PushStyleColor( ImGuiCol.ButtonActive, Gui.AeBlueActive );
            ImGui.PushStyleColor( ImGuiCol.Text, on ? new Vector4( 1, 1, 1, 1 ) : new Vector4( 0.70f, 0.70f, 0.70f, 1 ) );
            if( ImGui.Button( $"{Text( i, words )}###space{i}" ) ) UseWorkspace( i );
            Spots.Mark( $"workspace.{i}" );
            ImGui.PopStyleColor( 4 );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( Gui.T( Workspace.All[i].Name ) + "\n" + Gui.T( Workspace.All[i].Tip ) );
            if( i + 1 < Workspace.All.Length ) ImGui.SameLine( 0, 3 * Scale );
        }
        ImGui.PopStyleVar( 2 );
    }

    public void DrawMenu() {
        if( Gui.MenuItem( "停靠界面（新）¦Docked interface (new)", "", Now.Modern ) ) Switch( true );
        if( Gui.MenuItem( "经典界面¦Classic interface", "", !Now.Modern ) ) Switch( false );
        if( Now.Modern && Gui.MenuItem( "恢复默认布局¦Reset layout" ) ) ResetLayout();
        if( Now.Modern && Gui.BeginMenu( "布局¦Layout" ) ) {
            if( Gui.MenuItem( "新布局¦New layout", "", NewLayout ) && !NewLayout ) UseLayout( true );
            if( Gui.MenuItem( "原来的布局¦Layout of before", "", !NewLayout ) && NewLayout ) UseLayout( false );
            ImGui.EndMenu();
        }
        if( Now.Modern && Gui.BeginMenu( "工作区¦Workspace" ) ) {
            for( var i = 0; i < Workspace.All.Length; i++ ) if( Gui.MenuItem( Workspace.All[i].Name, "", i == Now.Workspace ) ) UseWorkspace( i );
            ImGui.EndMenu();
        }
        if( Now.Modern && Gui.MenuItem( "弹出窗口用独立窗口¦Separate windows for pickers", "", Now.Separate ) ) {
            Gui.Separate = Now.Separate = !Now.Separate;
            Save();
        }
        if( Gui.MenuItem( "启动时显示启动页¦Show start page on launch", "", Now.ShowStartPage ) ) {
            ShowStartPageOnLaunch = !Now.ShowStartPage;
        }
        ImGui.Separator();
        foreach( var (language, name) in new[] { (Language.Chinese, "中文"), (Language.English, "English"), (Language.Both, "中文 / English") } )
            if( ImGui.MenuItem( name, "", Language == language ) ) Language = language;
        Gui.TextDisabled( "按住 F4 看英文原名¦Hold F4 for the English names" );
    }
}
