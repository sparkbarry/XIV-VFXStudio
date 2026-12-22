using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The playing skill laid out in rows, one per kind, as XIV Instant Edit's timeline has it: animations, expressions,
/// sounds, effects, props, and the hand-made pose keys. A click opens the thing in its editor; the ruler moves the time.
/// </summary>
internal sealed class ArrangeWindow( PreviewWindow preview ) {
    public const string Title = "技能排布¦Arrangement###Arrange";
    public bool IsOpen;
    public Action<string>? OpenFile;
    public Action<string, string>? EditMotion;
    public Action? OpenPose, OpenTmb;
    /// <summary>Moves an event of the skill's own timeline (actor, track, entry) to a frame.</summary>
    public Action<(int Actor, int Track, int Entry), int>? Move;
    private object? Dragged;
    private float DragFrom;
    private float PixelsPerFrame = 1, FirstFrame;
    private bool Zoomed;
    private object? Chosen;
    private (int, int, int)? ChosenAt;
    private SkillTimeline? ShownSkill;
    private string ShownFor = "";

    /// <summary>What was clicked last: a motion, effect, sound, prop or pose key; null for nothing.</summary>
    public object? Picked => preview.PlayingSkill?.Skill is { } skill && skill == ShownSkill ? Chosen : null;
    /// <summary>The settings of the chosen thing are in a panel of their own, so none are drawn beside the rows.</summary>
    public Func<bool> SettingsElsewhere = () => false;
    /// <summary>Called when something is clicked.</summary>
    public Action<object?> OnPick = _ => { };

    public void Pick( object? item ) {
        Chosen = item;
        ChosenAt = item == null ? null : preview.PlayingSkill?.Skill.PlaceOf( item );
        OnPick( item );
    }

    /// <summary>The skill read again after a change has new objects for the same events: the choice moves to those.</summary>
    private void Follow( SkillTimeline skill ) {
        if( skill == ShownSkill ) return;
        ShownSkill = skill;
        if( ShownFor != skill.Source ) (ShownFor, Zoomed, Chosen, ChosenAt) = (skill.Source, false, null, null);
        else if( ChosenAt is { } place ) Chosen = skill.ItemAt( place );
        else if( Chosen is SkillTimeline.Motion m ) Chosen = skill.Motions.Concat( skill.Faces ).FirstOrDefault( x => x.Clip.Name == m.Clip.Name && x.Start == m.Start );
        else if( Chosen is SkillTimeline.Effect e ) Chosen = skill.Effects.FirstOrDefault( x => x.Path == e.Path && x.Start == e.Start );
    }

    private sealed record Bar( string Lane, float Start, float Length, string Text, uint Colour, object Item );

    public void Draw() {
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 1200, 360 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen, ImGuiWindowFlags.NoScrollbar ) ) Body();
        ImGui.End();
    }

    private void Body() {
        // The time has its bar on the preview (or the timeline panel); the ruler here moves it too

        if( preview.PlayingSkill is not { } player ) {
            Gui.TextWrapped( "在预览里播放一个技能（“技能…”或“在技能里播放”），它的动作、表情、声音、特效和道具会按时间排在这里¦Play a skill in the preview (Skill… or Play in skill); its animations, expressions, sounds, effects and props are laid out here by time" );
            return;
        }
        var skill = player.Skill;
        Follow( skill );
        ImGui.SameLine();
        Gui.TextDisabled( $"{skill.Source}  ·  {skill.Length:0} 帧¦{skill.Source}  ·  {skill.Length:0} frames" );
        ImGui.SameLine();
        if( OpenTmb != null && Gui.SmallButton( "在 TMB 编辑器里改时间¦Change times in the TMB editor" ) ) OpenTmb();

        var bars = new List<Bar>();
        foreach( var m in skill.Motions ) bars.Add( new( "动作¦Motion", m.Start, m.Length, m.Clip.Name, 0xFF3A8CC8, m ) );
        foreach( var f in skill.Faces ) bars.Add( new( "表情¦Expression", f.Start, f.Length, f.Clip.Name, 0xFFB050C0, f ) );
        foreach( var s in skill.Sounds ) bars.Add( new( "声音¦Sound", s.Start, Math.Max( 4, preview.SoundShape( s.Path, s.Index )?.Length ?? 8 ), $"{Path.GetFileNameWithoutExtension( s.Path )} #{s.Index}", 0xFF40B0B0, s ) );
        foreach( var e in skill.Effects ) bars.Add( new( "特效¦Effect", e.Start, e.Length, Path.GetFileNameWithoutExtension( e.Path ), 0xFFC07060, e ) );
        foreach( var p in skill.Summons ) bars.Add( new( "道具¦Prop", p.Start, p.Length, Path.GetFileNameWithoutExtension( p.Model ), 0xFF50A070, p ) );
        foreach( var (bone, keys) in PoseLayer.Bones ) foreach( var k in keys ) bars.Add( new( "姿势¦Pose", k.Frame, 0, bone, 0xFF40D0FF, (bone, k.Frame) ) );
        string[] lanes = ["动作¦Motion", "表情¦Expression", "声音¦Sound", "特效¦Effect", "道具¦Prop", "姿势¦Pose"];

        if( SettingsElsewhere() ) {
            Lanes( lanes, bars, Math.Max( 30, skill.Length ), skill );
            return;
        }
        var detail = 300 * ImGuiHelpers.GlobalScale;
        ImGui.BeginChild( "##lanes", new Vector2( -detail, 0 ), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse );
        Lanes( lanes, bars, Math.Max( 30, skill.Length ), skill );
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild( "##detail", Vector2.Zero, ImGuiChildFlags.Borders );
        Detail( player );
        ImGui.EndChild();
    }

    private void Lanes( string[] lanes, List<Bar> bars, float length, SkillTimeline skill ) {
        var io = ImGui.GetIO();
        var draw = ImGui.GetWindowDrawList();
        var corner = ImGui.GetCursorScreenPos();
        var size = Vector2.Max( ImGui.GetContentRegionAvail(), new Vector2( 200, 120 ) );
        var head = 110 * ImGuiHelpers.GlobalScale;
        var ruler = ImGui.GetFrameHeight();
        var row = MathF.Max( ImGui.GetFrameHeight() * 1.2f, ( size.Y - ruler ) / lanes.Length );
        // Fits the whole skill until the view is zoomed or panned by hand
        if( !Zoomed ) (PixelsPerFrame, FirstFrame) = (( size.X - head - 10 ) / ( length + 4 ), -2);
        ImGui.InvisibleButton( "##canvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle );
        var hovered = ImGui.IsItemHovered();
        float X( float frame ) => corner.X + head + ( frame - FirstFrame ) * PixelsPerFrame;

        draw.AddRectFilled( corner, corner + size, 0xFF202020 );
        draw.AddRectFilled( corner, new Vector2( corner.X + size.X, corner.Y + ruler ), 0xFF181818 );
        var step = Playback.RulerStep( PixelsPerFrame );
        draw.PushClipRect( new Vector2( corner.X + head, corner.Y ), corner + size, true );
        for( var f = ( int )MathF.Floor( FirstFrame / step ) * step; X( f ) < corner.X + size.X; f += step ) {
            draw.AddLine( new Vector2( X( f ), corner.Y + ruler ), new Vector2( X( f ), corner.Y + size.Y ), 0xFF303030 );
            draw.AddText( new Vector2( X( f ) + 2, corner.Y + 1 ), 0xFFA0A0A0, Playback.Tick( f ) );
        }
        draw.PopClipRect();

        Bar? under = null;
        // A bar of the skill's own timeline follows the mouse while it is dragged, in whole frames
        var (moved, snapped) = Dragged != null ? Moved( bars, io.MousePos.X ) : (0, null);
        if( moved != 0 && ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) bars = [.. bars.Select( b => Equals( b.Item, Dragged ) ? b with { Start = Math.Max( 0, b.Start + moved ) } : b )];
        for( var i = 0; i < lanes.Length; i++ ) {
            var top = corner.Y + ruler + i * row;
            if( i % 2 == 1 ) draw.AddRectFilled( new Vector2( corner.X, top ), new Vector2( corner.X + size.X, top + row ), 0x10FFFFFF );
            draw.AddText( new Vector2( corner.X + 6, top + ( row - ImGui.GetTextLineHeight() ) / 2 ), 0xFFD0D0D0, Gui.T( lanes[i] ) );
            draw.PushClipRect( new Vector2( corner.X + head, top ), new Vector2( corner.X + size.X, top + row ), true );
            // Overlapping bars of one row stack in thinner strips
            var mine = bars.Where( b => b.Lane == lanes[i] ).OrderBy( b => b.Start ).ToList();
            var ends = new List<float>();
            var slots = mine.Select( b => {
                var slot = ends.FindIndex( e => e <= b.Start );
                if( slot < 0 ) { slot = ends.Count; ends.Add( 0 ); }
                ends[slot] = b.Start + Math.Max( b.Length, 6 / PixelsPerFrame + 40 / PixelsPerFrame );
                return slot;
            } ).ToList();
            var strip = ( row - 4 ) / Math.Max( 1, ends.Count );
            for( var k = 0; k < mine.Count; k++ ) {
                var bar = mine[k];
                var y = top + 2 + slots[k] * strip;
                var a = new Vector2( X( bar.Start ), y );
                var b = new Vector2( bar.Length > 0 ? X( bar.Start + bar.Length ) : a.X + 8, y + strip - 1 );
                if( bar.Length <= 0 ) {
                    var mid = new Vector2( a.X, y + strip / 2 );
                    var r = MathF.Min( 6, strip / 2 );
                    draw.AddQuadFilled( mid - new Vector2( 0, r ), mid + new Vector2( r, 0 ), mid + new Vector2( 0, r ), mid - new Vector2( r, 0 ), bar.Colour );
                    b = mid + new Vector2( r, r );
                    a = mid - new Vector2( r, r );
                }
                else {
                    draw.AddRectFilled( a, b, Equals( bar.Item, Chosen ) ? 0xFFFFFFFF & bar.Colour | 0xFF000000 : bar.Colour & 0xD0FFFFFF, 3 );
                    if( Equals( bar.Item, Chosen ) ) draw.AddRect( a, b, 0xFFFFFFFF, 3, 0, 2 );
                    if( bar.Item is ValueTuple<float, string, int> sound && preview.SoundShape( sound.Item2, sound.Item3 ) is { Length: > 0 } shape ) {
                        // The sound's loudness over time, mirrored about the middle of its bar
                        var middle = ( a.Y + b.Y ) / 2;
                        var half = ( b.Y - a.Y ) / 2 - 1;
                        var peak = Math.Max( 0.05f, shape.Max() );
                        for( var f = 0; f < shape.Length; f++ ) {
                            float x0 = X( bar.Start + f ), x1 = X( bar.Start + f + 1 );
                            var h = shape[f] / peak * half;
                            draw.AddRectFilled( new Vector2( x0, middle - h ), new Vector2( MathF.Max( x0 + 1, x1 - 0.5f ), middle + h ), 0x90FFFFFF );
                        }
                    }
                    if( b.X - a.X > 20 ) draw.AddText( a + new Vector2( 4, MathF.Max( 0, ( strip - ImGui.GetTextLineHeight() ) / 2 ) ), 0xFFFFFFFF, bar.Text );
                }
                if( hovered && io.MousePos.X >= a.X && io.MousePos.X <= b.X && io.MousePos.Y >= a.Y && io.MousePos.Y <= b.Y ) under = bar;
            }
            draw.PopClipRect();
        }
        if( snapped is { } line && ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
            // What the dragged bar lines up with
            var x = X( line );
            draw.AddLine( new Vector2( x, corner.Y + ruler ), new Vector2( x, corner.Y + size.Y ), 0xFF60E0FF, 1.5f );
            draw.AddText( new Vector2( x + 4, corner.Y + ruler + 2 ), 0xFF60E0FF, $"{line:0}" );
        }
        foreach( var (frame, name) in Playback.Markers ) {
            var x = X( frame );
            if( x < corner.X + head ) continue;
            draw.AddLine( new Vector2( x, corner.Y + ruler ), new Vector2( x, corner.Y + size.Y ), 0x6040A0FF );
            draw.AddText( new Vector2( x + 3, corner.Y + size.Y - ImGui.GetTextLineHeight() - 2 ), 0xA040A0FF, name );
        }
        if( Playback.Host is { } host ) {
            var x = X( host.Frame );
            if( x >= corner.X + head ) draw.AddLine( new Vector2( x, corner.Y ), new Vector2( x, corner.Y + size.Y ), 0xFFE0C040, 2 );
        }
        // While dragging, the tip is about the bar being dragged, where it would go
        if( Dragged != null && ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) under = bars.FirstOrDefault( b => Equals( b.Item, Dragged ) ) ?? under;
        var movable = under != null && skill.PlaceOf( under.Item ) != null;
        if( movable || Dragged != null ) ImGui.SetMouseCursor( ImGuiMouseCursor.ResizeEw );
        if( under != null ) Gui.SetTooltip( $"{under.Text}  ·  {under.Start:0}–{under.Start + under.Length:0}" + ( movable && Dragged == null ? Gui.T( "\n左右拖动改开始时间（会吸附到其他条的头尾、当前帧、标记，按住 Shift 不吸附）¦\nDrag sideways to move it (snaps to other bars' ends, the current frame and markers; hold Shift not to)" ) : "" ) );
        if( Dragged != null && !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) {
            var frames = moved;
            var start = bars.FirstOrDefault( b => Equals( b.Item, Dragged ) )?.Start;
            if( frames != 0 && start != null && skill.PlaceOf( Dragged ) is { } place ) Move?.Invoke( place, ( int )Math.Max( 0, start.Value + frames ) );
            Dragged = null;
        }

        if( hovered && io.MouseWheel != 0 ) {
            var frame = FirstFrame + ( io.MousePos.X - corner.X - head ) / PixelsPerFrame;
            PixelsPerFrame = Math.Clamp( PixelsPerFrame * MathF.Pow( 1.15f, io.MouseWheel ), 0.3f, 60 );
            Zoomed = true;
            FirstFrame = frame - ( io.MousePos.X - corner.X - head ) / PixelsPerFrame;
        }
        if( hovered && ImGui.IsMouseDragging( ImGuiMouseButton.Middle ) ) { FirstFrame -= io.MouseDelta.X / PixelsPerFrame; Zoomed = true; }
        if( hovered && ImGui.IsKeyPressed( ImGuiKey.F ) ) Zoomed = false;
        if( ImGui.IsItemActive() && ImGui.IsMouseDown( ImGuiMouseButton.Left ) && io.MouseClickedPos[0].Y < corner.Y + ruler )
            Playback.Host?.Seek( Math.Max( 0, ( int )MathF.Round( FirstFrame + ( io.MousePos.X - corner.X - head ) / PixelsPerFrame ) ) );
        if( ImGui.IsItemClicked( ImGuiMouseButton.Left ) && io.MousePos.Y >= corner.Y + ruler ) {
            Pick( under?.Item );
            if( under != null ) Playback.Host?.Seek( ( int )under.Start );
            if( under != null && skill.PlaceOf( under.Item ) != null ) (Dragged, DragFrom) = (under.Item, io.MousePos.X);
        }
        if( hovered && ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) && under != null ) Open( under.Item );
    }

    /// <summary>
    /// How far the dragged bar has come, in whole frames, and the frame it lines up with when its start or end comes within a
    /// few pixels of another bar's start or end, the current frame or a marker (not with Shift held).
    /// </summary>
    private (float Frames, float? Line) Moved( List<Bar> bars, float mouseX ) {
        var frames = MathF.Round( ( mouseX - DragFrom ) / PixelsPerFrame );
        var bar = bars.FirstOrDefault( b => Equals( b.Item, Dragged ) );
        if( bar == null || ImGui.GetIO().KeyShift ) return (frames, null);
        var targets = bars.Where( b => !Equals( b.Item, Dragged ) && b.Length > 0 ).SelectMany( b => new[] { b.Start, b.Start + b.Length } )
            .Concat( Playback.Markers.Select( m => ( float )m.Frame ) ).Append( 0 );
        if( Playback.Host is { } host ) targets = targets.Append( host.Frame );
        var reach = 8 / PixelsPerFrame;
        float? best = null, line = null;
        foreach( var target in targets ) {
            foreach( var edge in bar.Length > 0 ? new[] { 0f, bar.Length } : [0f] ) {
                var shift = target - ( bar.Start + edge ) - frames;
                if( MathF.Abs( shift ) <= reach && ( best == null || MathF.Abs( shift ) < MathF.Abs( best.Value ) ) ) (best, line) = (shift, target);
            }
        }
        return best is { } by ? (MathF.Round( frames + by ), line) : (frames, null);
    }

    private void Open( object item ) {
        switch( item ) {
            case SkillTimeline.Effect e: OpenFile?.Invoke( e.Path ); break;
            case SkillTimeline.Motion m when preview.PlayingSkill?.Skill.PapOf( m ) is { } pap: EditMotion?.Invoke( pap, m.Clip.Name ); break;
            case SkillTimeline.Summon s: OpenFile?.Invoke( s.Model ); break;
            case ValueTuple<float, string, int> sound: OpenFile?.Invoke( sound.Item2 ); break;
            case (string, int): OpenPose?.Invoke(); break;
        }
    }

    private void Detail( SkillPlayer player ) {
        switch( Chosen ) {
            case null:
                Gui.TextWrapped( "点一个条看它的内容，双击在编辑器里打开；左右拖动技能自己的条改开始时间（写进 TMB，可撤销）；滚轮缩放，中键拖动，F 显示全部，在刻度上拖动改时间¦Click a bar to see it, double click opens it in its editor; drag the skill's own bars sideways to move them (written into the TMB, can be undone); wheel zooms, middle drag pans, F shows all, drag on the ruler to move the time" );
                break;
            case SkillTimeline.Effect e:
                Gui.SeparatorText( "特效¦Effect" );
                Gui.TextWrapped( e.Path );
                Gui.TextUnformatted( $"{Gui.T( "开始¦Start" )} {e.Start:0} · {Gui.T( "时长¦Length" )} {e.Length:0}" );
                Gui.TextUnformatted( $"{Gui.T( "绑定点¦Bind point" )} {e.BindPoint} · {e.Origin} → {e.Goal}" );
                if( e.Scale != Vector3.One ) Gui.TextUnformatted( $"{Gui.T( "缩放¦Scale" )} {e.Scale.X:0.##}, {e.Scale.Y:0.##}, {e.Scale.Z:0.##}" );
                if( Gui.Button( "在特效编辑器里打开¦Open in the effect editor" ) ) OpenFile?.Invoke( e.Path );
                break;
            case SkillTimeline.Motion m:
                Gui.SeparatorText( player.Skill.Faces.Contains( m ) ? "表情¦Expression" : "动作¦Motion" );
                Gui.TextUnformatted( m.Clip.Name );
                if( player.Skill.PapOf( m ) is { } pap ) {
                    Gui.TextWrapped( pap );
                    if( Gui.Button( "编辑动作¦Edit animation" ) ) EditMotion?.Invoke( pap, m.Clip.Name );
                }
                Gui.TextUnformatted( $"{Gui.T( "开始¦Start" )} {m.Start:0} · {Gui.T( "时长¦Length" )} {m.Length:0} · {Gui.T( "速度¦Speed" )} {m.Speed:0.##}" );
                if( OpenPose != null && Gui.Button( "在这段动作上摆姿势¦Pose on this animation" ) ) OpenPose();
                break;
            case ValueTuple<float, string, int> sound:
                Gui.SeparatorText( "声音¦Sound" );
                Gui.TextWrapped( sound.Item2 );
                Gui.TextUnformatted( $"#{sound.Item3} · {Gui.T( "开始¦Start" )} {sound.Item1:0}" + ( preview.SoundShape( sound.Item2, sound.Item3 ) is { } heard ? $" · {Gui.T( "时长¦Length" )} {heard.Length} ({heard.Length / 30f:0.00} s)" : "" ) );
                if( Gui.Button( "在声音编辑器里打开¦Open in the sound editor" ) ) OpenFile?.Invoke( sound.Item2 );
                break;
            case SkillTimeline.Summon s:
                Gui.SeparatorText( "道具¦Prop" );
                Gui.TextWrapped( s.Model );
                Gui.TextUnformatted( $"{Gui.T( "开始¦Start" )} {s.Start:0} · {Gui.T( "时长¦Length" )} {s.Length:0}" );
                break;
            case (string bone, int frame):
                Gui.SeparatorText( "姿势关键帧¦Pose key" );
                Gui.TextUnformatted( $"{bone} · {frame}" );
                if( OpenPose != null && Gui.Button( "打开姿势窗口¦Open the pose window" ) ) OpenPose();
                break;
        }
    }
}
