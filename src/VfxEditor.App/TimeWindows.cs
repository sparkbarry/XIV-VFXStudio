using Dalamud.Interface;
using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Data.Command;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The effect's timeline across the bottom. A row chosen here shows its emitter's settings on the right.</summary>
internal sealed class TimelineWindow( EffectSelection selection ) {
    public const string Title = "时间轴¦Timeline###EffectTimeline";
    public bool IsOpen;
    private AvfxFile? File;
    private AvfxTimeline? Shown;
    private AvfxNode? Seen;
    /// <summary>Starts moving (1), rotating (2) or scaling (3) in the preview.</summary>
    public Action<int>? Transform;
    public Action? OpenGame, NewEffect;

    /// <summary>Layers (bars and keyframes, as After Effects has them), the curves' graph, or the timeline's own settings.</summary>
    private enum View { Layers, Graph, Settings }
    private View Mode = View.Layers;
    private LayerView? layers;
    private CurveGraph? graph;
    private LayerView Layers => layers ??= new LayerView( selection ) { ShowGraph = node => { selection.Set( [node] ); Mode = View.Graph; } };
    private CurveGraph Graph => graph ??= new CurveGraph( selection );

    public void Draw() {
        if( Gui.Modern && IsOpen ) Playback.TimelineBelow = true;
        // The graph is here now: the curve editors in the settings pages send people to it
        Playback.CurvesBelow = Gui.Modern && IsOpen;
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 1200, 420 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen, ImGuiWindowFlags.NoScrollbar ) ) {
            if( selection.File is { } file ) {
                ModeButtons();
                // Every view starts with the play bar, on this same line
                if( Mode == View.Settings ) DrawBody( file );
                else {
                    if( Mode == View.Layers ) Playback.DrawBar();
                    using( new CommandRaii( file.Command ) ) {
                        if( Mode == View.Layers ) Layers.Draw( file );
                        else Graph.Draw();
                    }
                }
            }
            else {
                ImGui.Spacing();
                Modern.Hint( FontAwesomeIcon.Film, "打开或新建一个特效后，这里会按时间列出它的发射器、粒子和关键帧¦Open or create an effect, and its emitters, particles and keyframes are laid out here in time", Modern.Blue );
                ImGui.Spacing();
                if( OpenGame != null && Modern.Primary( FontAwesomeIcon.FolderOpen, "读取游戏特效 (Ctrl+G)¦Open game VFX (Ctrl+G)", Modern.Blue ) ) OpenGame();
                if( NewEffect != null ) {
                    ImGui.SameLine();
                    if( Modern.Secondary( FontAwesomeIcon.Plus, "新建空白特效¦New blank VFX" ) ) NewEffect();
                }
            }
        }
        ImGui.End();
    }

    /// <summary>Shows the graph (the curves' own window used to).</summary>
    public void ShowGraphView() { IsOpen = true; Mode = View.Graph; }

    private void ModeButtons() {
        var style = ImGui.GetStyle();
        ImGui.PushStyleVar( ImGuiStyleVar.ItemSpacing, new Vector2( 4, style.ItemSpacing.Y ) );
        void One( View view, string text, string help ) {
            var active = Mode == view;
            if( active ) {
                ImGui.PushStyleColor( ImGuiCol.Button, Gui.Accent );
                ImGui.PushStyleColor( ImGuiCol.ButtonHovered, Gui.AeBlueActive );
            }
            else {
                ImGui.PushStyleColor( ImGuiCol.Button, Gui.AeInputBg );
                ImGui.PushStyleColor( ImGuiCol.ButtonHovered, style.Colors[( int )ImGuiCol.ButtonHovered] );
            }
            if( ImGui.Button( Gui.T( text ) + $"##mode{( int )view}" ) ) Mode = view;
            ImGui.PopStyleColor( 2 );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( help );
            ImGui.SameLine();
        }
        One( View.Layers, "图层¦Layers", "每个发射器一行，展开看数据、动画、UV 集、贴图和关键帧¦A row per emitter, opened to Data, Animation, UV sets, Textures and keyframes" );
        One( View.Graph, "图表¦Graph", "选中的发射器和粒子的曲线画在一张图里¦The curves of what is selected in one graph" );
        One( View.Settings, "时间轴¦Timeline", "时间轴条与参数、项目参数、片段设置¦Timeline bars, timeline parameters, item parameters and clips" );
        ImGui.PopStyleVar();
        ImGui.TextDisabled( "|" );
        ImGui.SameLine();
    }

    private static bool Plays( AvfxTimelineItem item, AvfxNode node ) => item.EmitterSelect.Selected is { } emitter && ( emitter == node || emitter.Particles.Any( p => p.ParticleSelect.Selected == node ) ) || item.EffectorSelect.Selected == node && node != null;

    private void DrawBody( AvfxFile file ) {
        var all = file.Main.Timelines;
        if( file != File || Shown == null || !all.Contains( Shown ) ) (File, Shown, Seen) = (file, all.FirstOrDefault( t => t.Items.Count > 0 ) ?? all.FirstOrDefault(), null);
        // What was chosen elsewhere is marked here too.
        if( selection.Active is { } active && active != Seen ) {
            if( active is AvfxTimeline timeline ) Shown = timeline;
            else if( Shown?.Items.Any( i => Plays( i, active ) ) != true && all.FirstOrDefault( t => t.Items.Any( i => Plays( i, active ) ) ) is { } holder ) Shown = holder;
            if( Shown?.Items.FirstOrDefault( i => Plays( i, active ) ) is { } row ) Shown.ItemSplit.Selected = row;
        }
        Seen = selection.Active;
        if( Shown == null ) { Gui.TextDisabled( "这个特效没有时间轴¦This effect has no timeline" ); return; }

        if( all.Count > 1 ) {
            ImGui.SetNextItemWidth( 170 * ImGuiHelpers.GlobalScale );
            if( Gui.BeginCombo( "##timeline", EffectSelection.NameOf( Shown ) ) ) {
                foreach( var timeline in all ) if( ImGui.Selectable( $"{EffectSelection.NameOf( timeline )}##{timeline.GetIdx()}", timeline == Shown ) ) Shown = timeline;
                ImGui.EndCombo();
            }
            ImGui.SameLine();
        }
        Playback.DrawBar();

        var split = Shown.ItemSplit;
        var before = split.Selected;
        var flags = ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp;
        if( !ImGui.BeginTable( "##columns", 2, flags, ImGui.GetContentRegionAvail() ) ) return;
        ImGui.TableSetupColumn( "##bars", ImGuiTableColumnFlags.WidthStretch, 0.68f );
        ImGui.TableSetupColumn( "##settings", ImGuiTableColumnFlags.WidthStretch, 0.32f );
        ImGui.TableNextRow( 0, ImGui.GetContentRegionAvail().Y );
        using( new CommandRaii( file.Command ) ) {
            // Left: the rows of the timeline (#18: clean view without redundant scheduler column or bottom jump buttons)
            ImGui.TableNextColumn();
            ImGui.BeginChild( "##barsChild" );
            ImGui.PushID( Shown.GetIdx() );
            Playback.BarsOnly = true;
            try { Playback.InPanel( split.Draw ); }
            finally { Playback.BarsOnly = false; }
            ImGui.PopID();
            ImGui.EndChild();
            var item = split.Selected;

            // Right: the timeline's settings, the chosen row's, and the clips
            ImGui.TableNextColumn();
            ImGui.PushID( "settings" + Shown.GetIdx() );
            if( ImGui.BeginTabBar( "##tabs" ) ) {
                if( Gui.BeginTabItem( "时间轴参数¦Timeline" ) ) {
                    ImGui.BeginChild( "##t" );
                    Shown.DrawSettings();
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                if( Gui.BeginTabItem( "项目参数¦Item", item != null && item != before ? ImGuiTabItemFlags.SetSelected : 0 ) ) {
                    ImGui.BeginChild( "##i" );
                    if( item != null ) item.Draw();
                    else Gui.TextDisabled( "在左侧选一行¦Choose a row on the left" );
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                if( Gui.BeginTabItem( "片段¦Clips" ) ) {
                    ImGui.BeginChild( "##c" );
                    Shown.ClipSplit.Draw();
                    ImGui.EndChild();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
        if( split.Selected is { } chosen && chosen != before && ( ( AvfxNode? )chosen.EmitterSelect.Selected ?? chosen.EffectorSelect.Selected ) is { } node && !Plays( chosen, selection.Active! ) ) {
            selection.Set( [node] );
            Seen = node;
        }
    }
}

/// <summary>The curves of the selected particle or emitter, across the bottom.</summary>
internal sealed class CurvesWindow( EffectSelection selection ) {
    public const string Title = "曲线¦Curves###EffectCurves";
    public bool IsOpen;
    private bool List;
    private readonly CurveGraph Graph = new( selection );

    public void Draw() {
        Playback.CurvesBelow = Gui.Modern && IsOpen;
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 1200, 420 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen, ImGuiWindowFlags.NoScrollbar ) ) {
            if( Gui.RadioButton( "图表¦Graph", !List ) ) List = false;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "所有曲线画在一张图里，像 Spine 的图表¦Every curve in one graph, as in Spine" );
            ImGui.SameLine();
            if( Gui.RadioButton( "逐条¦One by one", List ) ) List = true;
            ImGui.SameLine();
            var curves = selection.Active switch { AvfxParticle p => p.AnimationSplitDisplay, AvfxEmitter e => e.AnimationSplitDisplay, _ => null };
            if( selection.File == null ) {
                ImGui.NewLine();
                Gui.TextDisabled( "先打开一个特效¦Open an effect first" );
            }
            else if( !List ) {
                ImGui.NewLine();
                using( new CommandRaii( selection.File.Command ) ) Graph.Draw();
            }
            else if( curves == null ) Gui.TextDisabled( "选中一个粒子或发射器，这里显示它的曲线¦Select a particle or an emitter to see its curves" );
            else {
                var node = selection.Active!;
                Gui.TextUnformatted( EffectSelection.NameOf( node ) );
                ImGui.SameLine();
                Playback.DrawBar();
                Playback.Drawing = node;
                ImGui.PushID( node.GetWorkspaceId() );
                using( new CommandRaii( selection.File!.Command ) ) Playback.InPanel( curves.Draw );
                ImGui.PopID();
            }
        }
        ImGui.End();
    }
}
