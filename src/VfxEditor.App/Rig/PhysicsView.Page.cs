using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.FileBrowser;
using VfxEditor.Parsing;
using VfxEditor.PhybFormat;
using VfxEditor.PhybFormat.Collision.NormalPlane;
using VfxEditor.PhybFormat.Simulator;
using VfxEditor.PhybFormat.Simulator.Chain;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// The settings of what is chosen, on one page: what is changed often first, every value of the file under Advanced.
internal sealed partial class PhysicsView {
    /// <summary>The physics editor's Properties page. The list is on it when it is not shown beside the preview.</summary>
    public void Page( PhybFile file ) {
        PageAt = ImGui.GetFrameCount();
        if( ImGui.GetFrameCount() - ListAt < 3 && !ListHere ) DrawPage( file );
        else {
            ListHere = true;
            var before = ListAt;
            RigUi.Beside( "physics", () => DrawList( file ), () => DrawPage( file ) );
            ListAt = before; // only the other place counts
            ListHere = false;
        }
    }
    private bool ListHere;

    private void DrawPage( PhybFile file ) {
        Ui.Frame();
        var state = Of( file );
        CommandManager.Push( file.Command );
        try {
            if( ImGui.BeginChild( "##page" ) ) {
                if( file != File || Player?.Sway == null ) { Modern.Hint( FontAwesomeIcon.InfoCircle, "这个文件没有在角色上预览，数值照样能改¦Not shown on a character; its values can be changed all the same" ); ImGui.Spacing(); }
                if( ImGui.GetTime() < NoteUntil ) Modern.Hint( FontAwesomeIcon.InfoCircle, Note, Modern.Amber );
                if( state.Picked.Count > 0 ) DrawPicked( file, state );
                else if( state.Bones.Count > 0 ) DrawBones( file, state );
                else Modern.Hint( "在列表或画面里点一条骨链、一个碰撞体，这里就是它的全部设置。点骨骼可以给它加物理。¦Click a chain or a shape, in the list or in the picture, and its settings are here. Click a bone to add physics to it." );
            }
            ImGui.EndChild();
        }
        finally { CommandManager.Pop(); }
    }

    private void DrawPicked( PhybFile file, State state ) {
        var lead = state.Picked[^1];
        var kind = lead is PhybChain ? 0 : PhybParts.ShapeOf( lead ) != PhybParts.Shape.None ? 1 : 2;
        // The same kind as the one chosen last; the rest keep their values
        var same = state.Picked.Where( p => ( p is PhybChain ? 0 : PhybParts.ShapeOf( p ) != PhybParts.Shape.None ? 1 : 2 ) == kind ).OrderBy( p => p != lead ).ToList();
        var all = kind == 2 ? [lead] : Linked( file, same );
        ImGui.PushID( System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( lead ) );
        DrawHeader( file, state, lead, same );
        if( kind == 0 ) DrawChains( file, state, ( PhybChain )lead, [.. all.Cast<PhybChain>()] );
        else if( kind == 1 ) DrawShapes( file, state, lead, all );
        else DrawExtra( file, lead );
        DrawFooter( file, state, same );
        ImGui.PopID();
    }

    private void DrawHeader( PhybFile file, State state, object lead, List<object> same ) {
        var s = RigUi.S;
        var row = state.RowOf( lead );
        var icon = lead is PhybChain ? FontAwesomeIcon.Wind : PhybParts.ShapeOf( lead ) is not PhybParts.Shape.None and var shape ? IconOf( shape ) : IconOf( state.Others.Find( o => o.Part == lead ).Kind );
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored( Gui.AeScrubBlue, icon.ToIconString() );
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var words = same.Count > 1 ? Gui.T( $"{PhybParts.NameOf( lead )} 等 {same.Count} 个¦{PhybParts.NameOf( lead )} and {same.Count - 1} more" ) : row?.Name ?? Gui.T( state.Others.Find( o => o.Part == lead ).Name ?? "" );
        var means = same.Count == 1 && lead is PhybChain ? "  " + RigUi.Meaning( PhybParts.NameOf( lead ), row?.Twin != null ) : "";
        var room = ImGui.GetContentRegionAvail().X - ( file == File ? 30 * s : 0 );
        ImGui.TextUnformatted( Standalone.Editor.Pages.Fit( words + means, room ) );
        if( ImGui.IsItemHovered() ) ImGui.SetTooltip( words + means );
        if( file == File && PhybParts.Extras.All( e => e.Kind != PhybParts.Extra.Header || lead is not PhybFile ) && ( lead is PhybChain || PhybParts.ShapeOf( lead ) != PhybParts.Shape.None ) ) {
            ImGui.SameLine();
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - 26 * s );
            if( Modern.Icon( FontAwesomeIcon.Crosshairs, "转过去看（F）¦Go to it (F)", "focus" ) ) Focus();
        }
        if( row?.Twin == null || same.Count > 1 ) return;
        var together = !state.Apart.Contains( row.Part );
        if( Gui.Checkbox( "左右一起改¦Edit both sides together", ref together ) ) { if( together ) state.Apart.Remove( row.Part ); else state.Apart.Add( row.Part ); state.Picks++; }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "左右两侧一起改，位置按身体镜像¦Changes go to both sides, places mirrored across the body" );
        if( together ) return;
        foreach( var (part, name) in new[] { (row.Part, "左¦Left"), (row.Twin, "右¦Right") } ) {
            Modern.Flow( 40 * s );
            if( Gui.RadioButton( name, lead == part ) ) Pick( file, part, false );
        }
    }

    // ===== Chains =====

    private void DrawChains( PhybFile file, State state, PhybChain lead, List<PhybChain> chains ) {
        void Slider( string name, Func<PhybChain, IEnumerable<ParsedFloat>> of, float low, float high, string help = "", float unit = 1 ) => Ui.Slider( file.Command, name, [.. chains.Select( c => of( c ).ToArray() )], low, high, help, unit );
        RigUi.Label( "手感预设¦Feel", "一次设好下面这些数值¦Sets the values below at once" );
        if( Gui.BeginCombo( "##feel", "选一个…¦Pick one…" ) ) {
            foreach( var feel in PhysicsFeel.All ) if( Gui.Selectable( feel.Name ) ) Try( file, edit => edit.ApplyAll( chains, feel ) );
            ImGui.EndCombo();
        }
        Slider( "重力¦Gravity", c => c.Nodes.Skip( 1 ).Select( n => n.GravityScale ), 0, 2 );
        Slider( "保持形状¦Keep shape", c => c.Nodes.Skip( 1 ).Select( n => n.AttractByAnimation ), 0, 0.3f, "越大越贴着动作，不乱晃¦Higher follows the animation more closely" );
        Slider( "阻力¦Damping", c => [c.Dampening], 0, 0.5f, "越大停得越快¦Higher comes to rest sooner" );
        Slider( "受风¦Wind", c => c.Nodes.Select( n => n.WindScale ), 0, 0.1f );
        Slider( "摆动范围 °¦Swing °", c => c.Nodes.SkipLast( 1 ).Select( n => n.ConeMaxAngle ), 0, 180, unit: MathF.PI / 180 );
        Slider( "粗细¦Thickness", c => c.Nodes.Select( n => n.Radius ), 0, 0.15f, "碰到碰撞体时留出的距离¦How far it stays off collision shapes" );

        if( RigUi.Section( "avoid", "避开哪些碰撞体¦Keeps off these shapes" ) ) {
            var edit = EditOf( file );
            var own = state.Shapes.Select( r => (r.Name, Names: r.Twin == null ? new[] { PhybParts.NameOf( r.Part ) } : [PhybParts.NameOf( r.Part ), PhybParts.NameOf( r.Twin )], Parts: r.Twin == null ? new[] { r.Part } : [r.Part, r.Twin]) ).ToList();
            var listed = own.SelectMany( o => o.Names ).ToHashSet();
            // The body's, and names the file mentions that no file open here has
            var beyond = edit.Shapes.Concat( chains.SelectMany( c => c.Simulator.CollisionObjects.Select( o => o.CollisionName.Value ) ) ).Distinct().Where( n => !listed.Contains( n ) ).Select( n => (Name: n, Names: new[] { n }, Parts: Array.Empty<object>()) ).ToList();
            Ticks( own, x => x.Name, x => All( x.Names.SelectMany( n => chains.Select( c => edit.Avoids( c, n ) ) ) ), ( x, on ) => Try( file, e => e.Avoid( chains, x.Names, on ) ), x => Under = x.Parts[0] );
            if( beyond.Count > 0 ) {
                Gui.TextDisabled( "身体和其他文件里的¦In the body's and other files" );
                Ticks( beyond, x => x.Name, x => All( chains.Select( c => edit.Avoids( c, x.Name ) ) ), ( x, on ) => Try( file, e => e.Avoid( chains, x.Names, on ) ), _ => { } );
            }
            if( own.Count + beyond.Count == 0 ) Modern.Hint( "还没有碰撞体¦No shapes yet" );
        }

        var missing = BonesOf( file ) is { Count: > 0 } known ? lead.Nodes.SkipLast( 1 ).Count( n => !known.Contains( n.BoneName.Value ) ) : 0;
        if( RigUi.Section( "bones", missing > 0 ? $"经过的骨骼（{missing} 根找不到）¦Bones it goes along ({missing} missing)" : "经过的骨骼¦Bones it goes along", missing > 0 ) ) {
            var twin = chains.Find( c => state.TwinOf( lead ) == c );
            for( var i = 0; i < lead.Nodes.Count; i++ ) {
                var last = i == lead.Nodes.Count - 1;
                RigUi.Label( last ? "末端¦Tip" : $"第 {i + 1} 节¦Bone {i + 1}", last ? "最后一点一般没有骨骼，只标出最后一根骨骼伸到哪里¦The last point usually has no bone: it marks how far the last one reaches" : "" );
                if( BonePick.Field( $"node{i}", lead.Nodes[i].BoneName.Value, BonesOf( file ), none: last ? "没有¦None" : null ) is { } bone ) { var at = i; Try( file, e => e.SetBone( lead, at, bone, twin ) ); }
            }
        }

        if( !RigUi.Section( "raw", "高级：文件里的全部数值¦Advanced: every value of the file", false ) ) return;
        if( chains.Count > 1 ) Modern.Hint( $"只改 {PhybParts.NameOf( lead )} 这一条¦Only for {PhybParts.NameOf( lead )}" );
        lead.DrawValues();
        Gui.TextDisabled( "逐节¦Point by point" );
        RigUi.Boxed( "nodes", lead.DrawNodes, 330 );
        Gui.TextDisabled( "这条骨链自己的碰撞表¦The chain's own list of shapes" );
        RigUi.Boxed( "own", lead.DrawCollisions, 190 );
        if( Gui.SmallButton( "到它所在的模拟器¦Go to its simulator" ) ) Pick( file, lead.Simulator, false );
    }

    /// <summary>All, none or some.</summary>
    private static bool? All( IEnumerable<bool> each ) { var all = each.Distinct().ToList(); return all.Count == 1 ? all[0] : all.Count == 0 ? false : null; }

    /// <summary>Tick boxes in as many columns as there is room for.</summary>
    private static void Ticks<T>( List<T> items, Func<T, string> name, Func<T, bool?> on, Action<T, bool> set, Action<T> over ) {
        if( items.Count == 0 ) return;
        var width = MathF.Max( 130 * RigUi.S, items.Max( i => ImGui.CalcTextSize( name( i ) ).X ) + 38 * RigUi.S );
        var columns = Math.Max( 1, ( int )( ImGui.GetContentRegionAvail().X / width ) );
        var x = ImGui.GetCursorPosX();
        for( var i = 0; i < items.Count; i++ ) {
            if( i % columns != 0 ) ImGui.SameLine( x + width * ( i % columns ) );
            var now = on( items[i] );
            var ticked = now == true;
            ImGui.PushID( i );
            if( now == null ) ImGui.PushItemFlag( ( ImGuiItemFlags )ImGuiItemFlagsPrivate.MixedValue, true );
            var hit = ImGui.Checkbox( $"{name( items[i] )}##{name( items[i] )}", ref ticked );
            if( now == null ) ImGui.PopItemFlag();
            if( ImGui.IsItemHovered() ) over( items[i] );
            ImGui.PopID();
            if( hit ) set( items[i], now != true );
        }
    }

    // ===== Shapes =====

    private object? Naming;
    private string NewName = "";

    private void DrawShapes( PhybFile file, State state, object lead, List<object> shapes ) {
        var twin = state.TwinOf( lead ) is { } other && shapes.Contains( other ) ? other : null;
        var edit = EditOf( file );
        if( shapes.Count == ( twin == null ? 1 : 2 ) ) {
            RigUi.Label( "名字¦Name", "骨链按名字避开它；改名时提到它的地方一起改¦Chains keep off it by its name; every mention is renamed with it" );
            var name = Naming == lead ? NewName : PhybParts.NameOf( lead );
            if( ImGui.InputText( "##name", ref name, 32 ) ) (Naming, NewName) = (lead, name);
            if( ImGui.IsItemDeactivated() && Naming == lead ) {
                Naming = null;
                var next = NewName.Trim();
                Try( file, e => {
                    // "arm_l" and its other side "arm_r" are renamed together
                    if( twin != null && PhybParts.NameOf( twin ) == PhybParts.Opposite( PhybParts.NameOf( lead ) ) && PhybParts.Opposite( next ) != next ) e.RenameBoth( lead, next, twin, PhybParts.Opposite( next ) );
                    else e.Rename( lead, next );
                } );
            }
        }
        RigUi.Label( "形状¦Shape" );
        var kind = PhybParts.ShapeOf( lead );
        if( ImGui.BeginCombo( "##shape", shapes.All( x => PhybParts.ShapeOf( x ) == kind ) ? Gui.T( PhybParts.Kinds.First( k => k.Shape == kind ).Name ) : Gui.T( "各不相同¦Mixed" ) ) ) {
            foreach( var (to, name) in PhybParts.Kinds ) if( ImGui.Selectable( $"{IconOf( to ).ToIconString()}  {Gui.T( name )}", to == kind ) ) Try( file, e => {
                var made = e.Reshape( shapes, to );
                PickAll( file, twin == null ? made : [made[0]] );
            } );
            ImGui.EndCombo();
        }

        // Its bones: the other side gets the bone of the other side
        var bones = PhybParts.Bones( lead );
        for( var i = 0; i < bones.Length; i++ ) {
            RigUi.Label( bones.Length == 1 ? "骨骼¦Bone" : i == 0 ? "起点骨骼¦Start bone" : "终点骨骼¦End bone" );
            if( BonePick.Field( $"bone{i}", bones[i].Value, BonesOf( file ) ) is { } bone ) { var which = i; Try( file, e => e.SetBone( lead, which, bone, twin ) ); }
        }
        Ui.Slider( file.Command, kind is PhybParts.Shape.NormalPlane or PhybParts.Shape.ThreePointPlane ? "厚度¦Thickness" : "半径¦Radius", [.. shapes.Select( x => new[] { PhybEdit.Thick( x ) } )], 0.002f, 0.5f );

        var places = PhybEdit.Places( lead );
        for( var i = 0; i < places.Length; i++ ) {
            if( RigUi.Three( places.Length == 1 ? "偏移¦Offset" : i == 0 ? "起点偏移¦Start offset" : "终点偏移¦End offset", places[i].Value, help: "从骨骼算起，单位米。也可以在画面里直接拖¦From the bone, in metres. It can be dragged in the picture too" ) is not { } to ) continue;
            var (at, by) = (i, to - places[i].Value);
            Ui.Do( file.Command, () => {
                PhybEdit.Set( places[at], to );
                if( twin != null && edit.Worn ) PhybEdit.Set( PhybEdit.Places( twin )[at], PhybEdit.Places( twin )[at].Value + edit.Across( bones[Math.Min( at, bones.Length - 1 )].Value, PhybParts.Bones( twin )[Math.Min( at, bones.Length - 1 )].Value, by ) );
            } );
        }
        if( lead is PhybNormalPlane plane && RigUi.Three( "朝向¦Facing", plane.Normal.Value, 0.01f, "%.3f", "往哪边推¦Which way it pushes" ) is { } normal ) {
            var by = normal - plane.Normal.Value;
            Ui.Do( file.Command, () => {
                PhybEdit.Set( plane.Normal, normal );
                if( twin is PhybNormalPlane across && edit.Worn ) PhybEdit.Set( across.Normal, across.Normal.Value + edit.Across( plane.Bone.Value, across.Bone.Value, by ) );
            } );
        }
        if( twin != null && !edit.Worn ) Modern.Hint( "没有在角色上预览，位置只改这一侧¦Not shown on a character: places change on this side only" );
        if( kind is PhybParts.Shape.Ellipsoid or PhybParts.Shape.ThreePointPlane ) Modern.Hint( "预览画不出这种形状，只标出它的骨骼¦The preview cannot draw this kind, only mark its bone" );

        if( RigUi.Section( "avoided", "哪些骨链会避开它¦Chains that keep off it" ) ) {
            var names = shapes.Select( PhybParts.NameOf ).ToList();
            Ticks( state.Chains, r => r.Name, r => All( names.SelectMany( n => new[] { r.Part, r.Twin }.OfType<PhybChain>().Select( c => edit.Avoids( c, n ) ) ) ),
                ( r, on ) => Try( file, e => e.Avoid( new[] { r.Part, r.Twin }.OfType<PhybChain>(), names, on ) ), r => Under = r.Part );
            if( state.Chains.Count == 0 ) Modern.Hint( "还没有骨链¦No chains yet" );
            else if( Gui.SmallButton( "全部避开¦All of them" ) ) Try( file, e => e.AvoidAll( [.. names] ) );
        }
        if( !RigUi.Section( "raw", "高级：文件里的全部数值¦Advanced: every value of the file", false ) ) return;
        if( shapes.Count > 1 ) Modern.Hint( $"只改 {PhybParts.NameOf( lead )} 这一个¦Only for {PhybParts.NameOf( lead )}" );
        ( ( PhybData )lead ).Draw();
    }

    // ===== The rest =====

    private void DrawExtra( PhybFile file, object part ) {
        if( part is PhybFile ) {
            file.Version.Draw();
            file.DataType.Draw();
            Modern.Hint( "类型是 0 的文件存出来是空的¦A file of type 0 is saved empty" );
        }
        else if( part is PhybSimulator simulator ) {
            simulator.Params.Draw();
            ImGui.Spacing();
            Gui.TextDisabled( "骨链可以避开的碰撞体（最多 32 个，按次序编号）¦Shapes its chains can keep off (32 at most, counted in this order)" );
            RigUi.Boxed( "objects", () => simulator.DrawCollisions( false ), 210 );
            Gui.TextDisabled( "连接器可以避开的碰撞体¦Shapes its connectors can keep off" );
            RigUi.Boxed( "connections", () => simulator.DrawCollisions( true ), 190 );
            if( Modern.Secondary( FontAwesomeIcon.Save, "存成 .phybsim…¦Save as .phybsim…" ) ) FileBrowserManager.SaveFileDialog( "Select a Save Location", ".phybsim,.*", "ExportedSimulator", "phybsim", ( ok, path ) => { if( ok ) SlotFxMod.TryWrite( path, simulator.ToBytes() ); } );
            Modern.Flow( "从 .phybsim 加一个…¦Add one from .phybsim…", true );
            if( Modern.Secondary( FontAwesomeIcon.Upload, "从 .phybsim 加一个…¦Add one from .phybsim…" ) ) LoadSimulator( file );
        }
        else if( part is Formats.PhybFormat.Extended.PhybExtended extended ) RigUi.Boxed( "ephb", extended.Draw, 520 );
        else {
            if( PhybParts.SimulatorOf( part ) is { } of ) Modern.Hint( $"骨链编号从 0 数，这个模拟器里有 {of.Chains.Count} 条¦Chains are counted from 0; this simulator has {of.Chains.Count}" );
            ( ( PhybData )part ).Draw();
        }
    }

    private void LoadSimulator( PhybFile file ) => FileBrowserManager.OpenFileDialog( "Select a File", "PHYB simulator{.phybsim},.*", ( ok, path ) => {
        if( ok ) Try( file, edit => Pick( file, edit.Load( System.IO.File.ReadAllBytes( path ) ), false ) );
    } );

    private void DrawFooter( PhybFile file, State state, List<object> same ) {
        var lead = same[0];
        if( lead is PhybFile or Formats.PhybFormat.Extended.PhybExtended ) return;
        ImGui.Dummy( new Vector2( 0, 4 * RigUi.S ) );
        ImGui.Separator();
        ImGui.Dummy( new Vector2( 0, 2 * RigUi.S ) );
        if( lead is PhybChain || PhybParts.ShapeOf( lead ) != PhybParts.Shape.None ) {
            if( Modern.Secondary( FontAwesomeIcon.Copy, "复制数值¦Copy values" ) ) CopyValues( lead );
            Modern.Flow( "粘贴数值¦Paste values", true );
            if( Modern.Secondary( FontAwesomeIcon.Paste, "粘贴数值¦Paste values", Copied is { } values && values.Chain == lead is PhybChain ) ) PasteValues( file, same );
            if( same.Any( p => state.TwinOf( p ) == null ) ) {
                Modern.Flow( "镜像¦Mirror", true );
                if( Modern.Secondary( FontAwesomeIcon.ExchangeAlt, "镜像¦Mirror" ) ) Mirror( file, same );
                if( ImGui.IsItemHovered() ) Gui.SetTooltip( "在身体另一侧做一个一样的（M）¦Makes the same on the other side of the body (M)" );
            }
            ImGui.Dummy( new Vector2( 0, 6 * RigUi.S ) );
        }
        ImGui.PushStyleColor( ImGuiCol.Text, Modern.Red );
        var count = Linked( file, same ).Count;
        if( Modern.Secondary( FontAwesomeIcon.TrashAlt, count > 1 ? $"删除这 {count} 个¦Delete these {count}" : "删除¦Delete" ) ) Delete( file, same );
        ImGui.PopStyleColor();
    }

    // ===== Bones =====

    private void DrawBones( PhybFile file, State state ) {
        ImGui.TextColored( Gui.AeScrubBlue, FontAwesomeIcon.Bone.ToIconString() );
        ImGui.SameLine();
        ImGui.TextWrapped( string.Join( ", ", state.Bones.Select( b => $"{b} {RigUi.Meaning( b )}".Trim() ) ) );
        ImGui.Spacing();
        var ready = EditOf( file ).Worn;
        if( Modern.Primary( FontAwesomeIcon.Wind, "让它飘起来¦Make it swing", Modern.Blue, ready ) ) Try( file, edit => {
            var skeleton = Player!.Scene.Caster.Skeleton!;
            PickAll( file, state.Bones.ToList().Select( b => ( object )edit.AddChain( skeleton.IndexOf( b ), edit.Usual ) ).ToList() );
        } );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "从这根骨骼到末端做一条骨链，手感之后再调¦A chain from this bone to its tip; how it feels is set after" );
        Modern.Flow( "加碰撞体¦Add a shape", true );
        if( Modern.Secondary( FontAwesomeIcon.Capsules, "加碰撞体¦Add a shape", ready ) ) Try( file, edit => {
            var skeleton = Player!.Scene.Caster.Skeleton!;
            PickAll( file, state.Bones.ToList().Select( b => ( object )edit.AddCapsule( skeleton.IndexOf( b ) ) ).ToList() );
        } );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "沿着骨骼加一个胶囊，粗细按身体算；别的形状之后再换¦A capsule along the bone, as thick as the body there; its kind can be changed after" );
        Modern.Hint( "按住 Ctrl 可以多选骨骼¦Hold Ctrl to choose several bones" );

        var using_ = state.Chains.Concat( state.Shapes ).Where( r => new[] { r.Part, r.Twin }.Any( p => p != null && PhybParts.Bones( p ).Any( b => state.Bones.Contains( b.Value ) ) ) ).ToList();
        if( using_.Count == 0 ) return;
        ImGui.Spacing();
        Gui.TextDisabled( "已经用到它的¦What is on it already" );
        foreach( var row in using_ ) Line( file, state, [], row, row.Part is PhybChain ? FontAwesomeIcon.Wind : IconOf( PhybParts.ShapeOf( row.Part ) ), "", false );
    }
}
