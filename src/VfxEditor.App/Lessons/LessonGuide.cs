using System.Numerics;
using System.Text.Json;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The list of lessons, and the small window that leads through one: it says what to do next, outlines where, and goes on
/// by itself once that is done. Every step can also be skipped, and gone back to.
/// </summary>
internal sealed class LessonGuide {
    public const string Title = "新手教程¦Lessons###Lessons", GuideTitle = "教程¦Lesson###LessonGuide";
    /// <summary>How long a step stays, ticked, before the next one comes.</summary>
    private const double Rest = 1.4;

    public bool IsOpen;
    private readonly HostUi ui;
    private Lesson? Now;
    private int At;
    private LessonFacts? Then; // when the step began
    private double? DoneAt;
    private bool Before; // it was already so when the step began: say it, and wait for a click
    private bool Small;
    private Vector2? Home; // the place it belongs at, and where its lower corner is
    private Vector2 Foot;
    private bool Dragged;

    public LessonGuide( HostUi ui ) {
        this.ui = ui;
        Read();
    }

    private static float S => ImGuiHelpers.GlobalScale;
    private bool Ended => Now != null && At >= Now.Steps.Length;

    // ===== What was done, kept between runs =====

    private sealed class Kept {
        public List<string> Done { get; set; } = [];
        /// <summary>The step each lesson was left at.</summary>
        public Dictionary<string, int> Left { get; set; } = [];
        /// <summary>Not offered on the start page any more.</summary>
        public bool Away { get; set; }
    }
    private Kept Notes = new();
    private static string KeptPath => Path.Combine( Dalamud.PluginInterface.ConfigDirectory.ToString(), "lessons.json" );

    private void Read() {
        try { if( File.Exists( KeptPath ) ) Notes = JsonSerializer.Deserialize<Kept>( File.ReadAllText( KeptPath ) ) ?? new(); }
        catch( Exception e ) when( e is JsonException or IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "lessons.json" ); }
    }

    private void Keep() {
        try { File.WriteAllText( KeptPath, JsonSerializer.Serialize( Notes ) ); }
        catch( Exception e ) when( e is IOException or UnauthorizedAccessException ) { Dalamud.Error( e, "lessons.json" ); }
    }

    public bool Away { get => Notes.Away; set { Notes.Away = value; Keep(); } }
    public bool IsDone( Lesson lesson ) => Notes.Done.Contains( lesson.Id );
    private int LeftAt( Lesson lesson ) => Math.Clamp( Notes.Left.GetValueOrDefault( lesson.Id ), 0, lesson.Steps.Length - 1 );

    // ===== Going through one =====

    public void Begin( Lesson lesson, bool afresh = false ) {
        (Now, IsOpen, Small, Home) = (lesson, false, false, null);
        Go( afresh ? 0 : LeftAt( lesson ) );
    }

    private void Go( int step ) {
        if( Now is not { } lesson ) return;
        At = Math.Clamp( step, 0, lesson.Steps.Length );
        if( Ended ) {
            Notes.Left.Remove( lesson.Id );
            if( !IsDone( lesson ) ) Notes.Done.Add( lesson.Id );
        }
        else {
            Notes.Left[lesson.Id] = At;
            lesson.Steps[At].Begin?.Invoke( ui );
        }
        Keep();
        Rebase();
    }

    /// <summary>What there is now counts as there when the step began, so an example that was opened does not tick it.</summary>
    public void Rebase() => (Then, DoneAt, Before) = (null, null, false);

    private void Watch( LessonStep step ) {
        if( step.Done is not { } done ) return;
        var now = ui.Facts();
        if( Then == null ) {
            Then = now;
            if( done( now, now ) ) (DoneAt, Before) = (ImGui.GetTime(), true);
        }
        else if( DoneAt == null && done( now, Then ) ) DoneAt = ImGui.GetTime();
        // Not while something is being dragged or chosen
        if( DoneAt is { } at && !Before && ImGui.GetTime() - at > Rest && !ImGui.IsAnyItemActive() && !ImGui.IsPopupOpen( "", ImGuiPopupFlags.AnyPopup ) ) Go( At + 1 );
    }

    // ===== Drawing =====

    public void Draw() {
        if( IsOpen ) DrawList();
        if( Now is not { } lesson ) return;
        if( !Ended ) {
            Watch( lesson.Steps[At] );
            if( !Ended && !Small && DoneAt == null ) Point( lesson.Steps[At] );
        }
        DrawGuide( lesson );
    }

    /// <summary>A line around where to click.</summary>
    private static void Point( LessonStep step ) {
        if( step.At.Where( Spots.Clear ).Select( Spots.Find ).FirstOrDefault( p => p != null ) is not var (min, max) ) return;
        var beat = 0.5f + 0.5f * MathF.Sin( ( float )ImGui.GetTime() * 4 );
        var panel = max.Y - min.Y > 120 * S;
        var spread = new Vector2( panel ? -2 * S : ( 3 + 2 * beat ) * S );
        var draw = ImGui.GetForegroundDrawList( ImGui.GetMainViewport() );
        draw.AddRect( min - spread, max + spread, ImGui.GetColorU32( Modern.Amber with { W = 0.55f + 0.45f * beat } ), 6 * S, 0, ( panel ? 2 : 2.5f ) * S );
    }

    private void DrawGuide( Lesson lesson ) {
        var view = ImGui.GetMainViewport();
        // At the lower left of the preview: clear of its tools above and of the notes at the lower right of the window. The
        // templates cover the preview; under their settings there is room.
        var templates = ui.TemplatesInFront ? Spots.Find( TemplatesWindow.Title ) : null;
        var (corner, end) = templates ?? Spots.Find( PreviewWindow.Title ) ?? (view.WorkPos, view.WorkPos + view.WorkSize - new Vector2( 0, ImGui.GetFrameHeight() ));
        var home = templates != null ? end - new Vector2( 10, 10 ) * S : new Vector2( corner.X + 12 * S, end.Y - 88 * S );
        ImGui.SetNextWindowViewport( view.ID );
        if( home != Home ) (Home, Foot) = (home, home); // until that place moves, it can be dragged elsewhere
        // Held by its lower edge, so that the buttons stay under the mouse from step to step
        ImGui.SetNextWindowPos( Foot, ImGuiCond.Always, new Vector2( templates != null ? 1 : 0, 1 ) );
        ImGui.SetNextWindowSize( new Vector2( 360 * S, 0 ) );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 14, 10 ) * S );
        ImGui.PushStyleVar( ImGuiStyleVar.WindowRounding, 8 * S );
        ImGui.PushStyleColor( ImGuiCol.WindowBg, 0xF82A2A2E );
        ImGui.PushStyleColor( ImGuiCol.Border, ImGui.GetColorU32( Modern.Amber with { W = 0.7f } ) );
        var open = ImGui.Begin( Gui.Window( GuideTitle ), ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoMove );
        ImGui.PopStyleColor( 2 ); // the window's own; its buttons keep the usual border
        if( open ) {
            // Above the panels and other windows, but not above an open menu
            if( !ImGui.IsPopupOpen( "", ImGuiPopupFlags.AnyPopup ) ) ImGuiP.BringWindowToDisplayFront( ImGuiP.GetCurrentWindow() );
            Bar( lesson );
            if( !Small ) {
                if( Ended ) DrawEnd( lesson );
                else DrawStep( lesson, lesson.Steps[At] );
            }
            Drag( view );
        }
        ImGui.End();
        ImGui.PopStyleVar( 2 );
    }

    private void Drag( ImGuiViewportPtr view ) {
        if( ImGui.IsMouseClicked( ImGuiMouseButton.Left ) && ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() ) Dragged = true;
        if( !ImGui.IsMouseDown( ImGuiMouseButton.Left ) ) Dragged = false;
        if( Dragged ) Foot = Vector2.Clamp( Foot + ImGui.GetIO().MouseDelta, view.WorkPos + new Vector2( 40 * S ), view.WorkPos + view.WorkSize );
    }

    private void Bar( Lesson lesson ) {
        var icon = ImGui.GetFrameHeight() + 2 * S;
        var room = ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored( Modern.Amber, lesson.Icon.ToIconString() );
        ImGui.SameLine();
        Gui.TextDisabled( global::VfxEditor.Standalone.Editor.Pages.Fit( Gui.T( lesson.Title ), room - icon * 3 - 20 * S ) );
        ImGui.SameLine( start + room - icon * 3 );
        if( Modern.Icon( FontAwesomeIcon.List, "全部课程¦All lessons", "all" ) ) IsOpen = true;
        ImGui.SameLine( start + room - icon * 2 );
        if( Modern.Icon( Small ? FontAwesomeIcon.ChevronUp : FontAwesomeIcon.Minus, Small ? "展开¦Unfold" : "先收起来¦Fold up", "small" ) ) (Small, Home) = (!Small, null);
        ImGui.SameLine( start + room - icon );
        if( Modern.Icon( FontAwesomeIcon.Times, "结束，下次从这一步接着学¦Stop here; next time it goes on from this step", "close" ) ) Now = null;
    }

    private void DrawStep( Lesson lesson, LessonStep step ) {
        Dots( lesson );
        Modern.Title( step.Title, 1.15f );
        Gui.TextWrapped( step.Text );
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        if( DoneAt != null ) Modern.Hint( FontAwesomeIcon.CheckCircle, Before ? "这一步已经做好了¦This is done already" : "做到了¦Done", Modern.Green );
        else if( step.Help is var (text, act) && step.Helps?.Invoke( ui.Facts() ) != false ) {
            if( Modern.Secondary( FontAwesomeIcon.HandPointer, text ) ) act( ui );
        }
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        // Reading steps and done ones go on with the blue button; before that, the way on is a quiet one
        var next = At + 1 == lesson.Steps.Length ? "完成¦Finish" : "下一步¦Next";
        if( Modern.Secondary( FontAwesomeIcon.ArrowLeft, "上一步¦Back", At > 0 ) ) { Go( At - 1 ); return; }
        ImGui.SameLine();
        ImGui.SetCursorPosX( ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - Modern.Width( next, true ) );
        if( step.Done == null || DoneAt != null ) ImGui.PushStyleColor( ImGuiCol.Button, Modern.Blue );
        else ImGui.PushStyleColor( ImGuiCol.Button, ImGui.GetStyle().Colors[( int )ImGuiCol.Button] );
        var on = Modern.Secondary( FontAwesomeIcon.ArrowRight, next );
        ImGui.PopStyleColor();
        if( on ) Go( At + 1 );
    }

    private void Dots( Lesson lesson ) {
        var draw = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        var gap = 4 * S;
        var width = ( ImGui.GetContentRegionAvail().X - gap * ( lesson.Steps.Length - 1 ) ) / lesson.Steps.Length;
        for( var i = 0; i < lesson.Steps.Length; i++ ) {
            var from = at + new Vector2( i * ( width + gap ), 0 );
            draw.AddRectFilled( from, from + new Vector2( width, 4 * S ), ImGui.GetColorU32( i < At || i == At && DoneAt != null ? Modern.Green : i == At ? Modern.Amber : new Vector4( 1, 1, 1, 0.14f ) ), 2 * S );
        }
        ImGui.Dummy( new Vector2( 0, 6 * S ) );
    }

    private void DrawEnd( Lesson lesson ) {
        ImGui.TextColored( Modern.Green, FontAwesomeIcon.CheckCircle.ToIconString() );
        ImGui.SameLine();
        Modern.Title( "这一课学完了¦Lesson finished", 1.15f );
        var next = LessonBook.After( lesson );
        Gui.TextWrapped( next != null ? $"下一课：{Zh( next.Title )}¦Next: {En( next.Title )}" : "教程都学完了。“帮助 > 新手教程…”里随时能再看¦That was the last one. They are always there under “Help > Lessons…”" );
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        if( next != null && Modern.Primary( FontAwesomeIcon.ArrowRight, "学下一课¦Next lesson", Modern.Blue ) ) { Begin( next ); return; }
        if( next != null ) ImGui.SameLine();
        if( Modern.Secondary( FontAwesomeIcon.Check, "先到这里¦That is all for now" ) ) Now = null;
    }

    private static string Zh( string text ) => text.Split( '¦' )[0];
    private static string En( string text ) => text.Split( '¦' )[^1];

    // ===== The list =====

    private void DrawList() {
        var view = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos( view.WorkPos + view.WorkSize / 2, ImGuiCond.Appearing, new Vector2( 0.5f ) );
        ImGui.SetNextWindowSize( Vector2.Min( new Vector2( 680, 620 ) * S, view.WorkSize * 0.92f ), ImGuiCond.Appearing );
        ImGui.SetNextWindowSizeConstraints( new Vector2( 440, 300 ) * S, new Vector2( 4000 ) );
        if( Gui.Begin( Title, ref IsOpen, ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings ) ) {
            Modern.Hint( "每一课都在真正的界面里做，会标出点哪里，做完一步自动到下一步¦Each lesson is done in the real windows: it marks where to click and goes on by itself when a step is done" );
            if( !ui.HasGameInstall ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, "还没有找到游戏。课程要读取游戏文件，请先在“界面 > 设置游戏目录…”里选择游戏¦The game was not found. The lessons read its files: choose its folder under “View > Game Folder…” first", Modern.Amber );
            ImGui.Spacing();
            foreach( var lesson in LessonBook.Shown ) {
                Modern.Card( lesson.Id, () => Row( lesson ), 0, lesson == Now ? Modern.Amber with { W = 0.7f } : null );
                ImGui.Spacing();
            }
        }
        ImGui.End();
    }

    private void Row( Lesson lesson ) {
        ImGui.TextColored( Modern.Amber, lesson.Icon.ToIconString() );
        ImGui.SameLine();
        Modern.Title( lesson.Title, 1.15f );
        Modern.Hint( lesson.Goal );
        Modern.Chip( $"约 {lesson.Minutes} 分钟¦About {lesson.Minutes} min", Modern.Grey, FontAwesomeIcon.Clock );
        if( lesson.Needs.Length > 0 ) {
            Modern.Flow( $"需要 {Zh( lesson.Needs )}¦Needs {En( lesson.Needs )}", true );
            Modern.Chip( $"需要 {Zh( lesson.Needs )}¦Needs {En( lesson.Needs )}", Modern.Grey );
        }
        if( IsDone( lesson ) ) {
            Modern.Flow( "学过了¦Done", true );
            Modern.Chip( "学过了¦Done", Modern.Green, FontAwesomeIcon.Check );
        }
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        var left = LeftAt( lesson );
        var words = left > 0 ? $"接着学（第 {left + 1} 步）¦Go on (step {left + 1})" : IsDone( lesson ) ? "再学一遍¦Do it again" : "开始¦Start";
        if( Modern.Primary( FontAwesomeIcon.Play, words, Modern.Blue, ui.HasGameInstall ) ) Begin( lesson );
        if( left > 0 ) {
            Modern.Flow( "从头开始¦From the start", true );
            if( Modern.Secondary( FontAwesomeIcon.Undo, "从头开始¦From the start", ui.HasGameInstall ) ) Begin( lesson, true );
        }
        if( lesson.Demo == null ) return;
        Modern.Flow( "看做好的例子¦See it finished", true );
        if( Modern.Secondary( FontAwesomeIcon.Eye, "看做好的例子¦See it finished", ui.HasGameInstall ) ) { IsOpen = false; ui.TryDemo( lesson ); }
        if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( lesson.DemoHelp );
    }

    // ===== On the start page =====

    /// <summary>A strip with the lessons for those who have not done them; nothing once it was put away or all are done.</summary>
    public void DrawStrip( float width ) {
        var shown = LessonBook.Shown.ToList();
        if( Away || shown.All( IsDone ) ) return;
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored( new Vector4( 0.94f, 0.94f, 0.95f, 1 ), Gui.T( "新手教程：照着做一遍¦Lessons: learn by doing" ) );
        ImGui.SameLine( width - ImGui.GetFrameHeight() - 6 * S );
        if( Modern.Icon( FontAwesomeIcon.Times, "不在这里显示，以后在“帮助 > 新手教程…”里找¦Do not show here; find them under “Help > Lessons…”", "lessonsaway" ) ) Away = true;
        var gap = 12 * S;
        var card = new Vector2( ( width - gap * ( shown.Count - 1 ) ) / shown.Count, 58 * S );
        var draw = ImGui.GetWindowDrawList();
        foreach( var lesson in shown ) {
            if( lesson != shown[0] ) ImGui.SameLine( 0, gap );
            var at = ImGui.GetCursorScreenPos();
            var hit = ImGui.InvisibleButton( $"##lesson{lesson.Id}", card );
            var hovered = ImGui.IsItemHovered();
            draw.AddRectFilled( at, at + card, hovered ? 0xFF2D2E32u : 0xFF1E1E20u, 8 * S );
            draw.AddRect( at, at + card, ImGui.GetColorU32( Modern.Amber with { W = hovered ? 0.95f : 0.4f } ), 8 * S );
            var words = card.X - 26 * S;
            draw.AddText( at + new Vector2( 13 * S, 10 * S ), 0xFFF4F4F4u, global::VfxEditor.Standalone.Editor.Pages.Fit( $"{lesson.Icon.ToIconString()}  {Gui.T( lesson.Title )}", words ) );
            var left = LeftAt( lesson );
            var state = IsDone( lesson ) ? "学过了¦Done" : left > 0 ? $"学到第 {left + 1} 步，共 {lesson.Steps.Length} 步¦At step {left + 1} of {lesson.Steps.Length}" : $"约 {lesson.Minutes} 分钟¦About {lesson.Minutes} min";
            draw.AddText( at + new Vector2( 13 * S, 32 * S ), IsDone( lesson ) ? ImGui.GetColorU32( Modern.Green ) : 0xFF96969A, Gui.T( state ) );
            if( hovered ) Gui.SetTooltip( Gui.T( lesson.Title ) + "\n" + Gui.T( lesson.Goal ) );
            if( hit ) {
                if( ui.HasGameInstall ) { Begin( lesson ); ui.DismissStartPage(); }
                else ui.OpenLessons();
            }
        }
        ImGui.Dummy( new Vector2( 0, 12 * S ) );
    }
}
