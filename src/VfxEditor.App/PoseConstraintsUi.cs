using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Constraints, as Blender's: a card to add a look at, a follow or a copied turn and set their weight, and in the
/// preview a green dot for each look-at point, dragged in the view.
/// </summary>
internal sealed partial class PoseWindow {
    private static readonly string[] KindNames = ["看向¦Look at", "跟随骨骼¦Follow a bone", "复制旋转¦Copy the turn"];
    private static readonly string[] KindTips = [
        "骨骼一直朝着一个点或另一根骨骼（头和眼睛跟着目标转）。点可以在预览里拖动¦The bone keeps pointing at a point or another bone (a head or eyes following something). Drag the point in the preview",
        "骨骼（或手脚的 IK 目标）保持和另一根骨骼现在的相对位置：手扶在腰上，身体怎么转都不离开¦The bone (or a hand's or foot's IK target) keeps where it is now against another bone: a hand on the hip stays there however the body turns",
        "只保持相对旋转：例如右手跟着左手一起转¦Keeps only the turn against it: the right hand turns along with the left, say",
    ];
    private int NewKind;
    private string? NewOwner, NewTarget;
    private string ConstraintSearch = "";
    private int? PointDrag;
    private Vector2 PointMouse;
    private Vector3 PointFrom;
    private int? PointHovered;

    private void ConstraintsCard( ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var list = PoseConstraints.List;
        if( ShowCard == "constraints" ) ImGui.SetNextItemOpen( true );
        if( !ImGui.CollapsingHeader( $"{FontAwesomeIcon.Link.ToIconString()}  {Gui.T( "约束¦Constraints" )}{( list.Count > 0 ? $" ({list.Count})" : "" )}###constraints" ) ) return;
        if( ShowCard == "constraints" ) { ImGui.SetScrollHereY( 0 ); ShowCard = null; }
        var s = ImGuiHelpers.GlobalScale;
        var labelWidth = Math.Max( ImGui.CalcTextSize( Gui.T( "约束¦Kind" ) ).X, Math.Max( ImGui.CalcTextSize( Gui.T( "骨骼¦Bone" ) ).X, ImGui.CalcTextSize( Gui.T( "目标¦Target" ) ).X ) ) + 10 * s;
        var fieldWidth = Math.Max( 80 * s, ImGui.GetContentRegionAvail().X - labelWidth );

        Label( "约束¦Kind", labelWidth );
        ImGui.SetNextItemWidth( fieldWidth );
        if( ImGui.BeginCombo( "##kind", Gui.T( KindNames[NewKind] ) ) ) {
            for( var k = 0; k < KindNames.Length; k++ ) {
                if( ImGui.Selectable( Gui.T( KindNames[k] ), k == NewKind ) ) NewKind = k;
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( KindTips[k] );
            }
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( KindTips[NewKind] );

        // The bone it moves: the chosen one by default; a follow can move an IK chain's target too
        var owner = NewOwner ?? Bone;
        Label( "骨骼¦Bone", labelWidth );
        ImGui.SetNextItemWidth( fieldWidth );
        if( ImGui.BeginCombo( "##owner", owner == null ? Gui.T( "（先选一根骨骼）¦(choose a bone)" ) : Named( owner ), ImGuiComboFlags.HeightLarge ) ) {
            if( NewKind == 1 ) foreach( var track in PoseIk.Tracks ) if( ImGui.Selectable( Gui.T( PoseIk.Label( track ) ), track == owner ) ) NewOwner = track;
            BonePicker( skeleton, owner, b => NewOwner = b );
            ImGui.EndCombo();
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "默认是现在选中的骨骼。跟随也可以选手脚的 IK（先在 IK 卡片里加上）¦The chosen bone by default. A follow can take a hand's or foot's IK (add it in the IK card first)" );

        Label( "目标¦Target", labelWidth );
        ImGui.SetNextItemWidth( fieldWidth );
        var pointOk = NewKind == 0;
        if( !pointOk && NewTarget == null ) NewTarget = "j_kosi";
        if( ImGui.BeginCombo( "##target", NewTarget == null ? Gui.T( "预览里的一个点¦A point in the preview" ) : Named( NewTarget ), ImGuiComboFlags.HeightLarge ) ) {
            if( pointOk && ImGui.Selectable( Gui.T( "预览里的一个点（绿色圆点，可拖动）¦A point in the preview (the green dot, dragged)" ), NewTarget == null ) ) NewTarget = null;
            BonePicker( skeleton, NewTarget, b => NewTarget = b );
            ImGui.EndCombo();
        }

        var ready = owner != null && ( NewTarget == null ? pointOk : NewTarget != owner ) && caster.Pose != null;
        if( Modern.Primary( FontAwesomeIcon.Plus, "添加约束¦Add constraint", Modern.Blue, ready ) && ready ) {
            PoseLayer.Remember();
            var model = caster.Pose!;
            var made = NewKind == 0
                ? PoseConstraints.LookAt( skeleton, model, owner!, NewTarget ?? "" )
                : PoseConstraints.Hold( skeleton, model, owner!, NewTarget!, NewKind == 2, Frame );
            list.Add( made );
            NewOwner = null;
            PoseLayer.Touch();
            Changed();
            Say( $"已添加：{Gui.T( PoseConstraints.Label( made ) )}¦Added: {Gui.T( PoseConstraints.Label( made ) )}" );
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "跟随和复制旋转记住的是现在这一刻的相对位置，所以先摆好再添加¦Follow and copy turn keep how things are right now, so pose first, then add" );

        if( list.Count == 0 ) {
            Modern.Hint( "还没有约束。例如：选中头 j_kao，约束选“看向”，目标选“预览里的一个点”，然后在预览里拖绿色圆点。¦No constraints yet. For one: choose the head j_kao, Look at, A point in the preview, then drag the green dot in the preview." );
            return;
        }
        ImGui.Spacing();
        for( var n = 0; n < list.Count; n++ ) {
            var c = list[n];
            ImGui.PushID( $"constraint{n}" );
            var on = c.On;
            if( ImGui.Checkbox( "##on", ref on ) ) { PoseLayer.Remember(); c.On = on; PoseLayer.Touch(); Changed(); }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "开关这个约束¦Turn this constraint on or off" );
            ImGui.SameLine();
            var deleteWidth = ImGui.GetFrameHeight() + 10 * s;
            var weightWidth = 64 * s;
            var text = Gui.T( PoseConstraints.Label( c ) );
            var rowRight = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var room = ImGui.GetContentRegionAvail().X - weightWidth - deleteWidth - 2 * ImGui.GetStyle().ItemSpacing.X;
            while( text.Length > 2 && ImGui.CalcTextSize( text ).X > room ) text = text[..^2] + "…";
            ImGui.AlignTextToFramePadding();
            if( c.On ) ImGui.TextUnformatted( text ); else Gui.TextDisabled( text );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{Gui.T( PoseConstraints.Label( c ) )}\n{Gui.T( KindTips[( int )c.Kind] )}" );
            ImGui.SameLine( rowRight - weightWidth - deleteWidth - ImGui.GetStyle().ItemSpacing.X );
            ImGui.SetNextItemWidth( weightWidth );
            var weight = c.Weight * 100;
            if( ImGui.DragFloat( "##weight", ref weight, 1, 0, 100, "%.0f%%" ) ) { c.Weight = Math.Clamp( weight / 100, 0, 1 ); PoseLayer.Touch(); Changed(); }
            if( ImGui.IsItemActivated() ) PoseLayer.Remember();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "影响：约束起多大作用¦Influence: how much the constraint counts" );
            ImGui.SameLine();
            if( Modern.Icon( FontAwesomeIcon.Trash, "删除这个约束¦Delete this constraint", "del", Modern.Red ) ) {
                PoseLayer.Remember();
                list.RemoveAt( n );
                PoseLayer.Touch();
                Changed();
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }
    }

    private static void Label( string text, float width ) {
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( text );
        ImGui.SameLine( width );
    }

    private static string Named( string bone ) => PoseIk.IsChain( bone ) ? Gui.T( PoseIk.Label( bone ) ) : BoneNames.Of( bone ) is { } name ? $"{bone}  {name}" : bone;

    private void BonePicker( Standalone.Core.HavokSkeleton skeleton, string? now, Action<string> pick ) {
        if( ImGui.IsWindowAppearing() ) { ConstraintSearch = ""; ImGui.SetKeyboardFocusHere(); }
        ImGui.SetNextItemWidth( -1 );
        ImGui.InputTextWithHint( "##find", Gui.T( "搜索骨骼¦Search bones" ), ref ConstraintSearch, 64 );
        foreach( var name in skeleton.Names ) {
            var label = Named( name );
            if( ConstraintSearch.Length > 0 && !label.Contains( ConstraintSearch, StringComparison.OrdinalIgnoreCase ) ) continue;
            if( ConstraintSearch.Length == 0 && !PoseTools.OnPage( name, Page ) ) continue; // this page's bones, or search for others
            if( ImGui.Selectable( label, name == now ) ) pick( name );
        }
    }

    /// <summary>Look-at points in the preview: green dots, dragged in the view's plane.</summary>
    private bool ConstraintHandles( ImDrawListPtr draw, ActorRig caster, bool hovered ) {
        var s = ImGuiHelpers.GlobalScale;
        var mouse = ImGui.GetMousePos();
        var actor = Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position );
        PointHovered = null;
        var list = PoseConstraints.List;
        for( var n = 0; n < list.Count; n++ ) {
            var c = list[n];
            if( c.Kind != PoseConstraints.Kind.LookAt || c.Target.Length > 0 ) continue;
            if( preview.ScreenOf( Vector3.Transform( c.Point, actor ) ) is not { } p ) continue;
            if( preview.ScreenOf( caster.Bone( c.Bone ) ) is { } from ) for( var t = 0f; t < 1; t += 0.08f ) draw.AddLine( Vector2.Lerp( from, p, t ), Vector2.Lerp( from, p, t + 0.04f ), 0xA060D060, 1.2f );
            var over = Vector2.Distance( p, mouse ) < 9 * s;
            var colour = c.On ? 0xFF60D060u : 0x8060D060u;
            draw.AddCircleFilled( p, ( over ? 8 : 6.5f ) * s, colour );
            draw.AddCircle( p, ( over ? 8 : 6.5f ) * s, 0xFF101010, 0, 1.5f );
            draw.AddCircle( p, ( over ? 12 : 10 ) * s, colour & 0x80FFFFFF, 0, 1.5f );
            if( over ) PointHovered = n;
        }
        if( preview.Passive ) return false;
        if( PointDrag == null && hovered && PointHovered is { } grab && !Gizmo.Over && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) {
            PoseLayer.Remember();
            (PointDrag, PointMouse, PointFrom) = (grab, mouse, list[grab].Point);
        }
        if( PointDrag is { } dragging && dragging < list.Count ) {
            if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) PointDrag = null;
            else {
                Matrix4x4.Invert( preview.CameraView, out var view );
                Vector3 right = Vector3.Normalize( new Vector3( view.M11, view.M12, view.M13 ) ), up = Vector3.Normalize( new Vector3( view.M21, view.M22, view.M23 ) );
                var centre = Vector3.Transform( PointFrom, actor );
                var perMetre = preview.ScreenOf( centre ) is { } m && preview.ScreenOf( centre + right * 0.1f ) is { } side ? Vector2.Distance( m, side ) / 0.1f : 500;
                var moved = mouse - PointMouse;
                var world = ( right * moved.X - up * moved.Y ) / Math.Max( perMetre, 1 );
                list[dragging].Point = PointFrom + Vector3.Transform( world, Quaternion.Inverse( caster.Rotation ) );
                PoseLayer.Touch();
                Changed();
                Gui.SetTooltip( Gui.T( "看向的点¦Look-at point" ) );
            }
        }
        else {
            PointDrag = null;
            if( PointHovered is { } over && hovered ) Gui.SetTooltip( $"{Gui.T( PoseConstraints.Label( list[over] ) )}: {Gui.T( "拖动移动这个点¦drag to move the point" )}" );
        }
        return PointDrag != null || PointHovered != null;
    }
}
