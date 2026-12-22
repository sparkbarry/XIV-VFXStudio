using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Parsing;
using VfxEditor.Select;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using VfxEditor.TmbFormat;
using VfxEditor.TmbFormat.Entries;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>The skill workspace: its panels, changing an event of the playing skill, and going to an editor and back.</summary>
internal sealed unsafe partial class HostUi {
    private const int EffectSpace = 0, PoseSpace = 1, SkillSpace = 3; // places in Workspace.All
    private SkillList? Skills;
    private SkillEvent? Event;

    internal nint Owner => Hwnd;

    internal void OpenSkills() {
        ( Skills ??= new( this, Preview ) ).IsOpen = true;
        OpenArrange();
        ( Event ??= new( this, Preview, () => Arrange.Picked ) ).IsOpen = true;
        Gui.ToFront( SkillList.Title );
        Gui.ToFront( SkillEvent.Title );
    }

    private void CloseSkills() {
        if( Skills != null ) Skills.IsOpen = false;
        if( Event != null ) Event.IsOpen = false;
    }

    private void DrawSkills() {
        WatchSkill();
        Preview.Corner = From != null && Bench.Current != SkillSpace ? BackToSkill : null;
        Skills?.Draw();
        Event?.Draw();
    }

    /// <summary>Something was clicked in the arrangement: its settings come forward, and for a sound its editor is beside them.</summary>
    private void SkillPicked( object? item ) {
        if( Event?.IsOpen != true || item == null ) return;
        if( FirstManager( Plugin.ScdManager ) is { } sounds ) {
            if( item is ValueTuple<float, string, int> ) sounds.Show();
            else sounds.IsOpen = false;
        }
        Gui.ToFront( SkillEvent.Title );
    }

    // ===== The timeline of the skill =====

    private (TmbFile File, int Changes)? Watched;

    /// <summary>The playing skill's timeline, when it is open in its editor.</summary>
    internal TmbFile? SkillTimelineOpen => Preview.PlayingSkill == null || Preview.PlayingSkillPath.Length == 0 ? null : OpenTmbFile( Preview.PlayingSkillPath );

    /// <summary>The skill plays with what was changed in its timeline, undone or redone, wherever that was done.</summary>
    private void WatchSkill() {
        if( SkillTimelineOpen is not { } file ) { Watched = null; return; }
        var before = Watched;
        Watched = (file, file.Command.Changes);
        if( before is { } was && was.File == file && was.Changes != file.Command.Changes ) Preview.ReloadSkill();
    }

    /// <summary>Opens the playing skill's timeline in its editor, which stays behind the panel in front.</summary>
    internal TmbFile? OpenSkillTimeline() {
        if( SkillTimelineOpen is { } open ) return open;
        var path = Preview.PlayingSkillPath;
        if( path.Length == 0 ) return null;
        if( File.Exists( path ) ) OpenLocalFile( path, newTab: true );
        else OpenGameFile( path, newTab: true );
        if( Event?.IsOpen == true ) Gui.ToFront( SkillEvent.Title );
        if( SkillTimelineOpen is not { } file ) return null;
        Watched = (file, file.Command.Changes); // before the first change, so that it is seen
        return file;
    }

    internal static TmbEntry? EventAt( TmbFile file, (int Actor, int Track, int Entry) place ) =>
        place.Actor < file.Actors.Count && place.Track < file.Actors[place.Actor].Tracks.Count && place.Entry < file.Actors[place.Actor].Tracks[place.Track].Entries.Count
            ? file.Actors[place.Actor].Tracks[place.Track].Entries[place.Entry] : null;

    /// <summary>Changes one value of an event in the skill's timeline, as a step that can be undone.</summary>
    internal bool ChangeEvent<T>( (int Actor, int Track, int Entry) place, string what, string field, T value ) {
        if( OpenSkillTimeline() is not { } file || EventAt( file, place ) is not { } entry || SkillTimeline.Field<T>( entry, field ) is not { } parsed ) {
            Notify( "没能在技能时间轴里找到这一项¦Could not find this event in the skill's timeline" );
            return false;
        }
        file.Command.AddAndExecute( new ParsedSimpleCommand<T>( parsed, value ) );
        Notify( $"改了{Gui.T( what )}，保存或导出后生效，Ctrl+Z 撤销¦Changed: {Gui.T( what )}. Save or export to keep it; Ctrl+Z undoes" );
        return true;
    }

    // ===== Another file in place of the skill's =====

    internal IEnumerable<string> RecentEffects => Recent.All.Where( r => r.Source == "local" && r.Extension.TrimStart( '.' ) == "avfx" ).Select( r => r.Path );

    /// <summary>Puts a file (on disk, or the game's or mod's by its path) in place of one of the game's.</summary>
    /// <param name="clip">For motions: the clip the skill plays, which the file must have.</param>
    /// <returns>Why it cannot be used, or null.</returns>
    internal string? ReplaceFile( string gamePath, string source, string? clip = null ) {
        try {
            var data = FormatRegistry.ReadBytes( source, out _ );
            if( clip != null ) {
                var clips = new PapClips( data, source ).Clips.Select( c => c.Name ).ToList();
                if( !clips.Contains( clip ) ) return $"这个文件里没有技能要放的动作 {clip}，只有 {string.Join( "、", clips.Take( 6 ) )}¦The skill plays {clip}, which is not in this file; it has {string.Join( ", ", clips.Take( 6 ) )}";
            }
            else FormatRegistry.Parse( data, source, false );
            SkillReplace.Put( gamePath, data );
        }
        catch( Exception e ) { return $"这个文件用不了：{e.Message}¦This file cannot be used: {e.Message}"; }
        Preview.ReloadSkill();
        Notify( $"{Path.GetFileName( gamePath )} 换成了 {Path.GetFileName( source )}，导出时会带上¦{Path.GetFileName( gamePath )} is now {Path.GetFileName( source )}; exporting includes it" );
        return null;
    }

    internal void PutBackFile( string gamePath ) {
        gamePath = gamePath.ToLowerInvariant();
        SkillReplace.Take( gamePath );
        // An open effect that stood in for it does so no longer
        foreach( var doc in ( Plugin.AvfxManager?.Managers ?? [] ).SelectMany( m => m.Documents ).Where( d => d.File != null && StandsIn( d, gamePath ) ) ) doc.SetReplace( null );
        Preview.ReloadSkill();
        Notify( $"{Path.GetFileName( gamePath )} 恢复成原来的¦{Path.GetFileName( gamePath )} is the original again" );
    }

    /// <summary>An open file from elsewhere that is set to replace a path.</summary>
    private static bool StandsIn( global::VfxEditor.Automation.IAutomationDocument doc, string gamePath ) {
        var summary = doc.AutomationSummary();
        return gamePath.Equals( summary["replace"]?.ToString(), StringComparison.OrdinalIgnoreCase ) && !gamePath.Equals( summary["source"]?.ToString(), StringComparison.OrdinalIgnoreCase )
            && !string.Equals( EffectMod.Original( gamePath ), summary["source"]?.ToString(), StringComparison.OrdinalIgnoreCase );
    }

    /// <summary>The effects open in the editor, by name, and what puts each in place of a path. Changes to it go on showing in the skill.</summary>
    internal List<(string Name, Action<string> Use)> OpenEffectsBut( string gamePath ) => [.. ( Plugin.AvfxManager?.Managers ?? [] ).SelectMany( m => m.Documents ).Where( d => d.File != null && !Names( d, gamePath ) ).Select( d => {
        var source = d.AutomationSummary()["source"]?.ToString() ?? "";
        return (source.Length > 0 ? Path.GetFileName( source ) : Gui.T( "新特效¦New effect" ), ( Action<string> )( path => {
            SkillReplace.Put( path, d.File.ToBytes() );
            d.SetReplace( new SelectResult( SelectResultType.GamePath, path, $"[GAME] {path}", path ) );
            Preview.ReloadSkill();
            Notify( $"{Path.GetFileName( path )} 换成了正在编辑的特效，接着改会一起变¦{Path.GetFileName( path )} is now the effect in the editor; further changes show too" );
        } ));
    } )];

    // ===== To an editor and back =====

    /// <summary>Where to go back to: the skill, the event chosen in it, and the frame.</summary>
    private (string Skill, string Name, (int, int, int)? Event, int Frame)? From;

    private void LeaveSkill( int to ) {
        var path = Preview.PlayingSkillPath;
        if( Preview.PlayingSkill is { } player && path.Length > 0 ) From = (path, SkillCatalog.Of( path ).Name, Arrange?.Picked is { } item ? player.Skill.PlaceOf( item ) : null, Playback.Host?.Frame ?? 0);
        UseWorkspace( to );
    }

    /// <summary>Opens the skill's effect in the effect workspace, by itself.</summary>
    internal void EditFromSkill( string path ) {
        if( !path.EndsWith( ".avfx", StringComparison.OrdinalIgnoreCase ) ) { OpenGameFile( path, newTab: true ); return; }
        if( Gui.Modern && Bench.Current == SkillSpace ) {
            if( !File.Exists( path ) && EffectMod.Resolve( path ) == null && !Dalamud.GameFileExists( path ) ) { Notify( $"找不到文件: {path}¦Not found: {path}" ); return; }
            LeaveSkill( EffectSpace );
            Preview.LeaveSkill();
        }
        if( Plugin.AvfxManager.Managers.SelectMany( m => m.Documents.Select( d => (Manager: m, Document: d) ) ).FirstOrDefault( x => x.Document.File != null && Names( x.Document, path ) ) is { Document: not null } open ) GoToFile( open.Manager, open.Document );
        else OpenGameFile( path, newTab: true );
    }

    internal void EditMotionFromSkill( string pap, string clip, bool import = false ) {
        if( Gui.Modern && Bench.Current == SkillSpace ) LeaveSkill( PoseSpace );
        Preview.EditMotion( pap, clip );
        if( import ) Pose?.AskImport();
    }

    internal void PoseFromSkill() {
        if( Gui.Modern && Bench.Current == SkillSpace ) LeaveSkill( PoseSpace );
        OpenPose();
    }

    internal void EditSound( string path ) => OpenGameFile( path, newTab: ( Plugin.ScdManager?.Managers ?? [] ).SelectMany( m => m.Documents ).Any( d => d.File != null ) );
    internal void ReplaceSkillSound( string path, int index ) => ReplaceSound( path, index );

    private void BackToSkill() {
        if( From is not { } from ) return;
        if( Modern.Primary( FontAwesomeIcon.ArrowLeft, $"回到技能：{from.Name}¦Back to {from.Name}", Modern.Blue ) ) {
            UseWorkspace( SkillSpace );
            if( !from.Skill.Equals( Preview.PlayingSkillPath, StringComparison.OrdinalIgnoreCase ) || Preview.PlayingSkill == null ) Preview.PlaySkill( from.Skill );
            else Preview.ReloadSkill();
            Playback.Host?.Seek( from.Frame );
            if( from.Event is { } place && Preview.PlayingSkill?.Skill.ItemAt( place ) is { } item ) Arrange.Pick( item );
            From = null;
            return;
        }
        ImGui.SameLine( 0, 4 * ImGuiHelpers.GlobalScale );
        if( Modern.Secondary( FontAwesomeIcon.Times, "##dropskill" ) ) From = null;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "不回去了，收起这个按钮¦Put this button away" );
    }
}
