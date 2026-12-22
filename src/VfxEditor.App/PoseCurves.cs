using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The curve editor of the pose timeline, like Blender's graph editor and Spine's graph view: each channel of the chosen
/// bones (turn, move, size; X, Y, Z) as the value it has at every frame. Drag points up and down to change a key's value
/// and sideways to move the key; a key with a custom curve shows two handles shaping how it goes on to the next.
/// </summary>
internal sealed partial class PoseTimeline {
    public bool Graph;

    private static readonly string[] CurveNames = ["旋转 X¦Turn X", "旋转 Y¦Turn Y", "旋转 Z¦Turn Z", "移动 X¦Move X", "移动 Y¦Move Y", "移动 Z¦Move Z", "缩放 X¦Size X", "缩放 Y¦Size Y", "缩放 Z¦Size Z"];
    // X red, Y green, Z blue as in Blender; turn bright, move lighter, size darker
    private static readonly uint[] CurveColours = [0xFF5050F0, 0xFF50D050, 0xFFF09040, 0xFF9090FF, 0xFFA0F0A0, 0xFFFFC090, 0xFF3030A0, 0xFF309030, 0xFFA06020];

    private readonly bool[] Shown = [true, true, true, false, false, false, false, false, false];
    private float Low = -45, High = 45;
    private bool Fit = true;
    private readonly HashSet<(string Bone, int Frame, int Curve)> Points = [];
    private enum CurveDragging { None, Points, Handle, Box, Pan }
    private CurveDragging CurveDrag;
    private Vector2 CurveFrom;
    private int CurveFrames;
    private Dictionary<(string Bone, int Frame, int Curve), float> StartValues = [];
    private (string Bone, int Frame, int Curve, int Side) HandleHeld;

    /// <summary>The bones whose curves show: the chosen ones that have keys, else those of the chosen keys.</summary>
    private List<string> CurveBones() {
        var bones = studio.Chosen.Where( PoseLayer.Bones.ContainsKey ).ToList();
        if( bones.Count == 0 ) bones = Selected.Select( k => k.Bone ).Distinct( StringComparer.OrdinalIgnoreCase ).Where( PoseLayer.Bones.ContainsKey ).ToList();
        return bones;
    }

    private static float Shows( int curve, float value ) => curve >= 6 ? value + 1 : value; // sizes as times, 1 = as it was
    private static float Stored( int curve, float shown ) => curve >= 6 ? shown - 1 : shown;

    private static float ValueAt( string bone, float frame, int curve ) {
        var change = PoseLayer.At( bone, frame );
        var v = ( curve / 3 ) switch { 0 => change.Turn, 1 => change.Move, _ => change.Size };
        return Shows( curve, ( curve % 3 ) switch { 0 => v.X, 1 => v.Y, _ => v.Z } );
    }

    private void Curves( Vector2 corner, float names, float width, float height, ImDrawListPtr draw ) {
        var s = ImGuiHelpers.GlobalScale;
        var bones = CurveBones();
        var mouse = ImGui.GetMousePos();
        var io = ImGui.GetIO();

        // ===== Left: which curves =====
        ImGui.SetCursorScreenPos( corner );
        ImGui.BeginChild( "##curvelist", new Vector2( names - 4 * s, height ) );
        if( bones.Count == 0 ) Gui.TextWrapped( "选择有关键帧的骨骼（在骨架图、列表或摄影表里），这里显示它的曲线¦Choose a bone with keys (on the body map, the list or the dope sheet) to see its curves" );
        else {
            Gui.TextDisabled( bones.Count == 1 ? BoneNames.Full( bones[0] ) : $"{bones.Count} 根骨骼¦{bones.Count} bones" );
            for( var group = 0; group < 3; group++ ) {
                var keyed = bones.Any( b => PoseLayer.Bones[b].Any( k => k.Has( PoseLayer.ChannelOf( group * 3 ) ) ) );
                var label = Gui.T( group switch { 0 => "旋转¦Turn", 1 => "移动¦Move", _ => "缩放¦Size" } );
                if( keyed ) ImGui.TextUnformatted( label );
                else ImGui.TextDisabled( label );
                if( !keyed && ImGui.IsItemHovered() ) Gui.SetTooltip( "这根骨骼的这个通道没有关键帧¦No keys in this channel" );
                for( var axis = 0; axis < 3; axis++ ) {
                    var c = group * 3 + axis;
                    ImGui.SameLine( ( 70 + axis * 42 ) * s );
                    ImGui.PushStyleColor( ImGuiCol.CheckMark, ImGui.ColorConvertU32ToFloat4( CurveColours[c] ) );
                    if( ImGui.Checkbox( $"{"XYZ"[axis]}##c{c}", ref Shown[c] ) ) Fit = true;
                    ImGui.PopStyleColor();
                }
            }
            if( Modern.Secondary( FontAwesomeIcon.Expand, "适应 (F)¦Fit (F)" ) ) Fit = true;
            ImGui.SameLine();
            if( Modern.Icon( FontAwesomeIcon.Eye, "只看有关键帧的通道¦Show only keyed channels", "keyedonly" ) ) {
                for( var c = 0; c < 9; c++ ) Shown[c] = bones.Any( b => PoseLayer.Bones[b].Any( k => k.Has( PoseLayer.ChannelOf( c ) ) ) );
                Fit = true;
            }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled( "(?)" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "上下拖点改数值，左右拖移动关键帧；Shift 锁定方向；Ctrl 吸附\n粉色手柄调整自定义曲线；Delete 只删这个通道的关键帧\nF 适应 · 滚轮上下平移 · Alt+滚轮纵向缩放 · Ctrl+滚轮横向缩放 · 中键拖动平移¦Drag points up and down for values, sideways to move keys; Shift locks the direction; Ctrl snaps\nPink handles shape a custom curve; Delete removes only this channel's key\nF fits · wheel pans up and down · Alt+wheel zooms values · Ctrl+wheel zooms frames · middle drag pans" );
        }
        ImGui.EndChild();

        // ===== The graph =====
        var area = corner + new Vector2( names, 0 );
        var size = new Vector2( width, height );
        ImGui.SetCursorScreenPos( area );
        ImGui.InvisibleButton( "##graph", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle );
        var hovered = ImGui.IsItemHovered();
        draw.PushClipRect( area, area + size, true );
        draw.AddRectFilled( area, area + size, 0xFF1C1C1C );
        var shown = Enumerable.Range( 0, 9 ).Where( c => Shown[c] ).ToList();
        var lastFrame = First + width / Zoom;

        if( Fit && bones.Count > 0 && shown.Count > 0 ) {
            float low = float.MaxValue, high = float.MinValue;
            foreach( var bone in bones ) foreach( var c in shown ) {
                    var keys = PoseLayer.Bones[bone].Where( k => k.Has( PoseLayer.ChannelOf( c ) ) ).ToList();
                    if( keys.Count == 0 ) continue;
                    for( float f = keys[0].Frame; f <= keys[^1].Frame; f += Math.Max( 0.5f, ( keys[^1].Frame - keys[0].Frame ) / 200f ) ) {
                        var v = ValueAt( bone, f, c );
                        (low, high) = (Math.Min( low, v ), Math.Max( high, v ));
                    }
                    foreach( var k in keys ) { var v = Shows( c, PoseLayer.Value( k, c ) ); (low, high) = (Math.Min( low, v ), Math.Max( high, v )); }
                }
            if( low <= high ) {
                var pad = Math.Max( ( high - low ) * 0.15f, shown.All( c => c >= 3 ) ? 0.05f : 2f );
                (Low, High) = (low - pad, high + pad);
            }
            Fit = false;
        }
        if( High - Low < 1e-4f ) High = Low + 1;
        float Y( float v ) => area.Y + height - ( v - Low ) / ( High - Low ) * height;
        float ValueOf( float y ) => Low + ( area.Y + height - y ) / height * ( High - Low );
        float Xg( float frame ) => area.X + ( frame - First ) * Zoom;

        // Grid: values across, frames down
        var rough = ( High - Low ) / Math.Max( 2, height / ( 40 * s ) );
        var power = MathF.Pow( 10, MathF.Floor( MathF.Log10( rough ) ) );
        var step = new[] { 1f, 2f, 5f, 10f }.Select( m => m * power ).First( v => v >= rough );
        for( var v = MathF.Ceiling( Low / step ) * step; v <= High; v += step ) {
            var y = Y( v );
            draw.AddLine( new Vector2( area.X, y ), new Vector2( area.X + width, y ), MathF.Abs( v ) < step / 2 ? 0x60FFFFFFu : 0x22FFFFFFu );
            draw.AddText( new Vector2( area.X + 4, y - ImGui.GetTextLineHeight() ), 0xFF808080, v.ToString( step < 0.01f ? "0.###" : step < 1 ? "0.##" : "0" ) );
        }
        var frameStep = new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200, 3000 }.FirstOrDefault( n => n * Zoom >= 42 * s, 3000 );
        for( var f = ( int )MathF.Ceiling( First / frameStep ) * frameStep; f <= lastFrame; f += frameStep ) draw.AddLine( new Vector2( Xg( f ), area.Y ), new Vector2( Xg( f ), area.Y + height ), 0x18FFFFFF );

        // Curves, points and handles
        var points = new List<(string Bone, int Frame, int Curve, Vector2 At)>();
        var handles = new List<(string Bone, int Frame, int Curve, int Side, Vector2 At)>();
        var moving = CurveDrag == CurveDragging.Points ? CurveFrames : 0;
        foreach( var bone in bones ) {
            var keys = PoseLayer.Bones[bone];
            foreach( var c in shown ) {
                var channel = PoseLayer.ChannelOf( c );
                var mine = keys.Where( k => k.Has( channel ) ).ToList();
                if( mine.Count == 0 ) continue;
                var colour = CurveColours[c];
                var stepF = Math.Max( 0.25f, 2 / Zoom );
                Vector2? last = null;
                for( var f = Math.Max( 0, First - 1 ); f <= lastFrame + 1; f += stepF ) {
                    var at = new Vector2( Xg( f ), Y( ValueAt( bone, f, c ) ) );
                    if( last is { } l ) draw.AddLine( l, at, colour, 1.8f * s );
                    last = at;
                }
                for( var i = 0; i < mine.Count; i++ ) {
                    var key = mine[i];
                    var picked = Points.Contains( (bone, key.Frame, c) );
                    var at = new Vector2( Xg( key.Frame + ( picked ? moving : 0 ) ), Y( Shows( c, PoseLayer.Value( key, c ) ) ) );
                    points.Add( (bone, key.Frame, c, at) );
                    // A custom curve's handles, on the chosen point's way to the next key
                    if( picked && key.Ease == PoseLayer.Custom && key.Curve is { Length: 4 } curve && i + 1 < mine.Count ) {
                        var next = mine[i + 1];
                        var to = new Vector2( Xg( next.Frame ), Y( Shows( c, PoseLayer.Value( next, c ) ) ) );
                        var one = new Vector2( at.X + curve[0] * ( to.X - at.X ), at.Y + curve[1] * ( to.Y - at.Y ) );
                        var two = new Vector2( at.X + curve[2] * ( to.X - at.X ), at.Y + curve[3] * ( to.Y - at.Y ) );
                        draw.AddLine( at, one, 0xC0FFFFFF, 1 );
                        draw.AddLine( to, two, 0xC0FFFFFF, 1 );
                        draw.AddCircleFilled( one, 4.5f * s, 0xFFF070D0 );
                        draw.AddCircleFilled( two, 4.5f * s, 0xFFF070D0 );
                        handles.Add( (bone, key.Frame, c, 0, one) );
                        handles.Add( (bone, key.Frame, c, 1, two) );
                    }
                    draw.AddCircleFilled( at, ( picked ? 5.5f : 4 ) * s, picked ? Chosen : colour );
                    draw.AddCircle( at, ( picked ? 5.5f : 4 ) * s, 0xFF101010, 0, 1.2f );
                }
            }
        }

        // ===== Mouse =====
        var overHandle = handles.Where( h => Vector2.Distance( h.At, mouse ) < 7 * s ).Select( h => (h.Bone, h.Frame, h.Curve, h.Side) ).FirstOrDefault( h => h.Bone != null );
        var overPoint = points.Where( p => Vector2.Distance( p.At, mouse ) < 7 * s ).OrderBy( p => Vector2.Distance( p.At, mouse ) ).Select( p => (p.Bone, p.Frame, p.Curve) ).FirstOrDefault( p => p.Bone != null );
        if( hovered && CurveDrag == CurveDragging.None && overPoint.Bone != null )
            Gui.SetTooltip( $"{overPoint.Bone}  {Gui.T( CurveNames[overPoint.Curve] )}\n{Gui.T( "第¦frame" )} {overPoint.Frame}: {ValueAt( overPoint.Bone, overPoint.Frame, overPoint.Curve ):0.###}" );

        if( ImGui.IsItemClicked( ImGuiMouseButton.Left ) ) {
            CurveFrom = mouse;
            CurveFrames = 0;
            if( overHandle.Bone != null ) {
                PoseLayer.Remember();
                (CurveDrag, HandleHeld) = (CurveDragging.Handle, overHandle);
            }
            else if( overPoint.Bone != null ) {
                if( io.KeyCtrl ) { if( !Points.Remove( overPoint ) ) Points.Add( overPoint ); }
                else if( !Points.Contains( overPoint ) ) { if( !io.KeyShift ) Points.Clear(); Points.Add( overPoint ); }
                SyncSelected();
                PoseLayer.Remember();
                StartValues = Points.Where( p => Find( p ) != null ).ToDictionary( p => p, p => PoseLayer.Value( Find( p )!, p.Curve ) );
                CurveDrag = CurveDragging.Points;
            }
            else {
                if( !io.KeyCtrl && !io.KeyShift ) Points.Clear();
                CurveDrag = CurveDragging.Box;
            }
        }
        if( ImGui.IsItemClicked( ImGuiMouseButton.Middle ) ) (CurveDrag, CurveFrom) = (CurveDragging.Pan, mouse);
        if( hovered && io.MouseWheel != 0 ) {
            if( io.KeyAlt ) { // values closer or further around the mouse
                var at = ValueOf( mouse.Y );
                var factor = MathF.Pow( 1.2f, -io.MouseWheel );
                (Low, High) = (at - ( at - Low ) * factor, at + ( High - at ) * factor);
            }
            else if( io.KeyCtrl ) {
                var at = ( mouse.X - area.X ) / Zoom + First;
                Zoom = Math.Clamp( Zoom * MathF.Pow( 1.2f, io.MouseWheel ), 1.5f, 60 );
                First = Math.Max( -2, at - ( mouse.X - area.X ) / Zoom );
            }
            else if( io.KeyShift ) First = Math.Max( -2, First - io.MouseWheel * 30 / Zoom * 3 );
            else { var by = ( High - Low ) * 0.1f * io.MouseWheel; (Low, High) = (Low + by, High + by); }
        }
        if( hovered && EffectSelection.Key( ImGuiKey.F ) ) Fit = true;

        switch( CurveDrag ) {
            case CurveDragging.Pan:
                if( !ImGui.IsMouseDown( ImGuiMouseButton.Middle ) ) { CurveDrag = CurveDragging.None; break; }
                First = Math.Max( -2, First - io.MouseDelta.X / Zoom );
                var pan = io.MouseDelta.Y / height * ( High - Low );
                (Low, High) = (Low + pan, High + pan);
                break;
            case CurveDragging.Points: {
                var moved = mouse - CurveFrom;
                if( io.KeyShift ) moved = MathF.Abs( moved.X ) > MathF.Abs( moved.Y ) ? moved with { Y = 0 } : moved with { X = 0 };
                CurveFrames = ( int )MathF.Round( moved.X / Zoom );
                var by = -moved.Y / height * ( High - Low );
                if( io.KeyCtrl ) by = MathF.Round( by / step * 4 ) * step / 4;
                foreach( var (point, start) in StartValues ) if( Find( point ) is { } key ) PoseLayer.SetValue( key, point.Curve, start + by );
                studio.Changed();
                if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                    if( CurveFrames != 0 ) {
                        var keys = Points.Select( p => (p.Bone, p.Frame) ).Distinct().ToList();
                        PoseLayer.MoveKeys( keys, CurveFrames );
                        var after = Points.Select( p => (p.Bone, Math.Max( 0, p.Frame + CurveFrames ), p.Curve) ).ToList();
                        Points.Clear();
                        foreach( var p in after ) Points.Add( p );
                        SyncSelected();
                        studio.Changed();
                    }
                    else if( moved.Length() < 3 && overPoint.Bone != null ) Seek( overPoint.Frame );
                    (CurveDrag, CurveFrames) = (CurveDragging.None, 0);
                }
                break;
            }
            case CurveDragging.Handle: {
                var (bone, frame, c, side) = HandleHeld;
                var keys = PoseLayer.Bones.GetValueOrDefault( bone )?.Where( k => k.Has( PoseLayer.ChannelOf( c ) ) ).ToList();
                var index = keys?.FindIndex( k => k.Frame == frame ) ?? -1;
                if( keys != null && index >= 0 && index + 1 < keys.Count && keys[index].Curve is { Length: 4 } curve ) {
                    var (a, b) = (keys[index], keys[index + 1]);
                    var x = Math.Clamp( ( ( mouse.X - area.X ) / Zoom + First - a.Frame ) / ( b.Frame - a.Frame ), 0, 1 );
                    var (va, vb) = (Shows( c, PoseLayer.Value( a, c ) ), Shows( c, PoseLayer.Value( b, c ) ));
                    curve[side * 2] = x;
                    if( MathF.Abs( vb - va ) > 1e-5f ) curve[side * 2 + 1] = Math.Clamp( ( ValueOf( mouse.Y ) - va ) / ( vb - va ), -2, 3 );
                    PoseLayer.Touch();
                    studio.Changed();
                }
                if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) CurveDrag = CurveDragging.None;
                break;
            }
            case CurveDragging.Box: {
                var a = Vector2.Min( CurveFrom, mouse );
                var b = Vector2.Max( CurveFrom, mouse );
                draw.AddRectFilled( a, b, 0x30FFB040 );
                draw.AddRect( a, b, 0xC0FFB040 );
                if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                    if( Vector2.Distance( mouse, CurveFrom ) < 3 ) Seek( Math.Max( 0, ( int )MathF.Round( ( mouse.X - area.X ) / Zoom + First ) ) );
                    else foreach( var p in points ) if( p.At.X >= a.X && p.At.X <= b.X && p.At.Y >= a.Y && p.At.Y <= b.Y ) Points.Add( (p.Bone, p.Frame, p.Curve) );
                    SyncSelected();
                    CurveDrag = CurveDragging.None;
                }
                break;
            }
        }
        if( bones.Count > 0 && shown.Count == 0 ) draw.AddText( area + new Vector2( 12, 12 ) * s, 0xFF909090, Gui.T( "左边勾选要显示的通道¦Tick the channels to show on the left" ) );
        draw.PopClipRect();
    }

    private static PoseLayer.Key? Find( (string Bone, int Frame, int Curve) point ) =>
        PoseLayer.Bones.GetValueOrDefault( point.Bone )?.Find( k => k.Frame == point.Frame && k.Has( PoseLayer.ChannelOf( point.Curve ) ) );

    /// <summary>The keys of the chosen points become the timeline's chosen keys, so eases and presets apply to them.</summary>
    private void SyncSelected() {
        Selected.Clear();
        foreach( var p in Points ) Selected.Add( (p.Bone, p.Frame) );
    }

    /// <summary>Keys of the curve editor: Delete takes the chosen points' channels out of their keys.</summary>
    private bool CurveKeys() {
        if( !Graph || Points.Count == 0 || !( EffectSelection.Key( ImGuiKey.Delete ) || EffectSelection.Key( ImGuiKey.X ) ) ) return false;
        PoseLayer.Remember();
        PoseLayer.RemoveChannels( Points.Select( p => (p.Bone, p.Frame, PoseLayer.ChannelOf( p.Curve )) ) );
        Points.Clear();
        Selected.Clear();
        studio.Changed();
        return true;
    }

    /// <summary>The curve presets with a picture of each.</summary>
    private void PresetMenu() {
        if( !ImGui.BeginPopup( "##presets" ) ) return;
        var s = ImGuiHelpers.GlobalScale;
        Gui.TextDisabled( Selected.Count == 0 ? "先选择关键帧，预设用于它之后的过渡¦Choose keys first: a preset shapes how each goes on" : $"用于 {Selected.Count} 个关键帧之后的过渡¦For how {Selected.Count} keys go on" );
        var presets = new List<(string Name, int Ease, float[]? Curve)> { ("平滑（默认）¦Smooth (default)", PoseLayer.Smooth, null), ("线性¦Linear", PoseLayer.Linear, null), ("阶梯（保持）¦Hold", PoseLayer.Hold, null) };
        presets.AddRange( PoseLayer.Presets.Select( p => (p.Name, PoseLayer.Custom, ( float[]? )p.Curve) ) );
        var draw = ImGui.GetWindowDrawList();
        var thumb = new Vector2( 54, 30 ) * s;
        for( var i = 0; i < presets.Count; i++ ) {
            var (name, ease, curve) = presets[i];
            var at = ImGui.GetCursorScreenPos();
            if( ImGui.Selectable( $"##preset{i}", false, Selected.Count == 0 ? ImGuiSelectableFlags.Disabled : 0, new Vector2( 250 * s, thumb.Y + 4 * s ) ) ) {
                PoseLayer.Remember();
                PoseLayer.SetEase( Selected, ease, curve );
                studio.Changed();
            }
            var box = at + new Vector2( 2, 2 ) * s;
            draw.AddRectFilled( box, box + thumb, 0xFF202020, 3 );
            var key = new PoseLayer.Key { Ease = ease, Curve = curve };
            Vector2? last = null;
            for( var n = 0; n <= 24; n++ ) {
                var t = n / 24f;
                var v = PoseLayer.Eased( key, t );
                var p = box + new Vector2( t * thumb.X, thumb.Y * ( 0.8f - 0.6f * v ) );
                if( last is { } l ) draw.AddLine( l, p, 0xFFF070D0, 1.6f * s );
                last = p;
            }
            draw.AddText( at + new Vector2( thumb.X + 12 * s, ( thumb.Y - ImGui.GetTextLineHeight() ) / 2 + 2 * s ), 0xFFE0E0E0, Gui.T( name ) );
        }
        Gui.TextDisabled( "自定义曲线可在曲线编辑器里拖动粉色手柄调整¦Drag the pink handles in the curve editor to shape a custom curve" );
        ImGui.EndPopup();
    }
}
