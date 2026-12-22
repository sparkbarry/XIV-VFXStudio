using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Controllers, as Blender rigs have them: a shape around each bone you can grab in the preview. A ring around a limb,
/// a wide ring round the hips and chest, a square on the ground for the whole body. Click one to choose its bone,
/// drag it to turn the bone (the root and the hips' square move instead); letting go keeps the change.
/// </summary>
internal sealed partial class PoseWindow {
    private bool Controllers = true;
    private float ControllerSize = 1;
    private bool ControllersOnPage = true;
    private string? ControllerHovered;
    private (string Bone, Vector2 Mouse)? ControllerPress;

    public enum Shape { Ring, Wide, Square, Diamond, Sphere }

    /// <summary>The shape a bone gets, its size in metres and whether dragging it moves (else turns).</summary>
    private static (Shape Shape, float Size, bool Moves)? ShapeOf( string bone, float length ) {
        if( bone is "n_hara" ) return (Shape.Square, 0.45f, true);
        // Bones that only help others (twists, the lowest spine, the chest) get none, so the body is not crowded
        if( bone is "j_sebo_a" || bone.StartsWith( "j_mune_", StringComparison.Ordinal ) || bone.StartsWith( "j_asi_b_", StringComparison.Ordinal ) ) return null;
        if( bone is "j_kosi" ) return (Shape.Wide, 0.26f, false);
        if( bone.StartsWith( "j_sebo_", StringComparison.Ordinal ) ) return (Shape.Wide, bone == "j_sebo_c" ? 0.21f : 0.17f, false);
        if( bone.StartsWith( "n_sippo_", StringComparison.Ordinal ) ) return (Shape.Ring, 0.045f, false);
        if( bone is "j_kubi" ) return (Shape.Ring, 0.07f, false);
        if( bone is "j_kao" ) return (Shape.Ring, 0.13f, false);
        if( bone.StartsWith( "j_te_", StringComparison.Ordinal ) ) return (Shape.Ring, 0.06f, false);
        if( bone.StartsWith( "j_asi_d_", StringComparison.Ordinal ) || bone.StartsWith( "j_asi_e_", StringComparison.Ordinal ) ) return (Shape.Ring, 0.07f, false);
        if( bone.StartsWith( "j_", StringComparison.Ordinal ) && PoseTools.PageOf( bone ) is PoseTools.Page.Hands ) return (Shape.Ring, 0.012f, false);
        if( bone.StartsWith( "j_", StringComparison.Ordinal ) || bone.StartsWith( "iv_", StringComparison.Ordinal ) ) return (Shape.Ring, Math.Clamp( length * 0.3f, 0.015f, 0.08f ), false);
        return null;
    }

    private int[]? FirstChild;
    private Standalone.Core.HavokSkeleton? ChildrenOf;

    /// <summary>Where a bone points: to its first child that is not an extra (as the motion paths take it).</summary>
    private int ChildOf( Standalone.Core.HavokSkeleton skeleton, int bone ) {
        if( ChildrenOf != skeleton || FirstChild == null || FirstChild.Length != skeleton.Count ) {
            FirstChild = Enumerable.Repeat( -1, skeleton.Count ).ToArray();
            for( var i = 0; i < skeleton.Count && i < skeleton.Parents.Length; i++ )
                if( skeleton.Parents[i] is var p and >= 0 && p < FirstChild.Length && FirstChild[p] < 0 && PoseTools.PageOf( skeleton.Names[i] ) is not ( PoseTools.Page.Extra or PoseTools.Page.Ivcs ) ) FirstChild[p] = i;
            ChildrenOf = skeleton;
        }
        return bone >= 0 && bone < FirstChild.Length ? FirstChild[bone] : -1;
    }

    /// <summary>Draws the controllers and handles the mouse on them; true when the mouse is theirs this frame.</summary>
    private bool DrawControllers( ImDrawListPtr draw, ActorRig caster, Standalone.Core.HavokSkeleton skeleton, bool hovered ) {
        ControllerHovered = null;
        if( !Controllers || !PoseMode || caster.Pose is not { } pose ) return false;
        var s = ImGuiHelpers.GlobalScale;
        var mouse = ImGui.GetMousePos();
        var actor = Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position );
        var lines = new List<(string Bone, List<Vector2[]> Loops, uint Colour, bool Chosen)>();
        var best = 7 * s;
        for( var i = 0; i < skeleton.Count && i < pose.Length; i++ ) {
            var name = skeleton.Names[i];
            if( ControllersOnPage && !Shows( name ) && !Chosen.Contains( name ) ) continue;
            var at = pose[i].Translation;
            var child = ChildOf( skeleton, i );
            var along = child >= 0 && child < pose.Length ? pose[child].Translation - at : Vector3.Zero;
            if( LookOf( name, along.Length() ) is not { } shape ) continue;
            // Round the bone, a little way along it; the flat ring lies level; the whole body's lies on the ground
            Vector3 normal, centre = at;
            if( along.LengthSquared() > 1e-8f ) {
                normal = Vector3.Normalize( along );
                centre = at + along * ( name.StartsWith( "j_kao" ) ? 0.5f : 0.35f );
            }
            else normal = Vector3.Normalize( Vector3.TransformNormal( Vector3.UnitX, pose[i] ) );
            if( shape.Shape == Shape.Wide ) (normal, centre) = (Vector3.UnitY, at);
            if( name == "n_hara" ) (normal, centre) = (Vector3.UnitY, at with { Y = 0.005f });
            var u = Vector3.Normalize( Vector3.Cross( normal, MathF.Abs( normal.Y ) < 0.9f ? Vector3.UnitY : Vector3.UnitX ) );
            var v = Vector3.Cross( normal, u );
            var radius = shape.Size * ControllerSize;
            var loops = new List<Vector2[]>();
            // A ball is three rings across each other
            var planes = shape.Shape == Shape.Sphere ? new[] { (u, v), (u, normal), (v, normal) } : new[] { (u, v) };
            foreach( var (x, y) in planes ) {
                var points = new List<Vector2>();
                var corners = shape.Shape is Shape.Square or Shape.Diamond ? 4 : 28;
                for( var k = 0; k <= corners; k++ ) {
                    var a = ( shape.Shape == Shape.Square ? MathF.PI / 4 : 0 ) + k * MathF.Tau / corners;
                    var p = centre + ( x * MathF.Cos( a ) + y * MathF.Sin( a ) ) * radius;
                    if( preview.ScreenOf( Vector3.Transform( p, actor ) ) is not { } screen ) { points.Clear(); break; }
                    points.Add( screen );
                }
                if( points.Count >= 3 ) loops.Add( [.. points] );
            }
            if( loops.Count == 0 ) continue;
            var chosen = Chosen.Contains( name );
            var colour = chosen ? 0xFF30E0FFu : shape.Colour != 0 ? shape.Colour : PoseTools.IsLeft( name ) ? 0xE0F0A050u : PoseTools.IsRight( name ) ? 0xE04090F0u : name == "n_hara" ? 0xE060E080u : 0xE0F0D060u;
            lines.Add( (name, loops, colour, chosen) );
            if( !hovered ) continue;
            foreach( var points in loops )
                for( var k = 0; k + 1 < points.Length; k++ ) {
                    var d = DistanceToSegment( mouse, points[k], points[k + 1] );
                    if( d < 7 * s ) UnderMouse.Add( (name, d) );
                    if( d < best ) (best, ControllerHovered) = (d, name);
                }
        }
        // The pressed controller keeps the mouse while it is held
        if( ControllerPress is { } held ) ControllerHovered = held.Bone;
        foreach( var (bone, loops, colour, chosen) in lines ) {
            var over = bone == ControllerHovered;
            var thickness = ( over ? 3.2f : chosen ? 2.6f : 1.6f ) * s;
            foreach( var points in loops ) draw.AddPolyline( ref points[0], points.Length, over ? 0xFFFFFFFF : colour, ImDrawFlags.None, thickness );
        }
        if( preview.Passive ) return false;
        // A right click (not a drag, which pans the camera) opens the controller's settings
        if( hovered && ControllerHovered != null && ImGui.IsMouseClicked( ImGuiMouseButton.Right ) && !Gizmo.Dragging ) RightPress = mouse;
        if( RightPress is { } right && ImGui.IsMouseReleased( ImGuiMouseButton.Right ) ) {
            RightPress = null;
            if( Vector2.Distance( mouse, right ) < 4 * s && ControllerHovered != null && !Gui.Modern ) EditLook( ControllerHovered );
        }
        else if( RightPress != null && !ImGui.IsMouseDown( ImGuiMouseButton.Right ) ) RightPress = null;

        // Clicks: a click chooses, a drag turns (or moves)
        if( ControllerPress == null && hovered && ControllerHovered != null && !Gizmo.Over && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) )
            ControllerPress = (ControllerHovered, mouse);
        if( ControllerPress is { } press ) {
            if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                // Let go without dragging: a click
                ControllerPress = null;
                Pick( press.Bone );
            }
            else if( Vector2.Distance( mouse, press.Mouse ) > 4 * s ) {
                ControllerPress = null;
                if( !Chosen.Contains( press.Bone ) || ImGui.GetIO().KeyCtrl ) Choose( press.Bone, ImGui.GetIO().KeyCtrl );
                else { Chosen.Remove( press.Bone ); Chosen.Insert( 0, press.Bone ); } // the one dragged leads
                var moves = LookOf( press.Bone, 0 )?.Moves == true;
                Gizmo.StartModal( moves ? PoseGizmo.Tool.Move : PoseGizmo.Tool.Rotate, release: true );
            }
        }
        if( ControllerHovered != null && ControllerPress == null && !Gizmo.Dragging && hovered )
            Gui.SetTooltip( $"{BoneNames.Full( ControllerHovered )}\n{Gui.T( LookOf( ControllerHovered, 0 )?.Moves == true ? "单击选中，拖动移动整个角色¦Click to choose, drag to move the whole character" : "单击选中，拖动旋转（松开保留，右键或 Esc 取消，拖动中按 X/Y/Z 锁轴）¦Click to choose, drag to turn (let go to keep, right click or Esc to cancel, X/Y/Z lock an axis while dragging)" )}\n{Gui.T( Gui.Modern ? "再点一次选它后面的骨骼；右键列出这里所有的骨骼¦Click again for the bone behind it; right click lists every bone here" : "右键：改这个控制器的形状、大小、颜色¦Right click: this controller's shape, size, colour" )}" );
        return ControllerHovered != null || ControllerPress != null;
    }

    private static float DistanceToSegment( Vector2 p, Vector2 a, Vector2 b ) {
        var ab = b - a;
        var t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp( Vector2.Dot( p - a, ab ) / ab.LengthSquared(), 0, 1 );
        return Vector2.Distance( p, a + ab * t );
    }

    private void ControllerButton() {
        var s = ImGuiHelpers.GlobalScale;
        if( Modern.Primary( FontAwesomeIcon.DotCircle, "控制器¦Controllers", Controllers ? Modern.Purple : Modern.Grey ) ) Controllers = !Controllers;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "像 Blender 的绑定控制器：预览里每根骨骼外面有一个圈，单击选中，直接拖动就能旋转；脚下的方框拖动移动整个角色。右键设置；在预览里右键某个控制器可以改它的形状、大小、颜色¦As in a Blender rig: a ring round each bone in the preview, click to choose, drag to turn; the square at the feet moves the whole character. Right click for settings; right click a controller in the preview to change its shape, size, colour" );
        if( ImGui.BeginPopupContextItem( "##controllers" ) ) {
            ImGui.SetNextItemWidth( 160 * s );
            Gui.SliderFloat( "大小¦Size", ref ControllerSize, 0.4f, 2.5f, "×%.1f" );
            Gui.Checkbox( "只显示当前页的骨骼¦Only this page's bones", ref ControllersOnPage );
            ImGui.Separator();
            LookMenu();
            ImGui.EndPopup();
        }
    }
}
