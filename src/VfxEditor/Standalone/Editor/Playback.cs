using System.Collections.Generic;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using System;
using VfxEditor.AvfxFormat;
using System.Linq;

namespace VfxEditor.Standalone {
    /// <summary>The preview, as far as the editors need it: where it is, and taking it elsewhere.</summary>
    public interface IPlayback {
        int Frame { get; }
        int Length { get; }
        bool Playing { get; set; }
        bool Loop { get; set; }
        /// <summary>How fast it plays: 1 is the game's speed.</summary>
        float Speed { get => 1; set { } }
        /// <summary>True when the user has manually overridden the timeline playback upper limit.</summary>
        bool HasCustomLength => false;
        /// <summary>Sets the playback upper limit (in frames), or pass null / <= 0 to restore automatic length.</summary>
        void SetLength( int? frames ) { }
        void Seek( int frame );
        /// <summary>Frames a node has been there for, or null when it is not there now.</summary>
        float? AgeOf( AvfxNode node );
    }

    public static class Playback {
        public static IPlayback Host { get; set; }

        /// <summary>
        /// The part played over and over (Spine's loop start and end); null plays it all. While playing, reaching the end
        /// goes back to the start; a frame before the start goes to it.
        /// </summary>
        public static (int Start, int End)? Range { get; set; }
        /// <summary>Named frames on the ruler, to find moments again (a hit, a step).</summary>
        public static List<(int Frame, string Name)> Markers { get; } = [];

        /// <summary>Where play goes next from a frame, keeping to the range: null to carry on.</summary>
        public static int? Wrap( float frame ) => Range is { } r && r.End > r.Start && ( frame >= r.End || frame < r.Start ) ? r.Start : null;

        /// <summary>
        /// Auto key (the record button): changes made in the preview, the timeline and the settings write a key at the frame
        /// shown, instead of changing the value at every frame alike.
        /// </summary>
        public static bool AutoKey { get; set; }
        /// <summary>The host's message line.</summary>
        public static Action<string> Say { get; set; } = _ => { };

        /// <summary>The frame on a node's own curves that the preview shows now, or null when it is not there.</summary>
        public static int? LocalFrame( AvfxNode node ) => Host?.AgeOf( node ) is { } age ? Math.Max( 0, ( int )MathF.Round( age ) ) : null;

        /// <summary>The colours of the record button and its marks.</summary>
        public const uint RecordColor = 0xFF3A3AE0;
        public static readonly System.Numerics.Vector4 RecordColorV = new( 0.88f, 0.23f, 0.23f, 1 );
        public static readonly System.Numerics.Vector4 PlayingColorV = new( 0.20f, 0.62f, 0.32f, 1 );

        /// <summary>Play / pause, green while playing.</summary>
        public static bool PlayButton( bool playing ) {
            if( playing ) ImGui.PushStyleColor( ImGuiCol.Button, PlayingColorV );
            var hit = Gui.Tool( playing ? FontAwesomeIcon.Pause : FontAwesomeIcon.Play, playing ? "暂停（空格）¦Pause (Space)" : "播放（空格）¦Play (Space)" );
            if( playing ) ImGui.PopStyleColor();
            return hit;
        }

        /// <summary>The record button: auto key on or off (Shift+K).</summary>
        public static void AutoKeyButton() {
            var on = AutoKey;
            if( on ) ImGui.PushStyleColor( ImGuiCol.Button, RecordColorV );
            if( Gui.Tool( FontAwesomeIcon.Circle, "自动关键帧（Shift+K）¦Auto key (Shift+K)", false,
                "开着时，在预览里移动、旋转、缩放，在时间轴或设置里改数值，都在当前帧写关键帧（没动画的属性会自动开始动画）。关着时改的是整条曲线¦On: moving, turning and sizing in the preview and changing values in the timeline or the settings key the frame shown (unanimated properties start animating). Off: the whole curve changes" ) ) AutoKey = !AutoKey;
            if( on ) ImGui.PopStyleColor();
            if( on ) {
                ImGui.SameLine();
                ImGui.TextColored( RecordColorV, Gui.T( "● 自动关键帧¦● Auto key" ) );
            }
        }
        /// <summary>The node whose settings are being drawn.</summary>
        public static AvfxNode Drawing { get; set; }

        // ===== Panels below =====

        /// <summary>The timeline and the curves have windows of their own.</summary>
        public static bool TimelineBelow { get; set; }
        public static bool CurvesBelow { get; set; }
        public static Action<bool> ShowTimeline { get; set; } = _ => { };
        public static Action<bool> ShowCurves { get; set; } = _ => { };
        /// <summary>One of those is being drawn: wide and low.</summary>
        public static bool Wide { get; private set; }
        /// <summary>The timeline panel draws its bars only; the chosen row's settings have a column of their own.</summary>
        public static bool BarsOnly { get; set; }

        /// <summary>
        /// Kept false so the original tabs stay visible alongside the outliner selection (#1).
        /// </summary>
        public static bool Focused { get; set; } = false;
        /// <summary>Draws a node's animated properties as stopwatches (the application's), alongside its Animation tab.</summary>
        public static Action<AvfxNode> Stopwatches { get; set; }

        /// <summary>
        /// Draws an optional collapsible stopwatch strip above the original Animation curve editor,
        /// returning false so the original curve editor always remains visible (#12).
        /// </summary>
        public static bool DrewAnimation( AvfxNode node ) {
            if( !Gui.Modern || Stopwatches == null ) return false;
            if( ImGui.CollapsingHeader( Gui.T( "秒表快捷 K 帧（与下方时间轴联动）¦Quick stopwatches (with timeline)" ) + "##StopwatchesBox" ) ) {
                Stopwatches( node );
                ImGui.Separator();
            }
            return false;
        }

        public static void InPanel( Action draw ) {
            Wide = true;
            try { draw(); }
            finally { Wide = false; }
        }

        /// <summary>
        /// Both the right-side editor and the bottom timeline/graph panel stay visible simultaneously (#9).
        /// </summary>
        public static bool Elsewhere( bool below, string text, Action<bool> show ) {
            if( Wide ) return false;
            if( !below ) {
                if( Gui.SmallButton( "在下方面板里打开（时间轴/图表）¦Open in the panel below" ) ) show( true );
            }
            return false;
        }

        // ===== Jumping between right editor and bottom timeline =====

        private static int JumpFrame = -99;
        /// <summary>A property picked in the timeline: the right editor switches to its tab and selects it.</summary>
        public static (AvfxNode Node, AvfxBase Curve)? Jump { get; private set; }
        public static void JumpTo( AvfxNode node, AvfxBase curve ) { Jump = (node, curve); JumpFrame = ImGui.GetFrameCount(); }
        /// <summary>For a tab of a node: selected once when a jump to it is waiting.</summary>
        public static ImGuiTabItemFlags JumpTab( AvfxNode node, Func<AvfxBase, bool> wants = null ) {
            if( Jump == null || ImGui.GetFrameCount() - JumpFrame > 30 ) { Jump = null; return 0; }
            return Jump.Value.Node == node && ( wants == null || wants( Jump.Value.Curve ) ) ? ImGuiTabItemFlags.SetSelected : 0;
        }
        public static void JumpDone() => Jump = null;

        /// <summary>A property picked in the right editor (Data/Animation/UV/Texture): the bottom timeline jumps to it (#12).</summary>
        public static (AvfxNode Node, AvfxBase Item)? JumpToTimeline { get; private set; }
        public static int JumpToTimelineSeq { get; private set; }
        public static void FollowInTimeline( AvfxNode node, AvfxBase item ) {
            if( node == null || item == null ) return;
            JumpToTimeline = (node, item);
            JumpToTimelineSeq++;
        }

        /// <summary>Tracks the last frame where a global Ctrl+Z / Ctrl+Y fired so nested panels never undo twice.</summary>
        public static int LastUndoFrame { get; set; } = -1;

        // ===== Frames or seconds =====

        /// <summary>Times are shown in seconds instead of frames (the files keep frames, 30 to a second).</summary>
        public static bool Seconds { get; set; }
        public const float PerSecond = 30;

        /// <summary>A time as the user wants to read it.</summary>
        public static string Time( float frame ) => Seconds ? $"{frame / PerSecond:0.00}s" : $"{frame:0}";

        /// <summary>A ruler's numbered tick.</summary>
        public static string Tick( int frame ) => Seconds ? ( frame % 30 == 0 ? $"{frame / 30}s" : $"{frame / PerSecond:0.##}s" ) : $"{frame}";

        /// <summary>The spacing of a ruler's numbered ticks: round frames, or round parts of a second.</summary>
        public static int RulerStep( float pixelsPerFrame, float least = 45 ) => ( Seconds ? new[] { 3, 6, 15, 30, 60, 150, 300, 600 } : new[] { 1, 2, 5, 10, 15, 30, 60, 150, 300, 600 } ).FirstOrDefault( s => s * pixelsPerFrame >= least, 600 );

        /// <summary>The button that switches between frames and seconds.</summary>
        public static void DrawUnitSwitch() {
            if( ImGui.SmallButton( Gui.T( Seconds ? "秒¦sec" : "帧¦frm" ) + "##unit" ) ) Seconds = !Seconds;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( Seconds ? "时间按秒显示，点一下改成帧（文件里存的是帧，1 秒 = 30 帧）¦Times in seconds; click for frames (30 frames to a second)" : "时间按帧显示，点一下改成秒（1 秒 = 30 帧）¦Times in frames; click for seconds (30 frames to a second)" );
        }

        /// <summary>The host's own controls beside the play button (speed, sound, triggers), each ending with SameLine.</summary>
        public static Action Tools { get; set; }

        /// <summary>The preview's controls and time, for use beside what is being edited.</summary>
        public static void DrawBar() {
            if( Wide || Host is not { } host ) return; // a panel has it at its top
            ImGui.PushID( "Playback" );
            if( PlayButton( host.Playing ) ) host.Playing = !host.Playing;
            ImGui.SameLine();
            if( Gui.Tool( FontAwesomeIcon.StepBackward, "回到开头¦To the start" ) ) host.Seek( 0 );
            ImGui.SameLine();
            if( Gui.Tool( FontAwesomeIcon.StepForward, "下一帧¦Next frame" ) ) host.Seek( host.Frame + 1 );
            ImGui.SameLine();
            var loop = host.Loop;
            Gui.Toggle( FontAwesomeIcon.Redo, "循环¦Loop", ref loop );
            if( loop != host.Loop ) host.Loop = loop;
            ImGui.SameLine();
            AutoKeyButton();
            ImGui.SameLine();
            DrawUnitSwitch();
            ImGui.SameLine();
            Tools?.Invoke();
            var frame = host.Frame;
            ImGui.SetNextItemWidth( -1 );
            var shown = Seconds ? $"{frame / PerSecond:0.00} 秒（帧 %d）¦{frame / PerSecond:0.00} s (frame %d)" : "帧 %d¦frame %d";
            if( Gui.SliderInt( "##time", ref frame, 0, host.Length, shown ) ) host.Seek( frame );
            ImGui.PopID();
        }

        /// <summary>When the scheduler starts a timeline, in frames of the preview.</summary>
        public static int StartOf( AvfxTimeline timeline ) {
            foreach( var scheduler in timeline.File.Main.Schedulers ) foreach( var item in scheduler.Items ) if( item.TimelineSelect.Selected == timeline ) return Math.Max( 0, item.StartTime.Value );
            return 0;
        }
    }
}
