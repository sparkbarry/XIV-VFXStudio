using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.FileManager;
using VfxEditor.FileManager.Interfaces;

namespace VfxEditor.App;

/// <summary>Going from one workspace to another, and back to what was worked on before.</summary>
internal sealed unsafe partial class HostUi {
    /// <summary>What each workspace was left with: its camera and moment, and the editor in front.</summary>
    private readonly Dictionary<int, (PreviewWindow.Moment? View, string? Editor)> Left = [];
    private Trail? trail;
    private Trail Trail => trail ??= new( this );

    public int WorkspaceNow => Bench.Current;
    public EffectSelection? Selection => Preview?.Selection;

    public void UseWorkspace( int index ) => UseWorkspace( index, null );

    /// <param name="front">The editor to have in front; otherwise the one last used there.</param>
    internal void UseWorkspace( int index, FileManagerBase? front ) {
        if( front != null ) Left[index] = (Left.GetValueOrDefault( index ).View, front.WindowName);
        Bench.UseWorkspace( index );
    }

    private void LeaveWorkspace( int from, int to ) {
        if( !Gui.Modern || Preview == null ) return;
        Left[from] = (Preview.Now, Gui.ShownEditor?.WindowName);
        if( Left.GetValueOrDefault( to ).View is { } view ) Preview.Return( view );
    }

    /// <summary>Puts away the panels of the other workspaces and opens this one's.</summary>
    private void ApplyModePanels( int mode ) {
        if( Preview == null ) return;
        Preview.IsOpen = true;
        HideAllWorkspacePanels();
        var space = Workspace.At( mode );
        Preview.Space = space;
        EffectInFront = space is EffectWorkspace;
        PapInFront = space is PoseWorkspace;
        Parked = (false, EffectInFront, false, EffectInFront, false);
        space.Open( this );
        // Its editors; the one used last is in front, the others are tabs beside it
        var editors = space.Editors.OfType<FileManagerGroupBase>().ToList();
        foreach( var group in Enumerable.Reverse( editors ) ) FirstManager( group )?.Show();
        var last = Managers().FirstOrDefault( m => m.WindowName == Left.GetValueOrDefault( mode ).Editor && ( editors.Contains( m.Group ) || DocumentOf( m ) != null ) ); // also one of another kind that was opened here
        if( last != null ) last.Show();
        var first = last ?? editors.Select( FirstManager ).FirstOrDefault();
        // A panel that stands for the first editor's file, where there is one
        if( space.RightFront.Length > 0 && ( last == null || last.Group == editors.FirstOrDefault() ) ) Gui.ToFront( space.RightFront );
        else if( first != null ) Gui.ToFront( first.WindowName );
        Preview.ShowTarget( space is not PoseWorkspace );
    }

    internal void ShowOutliner() {
        MakeOutliner().IsOpen = true;
        Gui.ToFront( OutlinerWindow.Title );
    }

    private OutlinerWindow MakeOutliner() => Outliner ??= new( Preview.Selection ) { Instead = Preview.PhysicsPanel, OpenGame = () => OpenGameDialog = true, NewEffect = NewEffect };

    /// <summary>What the pose window needs from the rest of the program.</summary>
    private PoseWindow MakePose() => Pose ??= new( Preview, Hwnd ) {
        ShowEditor = group => {
            if( group == null || FirstManager( group ) is not { } editor ) return;
            editor.Show();
            Gui.ToFront( editor.WindowName );
        },
        CharacterMenu = () => Preview.PickCharacter = true,
        OpenImport = () => OpenImport(),
    };

    internal void ShowPoseStudio() {
        Preview.EnsureIdleCharacter();
        if( Left.GetValueOrDefault( Bench.Current ).View == null ) Preview.FramePerson();
        OpenPose();
        Pose?.EnsureTimelineOpen();
        Gui.ToFront( PoseWindow.Title );
        Gui.ToFront( PoseTimeline.Title );
    }

    // ===== Back and forward =====

    /// <summary>The open file an editor shows; null when it has none.</summary>
    internal object? DocumentOf( FileManagerBase editor ) => ( editor as IFileManager )?.ShownDocument();

    internal bool GoToFile( FileManagerBase editor, object document ) {
        if( !Managers().Contains( editor ) || editor is not IFileManager files || !files.ShowDocument( document ) ) return false;
        editor.Show();
        Gui.ToFront( editor.WindowName );
        return true;
    }

    internal bool GoToNode( AvfxNode node ) {
        if( Preview == null ) return false;
        foreach( var manager in Plugin.AvfxManager?.Managers ?? [] ) foreach( var document in manager.Documents ) {
            if( document.File == null || document.File != node.File ) continue;
            if( !global::VfxEditor.Standalone.Core.EffectBatch.All( document.File ).Contains( node ) ) return false;
            manager.SelectDocument( document );
            Plugin.AvfxManager!.SetLastFocusedManager( manager );
            Preview.Selection.Follow( document.File );
            Preview.Selection.Set( [node] );
            Preview.Selection.Clicks++;
            return true;
        }
        return false;
    }

    private void HandleTrail() {
        if( !Gui.Modern ) return;
        Trail.Update( Bench.Current );
        var io = ImGui.GetIO();
        if( !io.KeyAlt || io.KeyCtrl || io.KeyShift || io.WantTextInput ) return;
        if( ImGui.IsKeyPressed( ImGuiKey.LeftArrow, false ) ) Trail.Back();
        else if( ImGui.IsKeyPressed( ImGuiKey.RightArrow, false ) ) Trail.Forward();
    }

    private void TrailItems() {
        if( Gui.MenuItem( "回到刚才的对象¦Back to the last object", "Alt+←", false, Trail.CanBack ) ) Trail.Back();
        if( Gui.MenuItem( "再往前¦Forward again", "Alt+→", false, Trail.CanForward ) ) Trail.Forward();
    }
}
