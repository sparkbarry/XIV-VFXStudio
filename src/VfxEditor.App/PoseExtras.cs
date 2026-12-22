using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// What animators look at besides the pose itself: onion skins (the skeleton a few frames or keys before and after, faded),
/// motion paths of the chosen bones, and the breakdown slider that keys a pose part way between the keys around.
/// </summary>
internal sealed partial class PoseWindow {
    private bool Onion, OnionByKeys = true, Trails = true;
    private int OnionBefore = 2, OnionAfter = 2, OnionStep = 5, TrailBefore = 20, TrailAfter = 20;
    private float BreakdownPart = 50;
    private bool BreakingDown;

    // Before in warm orange, after in cool green, as Blender and Spine colour them
    private const uint BeforeColour = 0x004890FF, AfterColour = 0x00B0E060;

    private static readonly (PoseTools.Side Side, FontAwesomeIcon Icon, string Name, string Tip)[] Follows = [
        (PoseTools.Side.None, FontAwesomeIcon.Unlink, "另一侧不动¦Other side stays", "只动选中的这一侧¦Only the chosen side moves"),
        (PoseTools.Side.Mirror, FontAwesomeIcon.ExchangeAlt, "对称镜像¦Mirror", "另一侧像照镜子一样对称地动：左臂向外抬，右臂也向外抬¦The other side moves as in a mirror: raise the left arm outward and the right one goes outward too"),
        (PoseTools.Side.Same, FontAwesomeIcon.ArrowsAltH, "同向同步¦Same way", "另一侧朝同一个方向动：左臂摆向角色左边，右臂也摆向左边（比如一起指向同一边）¦The other side moves the same way: swing the left arm to the character's left and the right one swings left too"),
        (PoseTools.Side.Opposite, FontAwesomeIcon.Random, "反向交替¦Opposite", "另一侧反着动：左臂向前摆，右臂向后摆，用于走路、跑步的手臂和腿¦The other side moves the opposite way: left arm forward, right arm back, as in walking and running"),
    ];

    /// <summary>Whether the chosen bones move together, and how the other side follows: mirror, same way, opposite.</summary>
    private void FollowButtons() {
        if( Modern.Primary( Together ? FontAwesomeIcon.Link : FontAwesomeIcon.Unlink, "选中联动¦Move chosen together", Together ? Modern.Amber : Modern.Grey ) ) Together = !Together;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "开：Ctrl 多选的骨骼一起转、一起移动同样的量。关：只动第一根¦On: bones chosen with Ctrl turn and move together by the same amount. Off: only the first one" );
        Modern.Flow( "对称镜像¦Mirror" );
        var current = Follows.First( f => f.Side == Follow );
        var colour = Follow switch { PoseTools.Side.Mirror => Modern.Purple, PoseTools.Side.Same => Modern.Blue, PoseTools.Side.Opposite => Modern.Green, _ => Modern.Grey };
        if( Modern.Primary( current.Icon, current.Name, colour ) ) ImGui.OpenPopup( "##follow" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{Gui.T( "另一侧的骨骼怎么跟着动（M 键切换）¦How the other side's bone follows (M switches)" )}\n{Gui.T( current.Tip )}" );
        if( ImGui.BeginPopup( "##follow" ) ) {
            Gui.TextDisabled( "另一侧的骨骼怎么跟着动¦How the other side follows" );
            foreach( var (side, icon, name, tip) in Follows ) {
                using( global::Dalamud.Interface.Utility.Raii.ImRaii.PushFont( UiBuilder.IconFont ) ) ImGui.TextUnformatted( icon.ToIconString() );
                ImGui.SameLine();
                if( ImGui.Selectable( Gui.T( name ), Follow == side ) ) Follow = side;
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( Gui.T( tip ) );
            }
            ImGui.EndPopup();
        }
    }

    private void ViewButtons() {
        var s = ImGuiHelpers.GlobalScale;
        if( Modern.Primary( FontAwesomeIcon.Clone, "洋葱皮¦Onion skin", Onion ? Modern.Amber : Modern.Grey ) ) Onion = !Onion;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在预览里显示前后几帧（或前后关键帧）的骨架残影：橙色是之前，绿色是之后。右键设置¦Shows the skeleton a few frames (or keys) before in orange and after in green. Right click for settings" );
        if( ImGui.BeginPopupContextItem( "##onion" ) ) {
            ImGui.SetNextItemWidth( 140 * s );
            Gui.SliderInt( "之前几个¦Before", ref OnionBefore, 0, 6 );
            ImGui.SetNextItemWidth( 140 * s );
            Gui.SliderInt( "之后几个¦After", ref OnionAfter, 0, 6 );
            Gui.Checkbox( "按关键帧（否则按固定间隔）¦At keys (else every few frames)", ref OnionByKeys );
            if( !OnionByKeys ) {
                ImGui.SetNextItemWidth( 140 * s );
                Gui.SliderInt( "间隔帧数¦Frames apart", ref OnionStep, 1, 30 );
            }
            ImGui.EndPopup();
        }
        Modern.Flow( "运动轨迹¦Motion path" );
        if( Modern.Primary( FontAwesomeIcon.Route, "运动轨迹¦Motion path", Trails ? Modern.Amber : Modern.Grey ) ) Trails = !Trails;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "选中骨骼在前后一段时间里经过的路线：每帧一个小点，大白点是关键帧，双击点跳到那一帧。右键设置范围¦The way the chosen bones go: a dot each frame, big white dots at keys; double click a dot to go to that frame. Right click for the span" );
        if( ImGui.BeginPopupContextItem( "##trail" ) ) {
            ImGui.SetNextItemWidth( 140 * s );
            Gui.SliderInt( "之前帧数¦Frames before", ref TrailBefore, 0, 120 );
            ImGui.SetNextItemWidth( 140 * s );
            Gui.SliderInt( "之后帧数¦Frames after", ref TrailAfter, 0, 120 );
            ImGui.EndPopup();
        }
        Modern.Flow( "控制器¦Controllers" );
        ControllerButton();
        Modern.Flow( "重心¦Balance" );
        BalanceButton();
        Modern.Flow( ImGui.CalcTextSize( Gui.T( "显示骨骼¦Bones" ) ).X + 40 * s );
        Gui.Checkbox( "显示骨骼¦Bones", ref ShowBones );
        Modern.Flow( ImGui.CalcTextSize( Gui.T( "启用姿势¦Posing on" ) ).X + 40 * s );
        var on = PoseLayer.Enabled;
        if( Gui.Checkbox( "启用姿势¦Posing on", ref on ) ) { PoseLayer.Enabled = on; PoseLayer.Touch(); Changed(); }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "暂时关掉所有姿势改动，对比原动作¦Turn every pose change off for now, to compare with the animation" );
    }

    /// <summary>The frames to show ghosts at: the keys around (of the chosen bones, or all) or every few frames.</summary>
    private List<int> OnionFrames() {
        var frames = new List<int>();
        var length = Playback.Host?.Length ?? int.MaxValue;
        IEnumerable<string>? bones = Chosen.Count > 0 && Chosen.Any( PoseLayer.Bones.ContainsKey ) ? Chosen : null;
        for( int n = 0, at = Frame; n < OnionBefore; n++ ) {
            int? next = OnionByKeys ? PoseLayer.NextKey( at, false, bones ) : at - OnionStep >= 0 ? at - OnionStep : null;
            if( next is not { } f ) break;
            frames.Add( at = f );
        }
        for( int n = 0, at = Frame; n < OnionAfter; n++ ) {
            int? next = OnionByKeys ? PoseLayer.NextKey( at, true, bones ) : at + OnionStep <= length ? at + OnionStep : null;
            if( next is not { } f ) break;
            frames.Add( at = f );
        }
        return frames;
    }

    private static uint Faded( uint colour, float alpha ) => colour | ( ( uint )Math.Clamp( alpha * 255, 0, 255 ) << 24 );

    /// <summary>Onion skins and motion paths over the preview.</summary>
    private void DrawGhosts( ImDrawListPtr draw, ActorRig caster, Standalone.Core.HavokSkeleton skeleton ) {
        var s = ImGuiHelpers.GlobalScale;
        var actor = Matrix4x4.CreateFromQuaternion( caster.Rotation ) * Matrix4x4.CreateTranslation( caster.Position );
        Vector2? Screen( Matrix4x4[] pose, int i ) => preview.ScreenOf( Vector3.Transform( pose[i].Translation, actor ) );

        if( Onion && caster.Pose is { } shown && shown.Length >= skeleton.Count ) {
            foreach( var frame in OnionFrames() ) {
                if( frame == Frame || preview.PoseAt( frame ) is not { } pose || pose.Length < skeleton.Count ) continue;
                var before = frame < Frame;
                var order = before ? OnionFrames().Count( f => f < Frame && f > frame ) : OnionFrames().Count( f => f > Frame && f < frame );
                var colour = Faded( before ? BeforeColour : AfterColour, 0.75f - order * 0.18f );
                for( var i = 0; i < skeleton.Count; i++ ) {
                    var parent = skeleton.Parents[i];
                    if( parent < 0 || !Shows( skeleton.Names[i] ) ) continue;
                    // Only what moves: a bone in the same place as now would hide the body under lines
                    if( Vector3.DistanceSquared( pose[i].Translation, shown[i].Translation ) < 0.006f * 0.006f && Vector3.DistanceSquared( pose[parent].Translation, shown[parent].Translation ) < 0.006f * 0.006f ) continue;
                    if( Screen( pose, i ) is { } a && Screen( pose, parent ) is { } b ) draw.AddLine( a, b, colour, 2.2f * s );
                }
            }
        }

        if( Trails && Chosen.Count > 0 ) {
            var length = Playback.Host?.Length ?? 0;
            var mouse = ImGui.GetMousePos();
            foreach( var bone in Chosen.Take( 6 ) ) {
                var own = skeleton.IndexOf( bone );
                if( own < 0 ) continue;
                // The path of the bone's tip (where its first child starts), as Blender draws it: a bone that only
                // turns keeps its own start in place
                var index = Enumerable.Range( own + 1, skeleton.Count - own - 1 ).FirstOrDefault( i => skeleton.Parents[i] == own && PoseTools.PageOf( skeleton.Names[i] ) is not ( PoseTools.Page.Extra or PoseTools.Page.Ivcs ), own );
                var keyed = PoseLayer.Bones.GetValueOrDefault( bone )?.Select( k => k.Frame ).ToHashSet() ?? [];
                Vector2? last = null;
                for( var f = Math.Max( 0, Frame - TrailBefore ); f <= Math.Min( Frame + TrailAfter, Math.Max( length, Frame ) ); f++ ) {
                    if( preview.PoseAt( f ) is not { } pose || pose.Length <= index || Screen( pose, index ) is not { } at ) { last = null; continue; }
                    var distance = MathF.Abs( f - Frame ) / ( float )Math.Max( 1, f < Frame ? TrailBefore : TrailAfter );
                    var colour = Faded( f < Frame ? BeforeColour : AfterColour, 0.95f - distance * 0.7f );
                    if( last is { } l ) draw.AddLine( l, at, colour, 2 * s );
                    last = at;
                    if( f == Frame ) draw.AddCircle( at, 5 * s, 0xFFFFFFFF, 0, 2 );
                    else if( keyed.Contains( f ) ) {
                        draw.AddCircleFilled( at, 4.5f * s, 0xFFFFFFFF );
                        draw.AddCircle( at, 4.5f * s, colour | 0xFF000000, 0, 1.5f );
                    }
                    else draw.AddCircleFilled( at, 1.8f * s, colour );
                    if( Vector2.Distance( at, mouse ) < 5 * s ) {
                        Gui.SetTooltip( $"{bone}  ·  {Gui.T( "第¦frame" )} {f}{( keyed.Contains( f ) ? Gui.T( "（关键帧）¦ (key)" ) : "" )}\n{Gui.T( "双击跳到这一帧¦Double click to go there" )}" );
                        if( ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) Playback.Host?.Seek( f );
                    }
                }
            }
        }
    }

    /// <summary>
    /// The breakdown slider: keys the chosen bones (all posed bones when none are chosen) part way between their keys before
    /// and after this frame, 0% the one before, 100% the one after; below 0 or past 100 pushes the pose further.
    /// </summary>
    public void BreakdownRow( bool compact = false ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "中间帧¦Breakdown" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在前后两个关键帧之间按百分比插出当前帧的姿势并打关键帧：0% 等于前一个关键帧，100% 等于后一个，可以拖到 0 以下或 100 以上来夸张。\n作用于选中的骨骼（没选就是所有改过的骨骼）。¦Keys this frame part way between the keys before and after: 0% the one before, 100% the one after; go past either end to push it.\nWorks on the chosen bones (every posed bone when none are chosen)." );
        ImGui.SameLine();
        var parts = compact ? new[] { 0, 50, 100 } : new[] { 0, 25, 50, 75, 100 };
        var buttons = parts.Sum( p => ImGui.CalcTextSize( $"{p}%" ).X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X );
        ImGui.SetNextItemWidth( Math.Clamp( ImGui.GetContentRegionAvail().X - buttons - ImGui.GetStyle().ItemSpacing.X, 80 * s, ( compact ? 130 : 180 ) * s ) );
        var changed = Gui.SliderFloat( "##breakdown", ref BreakdownPart, -50, 150, "%.0f%%" );
        if( ImGui.IsItemActivated() ) { PoseLayer.Remember(); BreakingDown = true; }
        if( changed ) Breakdown( BreakdownPart / 100 );
        if( ImGui.IsItemDeactivated() ) BreakingDown = false;
        foreach( var part in parts ) {
            Modern.Flow( ImGui.CalcTextSize( $"{part}%" ).X + ImGui.GetStyle().FramePadding.X * 2 );
            if( ImGui.SmallButton( $"{part}%##bd{part}" ) ) {
                PoseLayer.Remember();
                BreakdownPart = part;
                Breakdown( part / 100f );
            }
        }
        _ = BreakingDown;
    }

    private void Breakdown( float part ) {
        var bones = ( Chosen.Count > 0 ? Chosen : [.. PoseLayer.Bones.Keys] ).ToList();
        if( Follow != PoseTools.Side.None ) bones = bones.Concat( bones.Select( PoseTools.MirrorBone ) ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();
        var done = bones.Count( b => PoseLayer.Breakdown( b, Frame, part ) != 0 );
        if( done == 0 ) Say( "这一帧前后都要有关键帧才能插中间帧¦A breakdown needs keys before and after this frame", true );
        else Say( $"第 {Frame} 帧：{done} 根骨骼插到 {part * 100:0}%¦Frame {Frame}: {done} bones at {part * 100:0}%" );
        Changed();
    }
}
