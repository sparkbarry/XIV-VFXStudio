using System.Numerics;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using Hexa.NET.ImGui;

namespace VfxEditor.App;

/// <summary>What the lessons see of the editor, and the finished examples they can open.</summary>
internal sealed unsafe partial class HostUi {
    // Counted where they happen, for steps that ask whether something was done
    private int TemplatesMade, EffectsReturned, ModelsReceived;
    private (AvfxFormat.AvfxFile? File, int Changes) CountedFile;
    private int EffectEdits;

    private LessonGuide? lessons;
    internal LessonGuide Lessons => lessons ??= new( this );

    /// <param name="id">The lesson to begin (self-test: also one not shown to users yet).</param>
    public void OpenLessons( string id = "" ) {
        if( LessonBook.Find( id ) is { } lesson ) Lessons.Begin( lesson );
        else Lessons.IsOpen = true;
        Start.Dismiss();
    }

    /// <summary>The templates are open over the preview, not at its side.</summary>
    internal bool TemplatesInFront => Templates is { IsOpen: true, Aside: false };
    internal void PutTemplatesAway() { if( Templates != null ) Templates.IsOpen = false; }

    internal LessonFacts Facts() {
        // Edits by hand to the effect in front: opening another one is none
        var file = Preview.Selection.File;
        var changes = file?.Command.Changes ?? 0;
        if( file == CountedFile.File && changes != CountedFile.Changes ) EffectEdits++;
        CountedFile = (file, changes);
        return new( this ) {
            Workspace = Bench.Current,
            Made = TemplatesMade,
            Edits = EffectEdits,
            Saves = Projects.Saves,
            Options = PackParts().Pack.Options.Count( o => o.Option.Files.Count > 0 ),
            Delivered = Pack.Delivered,
            Swapped = SkillReplace.Loose.Count + SkillReplace.Changes.Count + ( SkillTimelineOpen?.Command.Changes ?? 0 ),
            Sent = SentCount,
            Returned = EffectsReturned,
            Models = ModelsReceived,
            Dressed = ModelSwap.Swaps.Count,
            TemplatesOpen = Templates?.IsOpen == true,
            EffectOpen = file != null,
            EffectPicked = Arrange?.Picked is SkillTimeline.Effect,
            BlenderLinked = BlenderConnected,
            Skill = Preview.PlayingSkill != null ? Preview.PlayingSkillPath : "",
        };
    }

    // The lessons' own list of changed files, so that the export window keeps what it shows
    private ExportWindow? lessonFiles;
    private ExportWindow LessonFiles => lessonFiles ??= new( Hwnd );
    private (double At, int Stamp, bool Is)? Packable;

    /// <summary>Asked every frame, but every open file is compared only after something changed.</summary>
    internal bool HasPackable() {
        var time = ImGui.GetTime();
        if( Packable is { } known && time - known.At < 0.5 ) return known.Is;
        var stamp = ExportWindow.Stamp();
        var found = Packable is { } before && before.Stamp == stamp ? before.Is : AnyPackable();
        Packable = (time, stamp, found);
        return found;
    }

    private bool AnyPackable() {
        try { return LessonFiles.Edited().Any( e => e.Target.Length > 0 && !IsTexture( e.Target ) && !e.Target.StartsWith( "vfx/custom/" ) ); }
        catch( Exception e ) { Dalamud.Error( e, "Lessons" ); return false; }
    }

    // ===== Finished examples =====

    /// <summary>The effect Stone hits with, which the examples replace. Only its path is used.</summary>
    private const string StoneHit = "vfx/action/mgc_stone1/eff/mgc_ston1t0h.avfx";

    internal void TryDemo( Lesson lesson ) {
        if( lesson.Demo?.Invoke( this ) is { } problem ) Toasts.Show( Gui.T( problem ), true );
        Start.Dismiss();
        Lessons.Rebase();
    }

    private static string? Failure( System.Text.Json.Nodes.JsonObject made ) => made["ok"]?.GetValue<bool>() == true ? null : made["error"]?["message"]?.ToString() ?? "生成失败¦Failed";

    internal string? DemoEffect( string template, Vector3? main, Vector3? accent ) => Failure( MakeTemplate( template, new( main, accent ), null ) );

    internal string? DemoSkill() {
        if( !SkillIndex.Ready ) return "还在读取游戏的技能表，过几秒再试¦Still reading the game's skills: try again in a few seconds";
        if( SkillIndex.ForEffect( StoneHit ).FirstOrDefault() is not { } skill ) return "没有在游戏里找到飞石这个技能¦Stone was not found in the game";
        if( Failure( MakeTemplate( "hit", new( new( 0.35f, 0.75f, 1 ), new( 0.8f, 0.95f, 1 ), Replaces: StoneHit ), null ) ) is { } problem ) return problem;
        UseWorkspace( SkillSpace );
        Preview.PlaySkill( skill.Timeline );
        return null;
    }

    internal string? DemoPack() {
        var pack = PackParts();
        if( !pack.Pack.Empty ) return "“打包”里已经有内容。先导出或清空它，再打开这个例子¦There is a mod in Pack already. Export or clear it, then open this example";
        List<(string Name, List<(string Path, byte[] Data)> Files)> options = [];
        foreach( var (name, main, accent) in new[] { ("蓝色¦Blue", new Vector3( 0.3f, 0.7f, 1 ), new Vector3( 0.8f, 0.95f, 1 )), ("金色¦Gold", new Vector3( 1, 0.7f, 0.25f ), new Vector3( 1, 0.95f, 0.7f )) } ) {
            var made = MakeTemplate( "hit", new( main, accent, Replaces: StoneHit ), null );
            if( Failure( made ) is { } problem ) return problem;
            var textures = $"vfx/custom/{made["data"]!["name"]}/";
            options.Add( (Gui.T( name ), [.. LessonFiles.Edited().Where( e => e.Target == StoneHit || e.Target.StartsWith( textures ) ).Select( e => (e.Target, e.Data) )]) );
            Session.Close( made["data"]!["document"]!["id"]!.ToString() ); // the pack has it now
        }
        pack.Example( Gui.T( "示例：飞石命中特效¦Example: Stone's hit" ), Gui.T( "颜色¦Colour" ), options );
        UseWorkspace( 4 );
        return null;
    }
}
