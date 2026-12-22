using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.Standalone;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// Everything in a physics file as one list: what moves, what is in its way, the rest. What is chosen in it is chosen everywhere.
internal sealed partial class PhysicsView {
    /// <summary>What is remembered for a file while it is open. Nothing of it is saved in the file.</summary>
    private sealed class State {
        public readonly List<object> Picked = []; // the last one leads
        public readonly List<string> Bones = []; // bones, when no part is chosen
        public readonly HashSet<object> Hidden = new( ReferenceEqualityComparer.Instance ), Solo = new( ReferenceEqualityComparer.Instance ), Apart = new( ReferenceEqualityComparer.Instance ); // Apart: pairs not edited together
        public readonly HashSet<PhybParts.Shape> Kinds = []; // only these are listed; none: all
        public List<object> Listed = []; // in the order they are listed, for Shift
        public string Find = "";
        public object? Anchor, ScrollTo;

        // Worked out again after a change
        private (int Changes, int Picks) Made = (-1, -1);
        public int Picks;
        public List<PhybParts.Row> Chains = [], Shapes = [];
        public List<(PhybParts.Extra Kind, object Part, string Name)> Others = [];
        /// <summary>What is chosen with the other side of what is edited together, and what goes with it: the shapes a chain keeps off, the chains that keep off a shape.</summary>
        public readonly HashSet<object> Lit = new( ReferenceEqualityComparer.Instance ), Related = new( ReferenceEqualityComparer.Instance );

        public void Update( PhybFile file ) {
            if( Made == (file.Command.Changes, Picks) ) return;
            if( Made.Changes != file.Command.Changes ) (Chains, Shapes, Others) = (PhybParts.Chains( file ), PhybParts.Shapes( file ), PhybParts.Others( file ));
            Made = (file.Command.Changes, Picks);
            Picked.RemoveAll( p => !PhybParts.Contains( file, p ) );
            Lit.Clear();
            Related.Clear();
            foreach( var part in Picked ) { Lit.Add( part ); if( TwinOf( part ) is { } twin && !Apart.Contains( RowOf( part )!.Part ) ) Lit.Add( twin ); }
            foreach( var part in Lit ) Related.UnionWith( PhybParts.Related( file, part ) );
            Related.ExceptWith( Lit );
        }

        public PhybParts.Row? RowOf( object part ) => ( part is PhybChain ? Chains : Shapes ).Find( r => r.Holds( part ) );
        public object? TwinOf( object part ) => RowOf( part ) is { Twin: not null } row ? ReferenceEquals( row.Part, part ) ? row.Twin : row.Part : null;
        public bool Shows( object part ) => Solo.Count > 0 ? Solo.Contains( part ) : !Hidden.Contains( part );
    }

    private readonly ConditionalWeakTable<PhybFile, State> States = [];
    private object? Under; // what is under the mouse, in the picture, the list or the page
    private readonly RigUi Ui = new();
    private int ListAt = -10, PageAt = -10; // the frame each was last drawn in, so one shows the other where it is missing
    private static PhybEdit.Values? Copied;

    public PhysicsView() => Reveal.Clicked += item => { // in the old pages
        if( File != null && Gui.Modern && PhybParts.Contains( File, item ) ) Pick( File, item, false, reveal: false );
    };

    private State Of( PhybFile file ) {
        var state = States.GetValue( file, _ => new() );
        state.Update( file );
        return state;
    }

    // ===== Choosing =====

    /// <param name="toggle">Adds to what is chosen, or takes out of it. Null: when Ctrl is held.</param>
    private void Pick( PhybFile file, object? part, bool? toggle = null, bool keep = false, bool reveal = true ) {
        var state = Of( file );
        if( keep && part == null ) return;
        if( ( toggle ?? ImGui.GetIO().KeyCtrl ) && part != null ) { if( !state.Picked.Remove( part ) ) state.Picked.Add( part ); }
        else {
            state.Picked.Clear();
            if( part != null ) state.Picked.Add( part );
        }
        state.Bones.Clear();
        state.Picks++;
        (state.Anchor, state.ScrollTo) = (part, part);
        if( part != null && reveal ) Reveal.Show( part ); // the old pages go to it
    }

    private void PickBone( PhybFile file, string bone ) {
        var state = Of( file );
        if( state.Picked.Count > 0 ) { state.Picked.Clear(); state.Picks++; }
        var on = state.Bones.Contains( bone );
        if( !ImGui.GetIO().KeyCtrl ) state.Bones.Clear();
        else state.Bones.Remove( bone );
        if( !on || !ImGui.GetIO().KeyCtrl ) state.Bones.Add( bone );
    }

    /// <summary>A part, and its other side when the two are edited together.</summary>
    private List<object> Linked( PhybFile file, object part ) {
        var state = Of( file );
        return state.TwinOf( part ) is { } twin && !state.Apart.Contains( state.RowOf( part )!.Part ) ? [part, twin] : [part];
    }

    private List<object> Linked( PhybFile file, IEnumerable<object> parts ) => [.. parts.SelectMany( p => Linked( file, p ) ).Distinct( ReferenceEqualityComparer.Instance )!];

    // ===== Editing =====

    /// <summary>With the character that wears the file when it is the one shown; without one only what has to know where bones are is missing.</summary>
    private PhybEdit EditOf( PhybFile file ) => file == File && Player?.Sway is { } sway && Player.Scene.Caster.Skeleton is { } skeleton ? new( file, skeleton, Player.Scene.Caster.Model, sway.Others( Path ), Path ) : PhybEdit.Without( file );

    private IReadOnlyCollection<string> BonesOf( PhybFile file ) => file == File && Player?.Scene.Caster.Skeleton is { } skeleton ? skeleton.Names : [];

    private string Note = "";
    private double NoteUntil;
    private void Say( string text ) => (Note, NoteUntil) = (text, ImGui.GetTime() + 5);

    private void Try( PhybFile file, Action<PhybEdit> action ) {
        try { action( EditOf( file ) ); }
        catch( Exception e ) { Say( e.Message ); }
    }

    private void PickAll( PhybFile file, IEnumerable<object> parts ) {
        Pick( file, null );
        foreach( var part in parts ) Pick( file, part, true );
    }

    private void Delete( PhybFile file, IEnumerable<object> parts ) => Try( file, edit => {
        var all = Linked( file, parts ).Where( p => p is not PhybFile and not Formats.PhybFormat.Extended.PhybExtended ).ToList();
        if( all.Count == 0 ) return;
        edit.DeleteAll( all );
        Pick( file, null, false );
        Say( $"已删除 {all.Count} 个，Ctrl+Z 撤销¦{all.Count} deleted, Ctrl+Z to undo" );
    } );

    private void Mirror( PhybFile file, IEnumerable<object> parts ) => Try( file, edit => {
        var state = Of( file );
        var alone = parts.Where( p => state.TwinOf( p ) == null ).ToList();
        if( !edit.Worn ) Say( "要先在角色上预览才知道另一侧在哪里¦It has to be shown on a character first, to know where the other side is" );
        else if( alone.Count == 0 ) Say( "另一侧已经有了¦The other side is there already" );
        else if( edit.MirrorAll( alone ) is { Count: > 0 } made ) PickAll( file, made );
        else Say( "另一侧没有对应的骨骼，或已经有骨链了¦No matching bones on the other side, or they have a chain" );
    } );

    private void CopyValues( object part ) {
        Copied = PhybEdit.Copy( part );
        Say( "已复制数值，选中别的再粘贴（Ctrl+V）¦Values copied; choose others and paste (Ctrl+V)" );
    }

    private void PasteValues( PhybFile file, IEnumerable<object> parts ) {
        if( Copied is { } values ) Try( file, edit => edit.Paste( Linked( file, parts ), values ) );
    }

    // ===== The list =====

    /// <summary>In the outliner's place. False when no physics file is shown.</summary>
    public bool Panel() {
        if( File is not { } file || Player?.Sway == null ) return false;
        if( ImGui.GetFrameCount() - PageAt < 3 ) DrawList( file );
        else RigUi.Beside( "physics", () => DrawList( file ), () => DrawPage( file ) );
        return true;
    }

    /// <summary>The list on its own, for a panel beside the preview; the page of settings then leaves it out.</summary>
    public void DrawList( PhybFile file ) {
        ListAt = ImGui.GetFrameCount();
        CommandManager.Push( file.Command );
        try { DrawParts( file ); }
        finally { CommandManager.Pop(); }
    }

    private void DrawParts( PhybFile file ) {
        var state = Of( file );
        var s = RigUi.S;
        var side = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth( MathF.Max( 60 * s, ImGui.GetContentRegionAvail().X - side - 4 * s ) );
        Gui.InputTextWithHint( "##find", "搜索：头发、j_kami、胶囊…¦Search: hair, j_kami, capsule…", ref state.Find, 48 );
        ImGui.SameLine( 0, 4 * s );
        if( ImGui.Button( $"{FontAwesomeIcon.Plus.ToIconString()}##add", new Vector2( side, 0 ) ) ) ImGui.OpenPopup( "##add" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( state.Bones.Count > 0 ? "给选中的骨骼加物理¦Add physics to the bones chosen" : "添加骨链、碰撞体…¦Add a chain, a collision shape…" );
        if( ImGui.BeginPopup( "##add" ) ) { AddMenu( file, state ); ImGui.EndPopup(); }

        if( ImGui.BeginChild( "##parts" ) ) {
            var words = state.Find.Trim();
            var seen = new List<object>();
            bool Found( params string[] texts ) => words.Length == 0 || texts.Any( t => t.Contains( words, StringComparison.OrdinalIgnoreCase ) );

            var chains = state.Chains.Where( r => Found( r.Name, Gui.T( r.Area ), RigUi.Meaning( PhybParts.NameOf( r.Part ) ), string.Join( ' ', PhybParts.Bones( r.Part ).Select( b => b.Value ) ) ) ).ToList();
            if( RigUi.Section( "chains", $"会动的  {Count( state.Chains )}¦Moves  {Count( state.Chains )}" ) ) {
                var area = "";
                foreach( var row in chains ) {
                    if( row.Area != area ) { area = row.Area; ImGui.Dummy( new Vector2( 0, 1 * s ) ); ImGui.SetCursorPosX( ImGui.GetCursorPosX() + 9 * s ); Gui.TextDisabled( area ); }
                    var bones = ( ( PhybChain )row.Part ).Nodes.Count - 1;
                    Line( file, state, seen, row, FontAwesomeIcon.Wind, $"{RigUi.Meaning( PhybParts.NameOf( row.Part ), row.Twin != null )} {Gui.T( $"{bones} 节¦{bones} bones" )}" );
                }
                if( state.Chains.Count == 0 ) Modern.Hint( file == File ? "还没有。选一根骨骼，点 + 让它飘起来¦None yet. Choose a bone and make it swing with +" : "还没有¦None yet" );
            }

            if( RigUi.Section( "shapes", $"挡住它的  {Count( state.Shapes )}¦In its way  {Count( state.Shapes )}" ) ) {
                var kinds = PhybParts.Kinds.Where( k => state.Shapes.Exists( r => PhybParts.ShapeOf( r.Part ) == k.Shape ) ).ToList();
                state.Kinds.RemoveWhere( k => !kinds.Exists( x => x.Shape == k ) );
                if( kinds.Count > 1 ) {
                    foreach( var (kind, name) in kinds ) {
                        var on = state.Kinds.Contains( kind );
                        if( on ) ImGui.PushStyleColor( ImGuiCol.Button, Gui.AeSelectedBg );
                        if( ImGui.SmallButton( $"{IconOf( kind ).ToIconString()} {state.Shapes.Where( r => PhybParts.ShapeOf( r.Part ) == kind ).Sum( r => r.Twin == null ? 1 : 2 )}##{kind}" ) && !state.Kinds.Remove( kind ) ) state.Kinds.Add( kind );
                        if( on ) ImGui.PopStyleColor();
                        if( ImGui.IsItemHovered() ) Gui.SetTooltip( $"只列出{Gui.T( name )}（再点取消）¦List only these: {Gui.T( name )} (click again for all)" );
                        if( kind != kinds[^1].Shape ) Modern.Flow();
                    }
                }
                foreach( var row in state.Shapes ) {
                    var kind = PhybParts.ShapeOf( row.Part );
                    var bones = PhybParts.Bones( row.Part ).Select( b => b.Value ).Distinct().ToList();
                    if( state.Kinds.Count > 0 && !state.Kinds.Contains( kind ) || !Found( [row.Name, Gui.T( PhybParts.Kinds.First( k => k.Shape == kind ).Name ), .. bones, .. bones.Select( b => RigUi.Meaning( b ) )] ) ) continue;
                    Line( file, state, seen, row, IconOf( kind ), string.Join( " → ", bones.Select( b => RigUi.Meaning( b, row.Twin != null ) is { Length: > 0 } means ? means : b ) ) );
                }
                if( state.Shapes.Count == 0 ) Modern.Hint( "没有碰撞体，头发和衣摆会穿过身体¦No shapes: hair and cloth go through the body" );
            }

            var others = state.Others.Where( o => Found( Gui.T( o.Name ), Gui.T( PhybParts.Extras.First( e => e.Kind == o.Kind ).Name ) ) ).ToList();
            if( RigUi.Section( "others", $"其他  {state.Others.Count}¦Others  {state.Others.Count}", false ) ) {
                PhybParts.Extra? last = null;
                foreach( var (kind, part, name) in others ) {
                    if( kind != last && kind is not ( PhybParts.Extra.Simulator or PhybParts.Extra.Extended or PhybParts.Extra.Header ) ) { ImGui.SetCursorPosX( ImGui.GetCursorPosX() + 9 * s ); Gui.TextDisabled( PhybParts.Extras.First( e => e.Kind == kind ).Name ); }
                    last = kind;
                    Line( file, state, seen, new( part, null, Gui.T( name ), "" ), IconOf( kind ), "", false );
                }
            }
            if( words.Length > 0 && seen.Count == 0 ) Modern.Hint( $"没有找到“{words}”¦Nothing like \"{words}\"" );
            state.Listed = seen;
            ImGui.Dummy( Vector2.Zero ); // the last row ends where the list does
            // Room below to click on nothing
            if( ImGui.IsWindowHovered() && ImGui.IsMouseClicked( ImGuiMouseButton.Left ) && !ImGui.IsAnyItemHovered() ) Pick( file, null );
            if( ImGui.IsWindowFocused() && !ImGui.GetIO().WantTextInput ) ListKeys( file, state );
        }
        ImGui.EndChild();
    }

    private static int Count( List<PhybParts.Row> rows ) => rows.Sum( r => r.Twin == null ? 1 : 2 );

    private void ListKeys( PhybFile file, State state ) {
        if( file == File ) Keys();
        else if( state.Picked.Count > 0 && EffectSelection.Key( ImGuiKey.Delete ) ) Delete( file, state.Picked );
    }

    private void Line( PhybFile file, State state, List<object> seen, PhybParts.Row row, FontAwesomeIcon icon, string detail, bool drawn = true ) {
        seen.Add( row.Part );
        var parts = row.Twin == null ? new[] { row.Part } : [row.Part, row.Twin];
        var mark = parts.Any( state.Picked.Contains ) ? RigUi.Mark.Chosen : parts.Any( state.Related.Contains ) ? RigUi.Mark.Related : RigUi.Mark.None;
        var hidden = parts.All( state.Hidden.Contains );
        var solo = parts.Any( state.Solo.Contains );
        ReadOnlySpan<(FontAwesomeIcon, bool, string)> buttons = drawn && file == File ? [
            (FontAwesomeIcon.Bullseye, solo, "只看它（再点取消）¦Show only this (click again for all)"),
            (hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, hidden, "在画面里显示或隐藏，不影响文件¦Show or hide it in the picture; the file stays as it is")] : [];
        if( state.ScrollTo != null && row.Holds( state.ScrollTo ) ) {
            state.ScrollTo = null;
            var y = ImGui.GetCursorPosY() - ImGui.GetScrollY();
            if( y < 0 || y > ImGui.GetWindowHeight() - RigUi.LineHeight ) ImGui.SetScrollHereY( 0.4f );
        }
        var (clicked, button, over) = RigUi.Line( $"{RuntimeHelpers.GetHashCode( row.Part )}", icon, row.Name, detail, mark, hidden || state.Solo.Count > 0 && !solo && drawn, buttons );
        var menu = $"##menu{RuntimeHelpers.GetHashCode( row.Part )}";
        if( over && ImGui.IsMouseReleased( ImGuiMouseButton.Right ) ) ImGui.OpenPopup( menu ); // the last item is one of the row's buttons
        if( ImGui.BeginPopup( menu ) ) {
            if( ImGui.IsWindowAppearing() && !parts.Any( state.Picked.Contains ) ) Pick( file, row.Part, false );
            PartMenu( file, row.Part );
            ImGui.EndPopup();
        }
        if( over ) Under = row.Part;
        if( button == 0 ) { foreach( var part in parts ) if( solo ) state.Solo.Remove( part ); else state.Solo.Add( part ); }
        if( button == 1 ) { foreach( var part in parts ) if( hidden ) state.Hidden.Remove( part ); else state.Hidden.Add( part ); }
        if( !clicked ) return;
        if( ImGui.GetIO().KeyShift && state.Anchor is { } from && state.Listed.FindIndex( x => state.RowOf( x )?.Holds( from ) ?? x == from ) is >= 0 and var start && state.Listed.IndexOf( row.Part ) is >= 0 and var last ) {
            foreach( var part in state.Listed[Math.Min( start, last )..( Math.Max( start, last ) + 1 )] ) if( !state.Picked.Contains( part ) ) state.Picked.Add( part );
            state.Picks++;
        }
        else if( parts.Length > 1 && ImGui.GetIO().KeyCtrl && parts.FirstOrDefault( state.Picked.Contains ) is { } there ) Pick( file, there, true );
        else Pick( file, row.Part );
        state.ScrollTo = null; // it is in sight: it was clicked
    }

    private static FontAwesomeIcon IconOf( PhybParts.Shape shape ) => shape switch {
        PhybParts.Shape.Capsule => FontAwesomeIcon.Capsules, PhybParts.Shape.Sphere => FontAwesomeIcon.Circle, PhybParts.Shape.Ellipsoid => FontAwesomeIcon.Egg, PhybParts.Shape.NormalPlane => FontAwesomeIcon.Square, _ => FontAwesomeIcon.DrawPolygon,
    };

    private static FontAwesomeIcon IconOf( PhybParts.Extra kind ) => kind switch {
        PhybParts.Extra.Simulator => FontAwesomeIcon.Cogs, PhybParts.Extra.Connector => FontAwesomeIcon.Link, PhybParts.Extra.Spring => FontAwesomeIcon.CompressArrowsAlt, PhybParts.Extra.Attract => FontAwesomeIcon.Magnet,
        PhybParts.Extra.Pin => FontAwesomeIcon.Thumbtack, PhybParts.Extra.PostAlignment => FontAwesomeIcon.AlignCenter, PhybParts.Extra.Extended => FontAwesomeIcon.PuzzlePiece, _ => FontAwesomeIcon.FileAlt,
    };

    // ===== Menus =====

    private void AddMenu( PhybFile file, State state ) {
        var worn = EditOf( file ).Worn;
        if( worn ) {
            if( state.Bones.Count > 0 ) {
                Gui.TextDisabled( string.Join( ", ", state.Bones.Take( 3 ) ) + ( state.Bones.Count > 3 ? "…" : "" ) );
                BoneMenu( file, state.Bones );
            }
            else {
                Gui.TextDisabled( "在画面里点一根骨骼，或从这里选¦Click a bone in the picture, or choose here" );
                // The bone is chosen then, and what can be made from it is on the page
                if( BonePick.List( "", BonesOf( file ) ) is { } bone ) { PickBone( file, bone ); ImGui.CloseCurrentPopup(); }
            }
            ImGui.Separator();
            Automatic( file );
        }
        else {
            Modern.Hint( "没有在角色上预览：加进来的是空的，骨骼名自己填¦Not shown on a character: what is added is empty, with the bones to be filled in" );
            if( Gui.MenuItem( "空骨链¦Empty chain" ) ) Try( file, edit => Pick( file, edit.AddEmptyChain(), false ) );
            foreach( var (kind, name) in PhybParts.Kinds ) if( Gui.MenuItem( name ) ) Try( file, edit => Pick( file, edit.AddShape( kind, "" ), false ) );
        }
        ImGui.Separator();
        if( Gui.BeginMenu( "少用的¦Rarely used" ) ) {
            var into = state.Picked.Select( PhybParts.SimulatorOf ).LastOrDefault( x => x != null );
            foreach( var (kind, name) in PhybParts.Extras.Where( e => e.Kind is not ( PhybParts.Extra.Extended or PhybParts.Extra.Header ) ) )
                if( Gui.MenuItem( name ) ) Try( file, edit => { if( edit.AddExtra( kind, into ) is { } made ) Pick( file, made, false ); else Pick( file, file.Simulation.Simulators[^1], false ); } );
            ImGui.Separator();
            if( Gui.MenuItem( "从 .phybsim 文件加一个模拟器…¦A simulator from a .phybsim file…" ) ) LoadSimulator( file );
            if( worn && Gui.MenuItem( "空骨链¦Empty chain" ) ) Try( file, edit => Pick( file, edit.AddEmptyChain( into ), false ) );
            ImGui.EndMenu();
        }
    }

    /// <summary>What can be made from bones.</summary>
    private void BoneMenu( PhybFile file, IReadOnlyList<string> bones ) {
        void Each( Func<PhybEdit, int, object?> make ) => Try( file, edit => {
            var made = new List<object>();
            var skeleton = Player!.Scene.Caster.Skeleton!;
            try { foreach( var bone in bones.ToList() ) if( skeleton.IndexOf( bone ) is >= 0 and var i && make( edit, i ) is { } part ) made.Add( part ); }
            finally { if( made.Count > 0 ) PickAll( file, made ); }
        } );
        if( Gui.BeginMenu( "让它飘起来¦Make it swing" ) ) {
            foreach( var feel in PhysicsFeel.All ) if( Gui.MenuItem( feel.Name ) ) Each( ( edit, bone ) => edit.AddChain( bone, feel ) );
            ImGui.EndMenu();
        }
        if( Gui.BeginMenu( "给它加碰撞体¦Give it a collision shape" ) ) {
            if( Gui.MenuItem( "胶囊，沿着骨骼¦Capsule, along the bone" ) ) Each( ( edit, bone ) => edit.AddCapsule( bone ) );
            if( Gui.MenuItem( "球¦Sphere" ) ) Each( ( edit, bone ) => edit.AddSphere( bone ) );
            foreach( var (kind, name) in PhybParts.Kinds.Skip( 2 ) ) if( Gui.MenuItem( name ) ) Each( ( edit, bone ) => edit.AddShape( kind, Player!.Scene.Caster.Skeleton!.Names[bone] ) );
            ImGui.EndMenu();
        }
    }

    private void Automatic( PhybFile file ) {
        if( Gui.MenuItem( "自动创建骨链¦Make missing chains" ) )
            Try( file, edit => Say( edit.AddMissing() is > 0 and var n ? $"新建 {n} 条骨链¦{n} chains made" : "没有缺物理的附加骨骼。可以右键任意骨骼创建¦No extra bones lack a chain. Right click any bone to make one" ) );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "给还没有物理的附加骨骼（j_ex_…）各建一条¦One for each extra bone (j_ex_…) that has none" );
        if( Gui.MenuItem( "自动创建身体碰撞体¦Make body collision" ) )
            Try( file, edit => Say( edit.AddBody() is > 0 and var n ? $"新建 {n} 个碰撞体，骨链会避开它们¦{n} shapes made; chains keep off them" : "已经有了，或这个角色没有人形骨骼¦Already there, or not a human skeleton" ) );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "按身体粗细生成，并让骨链避开¦Fitted to the body; chains keep off them" );
    }

    private void PartMenu( PhybFile file, object part ) {
        var state = Of( file );
        var parts = state.Picked.Contains( part ) ? state.Picked.ToList() : [part];
        Gui.TextDisabled( parts.Count > 1 ? $"选中的 {parts.Count} 个¦{parts.Count} chosen" : PhybParts.NameOf( part ) is { Length: > 0 } name ? name : Gui.T( state.Others.Find( o => o.Part == part ).Name ?? "" ) );
        var chains = Linked( file, parts ).OfType<PhybChain>().ToList();
        var shapes = Linked( file, parts ).Where( p => PhybParts.ShapeOf( p ) != PhybParts.Shape.None ).ToList();
        if( file == File && Gui.MenuItem( "转过去看¦Go to it", "F" ) ) { if( !state.Picked.Contains( part ) ) Pick( file, part, false ); Focus(); }
        if( chains.Count > 0 && Gui.BeginMenu( "换手感¦Change feel" ) ) {
            foreach( var feel in PhysicsFeel.All ) if( Gui.MenuItem( feel.Name ) ) Try( file, edit => edit.ApplyAll( chains, feel ) );
            ImGui.EndMenu();
        }
        if( shapes.Count > 0 && Gui.MenuItem( "让所有骨链避开它¦Keep every chain off it" ) ) Try( file, edit => edit.AvoidAll( [.. shapes.Select( PhybEdit.NameOf )] ) );
        if( chains.Count + shapes.Count > 0 ) {
            if( Gui.MenuItem( "复制数值¦Copy values", "Ctrl+C" ) ) CopyValues( part );
            if( Gui.MenuItem( "粘贴数值¦Paste values", "Ctrl+V", false, Copied != null && ( Copied.Chain ? chains.Count : shapes.Count ) > 0 ) ) PasteValues( file, parts );
            if( Gui.MenuItem( "镜像到另一侧¦Mirror to the other side", "M" ) ) Mirror( file, parts );
        }
        if( part is PhybFile or Formats.PhybFormat.Extended.PhybExtended ) return;
        ImGui.Separator();
        if( Gui.MenuItem( Linked( file, parts ).Count > parts.Count ? "删除（左右一起）¦Delete (both sides)" : "删除¦Delete", "X" ) ) Delete( file, parts );
    }
}
