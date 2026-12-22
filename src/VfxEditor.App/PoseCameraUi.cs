using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The camera animation of an MMD dance: brought in with the motion or from a file of its own, played along with it in the preview.</summary>
internal sealed partial class PoseWindow {
    /// <summary>A .vmd: its dance, its camera, or both.</summary>
    private void ImportVmd( string path, Standalone.Core.HavokSkeleton skeleton ) {
        try {
            var file = File.ReadAllBytes( path );
            var (bones, camera) = VmdCamera.Holds( file );
            BvhImport.Motion? motion = null;
            if( bones || !camera ) {
                try { motion = VmdImport.Parse( file, out _ ); }
                catch( InvalidDataException ) when( camera ) { } // a camera's file may carry a bone or two of no use
            }
            if( motion != null ) ImportMotion( path, motion, skeleton );
            if( !camera ) return;
            if( motion == null ) PoseLayer.Remember();
            else if( StatusBad ) return;
            var said = motion == null ? "" : Status + "\n";
            ImportCamera( path, file, skeleton );
            Status = said + Status;
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private void ImportCamera( string path, byte[] file, Standalone.Core.HavokSkeleton skeleton ) {
        if( VmdCamera.Parse( file, VmdCamera.ScaleFor( skeleton ), Path.GetFileNameWithoutExtension( path ), Frame ) is not { } track ) { Say( "这个 VMD 里没有镜头¦This VMD holds no camera", true ); return; }
        CameraTrack.Current = track;
        CameraTrack.Follow = true;
        if( !Timeline.IsOpen ) Timeline.IsOpen = true;
        if( Playback.Host is { Length: > 0 } host && track.End > host.Length ) host.SetLength( Math.Clamp( track.End, 10, 30000 ) );
        Say( $"已导入镜头 {track.Name}：{track.Keys.Count} 个关键帧，第 {track.Start}–{track.End} 帧¦Imported the camera {track.Name}: {track.Keys.Count} keys, frames {track.Start}–{track.End}" );
    }

    private bool CameraShifting;

    /// <summary>In the import card: the camera there is, whether the preview follows it, and where it starts.</summary>
    private void CameraControls( Standalone.Core.HavokSkeleton skeleton ) {
        if( CameraTrack.Current is not { } track ) return;
        var s = ImGuiHelpers.GlobalScale;
        ImGui.Spacing();
        Modern.Card( "camera", () => {
            Modern.Chip( $"镜头 {track.Name}¦Camera {track.Name}", Modern.Purple, FontAwesomeIcon.Video );
            Gui.TextDisabled( $"{track.Keys.Count} 个关键帧，第 {track.Start}–{track.End} 帧¦{track.Keys.Count} keys, frames {track.Start}–{track.End}" );
            var follow = CameraTrack.Follow;
            if( Gui.Checkbox( "预览跟随镜头¦The preview follows it", ref follow ) ) CameraTrack.Follow = follow;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "手动转动视角会自动取消跟随，从当前画面接着看¦Turning the view by hand lets go, and carries on from what is shown" );
            ImGui.SetNextItemWidth( Math.Min( 140 * s, ImGui.GetContentRegionAvail().X * 0.5f ) );
            var start = track.Start;
            if( ImGui.DragInt( Gui.T( "从第几帧开始¦Starts at frame" ), ref start, 0.3f, -30000, 30000 ) ) {
                if( !CameraShifting ) PoseLayer.Remember();
                CameraShifting = true;
                track.Start = start;
            }
            if( !ImGui.IsItemActive() ) CameraShifting = false;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "镜头和舞蹈对不上时，拖这个数值，或在时间轴里拖镜头那一行¦When camera and dance do not line up, drag this, or the camera's row in the timeline" );
            if( Modern.Secondary( FontAwesomeIcon.Trash, "去掉镜头¦Take the camera off" ) ) {
                PoseLayer.Remember();
                CameraTrack.Current = null;
            }
            Modern.Hint( "镜头只在预览里播放，不会写进游戏动作¦The camera plays in the preview only; it is not written into the game animation" );
        }, edge: Modern.Purple );
        ImGui.Spacing();
    }
}

internal sealed partial class PoseTimeline {
    private (float Mouse, int Start)? CameraDrag;

    /// <summary>The camera's keys in a row under the ruler: a click goes to a frame, a drag shifts the whole camera in time. Returns its height.</summary>
    private float CameraStrip( CameraTrack track, ImDrawListPtr draw, float left, Vector2 at, float width ) {
        var s = ImGuiHelpers.GlobalScale;
        var height = MathF.Round( ImGui.GetTextLineHeight() + 6 * s );
        draw.AddRectFilled( new Vector2( left, at.Y ), at + new Vector2( width, height ), 0xFF241E26 );
        draw.AddText( new Vector2( left + 10 * s, at.Y + 3 * s ), CameraTrack.Follow ? 0xFFE0A0D0 : 0xFF808080, Gui.T( "镜头¦Camera" ) );
        draw.PushClipRect( at, at + new Vector2( width, height ), true );
        float a = X( track.Start, at.X ), b = X( track.End, at.X );
        draw.AddRectFilled( new Vector2( a, at.Y + 3 * s ), new Vector2( Math.Max( b, a + 2 * s ), at.Y + height - 3 * s ), 0x50C070A0, 3 * s );
        var before = float.MinValue;
        foreach( var key in track.Keys ) {
            var x = X( track.Start + key.Frame, at.X );
            if( x < at.X - 6 * s || x - before < 2 ) continue; // out of sight, or on the one before
            if( x > at.X + width + 6 * s ) break;
            Diamond( draw, new Vector2( x, at.Y + height / 2 ), 4 * s, 0xFFE0A0D0, false );
            before = x;
        }
        draw.PopClipRect();
        ImGui.SetCursorScreenPos( at );
        ImGui.InvisibleButton( "##camera", new Vector2( width, height ) );
        var mouse = ImGui.GetMousePos().X;
        if( ImGui.IsItemActive() && ImGui.IsMouseDragging( ImGuiMouseButton.Left, 4 ) ) {
            if( CameraDrag == null ) { PoseLayer.Remember(); CameraDrag = (ImGui.GetIO().MouseClickedPos[0].X, track.Start); }
            track.Start = CameraDrag.Value.Start + ( int )MathF.Round( ( mouse - CameraDrag.Value.Mouse ) / Zoom );
            Gui.SetTooltip( $"镜头从第 {track.Start} 帧开始¦The camera starts at frame {track.Start}" );
        }
        else if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{track.Name}\n点一下跳到那一帧，左右拖动调整镜头和动作的对齐¦{track.Name}\nClick to go to a frame, drag to line the camera up with the motion" );
        if( ImGui.IsItemDeactivated() ) {
            if( CameraDrag == null ) Seek( ( int )MathF.Round( FrameAt( mouse, at.X ) ) );
            CameraDrag = null;
        }
        return height;
    }
}
