using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The pose keys as a dope sheet, like Spine's: a row for each posed bone and a summary row, keys as diamonds coloured by
/// what they change (green turn, blue move, red size). Click, Ctrl-click or drag a box to choose keys; drag them to
/// shift; copy, paste (also mirrored to the other side), delete, set how they ease; click the ruler to go to a frame.
/// Any frame can be written out as a Brio pose.
/// </summary>
internal sealed partial class PoseTimeline( PoseWindow studio ) {
    public const string Title = "动作时间轴¦Pose timeline###PoseTimeline";
    public bool IsOpen;
    public readonly HashSet<(string Bone, int Frame)> Selected = [];

    private float Zoom = 9;      // pixels a frame
    private float First = -1.5f; // frame at the left edge (a little before 0, so keys there show whole)
    private bool OnlyChosen;
    /// <summary>The playing skill's animations, effects and sounds in a strip under the ruler, to key the pose in time with them.</summary>
    private bool ShowEvents = true;
    private enum Dragging { None, Playhead, Keys, Box, RangeStart, RangeEnd }
    private Dragging Drag;
    private Vector2 DragFrom;
    private int DragBy;
    private (string Bone, int Frame)? Pressed;

    private static int Frame => Playback.Host?.Frame ?? 0;

    private static readonly uint TurnColour = 0xFF50D060, MoveColour = 0xFFF0A040, SizeColour = 0xFF5060F0, Summary = 0xFFC0C0C0, Chosen = 0xFF30E0FF;

    private bool WasOpen;

    public void Draw() {
        if( !IsOpen ) { WasOpen = false; return; }
        // First time: along the bottom, under the preview
        var screen = ImGui.GetMainViewport();
        // First time: across the bottom of the preview, not over the panels beside it
        // Docked under the preview each time it opens (the classic interface keeps it floating)
        if( IsOpen && !WasOpen && Gui.Modern ) { Gui.Redock.Add( Title ); Gui.ToFront( Title ); }
        WasOpen = IsOpen;
        ImGui.SetNextWindowSize( new Vector2( Math.Max( 760 * ImGuiHelpers.GlobalScale, screen.WorkSize.X * 0.4f ), 330 * ImGuiHelpers.GlobalScale ), ImGuiCond.FirstUseEver );
        ImGui.SetNextWindowPos( screen.WorkPos + new Vector2( screen.WorkSize.X * 0.287f, screen.WorkSize.Y - 350 * ImGuiHelpers.GlobalScale ), ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) Body();
        ImGui.End();
    }

    private List<string> Rows() {
        var skeleton = studio.Skeleton;
        var bones = PoseLayer.Bones.Keys.Concat( studio.Chosen ).Distinct( StringComparer.OrdinalIgnoreCase );
        if( OnlyChosen ) bones = bones.Where( b => studio.Chosen.Contains( b, StringComparer.OrdinalIgnoreCase ) );
        return [.. bones.OrderBy( b => skeleton?.IndexOf( b ) is >= 0 and var i ? i : int.MaxValue ).ThenBy( b => b, StringComparer.Ordinal )];
    }

    private void Body() {
        var s = ImGuiHelpers.GlobalScale;
        var focused = ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows );
        Toolbar();
        if( focused && !ImGui.GetIO().WantTextInput ) Keys();

        var rows = Rows();
        var length = Math.Max( Playback.Host?.Length ?? 60, PoseLayer.Bones.Values.SelectMany( k => k ).Select( k => k.Frame ).DefaultIfEmpty( 0 ).Max() + 10 );
        if( CameraTrack.Current is { } filmed ) length = Math.Max( length, filmed.End );
        var names = 210 * s;
        var rowHeight = ImGui.GetFrameHeight();
        var rulerHeight = rowHeight;
        var corner = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var width = avail.X - names;
        if( width < 50 ) return;

        // Ruler: click or drag to go to a frame
        var draw = ImGui.GetWindowDrawList();
        var rulerAt = corner + new Vector2( names, 0 );
        ImGui.SetCursorScreenPos( rulerAt );
        ImGui.InvisibleButton( "##ruler", new Vector2( width, rulerHeight ) );
        if( ImGui.IsItemActivated() ) {
            // On a loop edge: move the edge; on a marker: go there; else the playhead
            var x = ImGui.GetMousePos().X;
            var marker = Playback.Markers.FindIndex( m => MathF.Abs( X( m.Frame, rulerAt.X ) - x ) < 5 * s );
            if( Playback.Range is { } edges && MathF.Abs( X( edges.Start, rulerAt.X ) - x ) < 5 * s ) Drag = Dragging.RangeStart;
            else if( Playback.Range is { } edges2 && MathF.Abs( X( edges2.End, rulerAt.X ) - x ) < 5 * s ) Drag = Dragging.RangeEnd;
            else if( marker >= 0 ) Seek( Playback.Markers[marker].Frame );
            else Drag = Dragging.Playhead;
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "点击或拖动到某一帧；右键导出这一帧的 Brio 姿势¦Click or drag to go to a frame; right click to export that frame as a Brio pose" );
        if( ImGui.BeginPopupContextItem( "##rulermenu" ) ) {
            var at = FrameAt( ImGui.GetMousePosOnOpeningCurrentPopup().X, rulerAt.X );
            if( Gui.Selectable( $"导出第 {at} 帧为 Brio 姿势…¦Export frame {at} as a Brio pose…" ) ) studio.ExportAt( at );
            if( Gui.Selectable( $"在第 {at} 帧给所有改过的骨骼打关键帧¦Key every posed bone at frame {at}" ) ) { PoseLayer.Remember(); PoseLayer.KeyAll( at ); studio.Changed(); }
            ImGui.Separator();
            if( Gui.Selectable( $"循环区间从第 {at} 帧开始¦Loop from frame {at}" ) ) SetRange( at, null );
            if( Gui.Selectable( $"循环区间到第 {at} 帧结束¦Loop to frame {at}" ) ) SetRange( null, at );
            if( Gui.Selectable( "清除循环区间¦Clear the loop", false, Playback.Range == null ? ImGuiSelectableFlags.Disabled : 0 ) ) Playback.Range = null;
            if( Gui.Selectable( $"在第 {at} 帧加标记¦Marker at frame {at}" ) ) AddMarker( at );
            var near = Playback.Markers.FindIndex( m => Math.Abs( m.Frame - at ) <= Math.Max( 1, 6 / Zoom ) );
            if( near >= 0 ) {
                var name = Playback.Markers[near].Name;
                ImGui.SetNextItemWidth( 160 * s );
                if( ImGui.InputText( "##markername", ref name, 40 ) ) Playback.Markers[near] = (Playback.Markers[near].Frame, name);
                ImGui.SameLine();
                if( Gui.Selectable( "删除标记¦Delete marker" ) ) Playback.Markers.RemoveAt( near );
            }
            ImGui.EndPopup();
        }
        draw.AddRectFilled( rulerAt, rulerAt + new Vector2( width, rulerHeight ), 0xFF262626 );
        var step = new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200, 3000 }.FirstOrDefault( n => n * Zoom >= 42 * s, 3000 );
        for( var f = Math.Max( 0, ( int )MathF.Ceiling( First / step ) * step ); f <= First + width / Zoom; f += step ) {
            var x = X( f, rulerAt.X );
            draw.AddLine( new Vector2( x, rulerAt.Y + rulerHeight * 0.55f ), new Vector2( x, rulerAt.Y + rulerHeight ), 0xFF808080 );
            draw.AddText( new Vector2( x + 3, rulerAt.Y + 1 ), 0xFFB0B0B0, f.ToString() );
        }
        var endX = X( Playback.Host?.Length ?? length, rulerAt.X );
        draw.AddLine( new Vector2( endX, rulerAt.Y ), new Vector2( endX, rulerAt.Y + rulerHeight ), 0xFF4060E0, 2 );
        // The loop: outside it darker, its edges as brackets to drag
        if( Playback.Range is { } range ) {
            float a = Math.Max( rulerAt.X, X( range.Start, rulerAt.X ) ), b = Math.Min( rulerAt.X + width, X( range.End, rulerAt.X ) );
            draw.AddRectFilled( rulerAt, new Vector2( a, rulerAt.Y + avail.Y ), 0x50000000 );
            draw.AddRectFilled( new Vector2( b, rulerAt.Y ), rulerAt + new Vector2( width, avail.Y ), 0x50000000 );
            draw.AddRectFilled( new Vector2( a, rulerAt.Y + rulerHeight - 4 * s ), new Vector2( b, rulerAt.Y + rulerHeight ), 0xFF40B060 );
            foreach( var edge in new[] { X( range.Start, rulerAt.X ), X( range.End, rulerAt.X ) } ) draw.AddLine( new Vector2( edge, rulerAt.Y ), new Vector2( edge, rulerAt.Y + avail.Y ), 0xC040D070, 2 );
        }
        // What the feet check found: a strip along the bottom of the ruler (amber slides, red through the ground, purple balance)
        foreach( var found in studio.Findings ) {
            float a = Math.Max( rulerAt.X, X( found.From, rulerAt.X ) ), b = Math.Min( rulerAt.X + width, X( found.To + 1, rulerAt.X ) );
            if( b <= a ) continue;
            var c = found.Kind switch { PoseBalance.Problem.Slide => 0xD030A0F0u, PoseBalance.Problem.Through => 0xD04040F0u, _ => 0xD0F070A0u };
            draw.AddRectFilled( new Vector2( a, rulerAt.Y + rulerHeight - 3 * s ), new Vector2( b, rulerAt.Y + rulerHeight ), c );
        }
        foreach( var (frame, name) in Playback.Markers ) {
            var mx = X( frame, rulerAt.X );
            if( mx < rulerAt.X || mx > rulerAt.X + width ) continue;
            draw.AddTriangleFilled( new Vector2( mx - 5 * s, rulerAt.Y ), new Vector2( mx + 5 * s, rulerAt.Y ), new Vector2( mx, rulerAt.Y + 7 * s ), 0xFF40C0F0 );
            draw.AddLine( new Vector2( mx, rulerAt.Y ), new Vector2( mx, rulerAt.Y + avail.Y ), 0x4040C0F0 );
            draw.AddText( new Vector2( mx + 6 * s, rulerAt.Y + rulerHeight * 0.45f ), 0xFF40C0F0, name );
        }

        // The skill's own events, to line keys up with: animations, expressions, effects, sounds (with how loud they are)
        if( ShowEvents && studio.Preview.PlayingSkill?.Skill is { } skill ) {
            var lane = MathF.Round( ImGui.GetTextLineHeight() + 4 * s );
            var strip = lane * 3 + 2 * s;
            var stripTop = rulerAt.Y + rulerHeight;
            draw.AddRectFilled( new Vector2( corner.X, stripTop ), new Vector2( rulerAt.X + width, stripTop + strip ), 0xFF1E1E22 );
            string[] laneNames = ["动作 / 表情¦Motion", "特效¦Effects", "声音¦Sounds"];
            for( var l = 0; l < 3; l++ ) {
                if( l % 2 == 1 ) draw.AddRectFilled( new Vector2( corner.X, stripTop + 1 * s + l * lane ), new Vector2( rulerAt.X + width, stripTop + 1 * s + ( l + 1 ) * lane ), 0x0CFFFFFF );
                draw.AddText( new Vector2( corner.X + 10 * s, stripTop + 1 * s + l * lane + 2 * s ), 0xFFA8A8A8, Gui.T( laneNames[l] ) );
            }
            draw.AddLine( new Vector2( corner.X, stripTop + strip - 0.5f ), new Vector2( rulerAt.X + width, stripTop + strip - 0.5f ), 0xFF3A3A3A );
            var events = skill.Motions.Select( m => (m.Start, m.Length, m.Clip.Name, Colour: 0xFF3A8CC8u, Lane: 0) )
                .Concat( skill.Faces.Select( f => (f.Start, f.Length, f.Clip.Name, Colour: 0xFFB050C0u, Lane: 0) ) )
                .Concat( skill.Effects.Select( e => (e.Start, e.Length, Name: System.IO.Path.GetFileNameWithoutExtension( e.Path ), Colour: 0xFFC07060u, Lane: 1) ) )
                .Concat( skill.Sounds.Select( o => (o.Start, Length: ( float )( studio.Preview.SoundShape( o.Path, o.Index )?.Length ?? 8 ), Name: $"{System.IO.Path.GetFileNameWithoutExtension( o.Path )} #{o.Index}", Colour: 0xFF40B0B0u, Lane: 2) ) ).ToList();
            draw.PushClipRect( new Vector2( rulerAt.X, stripTop ), new Vector2( rulerAt.X + width, stripTop + strip ), true );
            string? tip = null;
            foreach( var (start, span, name, colour, which) in events.OrderBy( e => e.Lane ).ThenBy( e => e.Start ) ) {
                float a = X( start, rulerAt.X ), b = Math.Max( a + 3 * s, X( start + Math.Max( span, 1 ), rulerAt.X ) );
                var y = stripTop + 2 * s + which * lane;
                draw.AddRectFilled( new Vector2( a, y ), new Vector2( b, y + lane - 2 * s ), colour & 0x90FFFFFF, 3 * s );
                draw.AddLine( new Vector2( a, y ), new Vector2( a, y + lane - 2 * s ), colour | 0xFF000000, 2 * s );
                if( which == 2 && skill.Sounds.FirstOrDefault( o => o.Start == start && name.StartsWith( System.IO.Path.GetFileNameWithoutExtension( o.Path ) ) ) is { Path: { } path } sound
                    && studio.Preview.SoundShape( path, sound.Index ) is { Length: > 0 } shape ) {
                    var middle = y + ( lane - 2 * s ) / 2;
                    var half = ( lane - 2 * s ) / 2 - 1;
                    var peak = Math.Max( 0.05f, shape.Max() );
                    for( var f = 0; f < shape.Length; f++ ) {
                        float x0 = X( start + f, rulerAt.X ), x1 = X( start + f + 1, rulerAt.X );
                        var h = shape[f] / peak * half;
                        draw.AddRectFilled( new Vector2( x0, middle - h ), new Vector2( MathF.Max( x0 + 1, x1 - 0.5f ), middle + h ), 0x70FFFFFF );
                    }
                }
                if( b - a > 30 * s ) {
                    draw.PushClipRect( new Vector2( a, y ), new Vector2( b, y + lane ), true );
                    draw.AddText( new Vector2( a + 4 * s, y + 1 * s ), 0xFFFFFFFF, name );
                    draw.PopClipRect();
                }
                var at = ImGui.GetMousePos();
                if( ImGui.IsWindowHovered() && at.X >= a && at.X <= b && at.Y >= y && at.Y < y + lane ) tip = $"{name}  ·  {start:0}–{start + span:0}";
            }
            draw.PopClipRect();
            if( tip != null ) Gui.SetTooltip( tip + Gui.T( "\n点这条上的位置跳到那一帧¦\nClick here to go to that frame" ) );
            ImGui.SetCursorScreenPos( new Vector2( rulerAt.X, stripTop ) );
            ImGui.InvisibleButton( "##events", new Vector2( width, strip ) );
            if( ImGui.IsItemClicked() ) Seek( ( int )MathF.Round( FrameAt( ImGui.GetMousePos().X, rulerAt.X ) ) );
            rulerHeight += strip;
        }

        if( CameraTrack.Current is { } camera ) rulerHeight += CameraStrip( camera, draw, corner.X, new Vector2( rulerAt.X, rulerAt.Y + rulerHeight ), width );

        if( Graph ) {
            Curves( corner + new Vector2( 0, rulerHeight ), names, width, Math.Max( avail.Y - rulerHeight, rowHeight * 3 ), draw );
            Playhead( draw, rulerAt, width, avail.Y );
            return;
        }

        // The rows, scrolled under the ruler
        ImGui.SetCursorScreenPos( corner + new Vector2( 0, rulerHeight ) );
        ImGui.BeginChild( "##sheet", new Vector2( 0, Math.Max( avail.Y - rulerHeight, rowHeight * 2 ) ), ImGuiChildFlags.None, ImGuiWindowFlags.None );
        var top = ImGui.GetCursorScreenPos();
        var sheet = ImGui.GetWindowDrawList();
        var allRows = new List<string?> { null };
        allRows.AddRange( rows );
        var keysAt = new List<(string Bone, int Frame, Vector2 At)>();
        for( var r = 0; r < allRows.Count; r++ ) {
            var bone = allRows[r];
            var y = top.Y + r * rowHeight;
            var chosenRow = bone != null && studio.Chosen.Contains( bone, StringComparer.OrdinalIgnoreCase );
            sheet.AddRectFilled( new Vector2( top.X, y ), new Vector2( top.X + avail.X, y + rowHeight ), chosenRow ? 0x402090E0u : r % 2 == 0 ? 0x10FFFFFFu : 0 );
            // Name: click chooses the bone
            ImGui.SetCursorScreenPos( new Vector2( top.X, y ) );
            ImGui.PushID( r );
            // A click chooses the bone; a double click (or a click on an IK row or the summary) chooses all its keys
            if( ImGui.InvisibleButton( "##name", new Vector2( names - 4, rowHeight ) ) ) {
                if( bone != null && !PoseIk.IsChain( bone ) ) studio.Choose( bone, ImGui.GetIO().KeyCtrl );
                else SelectRow( bone );
            }
            if( ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) SelectRow( bone );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( bone != null && studio.Lacks( bone ) ? "现在的骨架没有这根骨骼：关键帧留着，换回有它的骨架就还在¦This skeleton has no such bone: its keys are kept for one that has it" : "单击选中骨骼，双击选中这一行的全部关键帧（Ctrl 加选）¦Click to choose the bone, double click for all its keys (Ctrl adds)" );
            var label = bone == null ? Gui.T( "◆ 全部（摘要）¦◆ All (summary)" ) : PoseIk.IsChain( bone ) ? "     " + Gui.T( PoseIk.Label( bone ) ) : $"{( PoseTools.IsLeft( bone ) ? Gui.T( "左 ¦L " ) : PoseTools.IsRight( bone ) ? Gui.T( "右 ¦R " ) : "     " )}{BoneNames.Full( bone )}";
            sheet.PushClipRect( new Vector2( top.X, y ), new Vector2( top.X + names - 6, y + rowHeight ), true );
            sheet.AddText( new Vector2( top.X + 6, y + ( rowHeight - ImGui.GetTextLineHeight() ) / 2 ), bone == null ? 0xFFFFFFFF : studio.Lacks( bone ) ? 0xFF7C7C7C : chosenRow ? Chosen : 0xFFD8D8D8, label );
            sheet.PopClipRect();
            ImGui.PopID();

            var left = top.X + names;
            sheet.PushClipRect( new Vector2( left, y ), new Vector2( left + width, y + rowHeight ), true );
            var middle = y + rowHeight / 2;
            if( bone == null ) {
                // Every key frame of any bone
                var frames = PoseLayer.Bones.SelectMany( b => b.Value.Select( k => (b.Key, k.Frame) ) ).GroupBy( k => k.Frame );
                foreach( var group in frames ) {
                    var at = new Vector2( X( group.Key, left ), middle );
                    var all = group.All( k => Selected.Contains( (k.Key, k.Frame) ) );
                    Diamond( sheet, at, 5.5f * s, all ? Chosen : Summary, all );
                    foreach( var k in group ) keysAt.Add( (k.Key, k.Frame, at) ); // the summary picks every key of its frame
                }
            }
            else if( PoseLayer.Bones.TryGetValue( bone, out var keys ) ) {
                for( var k = 0; k < keys.Count; k++ ) {
                    var key = keys[k];
                    var at = new Vector2( X( key.Frame + ( Drag == Dragging.Keys && Selected.Contains( (bone, key.Frame) ) ? DragBy : 0 ), left ), middle );
                    if( k + 1 < keys.Count ) {
                        var next = new Vector2( X( keys[k + 1].Frame, left ), middle );
                        if( key.Ease == PoseLayer.Hold ) for( var x = at.X; x < next.X; x += 6 * s ) sheet.AddLine( new Vector2( x, middle ), new Vector2( Math.Min( x + 3 * s, next.X ), middle ), 0x80FFFFFF );
                        else sheet.AddLine( at, next, key.Ease == PoseLayer.Linear ? 0x90FFFFFF : key.Ease == PoseLayer.Custom ? 0x80F070D0 : 0x60FFC060, key.Ease == PoseLayer.Linear ? 1.5f : 3 );
                    }
                    var selected = Selected.Contains( (bone, key.Frame) );
                    var colour = key.Channels switch { PoseLayer.TurnKey => TurnColour, PoseLayer.MoveKey => MoveColour, PoseLayer.SizeKey => SizeColour, _ => Summary };
                    Diamond( sheet, at, 6 * s, selected ? Chosen : colour, selected );
                    // A dot under for each other thing the key changes
                    var dots = new List<uint>();
                    if( key.Has( PoseLayer.TurnKey ) ) dots.Add( TurnColour );
                    if( key.Has( PoseLayer.MoveKey ) ) dots.Add( MoveColour );
                    if( key.Has( PoseLayer.SizeKey ) ) dots.Add( SizeColour );
                    if( dots.Count > 1 ) for( var d = 0; d < dots.Count; d++ ) sheet.AddCircleFilled( at + new Vector2( ( d - ( dots.Count - 1 ) / 2f ) * 5 * s, 9 * s ), 1.8f * s, dots[d] );
                    keysAt.Add( (bone, key.Frame, at) );
                }
            }
            sheet.PopClipRect();
        }
        var sheetHeight = allRows.Count * rowHeight;
        // The key area as one item: choosing, boxing, dragging keys
        var area = new Vector2( top.X + names, top.Y );
        ImGui.SetCursorScreenPos( area );
        ImGui.InvisibleButton( "##keys", new Vector2( width, Math.Max( sheetHeight, ImGui.GetContentRegionAvail().Y ) ), ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight );
        var hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetMousePos();
        var under = keysAt.Where( k => Vector2.Distance( k.At, mouse ) < 7 * s ).ToList();
        if( hovered && under.Count > 0 ) {
            var k = under[0];
            var key = PoseLayer.Bones.GetValueOrDefault( k.Bone )?.Find( x => x.Frame == k.Frame );
            if( key != null && under.Select( u => u.Bone ).Distinct().Count() == 1 )
                Gui.SetTooltip( PoseIk.IsChain( k.Bone )
                    ? $"{Gui.T( PoseIk.Label( k.Bone ) )}  ·  {Gui.T( "第¦frame" )} {k.Frame}" + ( key.Has( PoseLayer.TurnKey ) ? $"\nIK {key.Turn.X * 100:0}%" : "" ) + ( key.Has( PoseLayer.MoveKey ) ? $"\n{Gui.T( "目标¦Target" )} {key.Move:F2}" : "" ) + ( key.Has( PoseLayer.SizeKey ) ? $"\n{Gui.T( "膝肘朝向¦Bend towards" )} {key.Size:F2}" : "" ) + $"\n{Gui.T( EaseName( key.Ease ) )}"
                    : $"{k.Bone}  ·  {Gui.T( "第¦frame" )} {k.Frame}" + ( key.Has( PoseLayer.TurnKey ) ? $"\n{Gui.T( "旋转¦Turn" )} {key.Turn:F1}°" : "" ) + ( key.Has( PoseLayer.MoveKey ) ? $"\n{Gui.T( "移动¦Move" )} {key.Move:F3}" : "" ) + ( key.Has( PoseLayer.SizeKey ) ? $"\n{Gui.T( "缩放¦Size" )} {key.Size:F2}" : "" ) + $"\n{Gui.T( EaseName( key.Ease ) )}" );
            else Gui.SetTooltip( $"{Gui.T( "第¦frame" )} {k.Frame}: {under.Count} {Gui.T( "个关键帧¦keys" )}" );
        }
        if( ImGui.IsItemClicked( ImGuiMouseButton.Left ) ) {
            DragFrom = mouse;
            DragBy = 0;
            var io = ImGui.GetIO();
            if( under.Count > 0 ) {
                var picked = under.Select( u => (u.Bone, u.Frame) ).ToList();
                var already = picked.All( Selected.Contains );
                if( io.KeyCtrl ) { foreach( var p in picked ) if( !Selected.Remove( p ) ) Selected.Add( p ); }
                else if( !already ) { if( !io.KeyShift ) Selected.Clear(); foreach( var p in picked ) Selected.Add( p ); }
                Drag = Dragging.Keys;
                Pressed = picked[0];
                if( picked.Select( p => p.Bone ).Distinct().Count() == 1 ) studio.Choose( picked[0].Bone, false, reveal: false );
            }
            else {
                if( !io.KeyCtrl && !io.KeyShift ) Selected.Clear();
                Drag = Dragging.Box;
            }
        }
        if( ImGui.IsItemClicked( ImGuiMouseButton.Right ) && under.Count > 0 && !under.All( u => Selected.Contains( (u.Bone, u.Frame) ) ) ) {
            Selected.Clear();
            foreach( var u in under ) Selected.Add( (u.Bone, u.Frame) );
        }
        if( hovered && ImGui.GetIO().MouseWheel != 0 && ( ImGui.GetIO().KeyCtrl || ImGui.GetIO().KeyAlt ) ) {
            var at = ( mouse.X - area.X ) / Zoom + First;
            Zoom = Math.Clamp( Zoom * MathF.Pow( 1.2f, ImGui.GetIO().MouseWheel ), 0.25f, 60 );
            First = Math.Max( -2, at - ( mouse.X - area.X ) / Zoom );
        }
        if( hovered && ImGui.GetIO().MouseWheel != 0 && ImGui.GetIO().KeyShift ) First = Math.Max( -2, First - ImGui.GetIO().MouseWheel * 30 / Zoom * 3 );
        if( hovered && ImGui.IsMouseDragging( ImGuiMouseButton.Middle ) ) First = Math.Max( -2, First - ImGui.GetIO().MouseDelta.X / Zoom );
        KeyMenu();
        ImGui.EndChild();

        // Following the mouse
        if( Drag is Dragging.RangeStart or Dragging.RangeEnd ) {
            if( ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                var at = FrameAt( mouse.X, rulerAt.X );
                if( Drag == Dragging.RangeStart ) SetRange( at, null ); else SetRange( null, at );
            }
            else Drag = Dragging.None;
        }
        else if( Drag == Dragging.Playhead ) {
            if( ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) Seek( FrameAt( mouse.X, rulerAt.X ) );
            else Drag = Dragging.None;
        }
        else if( Drag == Dragging.Keys ) {
            DragBy = ( int )MathF.Round( ( mouse.X - DragFrom.X ) / Zoom );
            if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                if( DragBy != 0 && ImGui.GetIO().KeyAlt ) {
                    // Alt: copies go there, the keys stay
                    PoseLayer.Remember();
                    var copies = PoseLayer.DuplicateKeys( Selected.ToList(), DragBy );
                    Selected.Clear();
                    foreach( var c in copies ) Selected.Add( c );
                    studio.Changed();
                    studio.Say( $"已复制 {copies.Count} 个关键帧到 {DragBy:+0;-0} 帧处¦Copied {copies.Count} keys {DragBy:+0;-0} frames on" );
                }
                else if( DragBy != 0 ) {
                    PoseLayer.Remember();
                    var moved = Selected.ToList();
                    PoseLayer.MoveKeys( moved, DragBy );
                    Selected.Clear();
                    foreach( var (bone, frame) in moved ) Selected.Add( (bone, Math.Max( 0, frame + DragBy )) );
                    studio.Changed();
                }
                else if( Vector2.Distance( mouse, DragFrom ) < 3 && Pressed is { } p ) Seek( p.Frame ); // a click on a key goes there
                (Drag, DragBy, Pressed) = (Dragging.None, 0, null);
            }
        }
        else if( Drag == Dragging.Box ) {
            var a = Vector2.Min( DragFrom, mouse );
            var b = Vector2.Max( DragFrom, mouse );
            draw.AddRectFilled( a, b, 0x30FFB040 );
            draw.AddRect( a, b, 0xC0FFB040 );
            if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
                if( Vector2.Distance( mouse, DragFrom ) < 3 ) Seek( FrameAt( mouse.X, area.X ) ); // a click on nothing goes to that frame
                else foreach( var k in keysAt ) if( k.At.X >= a.X && k.At.X <= b.X && k.At.Y >= a.Y && k.At.Y <= b.Y ) Selected.Add( (k.Bone, k.Frame) );
                Drag = Dragging.None;
            }
        }

        Playhead( draw, rulerAt, width, avail.Y );
    }

    /// <summary>The frame shown, over everything.</summary>
    private void Playhead( ImDrawListPtr draw, Vector2 rulerAt, float width, float height ) {
        var playX = X( Frame, rulerAt.X );
        if( playX >= rulerAt.X && playX <= rulerAt.X + width ) {
            draw.AddLine( new Vector2( playX, rulerAt.Y ), new Vector2( playX, rulerAt.Y + height ), 0xFF30C0F0, 2 );
            var tag = Frame.ToString();
            var tagSize = ImGui.CalcTextSize( tag ) + new Vector2( 8, 2 );
            draw.AddRectFilled( new Vector2( playX - tagSize.X / 2, rulerAt.Y ), new Vector2( playX + tagSize.X / 2, rulerAt.Y + tagSize.Y ), 0xFF30C0F0, 3 );
            draw.AddText( new Vector2( playX - tagSize.X / 2 + 4, rulerAt.Y + 1 ), 0xFF101010, tag );
        }
    }

    private static string EaseName( int ease ) => ease switch { 1 => "之后：线性¦Then: even", 2 => "之后：阶梯（保持）¦Then: hold", 3 => "之后：自定义曲线¦Then: own curve", _ => "之后：平滑¦Then: smooth" };

    private float X( float frame, float left ) => left + ( frame - First ) * Zoom;
    private int FrameAt( float x, float left ) => Math.Max( 0, ( int )MathF.Round( ( x - left ) / Zoom + First ) );

    private static void Seek( int frame ) {
        if( Playback.Host is not { } host ) return;
        host.Playing = false;
        host.Seek( frame );
    }

    private static void Diamond( ImDrawListPtr draw, Vector2 at, float r, uint colour, bool outline ) {
        draw.AddQuadFilled( at + new Vector2( 0, -r ), at + new Vector2( r, 0 ), at + new Vector2( 0, r ), at + new Vector2( -r, 0 ), colour );
        draw.AddQuad( at + new Vector2( 0, -r ), at + new Vector2( r, 0 ), at + new Vector2( 0, r ), at + new Vector2( -r, 0 ), outline ? 0xFFFFFFFF : 0xFF101010, outline ? 2 : 1 );
    }

    /// <summary>A gap with a thin line between groups of buttons; a new row when the next group would not fit.</summary>
    private static void Group( float next ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SameLine( 0, 10 * s );
        if( ImGui.GetContentRegionAvail().X < next * s ) { ImGui.NewLine(); return; }
        var at = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddLine( at + new Vector2( 0, 4 * s ), at + new Vector2( 0, ImGui.GetFrameHeight() - 4 * s ), 0x50FFFFFF, 1 );
        ImGui.Dummy( new Vector2( 1, ImGui.GetFrameHeight() ) );
        ImGui.SameLine( 0, 10 * s );
    }

    private static void Tip( string text ) { if( ImGui.IsItemHovered() ) Gui.SetTooltip( text ); }

    private void Toolbar() {
        var s = ImGuiHelpers.GlobalScale;
        var any = Selected.Count > 0;
        // ===== Row 1: what to look at, keys, how keys go on =====
        if( Modern.Primary( Graph ? FontAwesomeIcon.Th : FontAwesomeIcon.ChartLine, Graph ? "摄影表¦Dope sheet" : "曲线¦Curves", Graph ? Modern.Blue : Modern.Purple ) ) Graph = !Graph;
        Tip( "在摄影表（关键帧）和曲线编辑器（每个通道的数值曲线）之间切换 (Tab)¦Switches between the dope sheet and the curves of each channel (Tab)" );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Stream, "在刻度下显示技能里的动作、特效和声音，方便和它们对齐打关键帧¦Show the skill's animations, effects and sounds under the ruler, to key in time with them", "events", ShowEvents ? Modern.Blue : Modern.Grey ) ) ShowEvents = !ShowEvents;
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.Key, "打关键帧¦Key", Playback.RecordColorV, studio.Chosen.Count > 0 ) ) KeyChosen();
        Tip( "给选中的骨骼在当前帧打关键帧 (K)¦Keys the chosen bones at this frame (K)" );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.LayerGroup, "所有改过的骨骼在当前帧打关键帧¦Key every posed bone at this frame", "keyall", Playback.RecordColorV ) ) { PoseLayer.Remember(); PoseLayer.KeyAll( Frame ); studio.Changed(); }

        Group( 140 );
        if( Modern.Icon( FontAwesomeIcon.Copy, "复制所选关键帧 (Ctrl+C)¦Copy the chosen keys (Ctrl+C)", "copy" ) && any ) CopyKeys();
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Paste, "粘贴到当前帧 (Ctrl+V)¦Paste at this frame (Ctrl+V)", "paste" ) ) PasteKeys( false );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.ExchangeAlt, "镜像粘贴：贴到另一侧的骨骼上 (Ctrl+Shift+V)¦Paste mirrored onto the other side (Ctrl+Shift+V)", "pastemirror", Modern.Purple ) ) PasteKeys( true );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Trash, "删除所选关键帧 (Delete)¦Delete the chosen keys (Delete)", "delete", Modern.Red ) && any ) DeleteKeys();
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.ArrowsAltH, "拉长或压缩所选关键帧的时间（改节奏）¦Stretch or squeeze the chosen keys in time (the timing)", "scaletime", Modern.Amber ) && any ) ImGui.OpenPopup( "##scaletime" );
        ScaleMenu();
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Compress, "精简关键帧：去掉不影响动作的多余关键帧（右键设精度）¦Reduce keys: take out keys the motion does not need (right click for the tolerance)", "reduce", Modern.Green ) ) {
            // The chosen keys' bones, else the chosen bones, else every bone
            var bones = Selected.Count > 0 ? Selected.Select( k => k.Bone ).Distinct().ToList() : studio.Chosen.Count > 0 ? [.. studio.Chosen] : [.. PoseLayer.Bones.Keys];
            PoseLayer.Remember();
            var gone = PoseLayer.Reduce( bones, ReduceDegrees );
            Selected.RemoveWhere( k => PoseLayer.Bones.GetValueOrDefault( k.Bone )?.Exists( x => x.Frame == k.Frame ) != true );
            studio.Changed();
            studio.Say( gone > 0 ? $"去掉了 {gone} 个多余的关键帧¦Took out {gone} keys" : "没有多余的关键帧¦No key to spare" );
        }
        if( ImGui.BeginPopupContextItem( "##reduce" ) ) {
            ImGui.SetNextItemWidth( 160 * ImGuiHelpers.GlobalScale );
            Gui.SliderFloat( "精度（度）¦Tolerance (°)", ref ReduceDegrees, 0.05f, 5, "%.2f°" );
            Gui.TextDisabled( "越大去掉得越多，动作也可能变得越多¦Higher takes out more, and may change the motion more" );
            ImGui.EndPopup();
        }

        Group( 190 );
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "过渡¦Ease" );
        foreach( var (ease, name, icon) in new[] { (0, "平滑¦Smooth", FontAwesomeIcon.Water), (1, "线性¦Linear", FontAwesomeIcon.ChartLine), (2, "阶梯（保持再跳）¦Hold", FontAwesomeIcon.ShoePrints) } ) {
            ImGui.SameLine();
            if( Modern.Icon( icon, $"所选关键帧之后的过渡：{name.Split( '¦' )[0]}¦How the chosen keys go on: {name.Split( '¦' )[^1]}", $"ease{ease}" ) && any ) { PoseLayer.Remember(); PoseLayer.SetEase( Selected, ease ); studio.Changed(); }
        }
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.BezierCurve, "曲线预设：缓入、缓出、回弹、预备……¦Curve presets: ease in, out, overshoot, anticipate…", "presets", Modern.Purple ) ) ImGui.OpenPopup( "##presets" );
        PresetMenu();

        Group( Gui.Modern ? 90 : 230 );
        if( Gui.Modern ? Modern.Icon( FontAwesomeIcon.FileExport, "导出这一帧为 Brio 姿势¦Export frame as Brio pose", "brio", Modern.Blue ) : Modern.Primary( FontAwesomeIcon.FileExport, "导出这一帧为 Brio 姿势¦Export frame as Brio pose", Modern.Blue ) ) studio.ExportAt( Frame );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Cog, "显示设置：只看选中骨骼、旋转插值、缩放¦View: chosen bones only, turning, zoom", "settings" ) ) ImGui.OpenPopup( "##timelinesettings" );
        if( ImGui.BeginPopup( "##timelinesettings" ) ) {
            Gui.Checkbox( "只显示选中的骨骼¦Chosen bones only", ref OnlyChosen );
            var euler = PoseLayer.EulerTurns;
            if( Gui.Checkbox( "按角度数值插值（可转超过 180°）¦Turn by numbers (spins past 180°)", ref euler ) ) { PoseLayer.EulerTurns = euler; PoseLayer.Touch(); }
            Tip( "关：旋转走最短路径（四元数），不会万向锁或绕远路，推荐。\n开：按角度数字过渡，0° 到 360° 会转一整圈，用于旋转超过 180° 的动作。¦Off: turns take the shortest way (quaternions), no gimbal flips; best for most.\nOn: turns follow the numbers, so 0° to 360° spins a whole turn." );
            ImGui.SetNextItemWidth( 180 * s );
            Gui.SliderFloat( "横向缩放¦Zoom", ref Zoom, 0.25f, 60, "%.2f" );
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled( "(?)" );
        Tip( "鼠标：点选、Ctrl 多选、拖框选、双击行名选整行；拖动关键帧平移，按住 Alt 拖动是复制；点刻度尺跳帧；右键刻度尺设循环区间、标记、导出\n缩放：Ctrl+滚轮；平移：Shift+滚轮或中键拖动\n键盘：K 打关键帧 · Delete 删除 · Ctrl+C/V 复制粘贴 · Ctrl+Shift+V 镜像粘贴 · Ctrl+A 全选 · Ctrl+I 反选 · Tab 曲线 · ↑↓ 上/下一个关键帧 · ←→ 逐帧¦Mouse: click, Ctrl-click, box, double click a row name to choose; drag keys to shift, Alt-drag to copy; click the ruler to go to a frame; right click the ruler for the loop, markers, export\nZoom: Ctrl+wheel; pan: Shift+wheel or middle drag\nKeys: K key · Delete · Ctrl+C/V · Ctrl+Shift+V mirrored · Ctrl+A all · Ctrl+I invert · Tab curves · Up/Down keys · Left/Right frames" );
        if( any ) { ImGui.SameLine(); Modern.Chip( $"已选 {Selected.Count} 个关键帧¦{Selected.Count} keys chosen", Modern.Amber ); }
        PlayRow();
    }

    /// <summary>The preview's sound switch and the sounds heard, beside the play button (ends with SameLine).</summary>
    public static Action? Sound;

    /// <summary>The second row: playing and going from key to key, the loop, markers, speed and the breakdown.</summary>
    private void PlayRow() {
        var s = ImGuiHelpers.GlobalScale;
        IEnumerable<string>? bones = OnlyChosen && studio.Chosen.Count > 0 ? studio.Chosen : null;
        if( Modern.Icon( FontAwesomeIcon.StepBackward, "上一个关键帧 (↑)¦Previous key (Up)", "prevkey" ) ) GoKey( false, bones );
        ImGui.SameLine();
        if( Playback.Host is { } host && Playback.PlayButton( host.Playing ) ) host.Playing = !host.Playing;
        ImGui.SameLine();
        Sound?.Invoke();
        if( Modern.Icon( FontAwesomeIcon.StepForward, "下一个关键帧 (↓)¦Next key (Down)", "nextkey" ) ) GoKey( true, bones );
        ImGui.SameLine();
        // Auto key, as the record button beside Blender's play controls (the same switch as in the studio; docked, it is under the preview)
        if( !Gui.Modern && Modern.Icon( studio.AutoKey ? FontAwesomeIcon.Circle : FontAwesomeIcon.DotCircle, studio.AutoKey ? "自动关键帧：开（改动记在当前帧）¦Auto key: on (changes are keyed at this frame)" : "自动关键帧：关¦Auto key: off", "autokey", studio.AutoKey ? Playback.RecordColorV : Modern.Grey ) ) studio.AutoKey = !studio.AutoKey;
        if( !Gui.Modern ) ImGui.SameLine();
        var capNow = Playback.Host?.Length ?? 300;
        var isCustomCap = Playback.Host?.HasCustomLength == true;
        if( Modern.ChipButton( "##poseFrameCap", $"第 {Frame} 帧 / {capNow}¦Frame {Frame} / {capNow}", isCustomCap ? Modern.Blue : Modern.Grey, FontAwesomeIcon.Clock ) ) ImGui.OpenPopup( "##poseFrameCapPop" );
        Tip( "点击调整当前帧与时间轴播放上限（可设 10–30000 帧）¦Click to jump to a frame or change timeline max length (10–30000)" );
        if( ImGui.BeginPopup( "##poseFrameCapPop" ) ) {
            Gui.TextDisabled( "时间轴帧数与播放上限¦Frame & Playback Limit" );
            ImGui.Separator();
            var cur = Frame;
            ImGui.SetNextItemWidth( 150 * s );
            if( ImGui.InputInt( Gui.T( "当前帧¦Current frame" ) + "##jumpFrame", ref cur, 1, 10 ) ) Seek( Math.Clamp( cur, 0, Math.Max( 1, capNow ) ) );
            var cap = capNow;
            ImGui.SetNextItemWidth( 150 * s );
            if( ImGui.InputInt( Gui.T( "播放上限 (帧)¦Max frames" ) + "##maxFrames", ref cap, 30, 100 ) ) {
                Playback.Host?.SetLength( Math.Clamp( cap, 10, 30000 ) );
            }
            ImGui.Spacing();
            Gui.TextDisabled( "快捷上限¦Quick presets" );
            var presets = new[] { 60, 120, 180, 300, 600, 1200, 2400 };
            for( var i = 0; i < presets.Length; i++ ) {
                if( i > 0 ) ImGui.SameLine( 0, 4 * s );
                if( ImGui.SmallButton( $"{presets[i]}##cap{presets[i]}" ) ) Playback.Host?.SetLength( presets[i] );
            }
            ImGui.Spacing();
            var lastKey = PoseLayer.Bones.Values.SelectMany( k => k ).Select( k => k.Frame ).DefaultIfEmpty( 0 ).Max();
            if( ImGui.SmallButton( Gui.T( $"对齐最后关键帧 ({Math.Max( 30, lastKey + 10 )})¦Fit last key ({Math.Max( 30, lastKey + 10 )})" ) ) ) {
                Playback.Host?.SetLength( Math.Clamp( Math.Max( 30, lastKey + 10 ), 10, 30000 ) );
            }
            ImGui.SameLine( 0, 6 * s );
            if( ImGui.SmallButton( Gui.T( "恢复自动¦Reset auto" ) ) ) Playback.Host?.SetLength( null );
            ImGui.EndPopup();
        }
        if( !Gui.Modern ) { // docked, the layers are listed on the left
            ImGui.SameLine();
            studio.LayerChip();
        }
        if( Playback.Host is { } speedHost ) {
            ImGui.SameLine();
            ImGui.SetNextItemWidth( 64 * s );
            if( ImGui.BeginCombo( "##speed", $"{speedHost.Speed:0.##}x" ) ) {
                foreach( var v in new[] { 0.1f, 0.25f, 0.5f, 1f, 1.5f, 2f } ) if( ImGui.Selectable( $"{v:0.##}x", v == speedHost.Speed ) ) speedHost.Speed = v;
                ImGui.EndCombo();
            }
            Tip( "播放速度（慢放看细节）¦Play speed (slow it down to look closely)" );
        }

        Group( 230 );
        if( Modern.Icon( FontAwesomeIcon.AngleDoubleLeft, "循环区间从当前帧开始¦Loop from this frame", "loopstart", Modern.Green ) ) SetRange( Frame, null );
        ImGui.SameLine();
        if( Playback.Range is { } range ) {
            Modern.Chip( $"循环 {range.Start}–{range.End}¦Loop {range.Start}–{range.End}", Modern.Green, FontAwesomeIcon.Redo );
            Tip( "播放时只在这一段里循环；在刻度尺上拖动绿色边线调整¦Plays this part over and over; drag the green edges on the ruler" );
        }
        else {
            ImGui.AlignTextToFramePadding();
            Gui.TextDisabled( "整段循环¦Whole clip" );
            Tip( "用左右两个绿色按钮把当前帧设为循环的开始或结束¦Make this frame the loop's start or end with the green buttons" );
        }
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.AngleDoubleRight, "循环区间到当前帧结束¦Loop to this frame", "loopend", Modern.Green ) ) SetRange( null, Frame );
        if( Playback.Range != null ) {
            ImGui.SameLine();
            if( Modern.Icon( FontAwesomeIcon.Times, "清除循环区间¦Clear the loop", "loopclear" ) ) Playback.Range = null;
        }
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.MapMarker, "在当前帧加标记（右键刻度尺可改名或删除）¦Marker at this frame (right click the ruler to rename or delete)", "marker", Modern.Blue ) ) AddMarker( Frame );

        Group( 330 );
        studio.BreakdownRow( true );
    }

    private float TimeScale = 2;
    private float ReduceDegrees = 0.5f;
    private bool ScaleFromPlayhead = true;

    private void ScaleMenu() {
        if( !ImGui.BeginPopup( "##scaletime" ) ) return;
        var s = ImGuiHelpers.GlobalScale;
        Gui.TextDisabled( $"{Selected.Count} 个关键帧¦{Selected.Count} keys" );
        ImGui.SetNextItemWidth( 220 * s );
        Gui.SliderFloat( "倍数¦Times", ref TimeScale, 0.25f, 4, "×%.2f" );
        foreach( var v in new[] { 0.5f, 0.75f, 1.5f, 2f } ) {
            if( ImGui.SmallButton( $"×{v:0.##}" ) ) TimeScale = v;
            ImGui.SameLine();
        }
        ImGui.NewLine();
        Gui.Checkbox( "以当前帧为中心（否则以第一个所选关键帧）¦About this frame (else the first chosen key)", ref ScaleFromPlayhead );
        Gui.TextDisabled( "大于 1 变慢、间隔变长；小于 1 变快¦Above 1 slower, keys further apart; below 1 faster" );
        if( Modern.Primary( FontAwesomeIcon.Check, "应用¦Apply", Modern.Amber ) && Selected.Count > 0 ) {
            PoseLayer.Remember();
            var pivot = ScaleFromPlayhead ? Frame : Selected.Min( k => k.Frame );
            var moved = PoseLayer.ScaleKeys( Selected.ToList(), pivot, TimeScale );
            Selected.Clear();
            foreach( var k in moved ) Selected.Add( k );
            studio.Changed();
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    /// <summary>Chooses every key of a row (the summary: every key), adding to the choice with Ctrl.</summary>
    private void SelectRow( string? bone ) {
        if( !ImGui.GetIO().KeyCtrl ) Selected.Clear();
        foreach( var (name, keys) in PoseLayer.Bones ) if( bone == null || name.Equals( bone, StringComparison.OrdinalIgnoreCase ) ) foreach( var k in keys ) Selected.Add( (name, k.Frame) );
    }

    private void GoKey( bool forward, IEnumerable<string>? bones ) {
        if( PoseLayer.NextKey( Frame, forward, bones ) is { } f ) Seek( f );
    }

    private static void SetRange( int? start, int? end ) {
        var (a, b) = Playback.Range ?? (0, Playback.Host?.Length ?? 60);
        a = start ?? a;
        b = end ?? b;
        if( b < a ) (a, b) = (b, a);
        Playback.Range = b > a ? (a, b) : null;
    }

    private static void AddMarker( int frame ) {
        if( Playback.Markers.Any( m => m.Frame == frame ) ) return;
        Playback.Markers.Add( (frame, $"{Gui.T( "标记¦Marker" )} {Playback.Markers.Count + 1}") );
        Playback.Markers.Sort( ( x, y ) => x.Frame.CompareTo( y.Frame ) );
    }

    private void KeyMenu() {
        if( !ImGui.BeginPopupContextItem( "##keymenu" ) ) return;
        var at = FrameAt( ImGui.GetMousePosOnOpeningCurrentPopup().X, ImGui.GetItemRectMin().X );
        if( Gui.Selectable( "在当前帧给选中骨骼打关键帧¦Key the chosen bones here" ) ) KeyChosen();
        if( Gui.Selectable( "复制¦Copy", false, Selected.Count == 0 ? ImGuiSelectableFlags.Disabled : 0 ) ) CopyKeys();
        if( Gui.Selectable( $"粘贴到第 {at} 帧¦Paste at frame {at}", false, PoseLayer.Copied.Count == 0 ? ImGuiSelectableFlags.Disabled : 0 ) ) { PoseLayer.Remember(); PoseLayer.Paste( at ); studio.Changed(); }
        if( Gui.Selectable( $"镜像粘贴到第 {at} 帧¦Paste mirrored at frame {at}", false, PoseLayer.Copied.Count == 0 ? ImGuiSelectableFlags.Disabled : 0 ) ) { PoseLayer.Remember(); PoseLayer.Paste( at, true ); studio.Changed(); }
        if( Gui.Selectable( "删除¦Delete", false, Selected.Count == 0 ? ImGuiSelectableFlags.Disabled : 0 ) ) DeleteKeys();
        ImGui.Separator();
        foreach( var (ease, name) in new[] { (0, "之后平滑¦Smooth after"), (1, "之后线性¦Linear after"), (2, "之后阶梯（保持）¦Hold after") } )
            if( Gui.Selectable( name, false, Selected.Count == 0 ? ImGuiSelectableFlags.Disabled : 0 ) ) { PoseLayer.Remember(); PoseLayer.SetEase( Selected, ease ); studio.Changed(); }
        if( ImGui.BeginMenu( Gui.T( "之后用曲线预设¦Curve preset after" ), Selected.Count > 0 ) ) {
            foreach( var (name, curve) in PoseLayer.Presets ) if( Gui.Selectable( name ) ) { PoseLayer.Remember(); PoseLayer.SetEase( Selected, PoseLayer.Custom, curve ); studio.Changed(); }
            ImGui.EndMenu();
        }
        ImGui.Separator();
        if( Gui.Selectable( $"导出第 {at} 帧为 Brio 姿势…¦Export frame {at} as a Brio pose…" ) ) studio.ExportAt( at );
        ImGui.EndPopup();
    }

    private void Keys() {
        if( CurveKeys() ) return;
        if( EffectSelection.Key( ImGuiKey.Delete ) || EffectSelection.Key( ImGuiKey.X ) ) DeleteKeys();
        else if( EffectSelection.Key( ImGuiKey.C, ctrl: true ) ) CopyKeys();
        else if( EffectSelection.Key( ImGuiKey.V, ctrl: true ) ) PasteKeys( false );
        else if( EffectSelection.Key( ImGuiKey.V, ctrl: true, shift: true ) ) PasteKeys( true );
        else if( EffectSelection.Key( ImGuiKey.Tab ) ) Graph = !Graph;
        else if( EffectSelection.Key( ImGuiKey.UpArrow ) ) GoKey( false, null );
        else if( EffectSelection.Key( ImGuiKey.DownArrow ) ) GoKey( true, null );
        else if( EffectSelection.Key( ImGuiKey.LeftArrow ) ) Seek( Math.Max( 0, Frame - 1 ) );
        else if( EffectSelection.Key( ImGuiKey.RightArrow ) ) Seek( Frame + 1 );
        else if( EffectSelection.Key( ImGuiKey.I, ctrl: true ) ) {
            var all = PoseLayer.Bones.SelectMany( b => b.Value.Select( k => (b.Key, k.Frame) ) ).ToList();
            var was = Selected.ToHashSet();
            Selected.Clear();
            foreach( var k in all ) if( !was.Contains( k ) ) Selected.Add( k );
        }
        else if( EffectSelection.Key( ImGuiKey.A, ctrl: true ) ) { Selected.Clear(); foreach( var (bone, keys) in PoseLayer.Bones ) foreach( var k in keys ) Selected.Add( (bone, k.Frame) ); }
        else studio.SharedKeys();
    }

    private void KeyChosen() {
        PoseLayer.Remember();
        PoseLayer.KeyAll( Frame, studio.Chosen );
        studio.Changed();
    }

    private void CopyKeys() => studio.Say( $"已复制 {PoseLayer.Copy( Selected )} 个关键帧¦Copied {Selected.Count} keys" );

    private void PasteKeys( bool mirrored ) {
        if( PoseLayer.Copied.Count == 0 ) return;
        PoseLayer.Remember();
        var count = PoseLayer.Paste( Frame, mirrored );
        studio.Changed();
        studio.Say( mirrored ? $"已镜像粘贴 {count} 个关键帧¦Pasted {count} keys mirrored" : $"已粘贴 {count} 个关键帧¦Pasted {count} keys" );
    }

    private void DeleteKeys() {
        if( Selected.Count == 0 ) return;
        PoseLayer.Remember();
        PoseLayer.RemoveKeys( Selected );
        Selected.Clear();
        studio.Changed();
    }
}
