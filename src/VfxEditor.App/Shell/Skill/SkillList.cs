using System.Numerics;
using System.Text.Json;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The left column of the skill workspace: the open mod's skills, the ones played last, what was replaced, and all of the game's
/// by job. A click plays a skill; under the list is the one that plays, which can be replaced as a whole.
/// </summary>
internal sealed class SkillList( HostUi ui, PreviewWindow preview ) {
    public const string Title = "技能列表¦Skills###SkillList";
    private const int MostRecent = 12;
    private const int MostFound = 300;
    public bool IsOpen;

    private static readonly (SkillReplace.Part Part, string Label)[] Parts = [(SkillReplace.Part.All, "动作和特效¦Both"), (SkillReplace.Part.Motion, "只换动作¦Animation"), (SkillReplace.Part.Effects, "只换特效¦Effects")];

    private string Query = "";
    private List<SkillCatalog.Skill>? Found;
    private List<IGrouping<string, SkillCatalog.Skill>>? Jobs;
    private float FootHeight;

    public void Draw() {
        if( !IsOpen ) return;
        if( Gui.Begin( Title, ref IsOpen ) ) Body();
        ImGui.End();
    }

    private void Body() {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth( -1 );
        if( Gui.InputTextWithHint( "##skillquery", "技能、职业或 .tmb 路径¦Skill, job or a .tmb path", ref Query, 256 ) ) Found = null;
        var playing = preview.PlayingSkill != null && SkillTimeline.IsSkill( preview.PlayingSkillPath ) ? SkillCatalog.Of( preview.PlayingSkillPath ) : null;
        var room = playing == null && preview.SkillProblem.Length == 0 ? 0 : FootHeight + ImGui.GetStyle().ItemSpacing.Y;
        if( ImGui.BeginChild( "##skilllist", new Vector2( 0, Math.Max( 90 * s, ImGui.GetContentRegionAvail().Y - room ) ) ) ) {
            if( Query.Trim().Length > 0 ) Searched();
            else Groups();
        }
        ImGui.EndChild();
        if( room == 0 ) return;
        var top = ImGui.GetCursorPosY();
        if( preview.SkillProblem.Length > 0 ) {
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
            Gui.TextWrapped( preview.SkillProblem );
            ImGui.PopStyleColor();
        }
        if( playing != null ) Playing( playing );
        FootHeight = ImGui.GetCursorPosY() - top;
    }

    // ===== The list =====

    private void Searched() {
        Found ??= [.. Mine( Query ), .. SkillTimeline.IsSkill( Query.Trim() ) ? [SkillCatalog.Of( Query.Trim() )] : Array.Empty<SkillCatalog.Skill>(), .. SkillCatalog.Search( Query ).Take( MostFound )];
        if( Found.Count == 0 ) Modern.Hint( SkillCatalog.ByJob().Any() ? "没有找到¦Nothing found" : "没有找到。游戏里的技能要先设置游戏目录才能搜¦Nothing found. The game's skills need the game folder" );
        foreach( var skill in Found ) Row( skill, "found" );
        if( Found.Count >= MostFound ) Gui.TextDisabled( $"只列出前 {MostFound} 个¦The first {MostFound}" );
    }

    /// <summary>The open mod's own skill timelines.</summary>
    private static IEnumerable<SkillCatalog.Skill> Mine( string query = "" ) => EffectMod.Files( "tmb" ).Where( e => SkillTimeline.IsSkill( e.GamePath ) ).Select( e => SkillCatalog.Of( e.GamePath ) )
        .Where( s => query.Split( ' ', StringSplitOptions.RemoveEmptyEntries ).All( w => $"{s.Name} {s.Job} {s.Timeline}".Contains( w, StringComparison.OrdinalIgnoreCase ) ) );

    private void Groups() {
        if( Mine().ToList() is { Count: > 0 } mine && Gui.CollapsingHeader( $"打开的模组里 {mine.Count}¦In the open mod {mine.Count}###mine", ImGuiTreeNodeFlags.DefaultOpen ) )
            foreach( var skill in mine ) Row( skill, "mine" );
        Changed();
        if( Recent.Count > 0 && Gui.CollapsingHeader( "最近用过¦Used lately###lately", ImGuiTreeNodeFlags.DefaultOpen ) )
            foreach( var skill in Recent.ToList() ) Row( skill, "lately" );
        if( Jobs is not { Count: > 0 } ) Jobs = [.. SkillCatalog.ByJob()];
        if( Jobs.Count == 0 ) {
            if( EffectMod.Current != null ) return;
            Modern.Hint( FontAwesomeIcon.InfoCircle, "设置游戏目录后，这里按职业列出游戏里的技能；也可以打开一个改了技能的模组¦With the game folder set, the game's skills are listed here by job; or open a mod that changes a skill" );
            ImGui.Spacing();
            if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "设置游戏目录…¦Set the game folder…" ) ) ui.ChooseGameFolder();
            return;
        }
        Gui.SeparatorText( "按职业¦By job" );
        foreach( var job in Jobs ) {
            if( !ImGui.TreeNodeEx( $"{( job.Key.Length > 0 ? job.Key : Gui.T( "其他¦Other" ) )}  {job.Count()}###job{job.Key}", ImGuiTreeNodeFlags.SpanAvailWidth ) ) continue;
            foreach( var skill in job ) Row( skill, "job" );
            ImGui.TreePop();
        }
    }

    private void Row( SkillCatalog.Skill skill, string list ) {
        ImGui.PushID( $"{list}{skill.Id}{skill.Timeline}" );
        var changed = SkillReplace.Changes.Any( c => c.Target.Timeline == skill.Timeline );
        if( ImGui.Selectable( "##row", preview.PlayingSkill != null && skill.Timeline.Equals( preview.PlayingSkillPath, StringComparison.OrdinalIgnoreCase ) ) ) Play( skill );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"{skill.Name}\n{skill.Timeline}" );
        if( ImGui.BeginPopupContextItem( "##rowmenu" ) ) {
            if( Gui.MenuItem( "播放¦Play" ) ) Play( skill );
            if( Gui.MenuItem( "替换整个技能…¦Replace the whole skill…" ) ) { Play( skill ); Asked = true; }
            if( changed && Gui.MenuItem( "恢复原来的技能¦Back to the skill as it was" ) ) PutBack( skill.Timeline );
            if( Gui.MenuItem( "复制路径¦Copy the path" ) ) ImGui.SetClipboardText( skill.Timeline );
            ImGui.EndPopup();
        }
        // The name keeps its room; what is said after it gives way
        ImGui.SameLine( 0, 0 );
        var width = ImGui.GetContentRegionAvail().X;
        var side = ( skill.Pvp ? "PvP " : "" ) + ( list == "job" ? "" : skill.Job );
        var sideWidth = side.Length > 0 ? ImGui.CalcTextSize( side ).X + 10 * ImGuiHelpers.GlobalScale : 0;
        if( sideWidth > width * 0.45f ) sideWidth = 0;
        var at = ImGui.GetCursorPosX();
        if( changed ) ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
        ImGui.TextUnformatted( Pages.Fit( skill.Name, width - sideWidth ) );
        if( changed ) ImGui.PopStyleColor();
        if( sideWidth > 0 ) {
            ImGui.SameLine( at + width - sideWidth + 10 * ImGuiHelpers.GlobalScale );
            ImGui.TextDisabled( side );
        }
        ImGui.PopID();
    }

    private void Play( SkillCatalog.Skill skill ) {
        preview.PlaySkill( skill.Timeline );
        if( preview.SkillProblem.Length == 0 ) Used( skill );
    }

    // ===== What was changed =====

    /// <summary>Whole skills and single files that stand in for the game's, each with its way back.</summary>
    private void Changed() {
        var files = SkillReplace.Loose.Keys.Where( p => Path.GetExtension( p ) is ".avfx" or ".scd" or ".pap" or ".tmb" ).ToList();
        var count = SkillReplace.Changes.Count + files.Count;
        if( count == 0 || !Gui.CollapsingHeader( $"换过的 {count}¦Replaced {count}###replaced", ImGuiTreeNodeFlags.DefaultOpen ) ) return;
        foreach( var change in SkillReplace.Changes.ToList() ) {
            ImGui.PushID( change.Target.Timeline );
            if( Modern.Icon( FontAwesomeIcon.Undo, "恢复原来的¦Back to the original", "back" ) ) PutBack( change.Target.Timeline );
            else {
                ImGui.SameLine();
                if( ImGui.Selectable( Pages.Fit( $"{change.Target.Name} → {change.Source.Name}", ImGui.GetContentRegionAvail().X ) + "###change" ) ) Play( change.Target );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( string.Join( "\n", new[] { $"{change.Target.Name} → {change.Source.Name}", Gui.T( Parts.First( p => p.Part == change.What ).Label ) }.Concat( change.Notes ) ) );
            }
            ImGui.PopID();
        }
        foreach( var path in files ) {
            ImGui.PushID( path );
            if( Modern.Icon( FontAwesomeIcon.Undo, "恢复原来的¦Back to the original", "back" ) ) ui.PutBackFile( path );
            ImGui.SameLine();
            ImGui.TextColored( Modern.Kind( path ).Colour, Modern.Kind( path ).Icon.ToIconString() );
            ImGui.SameLine();
            ImGui.TextUnformatted( Pages.Fit( Path.GetFileName( path ), ImGui.GetContentRegionAvail().X ) );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( path );
            ImGui.PopID();
        }
    }

    private void PutBack( string timeline ) {
        SkillReplace.Remove( timeline );
        if( timeline == preview.PlayingSkillPath ) preview.ReloadSkill();
        ui.Notify( "已恢复原来的技能¦The skill is as it was" );
    }

    // ===== The skill that plays =====

    private bool Asked;

    private void Playing( SkillCatalog.Skill skill ) {
        Modern.Card( "##playing", () => {
            Modern.Title( Pages.Fit( skill.Name, ImGui.GetContentRegionAvail().X / 1.1f ), 1.1f );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( skill.Timeline );
            if( skill.Job.Length > 0 ) ImGui.TextDisabled( skill.Job + ( skill.Pvp ? " PvP" : "" ) );
            if( SkillReplace.Changes.FirstOrDefault( c => c.Target.Timeline == skill.Timeline ) is { } change ) {
                Modern.Chip( Pages.Fit( Gui.T( $"现在是 {change.Source.Name}¦Now {change.Source.Name}" ), ImGui.GetContentRegionAvail().X - 40 * ImGuiHelpers.GlobalScale ), Modern.Amber, FontAwesomeIcon.ExchangeAlt );
                foreach( var note in change.Notes ) Modern.Hint( note );
                if( Modern.Secondary( FontAwesomeIcon.Undo, "恢复原来的¦Put back" ) ) PutBack( skill.Timeline );
            }
            if( Modern.Primary( FontAwesomeIcon.ExchangeAlt, "替换整个技能…¦Replace whole skill…", Modern.Blue, true, ImGui.GetContentRegionAvail().X ) || Asked ) {
                (Asked, Source, Error) = (false, null, "");
                ImGui.OpenPopup( "##replaceskill" );
            }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "让这个技能看起来像另一个：动作、特效，或两样都换¦Makes this skill look like another: its animation, its effects or both" );
            Replace( skill );
        } );
    }

    private SkillReplace.Part What;
    private string With = "", Error = "";
    private List<SkillCatalog.Skill>? Source;

    private void Replace( SkillCatalog.Skill target ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize( new Vector2( 420, 460 ) * s );
        if( !ImGui.BeginPopup( "##replaceskill" ) ) return;
        Modern.Title( $"把“{target.Name}”换成¦Make “{target.Name}” look like", 1.1f );
        foreach( var (part, label) in Parts ) {
            if( Gui.RadioButton( label, What == part ) ) What = part;
            ImGui.SameLine();
        }
        ImGui.NewLine();
        if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth( -1 );
        if( Gui.InputTextWithHint( "##with", "技能名或职业¦Skill or job", ref With, 64 ) ) Source = null;
        Source ??= [.. Mine( With ), .. SkillCatalog.Search( With ).Take( MostFound )];
        if( Error.Length > 0 ) {
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
            Gui.TextWrapped( Error );
            ImGui.PopStyleColor();
        }
        ImGui.BeginChild( "##sources" );
        foreach( var skill in Source ) {
            if( skill.Timeline == target.Timeline ) continue;
            if( Gui.Selectable( $"{skill.Name}##{skill.Id}{skill.Timeline}" ) && Apply( target, skill ) ) ImGui.CloseCurrentPopup();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( skill.Timeline );
            ImGui.SameLine();
            ImGui.TextDisabled( skill.Pvp ? $"{skill.Job} PvP" : skill.Job );
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    private bool Apply( SkillCatalog.Skill target, SkillCatalog.Skill source ) {
        try {
            SkillReplace.Apply( target.Timeline, source.Timeline, What );
            Error = "";
            preview.PlaySkill( target.Timeline );
            ui.Notify( $"“{target.Name}”换成了“{source.Name}”，左边“换过的”里可以恢复¦“{target.Name}” now looks like “{source.Name}”; put it back from Replaced on the left" );
            return true;
        }
        catch( Exception e ) {
            Error = e.Message;
            return false;
        }
    }

    // ===== Used lately =====

    private static readonly string RecentPath = Path.Combine( Dalamud.PluginInterface.ConfigDirectory.ToString(), "recent-skills.json" );
    private List<SkillCatalog.Skill>? recent;
    private List<SkillCatalog.Skill> Recent {
        get {
            if( recent != null ) return recent;
            try { recent = File.Exists( RecentPath ) ? JsonSerializer.Deserialize<List<SkillCatalog.Skill>>( File.ReadAllText( RecentPath ) ) ?? [] : []; }
            catch( JsonException ) { recent = []; }
            return recent;
        }
    }

    private void Used( SkillCatalog.Skill skill ) {
        // One that is in the list already keeps its place: rows must not move under the mouse
        if( Recent.Any( r => r.Timeline == skill.Timeline ) ) return;
        Recent.Insert( 0, skill );
        if( Recent.Count > MostRecent ) Recent.RemoveRange( MostRecent, Recent.Count - MostRecent );
        try { File.WriteAllText( RecentPath, JsonSerializer.Serialize( Recent ) ); }
        catch( IOException e ) { Dalamud.Error( e, "recent skills" ); }
    }
}
