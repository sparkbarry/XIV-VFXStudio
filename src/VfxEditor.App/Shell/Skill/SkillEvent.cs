using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using VfxEditor.TmbFormat.Entries;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The right column of the skill workspace: what was clicked in the arrangement. On top is what it is and "another one instead",
/// under it when and where it happens, and every value of its timeline entry for those who want them.
/// </summary>
internal sealed class SkillEvent( HostUi ui, PreviewWindow preview, Func<object?> picked ) {
    public const string Title = "选中的条目¦Event###SkillEvent";
    public bool IsOpen;

    public void Draw() {
        // Written once it is let go, also when that was by clicking another event or closing this
        if( Draft != null && !ImGui.IsAnyItemActive() ) Write();
        if( !IsOpen ) return;
        var file = ui.SkillTimelineOpen;
        if( file != Followed ) {
            Followed = file;
            if( file != null ) ui.ShowSkillTimeline( file ); // of several open ones, the playing skill's
        }
        if( Gui.Begin( Title, ref IsOpen, file != null ? ImGuiWindowFlags.MenuBar : 0 ) ) {
            // With this in front the skill's timeline is the file being worked on: Ctrl+Z is for it
            if( HostUi.FirstManager( Plugin.TmbManager ) is { } editor ) {
                Gui.EditorDrawn( editor, ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) );
                if( file != null ) editor.DrawLineIn( file.Command.CanUndo, () => file.Command.TryUndo(), file.Command.CanRedo, () => file.Command.TryRedo() );
            }
            Body();
        }
        ImGui.End();
    }

    private void Body() {
        if( preview.PlayingSkill?.Skill is not { } skill ) {
            Modern.Hint( FontAwesomeIcon.InfoCircle, "在左边点一个技能，它的动作、特效和声音会排在下面¦Click a skill on the left; its motions, effects and sounds are laid out below" );
            return;
        }
        var item = picked();
        // The same event has other values after a change: what is folded out stays so
        ImGui.PushID( $"{item?.GetType().Name}{( item == null ? null : skill.PlaceOf( item ) )}" );
        switch( item ) {
            case SkillTimeline.Effect e: Effect( skill, e ); break;
            case SkillTimeline.Motion m: Motion( skill, m ); break;
            case ValueTuple<float, string, int> sound: Sound( skill, sound ); break;
            case SkillTimeline.Summon p: Prop( skill, p ); break;
            case (string bone, int frame): PoseKey( bone, frame ); break;
            default: Nothing( skill ); break;
        }
        ImGui.PopID();
    }

    private static void Nothing( SkillTimeline skill ) {
        Modern.Hint( FontAwesomeIcon.MousePointer, "点下面的一条，这里就是它的属性；双击打开它的编辑器¦Click a bar below and its settings are here; a double click opens its editor" );
        ImGui.Spacing();
        Modern.Chip( $"{skill.Motions.Count} 段动作¦{skill.Motions.Count} motions", Modern.Cyan, FontAwesomeIcon.Running );
        Modern.Flow();
        Modern.Chip( $"{skill.Effects.Count} 个特效¦{skill.Effects.Count} effects", Modern.Purple, FontAwesomeIcon.Magic );
        Modern.Flow();
        Modern.Chip( $"{skill.Sounds.Count} 个声音¦{skill.Sounds.Count} sounds", Modern.Green, FontAwesomeIcon.Music );
        foreach( var note in skill.Notes.Distinct() ) Modern.Hint( FontAwesomeIcon.ExclamationTriangle, note, Modern.Amber );
    }

    /// <summary>What it is, and the button that puts another in its place.</summary>
    /// <returns>Whether that button was pressed.</returns>
    private bool Head( FontAwesomeIcon icon, Vector4 colour, string kind, string path, bool another = true ) {
        ImGui.TextColored( colour, icon.ToIconString() );
        ImGui.SameLine();
        Modern.Title( Pages.Fit( Path.GetFileNameWithoutExtension( path ), ImGui.GetContentRegionAvail().X / 1.15f ), 1.15f );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( path );
        if( ImGui.IsItemClicked( ImGuiMouseButton.Right ) ) { ImGui.SetClipboardText( path ); ui.Notify( "路径已复制¦Path copied" ); }
        ImGui.TextDisabled( Pages.Fit( $"{Gui.T( kind )}  ·  {path}", ImGui.GetContentRegionAvail().X ) );
        var hit = another && Modern.Primary( FontAwesomeIcon.ExchangeAlt, "换成别的…¦Another instead…", Modern.Blue, true, ImGui.GetContentRegionAvail().X );
        if( another ) Spots.Mark( "skill.another" );
        if( SkillReplace.Loose.ContainsKey( path.ToLowerInvariant() ) ) {
            Modern.Chip( "已换成别的文件¦Replaced by another file", Modern.Amber, FontAwesomeIcon.ExchangeAlt );
            Modern.Flow( Modern.Width( "恢复原来的¦Put back", true ) );
            if( Modern.Secondary( FontAwesomeIcon.Undo, "恢复原来的¦Put back" ) ) ui.PutBackFile( path );
        }
        return hit;
    }

    // ===== Effects =====

    private string Search = "", Problem = "";
    private List<(string Path, string From)>? Choices;

    private void Effect( SkillTimeline skill, SkillTimeline.Effect e ) {
        if( Head( FontAwesomeIcon.Magic, Modern.Purple, "特效¦Effect", e.Path ) ) {
            (Choices, Problem) = (null, "");
            ImGui.OpenPopup( "##anothereffect" );
        }
        AnotherEffect( skill, e );
        if( Modern.Secondary( FontAwesomeIcon.PencilAlt, "改这个特效（双击也行）¦Edit this effect (or double-click)" ) ) ui.EditFromSkill( e.Path );
        var others = SkillIndex.ForEffect( e.Path ).Where( s => s.Timeline != preview.PlayingSkillPath ).Select( s => s.Name ).Distinct().ToList();
        if( others.Count > 0 ) {
            Modern.Hint( FontAwesomeIcon.ShareAlt, $"还有 {others.Count} 个技能用它，改它会一起变¦{others.Count} more skills use it and change with it", Modern.Amber );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( string.Join( "\n", others.Take( 30 ) ) );
        }
        ImGui.Spacing();
        var place = skill.PlaceOf( e );
        Fields( place, e.From, () => {
            Whole( place, "开始（帧）¦Start (frame)", "Time", ( int )e.Start );
            Whole( place, "时长（帧）¦Length (frames)", "Duration", ( int )e.Length );
            Value( place, "放在谁身上¦On whom", "BindOrigin1", e.Origin, v => {
                if( ImGui.BeginCombo( "##on", Who( v ) ) ) {
                    foreach( var user in Enum.GetValues<BindUser>() ) if( ImGui.Selectable( Who( user ), user == v ) ) v = user;
                    ImGui.EndCombo();
                }
                return v;
            } );
            Whole( place, "绑定点¦Bind point", "BindId1", e.BindPoint, true );
            Value( place, "位置（米）¦Position (m)", "Position", e.Position, v => { Scrub.Float3( "##position", ref v, "%.2f" ); return v; } );
            Value( place, "旋转（度）¦Rotation (°)", "Rotation", e.Rotation, v => {
                var degrees = v * ( 180 / MathF.PI );
                return Scrub.Float3( "##rotation", ref degrees, "%.0f" ) ? degrees * ( MathF.PI / 180 ) : v;
            } );
            Value( place, "缩放¦Scale", "Scale", e.Scale, v => { Scrub.Float3( "##scale", ref v, "%.2f" ); return v; } );
            Value( place, "颜色¦Colour", "RGBA", e.Color, v => { ImGui.ColorEdit4( "##colour", ref v, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr | ImGuiColorEditFlags.AlphaPreviewHalf ); return v; } );
        } );
    }

    private static string Who( BindUser user ) => Gui.T( user switch {
        BindUser.Caster => "施法者¦Caster",
        BindUser.Target => "目标¦Target",
        BindUser.Default => "默认¦Default",
        BindUser.Disabled => "不绑定¦None",
        _ => user.ToString(),
    } );

    /// <summary>One's own first (open in the editor, on disk), then every effect of the game and the open mod.</summary>
    private void AnotherEffect( SkillTimeline skill, SkillTimeline.Effect e ) {
        var s = ImGuiHelpers.GlobalScale;
        ImGui.SetNextWindowSize( new Vector2( 440, 460 ) * s );
        if( !ImGui.BeginPopup( "##anothereffect" ) ) return;
        void Chosen( string? problem ) {
            Problem = problem ?? "";
            if( problem == null ) ImGui.CloseCurrentPopup();
        }
        if( Modern.Primary( FontAwesomeIcon.FolderOpen, "我的特效文件（.avfx）…¦My effect file (.avfx)…", Modern.Blue, true, ImGui.GetContentRegionAvail().X )
            && NativeDialogs.OpenFile( ui.Owner, "特效¦Effects", "*.avfx" ) is { Length: > 0 } file ) Chosen( ui.ReplaceFile( e.Path, file ) );
        if( Problem.Length > 0 ) {
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
            Gui.TextWrapped( Problem );
            ImGui.PopStyleColor();
        }
        if( ui.OpenEffectsBut( e.Path ) is { Count: > 0 } open ) {
            Gui.SeparatorText( "正在编辑的¦Open in the editor" );
            foreach( var (name, use) in open ) if( ImGui.Selectable( Pages.Fit( name, ImGui.GetContentRegionAvail().X ) + "###" + name ) ) { use( e.Path ); Chosen( null ); }
        }
        if( ui.RecentEffects.Where( File.Exists ).Take( 5 ).ToList() is { Count: > 0 } recent ) {
            Gui.SeparatorText( "最近打开的文件¦Files opened lately" );
            foreach( var path in recent ) {
                if( ImGui.Selectable( $"{Path.GetFileName( path )}##{path}" ) ) Chosen( ui.ReplaceFile( e.Path, path ) );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( path );
            }
        }
        Gui.SeparatorText( "游戏和模组里的¦From the game and the mod" );
        ImGui.SetNextItemWidth( -1 );
        if( Gui.InputTextWithHint( "##effectquery", "技能名，或路径里的词¦A skill, or words of the path", ref Search, 128 ) ) Choices = null;
        Choices ??= [.. Found( Search ).Where( c => !c.Path.Equals( e.Path, StringComparison.OrdinalIgnoreCase ) ).DistinctBy( c => c.Path ).Take( 300 )];
        // An event of the skill itself can point at another effect, which leaves every other skill alone
        var place = skill.PlaceOf( e );
        ImGui.BeginChild( "##effects", new Vector2( 0, Math.Max( ImGui.GetContentRegionAvail().Y, 120 * s ) ) );
        foreach( var (path, from) in Choices ) {
            if( ImGui.Selectable( $"{Path.GetFileNameWithoutExtension( path )}##{path}" ) )
                Chosen( place is { } at ? ui.ChangeEvent( at, "特效¦effect", "Path", path ) ? null : Gui.T( "没能打开这个技能的时间轴¦The skill's timeline could not be opened" ) : ui.ReplaceFile( e.Path, path ) );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( path );
            ImGui.SameLine();
            ImGui.TextDisabled( from );
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    private static IEnumerable<(string Path, string From)> Found( string query ) {
        foreach( var entry in EffectMod.Files( "avfx", query ) ) yield return (entry.GamePath, Gui.T( "模组¦mod" ));
        if( query.Trim().Length > 0 ) foreach( var skill in SkillCatalog.Search( query ).Take( 40 ) ) foreach( var path in SkillIndex.EffectsOf( skill.Timeline ) ) yield return (path, skill.Name);
        foreach( var path in PathIndex.Search( query, "avfx" ).Take( 300 ) ) yield return (path, "");
    }

    // ===== Motions, sounds and the rest =====

    private void Motion( SkillTimeline skill, SkillTimeline.Motion m ) {
        var pap = skill.PapOf( m ) ?? "";
        var face = skill.Faces.Contains( m );
        if( Head( face ? FontAwesomeIcon.Smile : FontAwesomeIcon.Running, Modern.Cyan, face ? "表情¦Expression" : "动作¦Motion", m.Clip.Name, pap.Length > 0 ) ) {
            Problem = "";
            ImGui.OpenPopup( "##anothermotion" );
        }
        if( ImGui.BeginPopup( "##anothermotion" ) ) {
            if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "另一个动作文件（.pap）…¦Another motion file (.pap)…" ) && NativeDialogs.OpenFile( ui.Owner, "动作¦Animations", "*.pap" ) is { Length: > 0 } file ) {
                Problem = ui.ReplaceFile( pap, file, m.Clip.Name ) ?? "";
                if( Problem.Length == 0 ) ImGui.CloseCurrentPopup();
            }
            if( Modern.Secondary( FontAwesomeIcon.FileImport, "导入 BVH、VMD、FBX…¦Import BVH, VMD, FBX…" ) ) { ui.OpenImport(); ImGui.CloseCurrentPopup(); }
            Modern.Hint( "用另一个技能的动作：左边“替换整个技能”，选“只换动作”¦For another skill's motion: Replace whole skill on the left, with Animation" );
            if( Problem.Length > 0 ) ImGui.TextColored( Modern.Red, Gui.T( Problem ) );
            ImGui.EndPopup();
        }
        if( pap.Length > 0 ) {
            if( Modern.Secondary( FontAwesomeIcon.PencilAlt, "改这个动作（双击也行）¦Edit this motion (or double-click)" ) ) ui.EditMotionFromSkill( pap, m.Clip.Name );
            ImGui.TextDisabled( Pages.Fit( pap, ImGui.GetContentRegionAvail().X ) );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( pap );
            if( SkillReplace.Loose.ContainsKey( pap.ToLowerInvariant() ) && Modern.Secondary( FontAwesomeIcon.Undo, "恢复原来的动作文件¦Put the motion file back" ) ) ui.PutBackFile( pap );
        }
        ImGui.Spacing();
        var place = skill.PlaceOf( m );
        Fields( place, "", () => {
            Whole( place, "开始（帧）¦Start (frame)", "Time", ( int )m.Start );
            Fact( "时长（帧）¦Length (frames)", $"{m.Length:0}" );
            Fact( "速度¦Speed", $"{m.Speed:0.##}×" );
            if( !m.OwnRace ) Fact( "骨架¦Skeleton", Gui.T( "借用别的种族的动作¦Borrowed from another race" ) );
        } );
    }

    private void Sound( SkillTimeline skill, (float Start, string Path, int Index) sound ) {
        if( Head( FontAwesomeIcon.Music, Modern.Green, "声音¦Sound", sound.Path ) ) {
            Problem = "";
            ImGui.OpenPopup( "##anothersound" );
        }
        if( ImGui.BeginPopup( "##anothersound" ) ) {
            if( Modern.Secondary( FontAwesomeIcon.FileAudio, "换成音频文件（wav、ogg）…¦An audio file (wav, ogg)…" ) ) { ui.ReplaceSkillSound( sound.Path, sound.Index ); ImGui.CloseCurrentPopup(); }
            if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "另一个声音文件（.scd）…¦Another sound file (.scd)…" ) && NativeDialogs.OpenFile( ui.Owner, "声音¦Sounds", "*.scd" ) is { Length: > 0 } file ) {
                Problem = ui.ReplaceFile( sound.Path, file ) ?? "";
                if( Problem.Length == 0 ) ImGui.CloseCurrentPopup();
            }
            if( Problem.Length > 0 ) ImGui.TextColored( Modern.Red, Gui.T( Problem ) );
            ImGui.EndPopup();
        }
        if( Modern.Secondary( FontAwesomeIcon.PencilAlt, "改这个声音（双击也行）¦Edit this sound (or double-click)" ) ) ui.EditSound( sound.Path );
        ImGui.Spacing();
        var place = skill.PlaceOf( sound );
        Fields( place, "", () => {
            Whole( place, "开始（帧）¦Start (frame)", "Time", ( int )sound.Start );
            Whole( place, "文件里第几个¦Which one in the file", "SoundIndex", sound.Index );
            if( preview.SoundShape( sound.Path, sound.Index ) is { } heard ) Fact( "时长¦Length", $"{heard.Length / 30f:0.00} s" );
        } );
    }

    private void Prop( SkillTimeline skill, SkillTimeline.Summon p ) {
        Head( FontAwesomeIcon.Cube, Modern.Amber, "道具¦Prop", p.Model, false );
        if( Modern.Secondary( FontAwesomeIcon.PencilAlt, "打开这个模型¦Open this model" ) ) ui.OpenGameFile( p.Model, newTab: true );
        ImGui.Spacing();
        var place = skill.PlaceOf( p );
        Fields( place, "", () => {
            Whole( place, "开始（帧）¦Start (frame)", "Time", ( int )p.Start );
            Whole( place, "时长（帧）¦Length (frames)", "Duration", ( int )p.Length );
        } );
    }

    private void PoseKey( string bone, int frame ) {
        Head( FontAwesomeIcon.Key, Modern.Amber, "姿势关键帧¦Pose key", BoneNames.Of( bone ) ?? bone, false );
        Fact( "第几帧¦Frame", $"{frame}" );
        if( Modern.Secondary( FontAwesomeIcon.Male, "去“动作”里摆姿势¦Pose it in Motion" ) ) ui.PoseFromSkill();
    }

    // ===== Values =====

    private bool Locked;
    private TmbFormat.TmbFile? Followed;
    /// <summary>While a value is dragged or typed; written once it is let go, as one step to undo.</summary>
    private (string Skill, (int, int, int) Place, string Field, object Value, Action Keep)? Draft;

    private void Write() {
        if( Draft is not { } done ) return;
        Draft = null;
        if( done.Skill == preview.PlayingSkillPath ) done.Keep();
    }

    private void Fields( (int, int, int)? place, string from, Action rows ) {
        Locked = place == null;
        if( Locked ) Modern.Hint( FontAwesomeIcon.Lock, from.Length > 0 ? $"这一条写在动作 {from} 里，时间和位置要在动作文件里改¦This one is in the motion {from}; its time and place are changed there"
            : "这一条写在动作文件里，时间要在那里改¦This one is in the motion file and is changed there" );
        ImGui.BeginDisabled( Locked );
        rows();
        ImGui.EndDisabled();
        if( place is not { } at ) return;
        ImGui.Spacing();
        if( !Gui.CollapsingHeader( "全部参数¦All values###allvalues" ) ) return;
        // The fields themselves are the timeline editor's, which needs the file open there
        if( ui.OpenSkillTimeline() is not { } file || HostUi.EventAt( file, at ) is not { } entry ) { Modern.Hint( "没能打开这个技能的时间轴¦The skill's timeline could not be opened" ); return; }
        CommandManager.Push( file.Command );
        try { entry.DrawBody(); }
        finally { CommandManager.Pop(); }
    }

    private static float LabelWidth => 116 * ImGuiHelpers.GlobalScale;

    private static void Name( string label ) {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted( Pages.Fit( Gui.T( label ), LabelWidth - 6 * ImGuiHelpers.GlobalScale ) );
        ImGui.SameLine( LabelWidth );
        ImGui.SetNextItemWidth( -1 );
    }

    private static void Fact( string label, string value ) {
        Name( label );
        ImGui.TextUnformatted( value );
    }

    private void Whole( (int, int, int)? place, string label, string field, int now, bool any = false ) =>
        Value( place, label, field, now, v => { ImGui.DragInt( "##" + field, ref v, 0.25f, any ? -1 : 0, short.MaxValue ); return any ? v : Math.Max( 0, v ); } );

    private void Value<T>( (int, int, int)? place, string label, string field, T now, Func<T, T> draw ) where T : notnull {
        var value = Draft is { } draft && draft.Field == field && draft.Place == place && draft.Value is T held ? held : now;
        Name( label );
        var next = draw( value );
        if( Equals( next, value ) || place is not { } at || Locked ) return;
        if( Draft is { } other && ( other.Field != field || other.Place != at ) ) Write();
        Draft = (preview.PlayingSkillPath, at, field, next, () => { if( !Equals( next, now ) ) ui.ChangeEvent( at, label, field, next ); });
    }
}
