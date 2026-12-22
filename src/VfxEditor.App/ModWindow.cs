using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Preview;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Browses the open effect mod by option; clicking a file opens it in its editor.</summary>
internal sealed class ModWindow( Action<string, string> openFile, Action<string> playSkill, Action<byte[], int, string> playClip, Func<IEnumerable<string>> shaderProblems ) {
    private static readonly string[] Extensions = ["", "avfx", "tmb", "pap", "atex", "tex", "scd", "phyb", "sklb", "skp", "eid", "atch", "kdb", "pbd", "mdl", "mtrl", "shpk", "uld"];
    private const string Title = "特效模组¦Effect mod###EffectMod";
    private string Query = "";
    private string Extension = "";
    private List<IGrouping<string, ModPackage.Entry>> Groups = [];
    private Dictionary<string, int> Counts = new( StringComparer.OrdinalIgnoreCase );
    public bool IsOpen;

    public void Open( string path ) {
        TakeOff();
        EffectMod.Use( path );
        IsOpen = true;
        Playing = null;
        // Default to showing all files in the mod.
        (Query, Extension) = ("", "");
        Refresh();
        // Only auto-open directly when the entire mod contains a single effect file.
        var all = EffectMod.Files().ToList();
        if( all is [var only] && only.GamePath.EndsWith( ".avfx", StringComparison.OrdinalIgnoreCase ) && Skills.Count == 0 ) openFile( EffectMod.Extract( only ), only.GamePath );
        else Gui.ToFront( Title );
    }

    private Dictionary<string, List<string>> Skills = [];
    private bool OnlyEditable;

    private void Refresh() {
        Skills = EffectMod.Files( "tmb" ).Where( e => Standalone.Preview.SkillTimeline.IsSkill( e.GamePath ) ).GroupBy( e => e.Option ).ToDictionary( g => g.Key, g => g.Select( e => e.GamePath ).ToList() );
        Counts.Clear();
        GearRace = "";
        var all = EffectMod.Files().ToList();
        Counts[""] = all.Count;
        foreach( var e in all ) {
            var ext = Path.GetExtension( e.GamePath ).TrimStart( '.' ).ToLowerInvariant();
            if( ext.Length > 0 ) Counts[ext] = Counts.GetValueOrDefault( ext ) + 1;
        }
        Groups = [.. EffectMod.Files( string.IsNullOrEmpty( Extension ) ? null : Extension, Query ).GroupBy( e => e.Option )];
    }

    private string FilterLabel( string ext ) {
        var count = Counts.GetValueOrDefault( ext );
        var name = string.IsNullOrEmpty( ext ) ? Gui.T( "全部¦All" ) : ext;
        return count > 0 ? $"{name} ({count})" : name;
    }

    // ===== Trying it on in the preview =====

    private static CharacterSetup Character => CharacterSetup.Current;
    private int GearCount;
    private string GearRace = "";
    private string? Playing; // the emote played last, played again when an option changes it

    private static void TakeOff() { if( Character.WearsMod ) Character.TakeOffMod(); }

    private void Choose( string group, ulong on ) {
        EffectMod.Choose( group, on );
        Refresh();
        if( Character.WearsMod ) Character.WearMod();
        if( Playing != null ) Play( Playing );
    }

    private void Play( string pap ) {
        if( EffectMod.Current?.Find( pap ) is not { } entry ) return;
        Playing = pap;
        playClip( EffectMod.Current.Read( entry ), 0, Path.GetFileNameWithoutExtension( pap ) );
    }

    private void DrawTry( float s ) {
        var mod = EffectMod.Current!;
        if( GearRace != Character.Race ) (GearRace, GearCount) = (Character.Race, Character.ModGear().Count);
        var clips = mod.Entries.Where( e => e.GamePath.EndsWith( ".pap" ) && e.GamePath.StartsWith( $"chara/human/{Character.Race}/animation/" ) ).Select( e => e.GamePath ).Distinct().ToList();
        var anyGear = mod.Entries.Any( e => e.GamePath.EndsWith( ".mdl" ) );
        if( mod.Choices.Count == 0 && !anyGear && clips.Count == 0 ) return;
        Modern.Card( "##try", () => {
            var wide = ImGui.GetContentRegionAvail().X;
            var label = mod.Choices.Select( c => ImGui.CalcTextSize( c.Group ).X ).DefaultIfEmpty( 0 ).Max();
            label = MathF.Min( label, wide * 0.4f ) + 12 * s; // a longer name goes on under the box
            foreach( var choice in mod.Choices ) {
                var left = ImGui.GetCursorPosX();
                ImGui.AlignTextToFramePadding();
                Gui.TextUnformatted( choice.Group );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( choice.Group );
                ImGui.SameLine( left + label );
                ImGui.SetNextItemWidth( -1 );
                var on = choice.Options.Where( ( _, i ) => i < 64 && ( choice.On >> i & 1 ) != 0 ).ToList();
                if( !ImGui.BeginCombo( $"##choice{choice.Group}", on.Count > 0 ? string.Join( "、", on ) : Gui.T( "都不启用¦None" ) ) ) continue;
                for( var i = 0; i < Math.Min( 64, choice.Options.Count ); i++ ) {
                    var chosen = ( choice.On >> i & 1 ) != 0;
                    if( ImGui.Selectable( $"{choice.Options[i]}##{i}", chosen, choice.Multi ? ImGuiSelectableFlags.NoAutoClosePopups : ImGuiSelectableFlags.None ) ) { Choose( choice.Group, choice.Multi ? choice.On ^ 1ul << i : 1ul << i ); break; }
                }
                ImGui.EndCombo();
            }
            if( Character.WearsMod ) {
                if( Modern.Secondary( FontAwesomeIcon.Undo, "换回原来的装备¦Back to the own gear" ) ) Character.TakeOffMod();
            }
            else if( anyGear ) {
                if( Modern.Primary( FontAwesomeIcon.Tshirt, "穿到预览角色上¦Wear in the preview", Modern.Blue, GearCount > 0 ) ) { Character.WearMod(); if( Playing == null && clips.Count > 0 ) Play( clips[0] ); }
                if( GearCount == 0 ) Modern.Hint( "这个模组没有当前角色种族能穿的装备¦Nothing in this mod fits the character's race" );
            }
            if( clips.Count > 0 ) {
                if( anyGear ) ImGui.SameLine( 0, 8 * s );
                if( clips.Count == 1 ) { if( Modern.Secondary( FontAwesomeIcon.Play, $"播放动作 {Path.GetFileNameWithoutExtension( clips[0] )}¦Play {Path.GetFileNameWithoutExtension( clips[0] )}" ) ) Play( clips[0] ); }
                else {
                    ImGui.SetNextItemWidth( MathF.Min( 200 * s, ImGui.GetContentRegionAvail().X ) );
                    if( Gui.BeginCombo( "##clips", Playing != null ? Path.GetFileNameWithoutExtension( Playing ) : Gui.T( $"播放动作（{clips.Count} 个）¦Play an animation ({clips.Count})" ) ) ) {
                        foreach( var clip in clips ) { if( ImGui.Selectable( $"{Path.GetFileNameWithoutExtension( clip )}##{clip}", clip == Playing ) ) Play( clip ); if( ImGui.IsItemHovered() ) Gui.SetTooltip( clip ); }
                        ImGui.EndCombo();
                    }
                }
            }
            if( Character.WearsMod ) foreach( var problem in shaderProblems() ) {
                ImGui.PushStyleColor( ImGuiCol.Text, Modern.Amber );
                Gui.TextWrapped( $"着色器无法预览：{problem}¦This shader cannot be previewed: {problem}" );
                ImGui.PopStyleColor();
            }
        } );
        ImGui.Dummy( new Vector2( 0, 2 * s ) );
    }

    public void Draw() {
        if( !IsOpen || EffectMod.Current == null ) return;
        ImGui.SetNextWindowSize( new Vector2( 620, 560 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            Gui.TextUnformatted( EffectMod.Current.Name );
            ImGui.SameLine();
            if( Gui.SmallButton( "关闭模组¦Close mod" ) ) {
                TakeOff();
                EffectMod.Use( null );
                ImGui.End();
                return;
            }
            var slot = EffectMod.Current.Slot;
            SlotFxMarks.Card( slot );
            DrawTry( ImGuiHelpers.GlobalScale );
            ImGui.SetNextItemWidth( 120 * ImGuiHelpers.GlobalScale );
            if( Gui.BeginCombo( "##ext", FilterLabel( Extension ) ) ) {
                foreach( var ext in Extensions ) {
                    if( ext.Length > 0 && Counts.GetValueOrDefault( ext ) == 0 && ext != Extension ) continue;
                    if( Gui.Selectable( FilterLabel( ext ) + $"##ext_{ext}", ext == Extension ) ) { Extension = ext; Refresh(); }
                }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.SetNextItemWidth( -1 );
            if( Gui.InputTextWithHint( "##query", "搜索技能或文件名¦Search", ref Query, 128 ) ) Refresh();
            if( slot != null ) Gui.Checkbox( "只看可改的特效¦Only what can be edited", ref OnlyEditable );
            ImGui.BeginChild( "##files" );
            foreach( var group in Groups ) {
                var shown = group.Where( e => slot == null || !OnlyEditable || slot.Editable( e.FilePath ) ).ToList();
                if( shown.Count == 0 ) continue;
                if( !ImGui.TreeNodeEx( $"{group.Key} ({shown.Count})###grp_{group.Key}", Query.Length > 0 || Groups.Count <= 2 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None ) ) continue;
                if( Skills.TryGetValue( group.Key, out var skills ) ) foreach( var skill in skills ) {
                    if( Gui.SmallButton( $"播放技能 {Path.GetFileNameWithoutExtension( skill )}¦Play {Path.GetFileNameWithoutExtension( skill )}##{skill}" ) ) playSkill( skill );
                }
                foreach( var entry in shown ) {
                    var extTag = Path.GetExtension( entry.GamePath ).TrimStart( '.' ).ToUpperInvariant();
                    var label = string.IsNullOrEmpty( Extension ) && extTag.Length > 0
                        ? $"[{extTag}] {Path.GetFileName( entry.GamePath )}##{entry.FilePath}"
                        : $"{Path.GetFileName( entry.GamePath )}##{entry.FilePath}";
                    var editable = slot?.Editable( entry.FilePath ) != false;
                    if( slot != null ) {
                        var (icon, colour) = SlotFxMarks.Mark( editable );
                        ImGui.TextColored( colour, icon.ToIconString() );
                        ImGui.SameLine( 0, 6 * ImGuiHelpers.GlobalScale );
                    }
                    if( !editable ) ImGui.PushStyleColor( ImGuiCol.Text, Modern.Grey );
                    if( Gui.Selectable( label, false, ImGuiSelectableFlags.AllowDoubleClick ) ) openFile( EffectMod.Extract( entry ), entry.GamePath );
                    if( !editable ) ImGui.PopStyleColor();
                    if( ImGui.IsItemHovered() ) Gui.SetTooltip( slot == null ? entry.GamePath : $"{entry.GamePath}\n{SlotFxMarks.Tip( slot, entry.FilePath )}" );
                }
                ImGui.TreePop();
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }
}
