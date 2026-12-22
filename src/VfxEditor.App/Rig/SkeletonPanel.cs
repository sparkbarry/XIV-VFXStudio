using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Parsing;
using VfxEditor.SklbFormat;
using VfxEditor.SklbFormat.Bones;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.App;

/// <summary>
/// A skeleton file as a tree of its bones and one page for the bone chosen: where it is, how it is turned, what it hangs on. The bone
/// chosen is the one of the old pages and of the preview. Layers, order and header are under Advanced.
/// </summary>
internal sealed class SkeletonPanel {
    private sealed class State {
        public string Find = "", Name = "";
        public SklbBone? Naming, Shown;
        public int Made = -1, Applied; // edits the names below, and the character shown, are of
        public double ChangedAt;
        public List<string> Names = [];
        public ILookup<SklbBone, SklbBone> Under = Enumerable.Empty<SklbBone>().ToLookup( b => b );
    }

    private readonly ConditionalWeakTable<SklbFile, State> States = [];
    private readonly RigUi Ui = new();
    private int TreeAt = -10;
    private bool TreeHere;
    private string Note = "";
    private double NoteUntil;
    private SklbBone? Dragged;
    /// <summary>Turns the camera to the bone chosen.</summary>
    public Action? Focus;

    private State Of( SklbFile file ) {
        var state = States.GetValue( file, f => new() { Applied = f.Command.Changes } );
        if( state.Made != file.Command.Changes ) {
            state.Made = file.Command.Changes;
            state.Names = [.. file.Bones.Bones.Select( b => b.Name.Value )];
            state.Under = file.Bones.Bones.Where( b => b.Parent != null ).ToLookup( b => b.Parent );
            state.ChangedAt = ImGui.GetTime();
        }
        return state;
    }

    private void Say( string text ) => (Note, NoteUntil) = (text, ImGui.GetTime() + 8);

    private void Try( Action action ) { try { action(); } catch( InvalidOperationException e ) { Say( e.Message ); } }

    // ===== The tree =====

    /// <summary>The tree on its own, for a panel beside the preview; the page then leaves it out.</summary>
    public void DrawTree( SklbFile file ) {
        TreeAt = ImGui.GetFrameCount();
        CommandManager.Push( file.Command );
        try { DrawBones( file, Of( file ) ); }
        finally { CommandManager.Pop(); }
    }

    private void DrawBones( SklbFile file, State state ) {
        var s = RigUi.S;
        var side = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth( MathF.Max( 60 * s, ImGui.GetContentRegionAvail().X - side - 4 * s ) );
        Gui.InputTextWithHint( "##find", "搜索：头发、j_kami…¦Search: hair, j_kami…", ref state.Find, 32 );
        ImGui.SameLine( 0, 4 * s );
        if( ImGui.Button( $"{FontAwesomeIcon.Plus.ToIconString()}##add", new Vector2( side, 0 ) ) ) Add( file );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( file.Bones.Chosen is { } on ? $"在 {on.Name.Value} 上加一根骨骼¦Add a bone on {on.Name.Value}" : "加一根根骨骼¦Add a bone at the root" );
        if( ImGui.BeginChild( "##bones" ) ) {
            var words = state.Find.Trim();
            var chosen = file.Bones.Chosen;
            var scroll = chosen != null && chosen != state.Shown;
            state.Shown = chosen;
            if( words.Length > 0 ) {
                var found = file.Bones.Bones.Where( b => b.Name.Value.Contains( words, StringComparison.OrdinalIgnoreCase ) || RigUi.Meaning( b.Name.Value ).Contains( words ) ).ToList();
                foreach( var bone in found ) {
                    var line = RigUi.Line( $"{bone.Id}", FontAwesomeIcon.Bone, bone.Name.Value, RigUi.Meaning( bone.Name.Value ), bone == chosen ? RigUi.Mark.Chosen : RigUi.Mark.None, false );
                    if( line.Clicked ) Choose( file, state, bone );
                    Menu( file, bone );
                }
                ImGui.Dummy( Vector2.Zero );
                if( found.Count == 0 ) Modern.Hint( $"没有找到“{words}”¦Nothing like \"{words}\"" );
            }
            else {
                ImGui.PushStyleVar( ImGuiStyleVar.IndentSpacing, 12 * s );
                var above = new HashSet<SklbBone>();
                if( scroll ) for( var up = chosen!.Parent; up != null; up = up.Parent ) above.Add( up );
                foreach( var bone in file.Bones.Bones.Where( b => b.Parent == null ).ToList() ) Branch( file, state, bone, chosen, above, scroll );
                ImGui.PopStyleVar();
            }
            if( ImGui.IsWindowFocused() && !ImGui.GetIO().WantTextInput && EffectSelection.Key( ImGuiKey.F ) ) Focus?.Invoke();
        }
        ImGui.EndChild();
    }

    private void Branch( SklbFile file, State state, SklbBone bone, SklbBone? chosen, HashSet<SklbBone> above, bool scroll ) {
        var under = state.Under[bone].ToList();
        var flags = ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanFullWidth;
        if( under.Count == 0 ) flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
        if( bone == chosen ) flags |= ImGuiTreeNodeFlags.Selected;
        if( above.Contains( bone ) ) ImGui.SetNextItemOpen( true );
        var parent = chosen?.Parent == bone;
        ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeSelectedBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderHovered, bone == chosen ? Gui.AeSelectedBg : Gui.AeInputBg );
        if( parent ) ImGui.PushStyleColor( ImGuiCol.Text, RigUi.RelatedColour );
        var open = ImGui.TreeNodeEx( $"{bone.Name.Value}###{bone.Id}", flags );
        if( parent ) ImGui.PopStyleColor();
        ImGui.PopStyleColor( 2 );
        if( bone == chosen ) {
            var (row, end) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            ImGui.GetWindowDrawList().AddRectFilled( row, new Vector2( row.X + 3 * RigUi.S, end.Y ), ImGui.GetColorU32( Gui.AeBlueActive ), 1 );
        }
        if( ImGui.IsItemClicked( ImGuiMouseButton.Left ) && !ImGui.IsItemToggledOpen() ) Choose( file, state, bone );
        if( bone == chosen && scroll ) ImGui.SetScrollHereY( 0.4f );
        Menu( file, bone );
        // Dragged onto another bone: hung on it
        if( ImGui.BeginDragDropSource() ) {
            unsafe { ImGui.SetDragDropPayload( "SKELETON_BONE", null, 0 ); }
            Dragged = bone;
            ImGui.TextUnformatted( bone.Name.Value );
            ImGui.EndDragDropSource();
        }
        if( ImGui.BeginDragDropTarget() ) {
            if( !ImGui.AcceptDragDropPayload( "SKELETON_BONE" ).IsNull && Dragged is { } moved ) { Hang( file, moved, bone ); Dragged = null; }
            ImGui.EndDragDropTarget();
        }
        if( RigUi.Meaning( bone.Name.Value ) is { Length: > 0 } means && ImGui.GetContentRegionAvail().X > 190 * RigUi.S ) { ImGui.SameLine(); ImGui.TextDisabled( means ); }
        if( under.Count == 0 || !open ) return;
        foreach( var child in under ) Branch( file, state, child, chosen, above, scroll );
        ImGui.TreePop();
    }

    private void Menu( SklbFile file, SklbBone bone ) {
        if( !ImGui.BeginPopupContextItem( $"##menu{bone.Id}" ) ) return;
        Gui.TextDisabled( $"{bone.Name.Value}  {RigUi.Meaning( bone.Name.Value )}" );
        if( Gui.MenuItem( "转过去看¦Go to it", "F" ) ) { Choose( file, Of( file ), bone ); Focus?.Invoke(); }
        if( Gui.MenuItem( "在它上面加一根¦Add a bone on it" ) ) { Choose( file, Of( file ), bone ); Add( file ); }
        ImGui.Separator();
        var count = new SklbEdit( file ).Under( bone ).Count;
        if( Gui.MenuItem( count > 1 ? $"删除它和挂在上面的 {count - 1} 根¦Delete it and the {count - 1} on it" : "删除¦Delete" ) ) Delete( file, bone );
        ImGui.EndPopup();
    }

    private static void Choose( SklbFile file, State state, SklbBone bone ) {
        file.Bones.Chosen = state.Shown = bone; // in sight already: it was clicked
        VfxEditor.Standalone.Reveal.Show( bone ); // the old pages go to it
    }

    // ===== Edits =====

    private const string Renumbered = "骨骼的编号变了。这个骨架上的动作按编号找骨骼，要用新骨架重新导出¦The bones are numbered anew. Animations find bones by number: export them again on this skeleton";

    private void Add( SklbFile file ) => Try( () => file.Bones.Chosen = new SklbEdit( file ).Add( file.Bones.Chosen ) );

    private void Delete( SklbFile file, SklbBone bone ) => Try( () => {
        var parent = bone.Parent;
        var last = file.Bones.Bones.Count;
        var edit = new SklbEdit( file );
        var gone = edit.Under( bone );
        var shifts = gone.Min( file.Bones.Bones.IndexOf ) + gone.Count < last;
        edit.Delete( bone );
        file.Bones.Chosen = parent;
        Say( shifts ? $"已删除 {gone.Count} 根。{Renumbered.Split( '¦' )[0]}¦{gone.Count} deleted. {Renumbered.Split( '¦' )[1]}" : $"已删除 {gone.Count} 根，Ctrl+Z 撤销¦{gone.Count} deleted, Ctrl+Z to undo" );
    } );

    private void Hang( SklbFile file, SklbBone bone, SklbBone? parent ) => Try( () => { if( new SklbEdit( file ).SetParent( bone, parent ) ) Say( Renumbered ); } );

    // ===== The page =====

    public void Page( SklbFile file ) {
        if( ImGui.GetFrameCount() - TreeAt < 3 && !TreeHere ) DrawPage( file );
        else {
            TreeHere = true;
            var before = TreeAt;
            RigUi.Beside( "skeleton", () => DrawTree( file ), () => DrawPage( file ) );
            TreeAt = before; // only the other place counts
            TreeHere = false;
        }
        ShowOnCharacter( file );
    }

    /// <summary>The character in the preview stands on the skeleton as it is now, a moment after the last edit.</summary>
    private void ShowOnCharacter( SklbFile file ) {
        var state = Of( file );
        if( state.Applied == file.Command.Changes || ImGui.IsAnyItemActive() || ImGui.GetTime() - state.ChangedAt < 0.4 ) return;
        state.Applied = file.Command.Changes;
        try { CharacterSetup.Current.Apply(); }
        catch( Exception e ) { Dalamud.Error( e, "Skeleton preview" ); }
    }

    private void DrawPage( SklbFile file ) {
        Ui.Frame();
        if( !ImGui.BeginChild( "##page" ) ) { ImGui.EndChild(); return; }
        var state = Of( file );
        if( ImGui.GetTime() < NoteUntil ) Modern.Hint( FontAwesomeIcon.InfoCircle, Note, Modern.Amber );
        if( file.Bones.Chosen is { } bone ) DrawBone( file, state, bone );
        else Modern.Hint( "在左边或画面里点一根骨骼，这里就是它的全部设置¦Click a bone, in the tree or in the picture, and its settings are here" );
        DrawFile( file );
        ImGui.EndChild();
    }

    private void DrawBone( SklbFile file, State state, SklbBone bone ) {
        ImGui.PushID( bone.Id );
        var edit = new SklbEdit( file );
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored( Gui.AeScrubBlue, FontAwesomeIcon.Bone.ToIconString() );
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted( Standalone.Editor.Pages.Fit( $"{bone.Name.Value}  {RigUi.Meaning( bone.Name.Value )}", ImGui.GetContentRegionAvail().X - 90 * RigUi.S ) );
        ImGui.SameLine();
        ImGui.TextDisabled( $"#{file.Bones.Bones.IndexOf( bone )}" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "编号：动作和层按它找骨骼¦Its number: animations and layers find the bone by it" );
        if( Focus != null ) {
            ImGui.SameLine();
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 26 * RigUi.S );
            if( Modern.Icon( FontAwesomeIcon.Crosshairs, "转过去看（F）¦Go to it (F)", "focus" ) ) Focus();
        }

        RigUi.Label( "名字¦Name" );
        var name = state.Naming == bone ? state.Name : bone.Name.Value;
        if( ImGui.InputText( "##name", ref name, 64 ) ) (state.Naming, state.Name) = (bone, name);
        if( ImGui.IsItemDeactivated() && state.Naming == bone ) { state.Naming = null; Try( () => edit.Rename( bone, state.Name.Trim() ) ); }

        RigUi.Label( "父骨骼¦Parent", "它跟着哪根骨骼动¦The bone it moves with" );
        if( BonePick.Field( "parent", bone.Parent?.Name.Value ?? "", state.Names, n => file.Bones.Named( n ) is { } to && to != bone && !to.IsChildOf( bone ), "没有（最上面）¦None (at the top)" ) is { } parent ) Hang( file, bone, parent.Length == 0 ? null : file.Bones.Named( parent ) );

        void Four( string label, ParsedFloat4 value, float speed, string help ) {
            var now = value.Value;
            if( RigUi.Three( label, new( now.X, now.Y, now.Z ), speed, help: help ) is { } next ) Ui.Do( file.Command, () => PhybEdit.Set( value, new Vector4( next, now.W ) ) );
        }
        Four( "位置¦Position", bone.Position, 0.001f, "离父骨骼多远，单位米¦From its parent, in metres" );
        if( RigUi.Three( "旋转 °¦Rotation °", bone.Rotation.Euler * ( 180 / MathF.PI ), 0.5f, "%.2f" ) is { } turned ) {
            var angles = turned * ( MathF.PI / 180 );
            Ui.Do( file.Command, () => PhybEdit.Set( bone.Rotation, (ParsedQuat.ToQuaternion( angles ), angles) ) );
        }
        Four( "缩放¦Scale", bone.Scale, 0.005f, "" );
        RigUi.Label( "锁定位移¦Lock translation", "动作里的位移对它不起作用¦Animations cannot move it, only turn it" );
        var locked = bone.LockTranslation.Value != 0;
        if( ImGui.Checkbox( "##lock", ref locked ) ) Ui.Do( file.Command, () => PhybEdit.Set( bone.LockTranslation, locked ? 1 : 0 ) );

        ImGui.Dummy( new Vector2( 0, 4 * RigUi.S ) );
        if( Modern.Secondary( FontAwesomeIcon.Plus, "加子骨骼¦Add a bone on it" ) ) Add( file );
        Modern.Flow( "删除¦Delete", true );
        ImGui.Dummy( new Vector2( 18 * RigUi.S, 0 ) );
        ImGui.SameLine();
        ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
        var count = edit.Under( bone ).Count;
        if( Modern.Secondary( FontAwesomeIcon.TrashAlt, count > 1 ? $"删除（连同下面 {count - 1} 根）¦Delete (with the {count - 1} on it)" : "删除¦Delete" ) ) Delete( file, bone );
        ImGui.PopStyleColor();
        ImGui.PopID();
    }

    private void DrawFile( SklbFile file ) {
        if( RigUi.Section( "exchange", "导入导出¦Import and export", false ) ) {
            Standalone.Editor.PapMotionPanel.SkeletonButton();
            if( Modern.Secondary( FontAwesomeIcon.FileExport, "导出 glTF…¦Export glTF…" ) ) file.Bones.ExportGltf();
            Modern.Flow( "导出 HKX…¦Export HKX…", true );
            if( Modern.Secondary( FontAwesomeIcon.FileExport, "导出 HKX…¦Export HKX…" ) ) file.Bones.ExportHavok();
            Modern.Flow( "从文件替换…¦Replace from a file…", true );
            if( Modern.Secondary( FontAwesomeIcon.FileImport, "从文件替换…¦Replace from a file…" ) ) file.Bones.ImportDialog();
        }
        if( !RigUi.Section( "raw", "高级：层、次序、映射、文件头¦Advanced: layers, order, mappings, header", false ) ) return;
        Gui.TextDisabled( "层：按骨骼分组¦Layers: groups of bones" );
        RigUi.Boxed( "layers", file.Layers.Draw, 240 );
        Gui.TextDisabled( "次序（拖动调整，父骨骼要在前面）¦Order (drag to change; parents first)" );
        RigUi.Boxed( "order", () => DrawOrder( file ), 220 );
        Gui.TextDisabled( "映射（只能查看，增删骨骼时编号自动跟着改）¦Mappings (only shown; their numbers follow when bones change)" );
        foreach( var mapping in file.Bones.MappingNames ) ImGui.BulletText( mapping );
        if( file.Bones.MappingNames.Count == 0 ) Modern.Hint( "没有¦None" );
        ImGui.Spacing();
        file.DrawHeader();
    }

    private void DrawOrder( SklbFile file ) {
        var bones = file.Bones.Bones;
        for( var i = 0; i < bones.Count; i++ ) {
            var bone = bones[i];
            if( ImGui.Selectable( $"{i:D3}  {bone.Name.Value}###{bone.Id}", bone == file.Bones.Chosen ) ) file.Bones.Chosen = bone;
            if( ImGui.BeginDragDropSource() ) {
                unsafe { ImGui.SetDragDropPayload( "SKELETON_ORDER", null, 0 ); }
                Dragged = bone;
                ImGui.TextUnformatted( bone.Name.Value );
                ImGui.EndDragDropSource();
            }
            if( !ImGui.BeginDragDropTarget() ) continue;
            var to = i;
            if( !ImGui.AcceptDragDropPayload( "SKELETON_ORDER" ).IsNull && Dragged is { } moved ) Try( () => { new SklbEdit( file ).Move( moved, to ); Say( Renumbered ); } );
            ImGui.EndDragDropTarget();
        }
    }
}
