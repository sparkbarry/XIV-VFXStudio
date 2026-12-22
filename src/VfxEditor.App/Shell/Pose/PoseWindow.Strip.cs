using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Under the preview while posing: the tools, their axes and auto key, then the chosen bone's three values, as effects have theirs.</summary>
internal sealed partial class PoseWindow {
    private void Strip() {
        if( Skeleton is not { } skeleton ) return;
        var s = ImGuiHelpers.GlobalScale;
        // Short words where the column is narrow, so that it stays one row
        var tight = ImGui.GetContentRegionAvail().X < 900 * s;
        void Tool( FontAwesomeIcon icon, string name, string key, PoseGizmo.Tool tool ) {
            var on = Gizmo.Mode == tool;
            if( CompactPill( tight ? $"{icon.ToIconString()}###strip{key}" : $"{icon.ToIconString()} {name.Split( '¦' )[0]} {key}¦{icon.ToIconString()} {name.Split( '¦' )[1]} {key}###strip{key}", on ) ) Gizmo.Mode = tool;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{name.Split( '¦' )[0]}（{key}）；在预览里按 {key} 可以直接用鼠标拖¦{name.Split( '¦' )[1]} ({key}); press {key} over the preview to drag with the mouse alone" );
            ImGui.SameLine( 0, 3 * s );
        }
        Tool( FontAwesomeIcon.SyncAlt, "旋转¦Rotate", "R", PoseGizmo.Tool.Rotate );
        Tool( FontAwesomeIcon.ArrowsAlt, "移动¦Move", "G", PoseGizmo.Tool.Move );
        Tool( FontAwesomeIcon.ExpandArrowsAlt, "缩放¦Scale", "S", PoseGizmo.Tool.Scale );
        ImGui.SameLine( 0, 10 * s );
        foreach( var (space, name, tip) in new[] { (PoseGizmo.Space.Local, "本地¦Local", "沿骨骼自己的轴¦Along the bone's own axes"), (PoseGizmo.Space.Parent, "父级¦Parent", "沿上一节骨骼的轴¦Along its parent's axes"), (PoseGizmo.Space.World, "世界¦World", "沿场景的轴¦Along the scene's axes") } ) {
            if( CompactPill( $"{name}###space{space}", Gizmo.Frame == space ) ) Gizmo.Frame = space;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{Gui.T( tip )}{Gui.T( "（T 切换）¦ (T switches)" )}" );
            ImGui.SameLine( 0, 3 * s );
        }
        ImGui.SameLine( 0, 10 * s );
        if( CompactPill( $"{FontAwesomeIcon.Circle.ToIconString()} 自动关键帧¦{FontAwesomeIcon.Circle.ToIconString()} Auto key###posekey", AutoKey, Playback.RecordColorV ) ) AutoKey = !AutoKey;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "开：改动在当前帧打关键帧。关：整段都跟着改¦On: changes are keyed at this frame. Off: they change the whole motion" );
        ImGui.SameLine( 0, 10 * s );
        var side = Follows.First( f => f.Side == Follow );
        if( CompactPill( tight ? $"{side.Icon.ToIconString()}###otherside" : $"{side.Icon.ToIconString()} {side.Name.Split( '¦' )[0]}¦{side.Icon.ToIconString()} {side.Name.Split( '¦' )[1]}###otherside", Follow != PoseTools.Side.None, Modern.Purple ) ) ImGui.OpenPopup( "##stripside" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{Gui.T( "另一侧的骨骼怎么跟着动（M 键切换）¦How the other side's bone follows (M switches)" )}\n{Gui.T( side.Tip )}" );
        if( ImGui.BeginPopup( "##stripside" ) ) {
            foreach( var (choice, _, name, tip) in Follows ) {
                if( ImGui.Selectable( Gui.T( name ), Follow == choice ) ) Follow = choice;
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( Gui.T( tip ) );
            }
            ImGui.EndPopup();
        }
        if( Chosen.Count > 1 ) {
            ImGui.SameLine( 0, 3 * s );
            if( CompactPill( Together ? $"一起动 {Chosen.Count}¦Together {Chosen.Count}###together" : "只动一根¦One only###together", Together, Modern.Amber ) ) Together = !Together;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "选中的骨骼一起转同样的量，还是只动第一根¦Whether the chosen bones all turn by the same amount, or only the first" );
        }

        var bone = Bone != null && skeleton.IndexOf( Bone ) >= 0 ? Bone : null;
        ImGui.BeginDisabled( bone == null );
        var now = bone == null ? default : PoseLayer.At( bone, Frame );
        var (turn, move, size) = (now.Turn, now.Move, Vector3.One + now.Size);
        var labels = new[] { "旋转°¦Rot°", "移动¦Move", "缩放¦Scale" };
        var room = ( ImGui.GetContentRegionAvail().X - labels.Sum( l => ImGui.CalcTextSize( Gui.T( l ) ).X ) - 5 * ImGui.GetStyle().ItemSpacing.X ) / 3;
        var changed = false;
        void Value( int i, ref Vector3 value, string format ) {
            if( i > 0 ) ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Gui.TextUnformatted( labels[i] );
            ImGui.SameLine();
            ImGui.SetNextItemWidth( room );
            changed |= Scrub.Float3( $"##strip{i}", ref value, format );
        }
        Value( 0, ref turn, "%.1f" );
        Value( 1, ref move, "%.3f" );
        Value( 2, ref size, "%.2f" );
        ImGui.EndDisabled();
        if( bone != null && changed ) Edit( skeleton, now, new( turn, move, size - Vector3.One ) );
    }

    /// <summary>A change typed or dragged in a field: one step to undo, however long the drag.</summary>
    private void Edit( Standalone.Core.HavokSkeleton skeleton, PoseLayer.Change before, PoseLayer.Change after ) {
        if( !Editing ) PoseLayer.Remember();
        Editing = true;
        Apply( skeleton, before, after );
    }
}
