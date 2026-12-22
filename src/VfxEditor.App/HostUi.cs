using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;
using global::Dalamud.Interface;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Hexa.NET.ImGui;
using VfxEditor.FileManager;
using VfxEditor.FileManager.Interfaces;
using VfxEditor.Select;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

/// <summary>
/// Host chrome around the upstream editor windows: main menu, "open game file" search, local file dialog,
/// drag-and-drop routing, status bar. The editor windows themselves are upstream's, drawn by Plugin.Draw().
/// </summary>
internal sealed unsafe class HostUi {
    private readonly string GamePath;
    private readonly string GameVersion;
    private readonly nint Hwnd;
    public bool QuitRequested { get; private set; }

    internal bool OpenGameDialog;
    private string GameSearch = "";
    private string GameExtension = "avfx";
    private List<string> GameResults = [];
    private string SelectedGamePath = "";
    private string Message = "";
    private static readonly System.Text.RegularExpressions.Regex Problem = new( "找不到|打不开|没能|不支持|没有|失败|错误|Could not|Not found|Unsupported|failed|error", System.Text.RegularExpressions.RegexOptions.IgnoreCase );
    private DateTime MessageTime;

    private bool FirstRun;
    private readonly PreviewWindow Preview;

    public HostUi( string gamePath, nint hwnd, bool firstRun, PreviewWindow preview, float scale, bool? modern = null ) {
        FirstRun = firstRun;
        Bench = new( scale, modern ) { Switched = OnSwitch, Restored = OpenPanels, Front = title => Gui.ToFront( title ), OnModeChanged = mode => { Start?.Dismiss(); ApplyModePanels( mode ); } };
        Preview = preview;
        global::VfxEditor.Standalone.Editor.Pages.EffectPage = new InspectorWindow( preview.Selection ).Draw;
        global::VfxEditor.Standalone.Editor.PapMotionPanel.Preview = preview.PlayClip;
        global::VfxEditor.Standalone.Editor.PapMotionPanel.PlaySkill = preview.PlaySkill;
        global::VfxEditor.Standalone.Editor.PapMotionPanel.SendToBlender = SendToBlender;
        global::VfxEditor.Standalone.Preview.SkillTimeline.Editing = EditingPap;
        preview.EditMotion = ( pap, clip ) => {
            global::VfxEditor.Standalone.Editor.PapMotionPanel.Want = clip;
            OpenGameFile( pap );
        };
        global::VfxEditor.Standalone.Core.SkillIndex.Start();
        global::VfxEditor.Standalone.Preview.CharacterSetup.Opened = OpenSkeletons;
        global::VfxEditor.Standalone.Preview.PhysicsSway.Opened = () => [.. ( Plugin.PhybManager?.Managers ?? [] ).SelectMany( m => m.Documents ).Where( d => d.File != null )
            .Select( d => (d.AutomationSummary()["source"]?.ToString() ?? "", d.File) )];
        Shared = new SharedSession( this );
        Recent = new RecentFiles();
        Projects = new Projects( Shared.Session, hwnd, Notify, path => { Recent.Record( path, "project" ); Start?.Dismiss(); } );
        try { Blender = new BlenderLink( FromBlender ); }
        catch( Exception e ) { Dalamud.Error( e, "Blender link" ); }
        if( Preview != null ) {
            if( Blender != null ) {
                Preview.SendBlender = SendToBlender;
                Preview.BlenderConnected = () => Blender.Connected;
            }
            Preview.SendGame = SendToGame;
            Preview.StopGame = StopInGame;
            Preview.IsLive = () => LiveGame;
            Preview.SetLive = on => { LiveGame = on; if( on ) SyncedChanges = -1; };
            Preview.GamePlays = () => WhatToPlay()?.Label;
            Preview.Staging = Staging;
            Preview.Material.Open = OpenMaterial;
        }
        Start = new StartPage( this );
        Updates = new UpdateUi( Notify, () => QuitRequested = true );
        Updates.StartAutoCheck();
        Gui.StartPage = Start.DrawEmbedded;
        Gui.OpenLocal = () => OpenLocalFileDialog();
        global::VfxEditor.Standalone.Preview.PreviewSound.Open = path => Plugin.ScdManager?.Documents.FirstOrDefault( d => d.File != null && Names( d, path ) )?.File;
        if( Preview != null ) Preview.ReplaceSound = ReplaceSound;
        ScdQuick.PickAudio = () => NativeDialogs.OpenFile( Hwnd, "音频¦Audio", "*.wav;*.ogg;*.mp3;*.flac;*.m4a" );
        Playback.Say = Notify;
        ScdQuick.Say = ( text, problem ) => { if( Gui.Modern ) Toasts.Show( text, problem ); else Notify( text ); };
        if( preview != null ) (preview.ToggleOutliner, preview.OpenGraph) = (ToggleOutliner, OpenGraph);
        GamePath = gamePath;
        Hwnd = hwnd;
        GameVersion = gamePath == null ? null : GameLocator.GameVersion( gamePath );
        Win32.SetWindowText( hwnd, $"XIV-VFXStudio — {( gamePath == null ? "未找到游戏 / no game install" : $"FFXIV {GameVersion}" )}" );
        if( Gui.Modern ) OnSwitch();
        else Plugin.AvfxManager?.Show();
    }

    private readonly Workbench Bench;
    internal readonly RecentFiles Recent;
    private readonly StartPage Start;
    internal readonly UpdateUi Updates;

    internal bool HasGameInstall => GamePath != null;
    internal string GameVersionText => GameVersion ?? "";
    internal bool BlenderConnected => Blender?.Connected == true;
    internal Language CurrentLanguage => Bench.Language;
    internal void SetLanguage( Language lang ) => Bench.Language = lang;
    internal void ConfirmFirstRunLanguage( Language lang ) => Bench.ConfirmLanguage( lang );
    internal bool ShowStartPageOnLaunch {
        get => Bench.ShowStartPageOnLaunch;
        set => Bench.ShowStartPageOnLaunch = value;
    }

    /// <summary>Configures initial Start Page & first-run language prompt after CLI startup targets are processed.</summary>
    public void ConfigureStartupHub( bool hasStartupTarget, bool forceStartPage, bool forceFirstRun ) {
        if( forceFirstRun ) {
            Start.ShowFirstRunLanguage = true;
            Start.Open();
            return;
        }
        if( forceStartPage ) {
            Start.Open();
            return;
        }
        if( hasStartupTarget ) {
            Start.Dismiss();
            return;
        }
        if( Bench.NeedsLanguageSetup ) {
            Start.ShowFirstRunLanguage = true;
            Start.Open();
        }
        else if( Bench.ShowStartPageOnLaunch ) {
            Start.Open();
        }
    }

    public void ShowStartPage() => Start.Open();
    public void DismissStartPage() => Start.Dismiss();

    internal void OpenRecent( RecentFiles.Entry entry ) {
        try {
            if( entry.Source == "project" ) {
                if( !File.Exists( entry.Path ) ) { Notify( $"找不到文件: {entry.Path}¦File not found: {entry.Path}" ); return; }
                Projects.Open( entry.Path );
                return;
            }
            if( entry.Source == "mod" ) {
                if( !File.Exists( entry.Path ) ) { Notify( $"找不到模组: {entry.Path}¦Mod not found: {entry.Path}" ); return; }
                OpenMod( entry.Path );
                return;
            }
            if( entry.Source == "spec" ) {
                if( !File.Exists( entry.Path ) ) { Notify( $"找不到文件: {entry.Path}¦File not found: {entry.Path}" ); return; }
                OpenSpec( entry.Path );
                return;
            }
            if( entry.Source == "game" ) {
                OpenGameFile( entry.Path );
                return;
            }
            if( !File.Exists( entry.Path ) ) { Notify( $"找不到文件: {entry.Path}¦File not found: {entry.Path}" ); return; }
            OpenLocalFile( entry.Path );
        }
        catch( Exception e ) {
            Notify( $"打开失败: {e.Message}¦Failed to open: {e.Message}" );
        }
    }

    internal bool OpenModDialog() {
        if( NativeDialogs.OpenFile( Hwnd, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is not { } modPath ) return false;
        try { OpenMod( modPath ); return true; }
        catch( Exception e ) { Notify( e.Message ); return false; }
    }

    internal void CreateBlankByExtension( string ext ) {
        var group = Plugin.Groups.OfType<FileManagerGroupBase>().FirstOrDefault( g =>
            g.Extension?.Split( ',', '|', ' ' ).Any( x => x.Trim().TrimStart( '.' ).Equals( ext, StringComparison.OrdinalIgnoreCase ) ) == true );
        CreateBlankFor( group );
    }

    private (bool Outliner, bool Graph) Classic;

    /// <summary>The docked interface has its panels open; the classic one shows its windows where they were.</summary>
    private void OnSwitch() {
        FrameCount = 0;
        if( Preview == null ) return;
        if( !Gui.Modern ) {
            // Only what was open in the classic interface; the graph would cover its editors.
            if( Outliner != null ) Outliner.IsOpen = Classic.Outliner;
            if( Graph != null ) Graph.IsOpen = Classic.Graph;
            if( Timeline != null ) Timeline.IsOpen = false;
            if( Curves != null ) Curves.IsOpen = false;
            return;
        }
        Classic = (Outliner?.IsOpen == true, Graph?.IsOpen == true);
        OpenPanels();
    }

    /// <summary>What the docked interface starts with: opens only the active workspace's dedicated UI.</summary>
    private void OpenPanels() {
        if( Preview == null ) return;
        Preview.IsOpen = true;
        // The node graph no longer opens by itself: Tab or Interface > Node graph opens it
        (Playback.ShowTimeline, Playback.ShowCurves) = (ShowTimeline, ShowCurves);
        var chosen = Preview.Selection;
        Playback.Stopwatches = node => Stopwatches.Draw( node, chosen );
        ApplyModePanels( Bench.Workspace );
    }

    public void UseWorkspace( int index ) => Bench.UseWorkspace( index );

    /// <summary>Hides all workspace-managed windows (documents remain open in memory).</summary>
    private void HideAllWorkspacePanels() {
        foreach( var m in Managers() ) m.IsOpen = false;
        if( Plugin.TextureManager != null ) Plugin.TextureManager.IsOpen = false;
        if( Outliner != null ) Outliner.IsOpen = false;
        if( Pack != null ) Pack.IsOpen = false;
        if( Slot != null ) Slot.IsOpen = false;
        if( Graph != null ) Graph.IsOpen = false;
        if( Timeline != null ) Timeline.IsOpen = false;
        if( Curves != null ) Curves.IsOpen = false;
        if( Presets != null ) Presets.IsOpen = false;
        if( Pose != null ) { Pose.IsOpen = false; Pose.CloseTimeline(); }
        if( Arrange != null ) Arrange.IsOpen = false;
        if( Lights != null ) Lights.IsOpen = false;
        if( Exports != null ) Exports.IsOpen = false;
        if( Replacing != null ) Replacing.IsOpen = false;
        if( Swapping != null ) Swapping.IsOpen = false;
    }

    /// <summary>Activates each workspace's distinct set of UI panels & editors while hiding unrelated ones.</summary>
    private void ApplyModePanels( int mode ) {
        if( Preview == null ) return;
        Preview.IsOpen = true;
        HideAllWorkspacePanels();
        EffectInFront = mode == 0;
        PapInFront = mode == 1;
        switch( mode ) {
            case 0: // 特效 VFX: Left=Outliner, Center=Preview, Right=AVFX+TEX, Bottom(full)=Timeline+Presets
                ( Outliner ??= new( Preview.Selection ) { Instead = Preview.PhysicsPanel, OpenGame = () => OpenGameDialog = true, NewEffect = NewEffect } ).IsOpen = true;
                ShowPresets( true );
                ShowTimeline( true );
                Parked = (false, true, false, true, false);
                Plugin.TextureManager?.Show();
                Plugin.AvfxManager?.Show();
                if( Gui.Modern ) {
                    Gui.ToFront( OutlinerWindow.Title );
                    Gui.ToFront( TimelineWindow.Title );
                }
                if( FirstManager( Plugin.AvfxManager ) is { } avfx ) Gui.ToFront( avfx.WindowName );
                break;
            case 1: // 动作与骨骼: Left=PoseWindow, CenterTop=Preview, CenterBottom=PoseTimeline, Right=PAP+SKLB+PHYB
                Preview.EnsureIdleCharacter();
                OpenPose();
                Pose?.EnsureTimelineOpen();
                if( Gui.Modern ) {
                    Gui.ToFront( PoseWindow.Title );
                    Gui.ToFront( PoseTimeline.Title );
                }
                Plugin.SklbManager?.Show();
                Plugin.PhybManager?.Show();
                Plugin.PapManager?.Show();
                if( FirstManager( Plugin.PapManager ) is { } pap ) Gui.ToFront( pap.WindowName );
                break;
            case 2: // 材质与着色器: Widescreen Center=3D LookDev/Equipment Preview, Right=MTRL+SHPK+MDL+TEX (no left/bottom dock)
                Plugin.TextureManager?.Show();
                Plugin.MdlManager?.Show();
                Plugin.ShpkManager?.Show();
                Plugin.MtrlManager?.Show();
                if( FirstManager( Plugin.MtrlManager ) is { } mtrl ) Gui.ToFront( mtrl.WindowName );
                break;
            case 3: // 技能与模组: Center(wide)=Preview, Bottom(full)=Arrange, Right=TMB+SCD+ULD+Replace+Export (no left dock)
                OpenArrange();
                if( GamePath != null ) { OpenReplace(); OpenSwap(); }
                OpenExport();
                Plugin.UldManager?.Show();
                Plugin.ScdManager?.Show();
                Plugin.TmbManager?.Show();
                if( Gui.Modern ) Gui.ToFront( ArrangeWindow.Title );
                if( FirstManager( Plugin.TmbManager ) is { } tmb ) Gui.ToFront( tmb.WindowName );
                break;
            case 4: // 打包与 SlotFX: Center=the mod pack (the preview is the tab behind it), Right=SlotFX
                OpenPack();
                Gui.ToFront( PackWindow.Title );
                Gui.ToFront( SlotFxWindow.Title );
                break;
        }
    }

    private bool EffectInFront = true;
    private (bool Graph, bool Timeline, bool Curves, bool Presets, bool Arrange) Parked;

    /// <summary>
    /// The effect's own panels (node graph, timeline, curves, presets) are there only while the effect editor is in front:
    /// with the skeleton, physics or sound editors they are put away, and come back as they were with the effect.
    /// </summary>
    private bool PapInFront;

    private void FollowEditor() {
        if( !Gui.Modern || Preview == null || Gui.ShownEditor is not { } shown ) return;
        if( Bench.Workspace == 4 ) return; // packing: a file opened from there is only a tab beside it
        // An animation in front: the pose studio opens as a tab beside the outliner
        var pap = shown.Group == ( object? )Plugin.PapManager;
        if( pap && !PapInFront ) {
            if( Pose?.IsOpen != true ) Gui.Redock.Add( PoseWindow.Title );
            OpenPose();
        }
        PapInFront = pap;
        var effect = shown.Group == ( object? )Plugin.AvfxManager;
        if( effect == EffectInFront ) return;
        EffectInFront = effect;
        if( !effect ) {
            Parked = (Graph?.IsOpen == true, Timeline?.IsOpen == true, Curves?.IsOpen == true, Presets?.IsOpen == true, Arrange?.IsOpen == true);
            if( Graph != null ) Graph.IsOpen = false;
            if( Timeline != null ) Timeline.IsOpen = false;
            if( Curves != null ) Curves.IsOpen = false;
            if( Presets != null ) Presets.IsOpen = false;
            // The skill's arrangement belongs with the skill timeline and animation editors too (moving a bar there opens the TMB editor)
            var skill = shown.Group == ( object? )Plugin.TmbManager || pap;
            if( Arrange != null && !skill ) Arrange.IsOpen = false;
        }
        else {
            if( Graph != null ) Graph.IsOpen = Parked.Graph;
            if( Timeline != null ) Timeline.IsOpen = Parked.Timeline;
            if( Curves != null ) Curves.IsOpen = Parked.Curves;
            if( Presets != null ) Presets.IsOpen = Parked.Presets;
            if( Arrange != null ) Arrange.IsOpen = Parked.Arrange;
        }
    }

    public static IEnumerable<FileManagerBase> Managers() => Plugin.Groups.OfType<FileManagerGroupBase>()
        .SelectMany( g => g.GetType().GetField( "Managers", BindingFlags.Public | BindingFlags.Instance )?.GetValue( g ) is System.Collections.IList managers ? managers.OfType<FileManagerBase>() : [] );

    private int FrameCount;

    /// <summary>
    /// Upstream sizes its windows for an in-game overlay (800 px wide). In a dedicated window, editor windows
    /// open filling the work area instead; positions the user changes are kept in imgui.ini afterwards.
    /// </summary>
    private void ApplyDefaultLayout( ImGuiCond condition ) {
        var viewport = ImGui.GetMainViewport();
        var margin = 8 * ImGuiHelpers.GlobalScale;
        var position = viewport.WorkPos + new Vector2( margin, margin );
        var full = viewport.WorkSize - new Vector2( margin * 2, margin * 2 + ImGui.GetFrameHeight() );
        // Editors on the left, live preview on the right.
        var size = new Vector2( MathF.Floor( full.X * 0.58f ), full.Y );
        if( condition == ImGuiCond.Always && Preview != null ) {
            ImGui.SetWindowPos( Gui.Window( PreviewWindow.Title ), position + new Vector2( size.X + margin, 0 ) );
            ImGui.SetWindowSize( Gui.Window( PreviewWindow.Title ), new Vector2( full.X - size.X - margin, full.Y ) );
        }
        foreach( var manager in Managers() ) {
            manager.Position = position;
            manager.PositionCondition = condition;
            manager.Size = size;
            manager.SizeCondition = condition;
        }
    }

    /// <summary>Opens the AVFX editor's "loaded VFX" picker (game items, actions, Penumbra, local files).</summary>
    public void ShowSourcePicker() => FirstManager( Plugin.AvfxManager )?.ShowSource();

    public void Draw() {
        DrawMenuBar();
        Bench.Begin( ImGui.GetFrameHeight() );
        // The viewport work area excludes the menu bar only from the second frame on.
        // On first run the size is forced once (upstream already sized the window on frame 1), then left to the user.
        FrameCount++;
        if( !Gui.Modern && FrameCount == 2 ) ApplyDefaultLayout( FirstRun ? ImGuiCond.Always : ImGuiCond.FirstUseEver );
        if( !Gui.Modern && FrameCount == 3 ) {
            ApplyDefaultLayout( ImGuiCond.FirstUseEver );
            FirstRun = false;
        }
        Playback.TimelineBelow = Gui.Modern && ( Timeline?.IsOpen == true || Pose?.TimelineOpen == true );
        FrameProfile.Time( "Editors (right)", Plugin.Draw );
        if( Preview != null ) {
            Safely.Draw( "Preview", () => {
                FrameProfile.Time( "  preview: simulate", () => Preview.Update( ImGui.GetIO().DeltaTime ) );
                FrameProfile.Time( "  preview: draw", Preview.Draw );
            } );
        }
        foreach( var (name, draw) in new (string, Action?)[] { ("Mods", Mods == null ? null : Mods.Draw), ("ModelSwap", Swapping == null ? null : Swapping.Draw), ("Export", Exports == null ? null : Exports.Draw), ("Pack", Pack == null ? null : Pack.Draw), ("SlotFx", Slot == null ? null : Slot.Draw), ("Replace", Replacing == null ? null : Replacing.Draw), ("Templates", Templates == null ? null : Templates.Draw), ("Motions", Motions == null ? null : Motions.Draw), ("Texture", Textures == null ? null : Textures.Draw),
            ("Lights", Lights == null ? null : Lights.Draw), ("Pose", Pose == null ? null : Pose.Draw), ("Arrange", Arrange == null ? null : Arrange.Draw), ("Library", Library == null ? null : Library.Draw), ("Character", Character == null ? null : Character.Draw), ("Materials", Materials == null ? null : Materials.Draw), ("Outliner", Outliner == null ? null : Outliner.Draw), ("Graph", Graph == null ? null : Graph.Draw),
            ("Timeline", Timeline == null ? null : Timeline.Draw), ("Curves", Curves == null ? null : Curves.Draw), ("Presets", Presets == null ? null : Presets.Draw) } ) if( draw != null ) Safely.Draw( name, draw );
        WatchSpec();
        Blender?.Work();
        SyncGame();
        Projects.Draw();
        ShortcutWindow.Draw();
        FollowSelection();
        FollowEditor();
        HandleGlobalUndo();
        DrawDropTextureDialog();
        DrawOpenGameDialog();
        Start.DrawOverlay( ImGui.GetFrameHeight() );
        Updates.DrawModal();
        DrawStatusBar();
        if( Gui.Modern ) Toasts.Draw( ImGui.GetFrameHeight() );
    }

    private AvfxFormat.AvfxNode Shown;
    private int ShownClicks;

    /// <summary>
    /// The effect editor beside the preview comes forward and shows what was selected in the outliner, preview, timeline or
    /// node graph, on its Properties page or on the old ones, whichever is chosen there.
    /// </summary>
    private void FollowSelection() {
        if( !Gui.Modern || Preview?.Selection is not { } selection || selection.Active == Shown && selection.Clicks == ShownClicks ) return;
        (Shown, ShownClicks) = (selection.Active, selection.Clicks);
        if( Shown == null ) return;
        selection.File?.SelectItem( Shown );
        if( FirstManager( Plugin.AvfxManager ) is { IsOpen: true } pages ) { Gui.Raise( pages.WindowName ); return; }
        // The effect editor comes forward when another editor's tab was in front of it
        if( Gui.ShownEditor != null && Gui.ShownEditor != ( object? )FirstManager( Plugin.AvfxManager ) && FirstManager( Plugin.AvfxManager ) is { } effects ) Gui.ToFront( effects.WindowName );
    }

    private ModWindow Mods;
    private ExportWindow Exports;
    private PackWindow Pack;
    private bool SavingOption;
    private Vector2 OptionCorner;
    private SlotFxWindow Slot;

    /// <summary>The mod pack and the SlotFX panel.</summary>
    public (PackWindow Pack, SlotFxWindow Slot) OpenPack() {
        PackParts().IsOpen = Slot.IsOpen = true;
        return (Pack, Slot);
    }

    private PackWindow PackParts() {
        List<(string, string, byte[])> Edited() => ( Exports ??= new( Hwnd ) ).Edited();
        Pack ??= new( Hwnd, Edited, ( file, gamePath ) => { OpenModFile( file, gamePath, true ); Gui.ToFront( PreviewWindow.Title ); }, () => UseWorkspace( 0 ), () => Gui.ToFront( SlotFxWindow.Title ) );
        Slot ??= new( Hwnd, OpenEffects, FindForPack, OpenPlain, Edited, path => Pack.AddProduct( path ) );
        return Pack;
    }

    private static List<(string Name, string Source, byte[] Data)> OpenEffects() => [.. ( Plugin.AvfxManager?.Managers ?? [] ).SelectMany( m => m.Documents ).Where( d => d.File != null )
        .Select( d => (Source: d.AutomationSummary()["source"]?.ToString() ?? "", d.File) ).Select( d => (d.Source.Length > 0 ? Path.GetFileName( d.Source ) : Gui.T( "新特效.avfx¦new.avfx" ), d.Source, d.File.ToBytes()) )];

    /// <summary>A texture an effect uses that is not the game's: replaced in the editors, in the pack, or in the open mod.</summary>
    private byte[] FindForPack( string gamePath ) {
        if( Exports?.Edited().FirstOrDefault( e => e.Target.Equals( gamePath, StringComparison.OrdinalIgnoreCase ) ) is { Data: { } data } ) return data;
        if( Pack?.Pack.Options.SelectMany( o => o.Option.Files ).FirstOrDefault( f => f.GamePath == gamePath ) is { } packed ) return ModPack.Read( packed.Stored );
        return ( EffectMod.Resolve( gamePath ) ?? GameOverlay.Resolve( gamePath ) ) is { } local && File.Exists( local ) ? File.ReadAllBytes( local ) : null;
    }

    /// <summary>A local effect with nothing it replaces, or one of the game's when there is no local file.</summary>
    private void OpenPlain( string file, string gamePath ) {
        Gui.ToFront( PreviewWindow.Title );
        if( file.Length == 0 ) OpenGameFile( gamePath, newTab: true );
        else OpenInEditor( file, new SelectResult( SelectResultType.Local, Path.GetFileName( file ), $"[SlotFX] {Path.GetFileName( file )}", file ), true, quiet: true );
    }
    // ===== Projects =====

    public JsonNode GraphLayout( FileManagerFile file ) => file is AvfxFormat.AvfxFile effect ? Graph?.Save( effect ) : null;
    public void SetGraphLayout( FileManagerFile file, JsonNode layout ) {
        if( file is AvfxFormat.AvfxFile effect ) ( Graph ??= new( Preview.Selection ) ).Load( effect, layout );
    }

    public JsonObject View {
        get => new() { ["preview"] = Preview?.View, ["graph"] = Graph?.IsOpen == true, ["outliner"] = Outliner?.IsOpen == true, ["description"] = string.Join( ";", Specs.Keys ) };
        set {
            if( value["preview"] is JsonObject preview && Preview != null ) Preview.View = preview;
            if( value["outliner"]?.GetValue<bool>() == true && Outliner?.IsOpen != true ) ToggleOutliner();
            Specs.Clear();
            foreach( var spec in ( value["description"]?.ToString() ?? "" ).Split( ';' ).Where( File.Exists ) ) Specs[spec] = (File.GetLastWriteTimeUtc( spec ), "");
        }
    }

    public Projects Projects { get; private set; }

    private SkillReplaceWindow Replacing;
    private ModelSwapWindow? Swapping;
    private TemplatesWindow? Templates;
    private MotionWindow Motions;
    private TexViewer? Textures;

    /// <summary>A .tex / .atex shown by itself (game path or file).</summary>
    public void OpenTexture( string path, string? displayPath = null ) {
        ( Textures ??= new( Hwnd ) ).Open( path, displayPath );
        if( Gui.Modern ) Gui.ToFront( TexViewer.Title );
    }

    public static bool IsTexture( string path ) => path.EndsWith( ".tex", StringComparison.OrdinalIgnoreCase ) || path.EndsWith( ".atex", StringComparison.OrdinalIgnoreCase );
    private LightWindow Lights;
    private PoseWindow Pose;
    private ArrangeWindow Arrange;
    private PenumbraWindow Library;

    public void OpenLibrary() => ( Library ??= new( Hwnd, OpenMod, () => ( Exports ??= new( Hwnd ) ).Changed(), OpenModFile ) ).Open();

    /// <summary>A file dropped on a row of the mod browser replaces that file in the mod.</summary>
    public bool DropOnLibrary( string path ) => Library?.TakeDrop( path ) == true || Swapping?.TakeDrop( path ) == true || Slot?.TakeDrop( path ) == true || Pack?.TakeDrop( path ) == true;

    private GameCharacterWindow Character;
    public void OpenCharacter() => ( Character ??= new( path => OpenGameFile( path ), OpenModFile ) ).Open();

    public void OpenArrange( bool toggle = false ) {
        Arrange ??= new( Preview ) {
            OpenFile = path => OpenGameFile( path, newTab: true ),
            EditMotion = ( pap, clip ) => Preview.EditMotion( pap, clip ),
            OpenPose = () => OpenPose(),
            OpenTmb = () => { if( Preview.PlayingSkillPath.Length > 0 ) OpenGameFile( Preview.PlayingSkillPath, newTab: true ); },
            Move = MoveSkillEntry,
        };
        Arrange.IsOpen = !toggle || !Arrange.IsOpen;
        if( Arrange.IsOpen ) Gui.ToFront( ArrangeWindow.Title );
    }

    public void OpenPose( string? file, string? bone = null, bool timeline = false, bool curves = false, string? card = null ) {
        OpenPose();
        Pose.ShowCard = card;
        Pose.Pending = file;
        if( bone != null ) Pose.Choose( bone, false );
        if( timeline ) Pose.ShowTimeline( curves );
    }

    public void PoseFrame( int frame ) { if( Pose != null ) Pose.PendingFrame = frame; }

    public void OpenPose( bool toggle = false ) {
        Pose ??= new( Preview, Hwnd );
        var wasOpen = Pose.IsOpen;
        Pose.IsOpen = !toggle || !Pose.IsOpen;
        Pose.Front = 4;
        if( Pose.IsOpen ) {
            Preview?.EnsureIdleCharacter();
            if( !wasOpen ) Pose.EnsureTimelineOpen();
            if( Gui.Modern ) {
                Gui.ToFront( PoseWindow.Title );
                if( !wasOpen ) Gui.ToFront( PoseTimeline.Title );
            }
        }
    }
    private TextureLibraryWindow Materials;

    public void OpenMaterials() => ( Materials ??= new( Hwnd, Plugin.DirectXManager.Device, Preview.Selection ) ).IsOpen = true;

    private OutlinerWindow Outliner;
    private NodeGraphWindow Graph;
    private TimelineWindow Timeline;
    private CurvesWindow Curves;
    private UsageMeter? Usage;
    private PresetsWindow? Presets;

    private void ShowPresets( bool open ) {
        ( Presets ??= new( Preview.Selection ) ).IsOpen = open;
        if( open ) Gui.ToFront( PresetsWindow.Title );
    }

    private void ShowTimeline( bool open ) {
        ( Timeline ??= new( Preview.Selection ) { Transform = Preview.Tools.Begin, OpenGame = () => OpenGameDialog = true, NewEffect = NewEffect } ).IsOpen = open;
        if( open ) Gui.ToFront( TimelineWindow.Title );
    }

    public void OpenCurves() => ShowCurves( true );

    /// <summary>The curves are the timeline panel's graph view.</summary>
    private void ShowCurves( bool open ) {
        if( !open ) return;
        ShowTimeline( true );
        Timeline.ShowGraphView();
    }


    /// <param name="model">Shown to place lights by.</param>
    public void OpenLights( string model = null, bool toggle = false ) {
        Lights ??= new( Hwnd, Preview );
        Lights.IsOpen = !toggle || !Lights.IsOpen;
        Lights.Front = 4;
        if( model != null ) Lights.Load( model );
    }

    public void OpenGraph() => ( Graph ??= new( Preview.Selection ) ).IsOpen = true;

    /// <summary>An effect with nothing in it but its scheduler.</summary>
    internal void NewEffect() {
        OpenLocalFile( Path.Combine( Plugin.RootLocation, "Files", "default_vfx.avfx" ) );
    }

    private FileManagerBase? CurrentEditor() =>
        Gui.ShownEditor as FileManagerBase ?? FirstManager( Plugin.AvfxManager );

    private CommandManager? CurrentCommands() =>
        CurrentEditor()?.ActiveCommands ?? Preview?.Selection.File?.Command;

    private void CreateBlankFor( FileManagerGroupBase? group ) {
        if( group == null ) return;
        if( FirstManager( group ) is { } mgr ) {
            mgr.Show();
            mgr.AddBlankDocument();
            if( Gui.Modern ) Gui.ToFront( mgr.WindowName );
        }
    }

    /// <summary>Lets the user point at their install (official launcher, Steam…) when it was not found by itself; used from the next start.</summary>
    private void ChooseGameFolder() {
        if( NativeDialogs.OpenFile( Hwnd, "FF14 游戏程序 (ffxiv_dx11.exe / ffxivgame.ver)¦FFXIV game (ffxiv_dx11.exe / ffxivgame.ver)", "ffxiv_dx11.exe;ffxivgame.ver;ffxivboot.exe;*.exe;*.ver" ) is not { } picked ) return;
        if( GameLocator.RootOf( picked ) is not { } root ) {
            Notify( "这不是 FF14 的安装目录：选游戏目录 game 文件夹里的 ffxiv_dx11.exe 或 ffxivgame.ver¦That is not an FFXIV install: pick ffxiv_dx11.exe or ffxivgame.ver in its game folder" );
            return;
        }
        try {
            GameLocator.Remember( Program.ConfigDir, root );
            Notify( string.Equals( root, GamePath, StringComparison.OrdinalIgnoreCase )
                ? $"游戏目录没变：{root}¦Game folder unchanged: {root}"
                : $"游戏目录已设为 {root}，重新启动程序后生效¦Game folder set to {root}; restart the program to use it" );
        }
        catch( Exception e ) { Notify( $"没能保存游戏目录：{e.Message}¦Could not save the game folder: {e.Message}" ); }
    }

    /// <summary>A zip for a bug report: what the program knows about itself, the system and what is open, and the log.</summary>
    private void ExportProblemReport() {
        if( NativeDialogs.SaveFile( Hwnd, "问题报告¦Problem report", "zip", ProblemReport.SuggestedName() ) is not { } output ) return;
        try {
            var extra = new List<(string, string)> {
                ("显卡 / Graphics", Program.GpuName),
                ("游戏 / Game", GamePath == null ? "未找到 / not found" : $"{GamePath} (FFXIV {GameVersion})"),
                ("界面 / Interface", $"{( Gui.Modern ? "停靠 / docked" : "经典 / classic" )}, {Gui.T( Workbench.Workspaces[Math.Clamp( Bench.Workspace, 0, Workbench.Workspaces.Length - 1 )].Name )}, {Bench.Language}"),
                ("Blender", BlenderConnected ? "已连接 / connected" : "未连接 / not connected"),
                ("模组 / Mod", global::VfxEditor.Standalone.Core.EffectMod.Current?.Source ?? "-"),
                ("角色文件 / Character file", GameOverlay.Source is { Length: > 0 } mcdf ? mcdf : "-"),
            };
            var open = Managers().OfType<global::VfxEditor.FileManager.Interfaces.IFileManager>()
                .SelectMany( m => m.GetDocuments().Select( d => (Kind: ( ( FileManagerBase )m ).Extension, Source: d.GetExportSource()) ) )
                .Where( x => !string.IsNullOrEmpty( x.Source ) ).ToList();
            extra.Add( ("打开的文件 / Open files", open.Count.ToString()) );
            foreach( var (kind, source) in open ) extra.Add( ($"  .{kind}", source) );
            var count = ProblemReport.Write( output, Program.ConfigDir, "XIV-VFXStudio", extra );
            Notify( $"问题报告已保存（{count} 个文件）：{output}¦Problem report saved ({count} files): {output}" );
            try { System.Diagnostics.Process.Start( "explorer.exe", $"/select,\"{output}\"" ); } catch { }
        }
        catch( Exception e ) {
            Notify( $"没能保存问题报告：{e.Message}¦Could not save the problem report: {e.Message}" );
        }
    }

    private void HandleGlobalUndo() {
        var io = ImGui.GetIO();
        if( io.WantTextInput ) return;
        var frame = ImGui.GetFrameCount();
        if( Playback.LastUndoFrame == frame ) return;
        if( io.KeyCtrl && !io.KeyShift && !io.KeyAlt && ImGui.IsKeyPressed( ImGuiKey.Z ) ) {
            Playback.LastUndoFrame = frame;
            if( CurrentCommands()?.TryUndo() == true ) Notify( "已撤销¦Undid" );
        }
        else if( io.KeyCtrl && !io.KeyAlt && ( ImGui.IsKeyPressed( ImGuiKey.Y ) || ( io.KeyShift && ImGui.IsKeyPressed( ImGuiKey.Z ) ) ) ) {
            Playback.LastUndoFrame = frame;
            if( CurrentCommands()?.TryRedo() == true ) Notify( "已重做¦Redid" );
        }
    }

    public void ToggleOutliner() {
        Outliner ??= new( Preview.Selection ) { Instead = Preview.PhysicsPanel };
        Outliner.IsOpen = !Outliner.IsOpen;
    }
    public readonly SharedSession Shared;
    private EditorSession Session => Shared.Session;

    /// <summary>Edits made from outside show in a paused preview too.</summary>
    public void Touch() => Preview?.Selection.Touch();

    public void OpenMotions( string path = "" ) => ( Motions ??= new( Hwnd, Session ) ).Open( path );

    // ===== Effects described by Blender =====

    private readonly Dictionary<string, (DateTime Time, string Document)> Specs = new( StringComparer.OrdinalIgnoreCase );
    private double SpecChecked;

    /// <summary>Builds the effect and keeps following the file: every export from Blender shows at once.</summary>
    public void OpenSpec( string path ) {
        var before = Specs.GetValueOrDefault( path ).Document ?? "";
        Specs[path] = (File.GetLastWriteTimeUtc( path ), before);
        var result = Session.ImportSpec( path );
        if( result["ok"]!.GetValue<bool>() ) {
            // The new version takes the place of the one before.
            if( before.Length > 0 ) Session.Close( before );
            Specs[path] = (Specs[path].Time, result["data"]!["document"]!["id"]!.ToString());
            Recent.Record( path, "spec" );
            Start.Dismiss();
        }
        else Notify( result["error"]!["message"]!.ToString() );
    }

    public void OpenTemplates( string id = "" ) {
        ( Templates ??= new( this ) ).Open( id );
        Start.Dismiss();
    }

    /// <summary>Makes an effect from a template; it takes the place of <paramref name="before"/>, if that is given and still open.</summary>
    internal JsonObject MakeTemplate( string id, EffectTemplates.Options options, string? before ) {
        UseWorkspace( 0 );
        var result = Session.MakeTemplate( id, options );
        if( result["ok"]!.GetValue<bool>() && before != null && Session.OpenDocuments.Any( d => d.Id == before ) ) Session.Close( before );
        return result;
    }

    /// <summary>The link with the Blender add-on; null when it could not start.</summary>
    public BlenderLink? Blender { get; private set; }

    /// <summary>What was sent to Blender, by the id Blender sends back with its export.</summary>
    private readonly Dictionary<string, (object Document, string Kind, string Source, string? Clip)> Sent = [];
    private int SentCount;

    private static string Safe( string text ) {
        var name = System.Text.RegularExpressions.Regex.Replace( text.ToLowerInvariant(), "[^a-z0-9_]+", "_" ).Trim( '_' );
        return name.Length == 0 ? "file" : name;
    }

    /// <summary>
    /// Sends what is being edited to Blender: in the animation editor its animation (with the character), in the skeleton
    /// editor its skeleton, otherwise the effect (the selected emitters and particles with what they create, or all of it).
    /// What Blender exports comes back by itself.
    /// </summary>
    public void SendToBlender() {
        if( Blender == null ) return;
        try {
            var shown = Gui.ShownEditor;
            if( shown != null && shown.Group == ( object? )Plugin.PapManager ) SendFile( shown, "animation" );
            else if( shown != null && shown.Group == ( object? )Plugin.SklbManager ) SendFile( shown, "skeleton" );
            else if( shown != null && shown.Group == ( object? )Plugin.MdlManager ) SendFile( shown, "model" );
            else SendEffect();
        }
        catch( Exception e ) {
            Dalamud.Error( e, "Send to Blender" );
            Notify( e.Message );
        }
    }

    private void SendEffect() {
        if( Preview?.Selection is not { File: { } file } selection ) { Notify( "先打开一个特效 / open an effect first" ); return; }
        var id = Session.IdOf( file ) ?? throw new ArgumentException( "这个特效还没有在编辑器里打开 / the effect is not open" );
        var chosen = selection.Nodes.Where( n => n is AvfxFormat.AvfxEmitter or AvfxFormat.AvfxParticle ).ToHashSet();
        Func<global::VfxEditor.Standalone.Preview.ParticleState, bool>? keep = chosen.Count == 0 ? null : p => {
            if( chosen.Contains( p.Node ) ) return true;
            for( var e = p.Owner; e != null; e = e.Link?.Parent ) if( chosen.Contains( e.Node ) ) return true;
            return false;
        };
        var name = Safe( Path.GetFileNameWithoutExtension( Session.OpenDocuments.FirstOrDefault( d => d.Id == id )?.SourcePath ?? "effect" ) ) + ( keep != null ? "_part" : "" );
        var output = Path.Combine( StudioPaths.BridgeTempDir, name, name + ".json" );
        var result = Session.ExportSpec( id, output, 300, true, keep );
        if( result["ok"]?.GetValue<bool>() != true ) throw new ArgumentException( result["error"]?["message"]?.ToString() ?? "导出失败 / failed" );
        var link = $"effect{++SentCount}";
        Sent[link] = (file, "effect", output, null);
        Notify( keep == null ? "正在发送整个特效到 Blender…" : $"正在发送选中的 {chosen.Count} 项到 Blender…" );
        Blender!.Send( "effect", output, link, name, Notify );
    }

    /// <summary>An animation or skeleton: its current contents go to Blender as glTF, with the character for an animation.</summary>
    private void SendFile( FileManager.FileManagerBase shown, string kind ) {
        object document = ( ( dynamic )shown ).ActiveDocument ?? throw new ArgumentException( "先打开一个文件 / open a file first" );
        FileManagerFile file = ( ( dynamic )document ).File ?? throw new ArgumentException( "先打开一个文件 / open a file first" );
        var source = ( ( JsonObject )( ( dynamic )document ).AutomationSummary() )["source"]?.ToString() ?? "";
        // Where it is in the game, which tells the race (and so the character and skeleton) of an animation.
        var gamePath = File.Exists( source ) ? SkillReplace.GamePathOf( source ) ?? Path.GetFileName( source ) : source;
        if( string.IsNullOrWhiteSpace( gamePath ) ) gamePath = kind switch { "animation" => "animation.pap", "model" => "model.mdl", _ => "skeleton.sklb" };
        var link = $"{kind}{++SentCount}";
        var folder = Path.Combine( StudioPaths.BridgeTempDir, link );
        var copy = Path.Combine( folder, gamePath.Replace( '/', Path.DirectorySeparatorChar ) );
        Directory.CreateDirectory( Path.GetDirectoryName( copy )! );
        File.WriteAllBytes( copy, file.ToBytes() );
        var glb = Path.Combine( folder, Safe( Path.GetFileNameWithoutExtension( gamePath ) ) + ".glb" );
        string? clip = null;
        JsonObject result;
        if( kind == "animation" ) {
            // The animation chosen in the editor; the first body animation otherwise.
            if( ( ( dynamic )file ).AnimationsDropdown.Chosen is object chosen ) {
                var index = ( ( System.Collections.IList )( ( dynamic )file ).Animations ).IndexOf( chosen );
                if( Session.Animations( copy )["data"]?["clips"] is JsonArray clips && index >= 0 && index < clips.Count ) clip = clips[index]?["name"]?.ToString();
            }
            result = Session.ExportAnimation( copy, clip, glb, true );
            clip = result["data"]?["clip"]?.ToString() ?? clip;
        }
        else if( kind == "model" ) {
            var (meshes, skinned) = global::VfxEditor.Standalone.Core.ModelGltf.Export( file.ToBytes(), gamePath, glb );
            result = new JsonObject { ["ok"] = true, ["data"] = new JsonObject { ["meshes"] = meshes, ["skinned"] = skinned } };
        }
        else result = Session.ExportSkeleton( copy, glb, true );
        if( result["ok"]?.GetValue<bool>() != true ) throw new ArgumentException( result["error"]?["message"]?.ToString() ?? "导出失败 / failed" );
        Sent[link] = (document, kind, copy, clip);
        Notify( kind switch { "animation" => $"正在发送动作 {clip} 到 Blender…", "model" => "正在发送模型到 Blender…（可以移动、雕刻顶点和改 UV；新增的顶点不会写回）", _ => "正在发送骨骼到 Blender…" } );
        Blender!.Send( kind, glb, link, kind == "animation" ? $"{Path.GetFileNameWithoutExtension( gamePath )} {clip}" : Path.GetFileNameWithoutExtension( gamePath ), Notify );
    }

    // ===== The running game (the VFX Studio plugin) =====

    /// <summary>Keeps the game up to date: changed files go over shortly after each edit, and what was played plays again.</summary>
    public bool LiveGame;
    /// <summary>Where effects play in the game, and whether they loop.</summary>
    private readonly GameStagingMenu Staging = new();
    private string? LiveProblem; // what live sync said last: said once, not after every edit
    private int SyncedChanges = -1, SeenChanges = -1;
    private DateTime ChangesSeenAt;
    private Task? GameWork;
    private DateTime GameQuietUntil;
    /// <summary>Live sync said the game is not there; it says so once until the game answers again.</summary>
    private bool GameFailed;

    /// <summary>
    /// What to play in the game for what is being edited: the skill playing in the preview, the animation in the animation editor,
    /// otherwise the effect itself, where the staging menu puts it. Null when there is nothing.
    /// </summary>
    public (string Kind, string Target, string Label)? WhatToPlay() {
        if( Preview?.PlayingSkill != null && Preview.PlayingSkillPath.EndsWith( ".tmb", StringComparison.OrdinalIgnoreCase ) )
            return ("timeline", Preview.PlayingSkillPath, $"技能 {Path.GetFileNameWithoutExtension( Preview.PlayingSkillPath )}");
        var shown = Gui.ShownEditor;
        if( shown != null && shown.Group == ( object? )Plugin.PapManager && ( ( dynamic )shown ).ActiveDocument is object pap
            && ( ( JsonObject )( ( dynamic )pap ).AutomationSummary() ) is var summary && GamePathOf( summary ) is { } animation )
            return ("timeline", animation, $"动作 {Path.GetFileNameWithoutExtension( animation )}");
        if( Preview?.Selection.File is { } effect && Plugin.AvfxManager?.Managers.SelectMany( m => m.Documents ).FirstOrDefault( d => d.File == effect ) is { } doc
            && GamePathOf( doc.AutomationSummary() ) is { } path )
            return ("effect", path, $"特效 {Path.GetFileName( path )}");
        return null;
    }

    /// <summary>Where a document goes in the game: what it replaces, else where it came from.</summary>
    private static string? GamePathOf( JsonObject summary ) {
        if( summary["replace"]?.ToString() is { Length: > 0 } replace ) return replace;
        var source = summary["source"]?.ToString() ?? "";
        return File.Exists( source ) ? SkillReplace.GamePathOf( source ) : source.Length > 0 ? source : null;
    }

    /// <summary>Every changed file into the running game as a temporary mod, in place of what was sent before, and then plays what is being edited.</summary>
    public void SendToGame() => SendToGame( true, false );

    private void SendToGame( bool play, bool quiet ) {
        if( GameWork is { IsCompleted: false } ) return;
        // Whatever happens below, these edits have had their turn: live sync waits for the next one.
        SyncedChanges = VfxEditor.CommandManager.AllChanges;
        List<ModExport.Item> files = [];
        try {
            var changed = ( Exports ??= new( Hwnd ) ).Changed();
            if( changed.Count > 0 ) {
                var (collected, issues) = ModExport.Collect( changed.Select( c => new ModExport.Item( c.Target, c.Data ) ) );
                if( issues.FirstOrDefault( i => i.Error ) is { } error ) { Notify( $"有错误，没有发送到游戏：{error.Message}" ); return; }
                files = collected;
            }
        }
        catch( Exception e ) { Notify( e.Message ); return; }
        var what = play ? WhatToPlay() : null;
        if( files.Count == 0 && what == null ) { if( !quiet ) Notify( "还没有改过的文件 / nothing has changed yet" ); return; }
        // Live sync keeps the effect where it is: the character may have walked off to look at it, or let go of the target
        var staging = what?.Kind == "effect" ? Staging.For( Preview?.Selection.File, quiet ) : null;
        // The game is asked off the editor's thread: it may take a moment, or not be there.
        GameWork = Task.Run( () => {
            string message;
            try {
                var request = what is { } w ? GameBridge.PlayRequest( w.Kind, w.Target, staging ) : null;
                var reply = files.Count > 0 ? GameBridge.Push( files, request ) : GameBridge.Play( what!.Value.Kind, what.Value.Target, staging );
                var played = what == null || reply["played"] != null;
                message = ( files.Count > 0 ? $"已发送 {files.Count} 个文件到游戏" : "" )
                    + ( what is { } shown ? $"{( files.Count > 0 ? "，" : "" )}{( played ? "正在" : "没有" )}播放{shown.Label}{( played && staging != null ? $"（{GameStagingMenu.Words( staging )}）" : "" )}" : "" );
                var problem = ( reply["playError"] ?? reply["note"] )?.ToString();
                if( problem != null ) message += $"：{problem}";
                if( quiet && problem != null && problem != LiveProblem ) quiet = false;
                LiveProblem = problem;
                GameFailed = false;
            }
            catch( Exception e ) {
                message = e.Message;
                GameQuietUntil = DateTime.UtcNow.AddSeconds( 5 ); // live sync waits before asking again
                if( quiet && GameFailed ) return;
                GameFailed = true;
                quiet = false;
            }
            if( !quiet ) Toasted.Enqueue( message );
        } );
    }

    /// <summary>Messages from work done off the editor's thread.</summary>
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> Toasted = new();

    public void StopInGame() {
        if( GameWork is { IsCompleted: false } ) return;
        GameWork = Task.Run( () => {
            try { GameBridge.Stop(); Toasted.Enqueue( "游戏里已停止 / stopped in the game" ); }
            catch( Exception e ) { Toasted.Enqueue( e.Message ); }
        } );
    }

    /// <summary>Once a frame: with live sync on, edits go to the game 0.6 s after the last one.</summary>
    private void SyncGame() {
        while( Toasted.TryDequeue( out var message ) ) Notify( message );
        if( !LiveGame || DateTime.UtcNow < GameQuietUntil ) return;
        var now = VfxEditor.CommandManager.AllChanges;
        if( now != SeenChanges ) { SeenChanges = now; ChangesSeenAt = DateTime.UtcNow; return; }
        if( now == SyncedChanges || DateTime.UtcNow - ChangesSeenAt < TimeSpan.FromSeconds( 0.6 ) || ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) return;
        SendToGame( true, true );
    }

    /// <summary>Blender exported something: an effect description is shown in place of the version before, an animation or skeleton goes into the file it came from.</summary>
    private void FromBlender( JsonObject back ) {
        var path = back["path"]!.ToString();
        var kind = back["kind"]?.ToString() ?? "effect";
        try {
            if( kind == "effect" ) {
                if( Specs.TryGetValue( path, out var known ) && known.Time == File.GetLastWriteTimeUtc( path ) && known.Document.Length > 0 ) return; // already caught by the watch
                OpenSpec( path );
                Notify( $"已从 Blender 更新：{Path.GetFileName( path )}" );
                return;
            }
            if( back["id"]?.ToString() is not { } link || !Sent.TryGetValue( link, out var sent ) || sent.Kind != kind )
                throw new ArgumentException( "编辑器里找不到它是从哪个文件发出的，请从编辑器重新发送 / not sent from this editor: send it again" );
            if( kind == "model" ) {
                var written = global::VfxEditor.Standalone.Core.ModelGltf.Import( path, File.ReadAllBytes( sent.Source ) );
                if( !( bool )( ( dynamic )sent.Document ).Load( written.Data ) ) throw new ArgumentException( "读不了写回后的模型 / could not read the model written back" );
                File.WriteAllBytes( sent.Source, written.Data );
                Notify( $"已从 Blender 更新模型：移动了 {written.Moved} 个顶点" + ( written.Ignored > 0 ? $"，{written.Ignored} 个新顶点无法写回（只能改已有的顶点）" : "" )
                    + ( written.Skipped.Count > 0 ? $"，没写入：{string.Join( "、", written.Skipped )}" : "" ) );
                return;
            }
            var output = Path.Combine( Path.GetDirectoryName( sent.Source )!, "back" + Path.GetExtension( sent.Source ) );
            var result = kind == "animation" ? Session.ImportAnimation( sent.Source, sent.Clip, path, null, output, false, true ) : Session.ImportSkeleton( sent.Source, path, output, true );
            if( result["ok"]?.GetValue<bool>() != true ) throw new ArgumentException( result["error"]?["message"]?.ToString() ?? "导入失败 / failed" );
            var data = File.ReadAllBytes( output );
            if( !( bool )( ( dynamic )sent.Document ).Load( data ) ) throw new ArgumentException( "读不了 Blender 导出的结果 / could not read what Blender exported" );
            File.WriteAllBytes( sent.Source, data ); // the next export works on this version
            var info = result["data"]!;
            Notify( kind == "animation" ? $"已从 Blender 更新动作 {info["clip"]}：{info["frames"]} 帧" + ( info["bonesNotInFile"] is JsonArray { Count: > 0 } missing ? $"，{missing.Count} 根骨骼不在文件里" : "" )
                : $"已从 Blender 更新骨骼：移动 {( info["moved"] as JsonArray )?.Count ?? 0} 根，新增 {( info["added"] as JsonArray )?.Count ?? 0} 根" );
        }
        catch( Exception e ) when( e is ArgumentException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException ) { Notify( e.Message ); }
    }

    private void WatchSpec() {
        if( Specs.Count == 0 || ImGui.GetTime() - SpecChecked < 0.5 ) return;
        SpecChecked = ImGui.GetTime();
        foreach( var (path, (time, _)) in Specs.ToList() ) if( File.Exists( path ) && File.GetLastWriteTimeUtc( path ) != time ) OpenSpec( path );
    }

    /// <summary>Replacing the model of gear, a minion or a mount.</summary>
    public void OpenSwap( string? test = null, bool front = false ) {
        ( Swapping ??= new( Hwnd, Preview.ShowThing, () => SavingOption = true, () => UseWorkspace( 4 ) ) ).Open( test );
        if( front ) Gui.ToFront( ModelSwapWindow.Title );
    }

    public void OpenReplace( string pair = null ) => ( Replacing ??= new( Preview.PlaySkill, () => OpenExport() ) ).Open( pair );

    /// <summary>Reminds of exported mods a game update has overtaken.</summary>
    public void WatchMods() => ( Exports ??= new( Hwnd ) ).Watch();

    public void OpenExport( string output = null ) => ( Exports ??= new( Hwnd ) ).Open( output );

    /// <summary>Partial skeletons open in the skeleton editor, as they are now; a race's base skeleton is already the character's.</summary>
    private static IEnumerable<global::VfxEditor.Standalone.Core.HavokSkeleton> OpenSkeletons() {
        var found = new List<global::VfxEditor.Standalone.Core.HavokSkeleton>();
        foreach( var manager in Plugin.SklbManager?.Managers ?? [] ) foreach( var doc in manager.Documents ) {
            if( doc.File == null ) continue;
            var source = doc.AutomationSummary()["source"]?.ToString() ?? "";
            if( source.Replace( "\\", "/" ).Contains( "/skeleton/base/" ) ) continue;
            try { found.Add( global::VfxEditor.Standalone.Core.HavokSkeleton.FromSklb( doc.File.ToBytes(), source ) ); }
            catch( Exception e ) { Dalamud.Error( $"skeleton {source}: {e.Message}" ); }
        }
        return found;
    }

    /// <summary>A .pap open in the editor for this game path (what it replaces, or where it came from), as it is now.</summary>
    private static byte[] EditingPap( string gamePath ) => ( OpenPap( gamePath ) ?? ( object )OpenTmbFile( gamePath ) ) switch {
        global::VfxEditor.PapFormat.PapFile pap => pap.ToBytes(),
        global::VfxEditor.TmbFormat.TmbFile tmb => tmb.ToBytes(),
        _ => null,
    };

    private static bool Names( global::VfxEditor.Automation.IAutomationDocument doc, string gamePath ) {
        var summary = doc.AutomationSummary();
        return gamePath.Equals( summary["replace"]?.ToString(), StringComparison.OrdinalIgnoreCase ) || gamePath.Equals( summary["source"]?.ToString(), StringComparison.OrdinalIgnoreCase );
    }

    private static global::VfxEditor.PapFormat.PapFile OpenPap( string gamePath ) =>
        ( Plugin.PapManager?.Managers ?? [] ).SelectMany( m => m.Documents ).FirstOrDefault( d => d.File != null && Names( d, gamePath ) )?.File;

    private static global::VfxEditor.TmbFormat.TmbFile OpenTmbFile( string gamePath ) =>
        ( Plugin.TmbManager?.Managers ?? [] ).SelectMany( m => m.Documents ).FirstOrDefault( d => d.File != null && Names( d, gamePath ) )?.File;

    /// <summary>
    /// Moves an event of the playing skill: its entry in the skill's .tmb gets the new frame, in the TMB editor (opened if it
    /// is not), as a change that can be undone there; the skill then plays again from the same frame.
    /// </summary>
    private void MoveSkillEntry( (int Actor, int Track, int Entry) place, int frame ) {
        var path = Preview.PlayingSkillPath;
        if( path.Length == 0 ) return;
        var tmb = OpenTmbFile( path );
        if( tmb == null ) {
            OpenGameFile( path, newTab: true );
            tmb = OpenTmbFile( path );
        }
        if( tmb == null || place.Actor >= tmb.Actors.Count || place.Track >= tmb.Actors[place.Actor].Tracks.Count || place.Entry >= tmb.Actors[place.Actor].Tracks[place.Track].Entries.Count ) {
            Notify( "没能在 TMB 编辑器里找到这一项¦Could not find this event in the TMB editor" );
            return;
        }
        var entry = tmb.Actors[place.Actor].Tracks[place.Track].Entries[place.Entry];
        frame = Math.Clamp( frame, 0, short.MaxValue );
        tmb.Command.AddAndExecute( new global::VfxEditor.Parsing.ParsedSimpleCommand<int>( entry.Time, frame ) );
        var at = Playback.Host?.Frame ?? 0;
        Preview.PlaySkill( path );
        Playback.Host?.Seek( ( int )at );
        Notify( $"{entry.DisplayName} 移到第 {frame} 帧，在 TMB 编辑器里保存或导出后生效¦{entry.DisplayName} moved to frame {frame}; save or export the TMB to keep it" );
    }

    public void OpenMod( string path ) {
        ( Mods ??= new( ( file, gamePath ) => OpenModFile( file, gamePath ), path => Preview?.PlaySkill( path ), ( pap, clip, name ) => Preview?.PlayClip( pap, clip, name ), () => Preview?.ShaderProblems ?? [] ) ).Open( path );
        Recent.Record( path, "mod" );
        Start.Dismiss();
    }

    /// <summary>A file of the open mod, in its editor, replacing the game path it replaces in the mod.</summary>
    private void OpenModFile( string file, string gamePath ) => OpenModFile( file, gamePath, false );

    /// <summary>A material picked on a model: its tab when it is open already, else a new one, so that nothing being worked on is replaced.</summary>
    private void OpenMaterial( string path ) {
        foreach( var manager in Plugin.MtrlManager.Managers ) if( manager.Documents.FirstOrDefault( d => d.File != null && Names( d, path ) ) is { } open ) {
            manager.SelectDocument( open );
            manager.Show();
            Gui.ToFront( manager.WindowName );
            return;
        }
        if( EffectMod.Resolve( path ) is { } modFile ) OpenModFile( modFile, path, newTab: true );
        else if( File.Exists( path ) ) OpenLocalFile( path, newTab: true );
        else if( GameOverlay.Resolve( path ) is { } local ) OpenLocalFile( local, newTab: true );
        else OpenGameFile( path, newTab: true );
    }

    private void OpenModFile( string file, string gamePath, bool newTab ) {
        if( IsTexture( file ) || IsTexture( gamePath ) ) {
            OpenTexture( file, gamePath );
            return;
        }
        if( OpenInEditor( file, new SelectResult( SelectResultType.Local, Path.GetFileName( file ), $"[MOD] {Path.GetFileName( gamePath )}", file ), newTab, quiet: true ) is { } manager ) {
            manager.SetReplace( new SelectResult( SelectResultType.GamePath, gamePath, $"[GAME] {gamePath}", gamePath ) );
            Notify( $"已打开 {gamePath}（模组）¦Opened {gamePath} (mod)" );
        }
    }

    // ===== Menu =====

    private static readonly Dictionary<string, string> Formats = new() {
        ["vfx"] = "特效¦Effects", ["tex"] = "贴图¦Textures", ["tmb"] = "技能时间轴¦Skill timelines", ["pap"] = "动作¦Animations", ["scd"] = "声音¦Sounds", ["uld"] = "游戏界面¦UI layouts",
        ["sklb"] = "骨架¦Skeletons", ["skp"] = "骨架参数¦Skeleton parameters", ["phyb"] = "物理¦Physics", ["eid"] = "绑定点¦Bind points", ["atch"] = "武器挂点¦Attachments", ["kdb"] = "骨骼驱动¦Kinedrivers",
        ["pbd"] = "体型变形¦Deformers", ["mdl"] = "模型¦Models", ["mtrl"] = "材质¦Materials", ["shpk"] = "着色器包¦Shader packages", ["shcd"] = "着色器¦Shaders",
    };

    private void DrawMenuBar() {
        if( !ImGui.BeginMainMenuBar() ) return;

        // Official Figma "Vfx" brand icon at top-left of menu bar (click to open Start Page)
        {
            var iconSz = MathF.Max( 16f, ImGui.GetFrameHeight() - 4f );
            var pos = ImGui.GetCursorScreenPos() + new Vector2( 0, ( ImGui.GetFrameHeight() - iconSz ) * 0.5f );
            if( ImGui.InvisibleButton( "##topBrandIcon", new Vector2( iconSz + 2, ImGui.GetFrameHeight() ) ) ) Start.Open();
            StartPage.DrawBrandIcon( ImGui.GetWindowDrawList(), pos, iconSz );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "XIV-VFXStudio · 点击打开启动页¦XIV-VFXStudio · Click to open Start Page" );
        }

        if( Gui.BeginMenu( "文件¦File" ) ) {
            if( Gui.MenuItem( "启动页 / 工程中心…¦Start Page / Hub…" ) ) Start.Open();
            ImGui.Separator();
            if( Preview != null && Gui.MenuItem( "新建特效¦New effect" ) ) { NewEffect(); Start.Dismiss(); }
            if( Preview != null && Gui.MenuItem( "从模板新建特效…¦New effect from a template…" ) ) OpenTemplates();
            if( Gui.BeginMenu( "新建文件¦New file" ) ) {
                if( Gui.MenuItem( "特效 (.avfx)¦Effect (.avfx)" ) ) { CreateBlankFor( Plugin.AvfxManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "动作 (.pap)¦Animation (.pap)" ) ) { CreateBlankFor( Plugin.PapManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "技能时间轴 (.tmb)¦Skill timeline (.tmb)" ) ) { CreateBlankFor( Plugin.TmbManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "骨架 (.sklb) · 游戏模板¦Skeleton (.sklb) · game template" ) ) { CreateBlankFor( Plugin.SklbManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "物理 (.phyb)¦Physics (.phyb)" ) ) { CreateBlankFor( Plugin.PhybManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "声音 (.scd) · 游戏模板¦Sound (.scd) · game template" ) ) { CreateBlankFor( Plugin.ScdManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "材质 (.mtrl) · 游戏模板¦Material (.mtrl) · game template" ) ) { CreateBlankFor( Plugin.MtrlManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "着色器包 (.shpk) · 游戏模板¦Shader package (.shpk) · game template" ) ) { CreateBlankFor( Plugin.ShpkManager ); Start.Dismiss(); }
                if( Gui.MenuItem( "绑定点 (.eid)¦Bind points (.eid)" ) ) { CreateBlankFor( Plugin.EidManager ); Start.Dismiss(); }
                ImGui.EndMenu();
            }
            if( Gui.MenuItem( "打开本地文件…¦Open local file", "Ctrl+O" ) ) OpenLocalFileDialog();
            if( Gui.MenuItem( "打开游戏文件…¦Open game file", "Ctrl+G", false, GamePath != null ) ) OpenGameDialog = true;
            if( Gui.MenuItem( "Penumbra 模组库…¦Penumbra mods…" ) ) OpenLibrary();
            if( Gui.MenuItem( "游戏里的角色…¦Character in the game…" ) ) OpenCharacter();
            if( Gui.MenuItem( "打开特效模组…¦Open effect mod" ) && NativeDialogs.OpenFile( Hwnd, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is { } modPath ) {
                try { OpenMod( modPath ); }
                catch( Exception e ) { Notify( e.Message ); }
            }
            if( Gui.MenuItem( Blender?.Connected == true ? "发送到 Blender（已连接）¦Send to Blender (connected)" : "发送到 Blender（未连接）¦Send to Blender (not connected)", "Ctrl+B", false, Blender != null && ( Preview?.Selection.File != null || Gui.ShownEditor?.Group is { } g && ( g == ( object? )Plugin.MdlManager || g == ( object? )Plugin.PapManager || g == ( object? )Plugin.SklbManager ) ) ) ) SendToBlender();
            if( Gui.MenuItem( "打开特效描述（Blender）…¦Open effect description", "", false, GamePath != null ) && NativeDialogs.OpenFile( Hwnd, "特效描述¦Effect description", "*.json" ) is { } specPath ) OpenSpec( specPath );
            ImGui.Separator();
            Projects.DrawMenu();
            if( Gui.MenuItem( "工作区另存为¦Save workspace as" ) ) Plugin.HostSaveAsWorkspace();
            ImGui.Separator();
            var editor = CurrentEditor();
            if( Gui.MenuItem( $"导出当前文件{( editor != null ? $" (.{editor.Extension})" : "" )}…¦Export current file…", "", false, editor?.ActiveCommands != null ) ) editor?.ExportActiveStandalone();
            if( Gui.MenuItem( "导出模组…¦Export mod", "Ctrl+E" ) ) OpenExport();
            if( Gui.Modern && Gui.MenuItem( "打包带选项的模组…¦Pack a mod with options…" ) ) UseWorkspace( 4 );
            if( Gui.MenuItem( "导出（旧版）¦Export (old)" ) ) Plugin.PenumbraExportDialog?.Show();
            ImGui.Separator();
            if( Gui.MenuItem( "退出¦Exit" ) ) QuitRequested = true;
            ImGui.EndMenu();
        }

        if( Gui.BeginMenu( "编辑¦Edit" ) ) {
            var cmds = CurrentCommands();
            if( Gui.MenuItem( "撤销¦Undo", "Ctrl+Z", false, cmds?.CanUndo == true ) ) {
                if( cmds!.TryUndo() ) Notify( "已撤销¦Undid" );
            }
            if( Gui.MenuItem( "重做¦Redo", "Ctrl+Y", false, cmds?.CanRedo == true ) ) {
                if( cmds!.TryRedo() ) Notify( "已重做¦Redid" );
            }
            ImGui.EndMenu();
        }

        if( Gui.BeginMenu( "格式中心¦Formats" ) ) {
            DrawGroupedFormatMenu();
            ImGui.Separator();
            if( Preview != null && Gui.MenuItem( "节点图¦Node graph", "Tab" ) ) OpenGraph();
            if( Preview != null && Gui.MenuItem( "时间轴¦Timeline", "", Timeline?.IsOpen == true ) ) ShowTimeline( Timeline?.IsOpen != true );
            if( Preview != null && Gui.MenuItem( "曲线（时间轴的图表）¦Curves (the timeline's graph)" ) ) ShowCurves( true );
            if( Preview != null && Gui.MenuItem( "预设¦Presets", "", Presets?.IsOpen == true ) ) ShowPresets( Presets?.IsOpen != true );
            if( Preview != null && Gui.MenuItem( "节点大纲¦Outliner", "N", Outliner?.IsOpen == true ) ) ToggleOutliner();
            if( Preview != null && Gui.MenuItem( "灯光¦Lights", "", Lights?.IsOpen == true ) ) OpenLights( toggle: true );
            if( Preview != null && Gui.MenuItem( "姿势（骨骼）¦Pose (bones)", "", Pose?.IsOpen == true ) ) OpenPose( toggle: true );
            if( Preview != null && Gui.MenuItem( "技能排布¦Skill arrangement", "", Arrange?.IsOpen == true ) ) OpenArrange( toggle: true );
            if( Preview != null && Gui.MenuItem( "素材库…¦Material library…", "", Materials?.IsOpen == true ) ) OpenMaterials();
            if( GamePath != null && Gui.MenuItem( "角色动作¦Animations" ) ) OpenMotions();
            if( Gui.MenuItem( "查看贴图…¦View a texture…" ) ) OpenTexture( "" );
            if( GamePath != null && Gui.MenuItem( "技能替换¦Replace skill" ) ) OpenReplace();
            if( GamePath != null && Gui.MenuItem( "替换模型（装备、宠物、坐骑）¦Replace model (gear, minions, mounts)" ) ) OpenSwap( front: true );
            if( Gui.MenuItem( "节点库¦Library" ) ) Plugin.LibraryManager?.Show();
            if( Preview != null && Gui.MenuItem( "实时预览¦Live preview", "", Preview.IsOpen ) ) Preview.IsOpen = !Preview.IsOpen;
            ImGui.EndMenu();
        }

        if( Gui.BeginMenu( "界面¦View" ) ) {
            Bench.DrawMenu();
            ImGui.Separator();
            if( Gui.MenuItem( "设置…¦Settings…" ) ) Plugin.HostSettings();
            if( Gui.MenuItem( "设置游戏目录…¦Game Folder…" ) ) ChooseGameFolder();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( GamePath == null ? "没有找到游戏。选择游戏目录里的 ffxiv_dx11.exe 或 ffxivgame.ver（在 game 文件夹里）¦No game found. Pick ffxiv_dx11.exe or ffxivgame.ver (in the game folder) of your install" : $"现在用的是：{GamePath}¦In use: {GamePath}" );
            ImGui.EndMenu();
        }

        if( Gui.BeginMenu( "帮助¦Help" ) ) {
            if( Gui.MenuItem( "快捷键¦Shortcuts", "F1" ) ) ShortcutWindow.IsOpen = true;
            if( Gui.MenuItem( "检查更新…¦Check for Updates…" ) ) Updates.OpenAndCheck( force: true );
            var autoUpd = UpdateService.AutoCheckEnabled;
            if( Gui.MenuItem( "启动时自动检查更新¦Auto-check for updates on launch", "", autoUpd ) ) UpdateService.AutoCheckEnabled = !autoUpd;
            ImGui.Separator();
            if( Gui.MenuItem( "项目地址 (GitHub)…¦Project Home (GitHub)…" ) ) UpdateService.OpenReleasesPage( StartPage.ProjectUrl );
            if( Gui.MenuItem( "提交反馈 (GitHub Issues)…¦Report Issue (GitHub Issues)…" ) ) UpdateService.OpenReleasesPage( StartPage.IssuesUrl );
            if( Gui.MenuItem( $"讨论 QQ 群：{StartPage.QqGroup}（点击复制）¦QQ Group: {StartPage.QqGroup} (Copy)" ) ) {
                ImGui.SetClipboardText( StartPage.QqGroup );
                Notify( $"已复制讨论 QQ 群号：{StartPage.QqGroup}¦Copied QQ Group: {StartPage.QqGroup}" );
            }
            if( Gui.MenuItem( "导出问题报告…¦Export Problem Report…" ) ) ExportProblemReport();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把版本、系统、显卡、打开的文件和日志打包成一个 zip，反馈问题时附上。不含模组和游戏文件。¦Packs the version, system, graphics card, open files and log into a zip to attach to a bug report. No mod or game files." );
            if( Gui.MenuItem( "打开缓存与备份目录…¦Open Cache & Backups Folder…" ) ) StudioPaths.OpenDataFolder();
            if( Gui.MenuItem( "清理临时缓存¦Clear Temp Cache" ) ) {
                // Files this session opened or still shows (a character file's, baked textures) stay; the rest goes
                var started = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
                var (freed, count, kept) = StudioPaths.ClearCache( StudioPaths.InUseSince( started, GameOverlay.LocalFiles ) );
                var keptNote = kept > 0 ? $"；{kept} 个正在使用的文件保留¦; kept {kept} file(s) in use" : "¦";
                var (zh, en) = (keptNote.Split( '¦' )[0], keptNote.Split( '¦' )[1]);
                Notify( count > 0
                    ? $"已清理 {count} 个临时文件，释放 {UpdateService.FormatBytes( freed )}{zh}¦Cleared {count} temp file(s), freed {UpdateService.FormatBytes( freed )}{en}"
                    : $"没有可清理的临时文件{zh}¦Nothing to clear{en}" );
            }
            if( Gui.MenuItem( "关于与 MIT 开源协议…¦About & MIT License…" ) ) Start.ShowLicenseModal = true;
            ImGui.Separator();
            Gui.TextDisabled( $"XIV-VFXStudio v{UpdateService.CurrentVersion} (MIT)" );
            Gui.TextDisabled( $"游戏目录：{GamePath ?? "-"}¦Game: {GamePath ?? "-"}" );
            Gui.TextDisabled( $"配置: {Dalamud.PluginInterface?.ConfigDirectory}¦Config: {Dalamud.PluginInterface?.ConfigDirectory}" );
            Gui.TextDisabled( $"缓存与备份: {StudioPaths.LocalRoot}¦Data: {StudioPaths.LocalRoot}" );
            ImGui.EndMenu();
        }

        // Prominent always-accessible "读取游戏文件" & "本地打开" buttons in the top bar (AE Design)
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SameLine( 0, 10 * s );
        ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * s );
        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 8, 2 ) * s );
        if( GamePath != null ) {
            ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
            ImGui.PushStyleColor( ImGuiCol.ButtonActive, Gui.AeBlueActive );
            if( ImGui.Button( $"{FontAwesomeIcon.FolderOpen.ToIconString()} {Gui.T( "读取游戏文件¦Load game file" )}###topGameLoad" ) ) { Start?.Dismiss(); OpenGameDialog = true; }
            ImGui.PopStyleColor( 3 );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "从 FFXIV 游戏数据读取现有文件（支持全部 17 种格式，Ctrl+G）¦Open an existing FFXIV game file (all 17 formats, Ctrl+G)" );
            ImGui.SameLine( 0, 4 * s );
        }
        if( ImGui.Button( $"{Gui.T( "本地打开¦Open local" )}###topLocalLoad" ) ) OpenLocalFileDialog();
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "打开本地文件或工程 (Ctrl+O)¦Open a local file or project (Ctrl+O)" );
        ImGui.PopStyleVar( 2 );

        // 4 AE-style Task Modes centered in the top bar
        var barW = ImGui.GetWindowWidth();
        var centerStart = MathF.Max( ImGui.GetCursorPosX() + 12 * s, barW * 0.37f );
        ImGui.SameLine( centerStart );
        Bench.DrawSwitcher();

        // Right Delivery Zone: optional Update badge, Blender status, Export CTA, Classic toggle
        var classicTxt = Gui.T( Gui.Modern ? "经典¦Classic" : "新版¦New UI" );
        var exportTxt = Gui.T( "导出¦Export" );
        var optionTxt = Gui.T( "存为选项¦Save option" );
        var blenderTxt = "Blender";
        var updW = Updates.BadgeWidth( s );
        var rightTotal = ( updW > 0 ? updW + 6 * s : 0 ) + ImGui.CalcTextSize( classicTxt ).X + ImGui.CalcTextSize( exportTxt ).X + ( Gui.Modern ? ImGui.CalcTextSize( optionTxt ).X + 20 * s : 0 ) + ImGui.CalcTextSize( blenderTxt ).X + 76 * s;
        if( barW - rightTotal > ImGui.GetCursorPosX() + 8 * s ) {
            ImGui.SameLine( barW - rightTotal );
            ImGui.PushStyleVar( ImGuiStyleVar.FrameRounding, 4 * s );
            ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 7, 2 ) * s );
            if( updW > 0 ) {
                Updates.DrawTopBarBadge( s );
                ImGui.SameLine( 0, 4 * s );
            }
            if( Blender != null ) {
                ImGui.PushStyleColor( ImGuiCol.Text, Blender.Connected ? Gui.AeGreen : new Vector4( 0.72f, 0.72f, 0.72f, 1 ) );
                if( ImGui.Button( $"● {blenderTxt}###topBlender" ) ) SendToBlender();
                ImGui.PopStyleColor();
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( Blender.Connected ? "Blender 已连接，点击同步 (Ctrl+B)¦Blender connected, click to sync (Ctrl+B)" : "发送到 Blender (Ctrl+B)¦Send to Blender (Ctrl+B)" );
                ImGui.SameLine( 0, 4 * s );
            }
            if( Gui.Modern ) {
                if( ImGui.Button( $"{optionTxt}###topOption" ) ) SavingOption = true;
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把现在的改动存成模组里的一个选项，然后接着改下一种 (Ctrl+D)¦Save the current changes as an option of a mod, then go on to the next (Ctrl+D)" );
                OptionCorner = new Vector2( ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y + 4 * s );
                ImGui.SameLine( 0, 4 * s );
            }
            ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
            ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
            if( ImGui.Button( $"{exportTxt}###topExport" ) ) OpenExport();
            ImGui.PopStyleColor( 2 );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "导出模组或单文件 (Ctrl+E)¦Export mod or files (Ctrl+E)" );
            ImGui.SameLine( 0, 4 * s );
            if( ImGui.Button( $"{classicTxt}###other" ) ) Bench.Switch( !Gui.Modern );
            ImGui.PopStyleVar( 2 );
        }

        ImGui.EndMainMenuBar();
        if( SavingOption ) { SavingOption = false; ImGui.OpenPopup( "###saveOption" ); }
        if( OptionCorner.X > 0 ) ImGui.SetNextWindowPos( OptionCorner, ImGuiCond.Appearing, new Vector2( 1, 0 ) );
        if( Gui.Modern && ImGui.IsPopupOpen( "###saveOption" ) ) PackParts().SavePopup( "###saveOption", () => UseWorkspace( 4 ) );

        var io = ImGui.GetIO();
        if( ImGui.IsKeyPressed( ImGuiKey.F1, false ) ) ShortcutWindow.IsOpen = !ShortcutWindow.IsOpen;
        if( Gui.Modern && io.KeyCtrl && !io.KeyShift && ImGui.IsKeyPressed( ImGuiKey.D, false ) && !io.WantTextInput ) SavingOption = true;
        if( io.KeyCtrl && ImGui.IsKeyPressed( ImGuiKey.S, false ) ) Projects.Save( io.KeyShift );
        if( io.KeyCtrl && ImGui.IsKeyPressed( ImGuiKey.E ) ) OpenExport();
        if( io.KeyCtrl && ImGui.IsKeyPressed( ImGuiKey.O ) ) OpenLocalFileDialog();
        if( io.KeyCtrl && !io.KeyShift && ImGui.IsKeyPressed( ImGuiKey.B, false ) && !io.WantTextInput ) SendToBlender();
        if( io.KeyCtrl && ImGui.IsKeyPressed( ImGuiKey.G ) && GamePath != null ) OpenGameDialog = true;
    }

    private void DrawStatusBar() {
        var viewport = ImGui.GetMainViewport();
        var height = ImGui.GetFrameHeight();
        ImGui.SetNextWindowViewport( viewport.ID );
        ImGui.SetNextWindowPos( new Vector2( viewport.WorkPos.X, viewport.WorkPos.Y + viewport.WorkSize.Y - height ) );
        ImGui.SetNextWindowSize( new Vector2( viewport.WorkSize.X, height ) );
        var flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoDocking;
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 8, 2 ) );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowBorderSize, 0 );
        if( Gui.Begin( "##StatusBar", flags ) ) {
            Gui.TextDisabled( GamePath == null ? "未找到游戏目录¦Game install not found (local files only)" : $"FFXIV {GameVersion}  ·  {GamePath}" );
            if( !Gui.Modern && !string.IsNullOrEmpty( Message ) && ( DateTime.Now - MessageTime ).TotalSeconds < 8 ) {
                ImGui.SameLine();
                Gui.TextUnformatted( "  ·  " + Message );
            }
            if( Shared.Clients > 0 ) {
                ImGui.SameLine();
                Gui.TextColored( new Vector4( 0.5f, 0.9f, 0.6f, 1 ), "  ·  AI 已连接¦  ·  AI connected" );
            }
            var fps = $"{ImGui.GetIO().Framerate:F0} FPS";
            // The game's limits, always in sight, just before the frame rate
            if( Preview?.Selection.File is { } effect && Gui.Modern ) {
                Usage ??= new UsageMeter( Preview.Selection );
                ImGui.SameLine( ImGui.GetWindowWidth() - Gui.CalcTextSize( fps ).X - 24 - Usage.Width( effect ) );
                Usage.Draw( effect );
            }
            ImGui.SameLine( ImGui.GetWindowWidth() - Gui.CalcTextSize( fps ).X - 12 );
            Gui.TextDisabled( fps );
        }
        ImGui.End();
        ImGui.PopStyleVar( 2 );
    }

    internal void Notify( string message ) {
        Dalamud.Log( $"[notice] {message}" );
        Message = message;
        MessageTime = DateTime.Now;
        if( Gui.Modern ) Toasts.Show( message, Problem.IsMatch( Gui.T( message ) ) );
    }

    // ===== Opening files =====

    /// <summary>Routes a file to the editor group for its extension and loads it into that editor's active document.</summary>
    /// <summary>
    /// A .gif dropped on the window: its frames become a sprite sheet on the selected particles, keyed to play through
    /// at the GIF's own speed and loop.
    /// </summary>
    // ===== Drag-and-drop texture import (#4) =====

    private sealed class DroppedTexItem( string localPath, string targetPath ) {
        public string LocalPath = localPath;
        public string TargetPath = targetPath;
    }

    private readonly List<DroppedTexItem> DroppedTextures = [];
    private bool OpenDropTextureDialog;
    private bool DropReplaceSelected;

    /// <summary>
    /// Handles dropping .png, .dds, .atex or .tex into the window when an effect or texture editor is open (#4):
    /// opens an import modal with .png import settings (default DXT5) and sequential vfx/vfxstudio/1.atex… paths.
    /// </summary>
    public bool DropTextureImage( string localPath ) {
        var effect = Preview?.Selection.File;
        var inTexEditor = Gui.ShownEditor?.Group == ( object? )Plugin.TextureManager;
        if( effect == null && !inTexEditor ) {
            var ext = Path.GetExtension( localPath ).ToLowerInvariant();
            if( ext is ".tex" or ".atex" ) return false; // let TexViewer open standalone .tex/.atex when no effect is open
        }
        if( Plugin.Configuration.PngFormat == global::VfxEditor.Formats.TextureFormat.TextureFormat.Null ) {
            Plugin.Configuration.PngFormat = global::VfxEditor.Formats.TextureFormat.TextureFormat.DXT5;
        }
        var target = NextStudioTexPath( effect );
        DroppedTextures.Add( new DroppedTexItem( localPath, target ) );
        OpenDropTextureDialog = true;
        return true;
    }

    private string NextStudioTexPath( global::VfxEditor.AvfxFormat.AvfxFile? effect ) {
        var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
        if( effect != null ) foreach( var t in effect.Main.Textures ) used.Add( t.PathTrimmed );
        foreach( var item in DroppedTextures ) used.Add( item.TargetPath );
        for( var n = 1; ; n++ ) {
            var candidate = $"vfx/vfxstudio/{n}.atex";
            if( !used.Contains( candidate ) && Plugin.TextureManager?.FileExists( candidate ) != true ) return candidate;
        }
    }

    private void DrawDropTextureDialog() {
        var popupTitle = Gui.T( "导入贴图¦Import textures" ) + "###DropTextureImport";
        if( OpenDropTextureDialog ) {
            ImGui.OpenPopup( popupTitle );
            OpenDropTextureDialog = false;
            DropReplaceSelected = false;
        }
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize( new Vector2( 580, 400 ) * scale, ImGuiCond.Appearing );
        var open = true;
        if( !ImGui.BeginPopupModal( popupTitle, ref open ) ) {
            if( !open ) DroppedTextures.Clear();
            return;
        }

        Gui.TextDisabled( ".png 导入设置（默认 DXT5）¦.png import settings (default DXT5)" );
        global::VfxEditor.Formats.TextureFormat.Ui.TextureView.DrawPngSettings();
        ImGui.Separator();

        var effect = Preview?.Selection.File;
        var selectedTex = effect?.TextureView.GetSelected();
        if( effect != null && DroppedTextures.Count == 1 && selectedTex != null ) {
            Gui.Checkbox( $"替换当前选中的贴图节点（{selectedTex.GetText()}）¦Replace selected texture node ({selectedTex.GetText()})", ref DropReplaceSelected );
        }

        Gui.TextDisabled( "导入列表（路径可修改，自动按 vfx/vfxstudio/1.atex… 递增）¦Files to import (auto-numbered vfx/vfxstudio/1.atex…)" );
        using( var child = new ChildScope( "##DropTexList", new Vector2( 0, -ImGui.GetFrameHeightWithSpacing() * 1.5f ), true ) ) {
            for( var i = 0; i < DroppedTextures.Count; i++ ) {
                var item = DroppedTextures[i];
                ImGui.PushID( i );
                ImGui.TextUnformatted( Path.GetFileName( item.LocalPath ) );
                ImGui.SameLine( 180 * scale );
                ImGui.SetNextItemWidth( -1 );
                ImGui.InputText( "##path", ref item.TargetPath, 255 );
                ImGui.PopID();
            }
        }

        if( Gui.Button( $"导入 ({DroppedTextures.Count})¦Import ({DroppedTextures.Count})" ) && DroppedTextures.Count > 0 ) {
            var imported = 0;
            try {
                foreach( var item in DroppedTextures ) {
                    var targetPath = item.TargetPath.Trim().Replace( '\\', '/' );
                    if( string.IsNullOrEmpty( targetPath ) ) continue;
                    Plugin.TextureManager?.ReplaceTexture( item.LocalPath, targetPath );
                    if( effect != null ) {
                        if( DropReplaceSelected && DroppedTextures.Count == 1 && selectedTex != null ) {
                            effect.Command.AddAndExecute( new global::VfxEditor.Parsing.ParsedSimpleCommand<string>( selectedTex.Path.Parsed, targetPath ) );
                        }
                        else {
                            var node = ( global::VfxEditor.AvfxFormat.AvfxTexture )new EffectLinks( effect ).Create( "texture" );
                            effect.Command.AddAndExecute( new global::VfxEditor.Parsing.ParsedSimpleCommand<string>( node.Path.Parsed, targetPath ) );
                            effect.SelectItem( node );
                        }
                    }
                    imported++;
                }
                Preview?.Selection.Touch();
                Notify( $"已导入 {imported} 张贴图¦Imported {imported} texture(s)" );
            }
            catch( Exception e ) {
                Notify( $"导入贴图失败：{e.Message}¦Texture import failed: {e.Message}" );
            }
            DroppedTextures.Clear();
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if( Gui.Button( "取消¦Cancel" ) ) {
            DroppedTextures.Clear();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private readonly struct ChildScope : IDisposable {
        public ChildScope( string id, Vector2 size, bool border ) => ImGui.BeginChild( id, size, border ? ImGuiChildFlags.Borders : ImGuiChildFlags.None );
        public void Dispose() => ImGui.EndChild();
    }

    public void DropGif( string path ) {
        if( Preview?.Selection is not { File: { } file } selection ) { Notify( "先打开一个特效，再把 GIF 拖进来¦Open an effect first, then drop the GIF" ); return; }
        var particles = selection.Nodes.OfType<global::VfxEditor.AvfxFormat.AvfxParticle>().ToList();
        if( particles.Count == 0 ) { Notify( "先在大纲里选中要用这张动图的粒子¦Select the particles for the GIF in the outliner first" ); return; }
        try {
            var sheet = GifSheet.Read( path );
            var name = new string( Path.GetFileNameWithoutExtension( path ).Where( char.IsAsciiLetterOrDigit ).Take( 24 ).ToArray() );
            var texture = EditorSession.UseImage( file, sheet.Png, name.Length > 0 ? name : "gif", particles );
            new EffectBatch( file, particles ).Flipbook( sheet.Columns, sheet.Rows, sheet.Count, sheet.FramesEach, true );
            selection.Touch();
            Notify( $"GIF 的 {sheet.Count} 帧排成 {sheet.Columns}×{sheet.Rows} 的序列帧（贴图 {texture.GetIdx()}，{sheet.Width}×{sheet.Height}），已给 {particles.Count} 个粒子 K 好，每格 {sheet.FramesEach} 帧¦"
                + $"The GIF's {sheet.Count} frames make a {sheet.Columns}×{sheet.Rows} sheet (texture {texture.GetIdx()}, {sheet.Width}×{sheet.Height}), keyed on {particles.Count} particles, {sheet.FramesEach} frames each" );
        }
        catch( Exception e ) { Notify( $"读不了这张 GIF：{e.Message}¦Cannot read the GIF: {e.Message}" ); }
    }

    public void OpenLocalFile( string path, bool newTab = false ) {
        if( path.EndsWith( ".vfxproj", StringComparison.OrdinalIgnoreCase ) || path.EndsWith( ".vfxworkspace", StringComparison.OrdinalIgnoreCase ) ) { Projects.Open( path ); return; }
        if( path.EndsWith( ".pmp", StringComparison.OrdinalIgnoreCase ) ) { OpenMod( path ); return; }
        if( path.EndsWith( ".json", StringComparison.OrdinalIgnoreCase ) ) { OpenSpec( path ); return; }
        if( IsTexture( path ) ) {
            OpenTexture( path );
            Recent.Record( path, "local" );
            Start.Dismiss();
            return;
        }
        if( OpenInEditor( path, new SelectResult( SelectResultType.Local, Path.GetFileName( path ), $"[LOCAL] {Path.GetFileName( path )}", path ), newTab ) != null ) {
            Recent.Record( path, "local" );
            Start.Dismiss();
        }
    }

    /// <summary>Opens a game path: the open mod's version of it when there is one.</summary>
    /// <summary>A sound heard in the preview: its .scd opens in the sound editor at the recording it plays, and an audio file replaces that.</summary>
    private void ReplaceSound( string gamePath, int sound ) {
        var doc = Plugin.ScdManager?.Documents.FirstOrDefault( d => d.File != null && Names( d, gamePath ) );
        if( doc == null ) {
            OpenGameFile( gamePath, newTab: Plugin.ScdManager?.Documents.Any( d => d.File != null ) == true );
            doc = Plugin.ScdManager?.Documents.FirstOrDefault( d => d.File != null && Names( d, gamePath ) ) ?? Plugin.ScdManager?.Managers.Select( m => m.ActiveDocument ).FirstOrDefault( d => d?.File != null );
        }
        if( doc?.File is not { } file ) return;
        if( FirstManager( Plugin.ScdManager ) is { } manager ) Gui.ToFront( manager.WindowName );
        // The recording that sound plays (its first track)
        var entry = sound >= 0 && sound < file.Sounds.Count ? file.Sounds[sound] : null;
        var track = entry?.Tracks.Entries.Select( t => t.AudioIdx.Value ).Concat( entry.RandomTracks.Entries.Select( r => r.Track.AudioIdx.Value ) ).Cast<int?>().FirstOrDefault();
        var audio = track is int a && a >= 0 && a < file.Audio.Count ? file.Audio[a] : file.Audio.FirstOrDefault( x => x.DataLength > 0 );
        if( audio == null ) return;
        file.AudioSplitView.Chosen = audio;
        if( ScdQuick.PickAudio() is { Length: > 0 } path ) ScdQuick.Replace( file, audio, path );
    }

    public void OpenGameFile( string gamePath, bool newTab = false ) {
        if( IsTexture( gamePath ) ) {
            OpenTexture( gamePath );
            Recent.Record( gamePath, "game" );
            Start.Dismiss();
            return;
        }
        if( EffectMod.Resolve( gamePath ) is { } modFile ) {
            OpenModFile( modFile, gamePath );
            Recent.Record( gamePath, "game" );
            Start.Dismiss();
        }
        else if( !Dalamud.GameFileExists( gamePath ) ) Notify( GamePath == null
            ? $"未配置游戏目录，无法读取游戏文件: {gamePath}¦Configure an FFXIV game directory to read game files: {gamePath}"
            : $"找不到文件: {gamePath}¦Not found: {gamePath}" );
        else if( OpenInEditor( gamePath, new SelectResult( SelectResultType.GamePath, gamePath, $"[GAME] {gamePath}", gamePath ), newTab ) != null ) {
            Recent.Record( gamePath, "game" );
            Start.Dismiss();
        }
    }

    private FileManagerBase OpenInEditor( string path, SelectResult result, bool newTab, bool quiet = false ) {
        var ext = Path.GetExtension( path ).TrimStart( '.' ).ToLowerInvariant();
        var group = Plugin.Groups.OfType<FileManagerGroupBase>().FirstOrDefault( g => g.Extension?.Split( ',', '|', ' ' ).Any( x => x.Trim().TrimStart( '.' ).Equals( ext, StringComparison.OrdinalIgnoreCase ) ) == true );
        if( group == null ) {
            Notify( $"不支持的文件类型: .{ext}¦Unsupported file type: .{ext}" );
            return null;
        }
        var manager = FirstManager( group );
        if( manager == null ) {
            Notify( $"没有 .{ext} 的编辑器窗口¦No editor window for .{ext}" );
            return null;
        }
        manager.Show();
        if( Gui.Modern ) Gui.ToFront( manager.WindowName ); // after whatever was asked to the front before it
        else manager.BringToFront();
        if( ( ( dynamic )manager ).ActiveDocument == null || newTab && ( ( dynamic )manager ).ActiveFile != null ) ( ( dynamic )manager ).AddDocument();
        manager.SetSource( result );
        if( !quiet ) {
            var shown = !string.IsNullOrEmpty( result.DisplayString ) ? result.DisplayString : Path.GetFileName( path );
            Notify( $"已打开 {shown}¦Opened {shown}" );
        }
        return manager;
    }

    internal static FileManagerBase FirstManager( FileManagerGroupBase group ) {
        // FileManagerGroup<M, …>.Managers is a List<M> of FileManagerBase; reach it without knowing M.
        var field = group.GetType().GetField( "Managers", BindingFlags.Public | BindingFlags.Instance );
        if( field?.GetValue( group ) is not System.Collections.IList managers ) return null;
        if( managers.Count == 0 ) group.NewWindow();
        return managers.Count > 0 ? managers[0] as FileManagerBase : null;
    }

    internal bool OpenLocalFileDialog() {
        var path = NativeDialogs.OpenFile( Hwnd, "FFXIV 文件与工程¦FFXIV files & projects", "*.vfxproj;*.vfxworkspace;*.pmp;*.avfx;*.tmb;*.pap;*.scd;*.eid;*.atch;*.uld;*.phyb;*.sklb;*.skp;*.kdb;*.pbd;*.shpk;*.shcd;*.mtrl;*.mdl;*.atex;*.tex;*.json" );
        if( path == null ) return false;
        OpenLocalFile( path );
        return true;
    }

    private void DrawOpenGameDialog() {
        if( OpenGameDialog ) {
            Gui.OpenPopup( "打开游戏文件¦Open game file" );
            OpenGameDialog = false;
            RefreshSearch();
        }

        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowSize( new Vector2( 760, 520 ) * ImGuiHelpers.GlobalScale, ImGuiCond.Appearing );
        ImGui.SetNextWindowPos( viewport.WorkPos + viewport.WorkSize * 0.5f, ImGuiCond.Appearing, new Vector2( 0.5f, 0.5f ) );
        var open = true;
        if( !Gui.BeginPopupModal( "打开游戏文件¦Open game file", ref open ) ) return;

        Gui.TextDisabled( "输入完整游戏路径直接打开，或按分类/格式快速检索全部 17 种 FFXIV 游戏文件¦Type a full game path, or filter and search all 17 FFXIV file formats" );
        var sc = ImGuiHelpers.GlobalScale;

        // Quick source category shortcuts (matching Figma Screen 15!)
        if( Gui.SmallButton( "特效 vfx/¦Effects" ) ) { GameExtension = "avfx"; GameSearch = "vfx/"; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "动作 pap/¦Anims" ) ) { GameExtension = "pap"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "技能 tmb/¦Skills" ) ) { GameExtension = "tmb"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "骨骼 sklb/¦Skeletons" ) ) { GameExtension = "sklb"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "物理 phyb/¦Physics" ) ) { GameExtension = "phyb"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "材质 mtrl/¦Materials" ) ) { GameExtension = "mtrl"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "着色器 shpk/¦Shaders" ) ) { GameExtension = "shpk"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "音效 scd/¦Sounds" ) ) { GameExtension = "scd"; GameSearch = ""; RefreshSearch(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "角色实时树…¦Character…" ) ) { ImGui.CloseCurrentPopup(); OpenCharacter(); }
        ImGui.SameLine();
        if( Gui.SmallButton( "模组库…¦Mods…" ) ) { ImGui.CloseCurrentPopup(); OpenLibrary(); }

        ImGui.SetNextItemWidth( -230 * sc );
        if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
        var changed = Gui.InputTextWithHint( "##search", "例如 abl_brs004 / c0701 / character.shpk，或粘贴完整路径¦e.g. abl_brs004 / c0701 / character.shpk", ref GameSearch, 512 );
        ImGui.SameLine();
        ImGui.SetNextItemWidth( 105 * sc );
        if( Gui.BeginCombo( "##ext", GameExtension == "" ? "全部¦all" : "." + GameExtension ) ) {
            foreach( var ext in new[] { "", "avfx", "pap", "tmb", "scd", "sklb", "phyb", "eid", "atch", "skp", "pbd", "kdb", "mtrl", "mdl", "shpk", "shcd", "uld", "atex", "tex" } ) {
                if( Gui.Selectable( ext == "" ? "全部¦all" : "." + ext, ext == GameExtension ) ) { GameExtension = ext; changed = true; }
            }
            ImGui.EndCombo();
        }
        if( changed ) RefreshSearch();

        var exact = GameSearch.Trim().Contains( '/' ) && Dalamud.GameFileExists( GameSearch.Trim() );
        ImGui.SameLine();
        ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
        if( Gui.Button( "读取打开¦Load" ) || ( exact && ImGui.IsKeyPressed( ImGuiKey.Enter ) ) ) {
            var target = exact ? GameSearch.Trim() : SelectedGamePath;
            if( !string.IsNullOrEmpty( target ) ) {
                OpenGameFile( target );
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.PopStyleColor();

        Gui.TextDisabled( exact ? "✓ 游戏中存在该路径¦path exists in the game" : $"{GameResults.Count}{( GameResults.Count >= 500 ? "+" : "" )} 条结果¦{GameResults.Count}{( GameResults.Count >= 500 ? "+" : "" )} results" );
        if( ImGui.BeginChild( "##results", new Vector2( 0, 0 ), ImGuiChildFlags.Borders ) ) {
            foreach( var path in GameResults ) {
                if( Gui.Selectable( path, path == SelectedGamePath, ImGuiSelectableFlags.AllowDoubleClick ) ) {
                    SelectedGamePath = path;
                    if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) {
                        OpenGameFile( path );
                        ImGui.CloseCurrentPopup();
                    }
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    private void DrawGroupedFormatMenu() {
        var groups = new (string Header, (string Label, string Ext, IFileManagerGroup? Group)[] Items)[] {
            ("一、特效与贴图¦Effects & Textures", [
                ("特效 (.avfx)¦Effects (.avfx)", "avfx", Plugin.AvfxManager),
                ("贴图 (.atex/.tex)¦Textures (.atex/.tex)", "tex", Plugin.TextureManager),
            ]),
            ("二、动作、技能与音效¦Animation, Skill & Audio", [
                ("动作 (.pap)¦Animations (.pap)", "pap", Plugin.PapManager),
                ("技能时间轴 (.tmb)¦Skill timelines (.tmb)", "tmb", Plugin.TmbManager),
                ("音效包 (.scd)¦Sounds (.scd)", "scd", Plugin.ScdManager),
            ]),
            ("三、骨骼、物理与绑定¦Skeleton, Physics & Rig", [
                ("基础骨骼 (.sklb)¦Skeletons (.sklb)", "sklb", Plugin.SklbManager),
                ("物理摆动 (.phyb)¦Physics (.phyb)", "phyb", Plugin.PhybManager),
                ("特效绑定点 (.eid)¦Bind points (.eid)", "eid", Plugin.EidManager),
                ("武器挂点 (.atch)¦Attachments (.atch)", "atch", Plugin.AtchManager),
                ("骨架参数 (.skp)¦Skeleton params (.skp)", "skp", Plugin.SkpManager),
                ("体型变形 (.pbd)¦Bone deformers (.pbd)", "pbd", Plugin.PbdManager),
                ("骨骼驱动 (.kdb)¦Kinedrivers (.kdb)", "kdb", Plugin.KdbManager),
            ]),
            ("四、着色器、材质、模型与界面¦Shader, Material, Model & UI", [
                ("材质 (.mtrl)¦Materials (.mtrl)", "mtrl", Plugin.MtrlManager),
                ("着色器包 (.shpk)¦Shader packages (.shpk)", "shpk", Plugin.ShpkManager),
                ("单着色器 (.shcd)¦Shaders (.shcd)", "shcd", Plugin.ShcdManager),
                ("3D 模型 (.mdl)¦Models (.mdl)", "mdl", Plugin.MdlManager),
                ("游戏界面 (.uld)¦UI layouts (.uld)", "uld", Plugin.UldManager),
            ]),
        };
        foreach( var (header, items) in groups ) {
            Gui.TextDisabled( header );
            foreach( var (label, ext, group) in items ) {
                if( group == null ) continue;
                if( Gui.MenuItem( "  " + label, "", group.AnyWindowsOpen() ) ) {
                    group.Show();
                    if( Gui.Modern && group is FileManagerGroupBase editors ) FirstManager( editors )?.BringToFront();
                }
            }
        }
    }

    private void RefreshSearch() {
        GameResults = PathIndex.Search( GameSearch.Trim().Contains( '/' ) ? GameSearch.Trim() : GameSearch, GameExtension ).Take( 500 ).ToList();
    }
}

/// <summary>Win32 common open-file dialog.</summary>
internal static unsafe class NativeDialogs {
    [StructLayout( LayoutKind.Sequential, CharSet = CharSet.Unicode )]
    private struct OPENFILENAME {
        public int lStructSize;
        public nint hwndOwner;
        public nint hInstance;
        public string lpstrFilter;
        public nint lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public nint lpstrFile;
        public int nMaxFile;
        public nint lpstrFileTitle;
        public int nMaxFileTitle;
        public string lpstrInitialDir;
        public string lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string lpstrDefExt;
        public nint lCustData;
        public nint lpfnHook;
        public string lpTemplateName;
        public nint pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport( "comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetOpenFileNameW" )]
    private static extern bool GetOpenFileName( ref OPENFILENAME ofn );

    [DllImport( "comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetSaveFileNameW" )]
    private static extern bool GetSaveFileName( ref OPENFILENAME ofn );

    /// <summary>Asks where to save; Windows confirms before an existing file is chosen.</summary>
    public static string SaveFile( nint owner, string description, string extension, string name ) => Show( owner, description, "*." + extension, name, extension );

    public static string OpenFile( nint owner, string description, string patterns ) => Show( owner, description, patterns, "", null );

    /// <summary>One or more files.</summary>
    public static List<string> OpenFiles( nint owner, string description, string patterns ) {
        if( Show( owner, description, patterns, "", null, true ) is not { } picked ) return [];
        var parts = picked.Split( '\0' ); // a folder and names, or one full path
        return parts.Length == 1 ? [.. parts] : [.. parts.Skip( 1 ).Select( p => Path.Combine( parts[0], p ) )];
    }

    [ComImport, Guid( "DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7" )]
    private class FolderPicker;

    [ComImport, Guid( "42f85136-db7e-439c-85f1-e4075d135fc8" ), InterfaceType( ComInterfaceType.InterfaceIsIUnknown )]
    private interface IFileDialog {
        [PreserveSig] int Show( nint owner );
        void SetFileTypes( uint count, nint types );
        void SetFileTypeIndex( uint index );
        void GetFileTypeIndex( out uint index );
        void Advise( nint events, out uint cookie );
        void Unadvise( uint cookie );
        void SetOptions( uint options );
        void GetOptions( out uint options );
        void SetDefaultFolder( nint item );
        void SetFolder( nint item );
        void GetFolder( out nint item );
        void GetCurrentSelection( out nint item );
        void SetFileName( [MarshalAs( UnmanagedType.LPWStr )] string name );
        void GetFileName( [MarshalAs( UnmanagedType.LPWStr )] out string name );
        void SetTitle( [MarshalAs( UnmanagedType.LPWStr )] string title );
        void SetOkButtonLabel( [MarshalAs( UnmanagedType.LPWStr )] string text );
        void SetFileNameLabel( [MarshalAs( UnmanagedType.LPWStr )] string label );
        void GetResult( out IShellItem item );
    }

    [ComImport, Guid( "43826d1e-e718-42ee-bc55-a1e261c37bfe" ), InterfaceType( ComInterfaceType.InterfaceIsIUnknown )]
    private interface IShellItem {
        void BindToHandler( nint context, ref Guid handler, ref Guid id, out nint result );
        void GetParent( out IShellItem parent );
        void GetDisplayName( uint form, [MarshalAs( UnmanagedType.LPWStr )] out string name );
    }

    public static string OpenFolder( nint owner, string title ) {
        var dialog = ( IFileDialog )new FolderPicker();
        try {
            dialog.GetOptions( out var options );
            dialog.SetOptions( options | 0x20 | 0x40 | 0x8 ); // PICKFOLDERS, FORCEFILESYSTEM, NOCHANGEDIR
            dialog.SetTitle( Gui.T( title ) );
            if( dialog.Show( owner ) != 0 ) return null;
            dialog.GetResult( out var item );
            item.GetDisplayName( 0x80058000, out var path );
            return path;
        }
        finally { Marshal.ReleaseComObject( dialog ); }
    }

    private static string Show( nint owner, string description, string patterns, string name, string saveAs, bool many = false ) {
        var size = many ? 65536 : 4096;
        var buffer = Marshal.AllocHGlobal( size * 2 );
        try {
            foreach( var c in Path.GetInvalidFileNameChars() ) name = name.Replace( c, '_' );
            Marshal.Copy( ( name + ( char )0 ).ToCharArray(), 0, buffer, name.Length + 1 );
            var ofn = new OPENFILENAME {
                lStructSize = Marshal.SizeOf<OPENFILENAME>(),
                hwndOwner = owner,
                lpstrFilter = $"{Gui.T( description )}\0{patterns}\0所有文件 All files\0*.*\0\0",
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = size,
                lpstrDefExt = saveAs,
                Flags = 0x00000800 | 0x00080000 | 0x00000008 | ( saveAs == null ? 0x00001000 : 0x00000002 ) | ( many ? 0x200 : 0 ), // ALLOWMULTISELECT, PATHMUSTEXIST | EXPLORER | NOCHANGEDIR, FILEMUSTEXIST or OVERWRITEPROMPT
            };
            return ( saveAs == null ? GetOpenFileName( ref ofn ) : GetSaveFileName( ref ofn ) ) ? many ? Marshal.PtrToStringUni( buffer, size ) is var all ? all[..all.IndexOf( "\0\0", StringComparison.Ordinal )] : null : Marshal.PtrToStringUni( buffer ) : null;
        }
        finally {
            Marshal.FreeHGlobal( buffer );
        }
    }
}
