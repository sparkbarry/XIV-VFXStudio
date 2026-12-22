using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Picking bones on the character where several lie over each other: clicking the same spot again goes to the next one, and a
/// right click lists them all.
/// </summary>
internal sealed partial class PoseWindow {
    /// <summary>The bones under the mouse this frame, nearest first: the controllers it touches, then the dots.</summary>
    private readonly List<(string Bone, float Distance)> UnderMouse = [];
    private (Vector2 Mouse, string Bone)? LastPick;
    private List<string> RightList = [];
    private Vector2? RightFrom;

    private List<string> PickList() => [.. UnderMouse.OrderBy( u => u.Distance ).Select( u => u.Bone ).Distinct()];

    /// <summary>A click in the preview on a bone. On the spot of the last click it takes the bone after that one.</summary>
    private void Pick( string bone ) {
        var mouse = ImGui.GetMousePos();
        var add = ImGui.GetIO().KeyCtrl;
        if( !add && Gui.Modern && LastPick is { } last && Vector2.Distance( last.Mouse, mouse ) < 4 * ImGuiHelpers.GlobalScale && last.Bone == Bone && PickList() is { Count: > 1 } list && list.IndexOf( last.Bone ) is >= 0 and var at ) bone = list[( at + 1 ) % list.Count];
        LastPick = (mouse, bone);
        Choose( bone, add );
    }

    /// <summary>What the panel's button under the mouse stands for, on the character.</summary>
    private void DrawPanelOver( ImDrawListPtr draw, ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        foreach( var bone in PanelOver ) {
            if( skeleton.IndexOf( bone ) < 0 || preview.ScreenOf( caster.Bone( bone ) ) is not { } at ) continue;
            draw.AddCircle( at, 8 * s, 0xFFFFFFFF, 0, 2.2f * s );
            draw.AddCircleFilled( at, 3.5f * s, 0xFFFFFFFF );
            if( PanelOver.Length == 1 ) draw.AddText( at + new Vector2( 12, -8 ) * s, 0xFFFFFFFF, BoneNames.Of( bone ) ?? bone );
        }
    }

    /// <summary>A right click that is not a drag of the camera: every bone there, to choose from.</summary>
    private void RightClickList( bool hovered ) {
        var mouse = ImGui.GetMousePos();
        if( hovered && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) && !Gizmo.Dragging ) RightFrom = mouse;
        if( RightFrom is { } from && !ImGui.IsMouseDown( ImGuiMouseButton.Right ) ) {
            RightFrom = null;
            if( Vector2.Distance( from, mouse ) < 4 * ImGuiHelpers.GlobalScale && PickList() is { Count: > 0 } list ) {
                RightList = list;
                ImGui.OpenPopup( "##bonesunder" );
            }
        }
        if( !ImGui.BeginPopup( "##bonesunder" ) ) return;
        Gui.TextDisabled( "鼠标下的骨骼¦Bones under the mouse" );
        foreach( var bone in RightList ) {
            if( ImGui.Selectable( $"{BoneNames.Full( bone )}##{bone}", Chosen.Contains( bone ) ) ) Choose( bone, ImGui.GetIO().KeyCtrl );
            if( ImGui.IsItemHovered() ) PanelOver = [bone];
        }
        ImGui.Separator();
        if( ImGui.MenuItem( $"{Gui.T( "改控制器的样子¦Change the controller's look" )}：{BoneNames.Of( RightList[0] ) ?? RightList[0]}…" ) ) EditLook( RightList[0] );
        ImGui.EndPopup();
    }

    /// <summary>The first bone that hangs from the chosen one, for going down a chain with the keyboard.</summary>
    private void ChooseChild() {
        if( Bone == null || Skeleton is not { } skeleton || skeleton.IndexOf( Bone ) is not ( >= 0 and var i ) ) return;
        var children = Enumerable.Range( i + 1, skeleton.Count - i - 1 ).Where( c => skeleton.Parents[c] == i ).Select( c => skeleton.Names[c] ).ToList();
        // On from the hand to a finger rather than to what the hand holds
        if( ( children.FirstOrDefault( c => BoneLayout.PageOf( c ) == BoneLayout.PageOf( Bone ) ) ?? children.FirstOrDefault() ) is { } child ) Choose( child, false );
    }
}
