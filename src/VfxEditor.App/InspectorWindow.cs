using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Data.Command.ListCommands;
using VfxEditor.Formats.AvfxFormat.Assign;
using VfxEditor.Formats.AvfxFormat.Curve;
using VfxEditor.Localization;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Editor;
using VfxEditor.Standalone.Preview;
using VFXEditor.Formats.AvfxFormat.Curve;
using static VfxEditor.Standalone.Editor.EffectFields;
using static VfxEditor.AvfxFormat.Enums;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The effect editor's Properties page: every setting of what is selected on one page. Settings are grouped by what they are
/// for, found by typing, and changed for all selected parts together. The old nested pages stay beside it; this writes the
/// same values through the same undo.
/// </summary>
internal sealed unsafe class InspectorWindow( EffectSelection selection ) {
    private enum Show { Common, All, Changed }
    private Show Filter = Show.Common;
    private string Query = "";
    private AvfxNode Back; // where a jump came from
    /// <summary>Colour, time and size of all that is selected at once, over the settings.</summary>
    public Action<AvfxFile> Adjust;
    /// <summary>Opens the library of made textures, to put one in the effect.</summary>
    public Action MakeTexture;

    private List<AvfxBase> Parts = []; // all of one kind, the one chosen last first
    private List<AvfxParticle> Particles = []; // the same, when they are particles
    private AvfxNode Node( int index ) => ( AvfxNode )Parts[index];
    private List<Field> Fields = [];
    private (AvfxFile File, int Changes, Language Language, bool Original) Made;

    private static float S => ImGuiHelpers.GlobalScale;
    private static readonly uint[] AxisColours = [0xFF5050E0, 0xFF50B860, 0xFFE08848];
    private float LabelWidth;
    private static float IconWidth => ImGui.CalcTextSize( FontAwesomeIcon.Stopwatch.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2 + 4 * S;

    // ===== Changes: one drag is one step to undo =====

    private object Gesture = new();
    private uint GestureItem;

    private void Edit( Action change, bool batch = false ) {
        var commands = selection.File.Command;
        commands.Gesture = Gesture;
        try {
            if( batch ) change(); // makes one change of its own
            else commands.ExecuteAutomation( change );
        }
        finally { commands.Gesture = null; }
        selection.Touch();
    }

    // ===== The page =====

    public void Draw( AvfxFile file ) {
        if( selection.File != file ) {
            // Two effects side by side: the one worked on has the selection
            if( selection.File != null && !ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) ) { Empty( "点一下这里，切换到这个特效¦Click here to work on this effect" ); return; }
            selection.Follow( file );
        }
        var active = ImGuiP.GetActiveID();
        if( active == 0 || active != GestureItem ) (Gesture, GestureItem) = (new(), active);
        DrawHeader( file );
        switch( selection.Active ) {
            case AvfxTexture texture: DrawTexture( file, texture ); break;
            case AvfxModel model: DrawModel( file, model ); break;
            case null: DrawParts( file, [file.Main] ); break;
            case var lead: DrawParts( file, [lead, .. selection.Nodes.Where( n => n != lead && n.GetType() == lead.GetType() )] ); break;
        }
    }

    private static void Empty( string text ) {
        ImGui.Spacing();
        Modern.Hint( FontAwesomeIcon.InfoCircle, text );
    }

    private static readonly (string Name, FontAwesomeIcon Icon, Func<AvfxMain, IEnumerable<AvfxNode>> Of)[] Kinds = [
        ("调度器¦Schedulers", FontAwesomeIcon.CalendarAlt, m => m.Schedulers), ("时间轴¦Timelines", FontAwesomeIcon.Stream, m => m.Timelines), ("发射器¦Emitters", FontAwesomeIcon.Bullseye, m => m.Emitters),
        ("粒子¦Particles", FontAwesomeIcon.Splotch, m => m.Particles), ("效果器¦Effectors", FontAwesomeIcon.Lightbulb, m => m.Effectors), ("绑定点¦Binders", FontAwesomeIcon.Link, m => m.Binders),
        ("贴图¦Textures", FontAwesomeIcon.Image, m => m.Textures), ("模型¦Models", FontAwesomeIcon.Cube, m => m.Models),
    ];
    private string PartWords = "";

    /// <summary>What is shown, as a list to go to any other part of the effect from.</summary>
    private void DrawHeader( AvfxFile file ) {
        if( Back != null && ( Back == selection.Active || !EffectBatch.All( file ).Contains( Back ) ) ) Back = null;
        if( Back != null ) {
            if( Modern.Icon( FontAwesomeIcon.ArrowLeft, $"回到 {EffectSelection.NameOf( Back )}¦Back to {EffectSelection.NameOf( Back )}", "back", Modern.Blue ) ) { var to = Back; Back = null; selection.Set( [to] ); }
            ImGui.SameLine( 0, 4 * S );
        }
        var node = selection.Active;
        var kind = Kinds.FirstOrDefault( k => node != null && k.Of( file.Main ).Contains( node ) );
        var peers = kind.Of?.Invoke( file.Main ).ToList() ?? [];
        var index = peers.IndexOf( node );
        var count = selection.Nodes.Count > 1 ? Gui.T( $"已选 {selection.Nodes.Count} 个¦{selection.Nodes.Count} selected" ) : node == null ? "" : $"{index + 1} / {peers.Count}";
        var arrow = ImGui.CalcTextSize( FontAwesomeIcon.ChevronRight.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2;
        ImGui.SetNextItemWidth( MathF.Max( 100 * S, ImGui.GetContentRegionAvail().X - ( node == null ? 0 : arrow * 2 + 9 * S ) - ( count.Length > 0 ? ImGui.CalcTextSize( count ).X + 8 * S : 0 ) ) );
        if( ImGui.BeginCombo( "##part", node == null ? $"{FontAwesomeIcon.Magic.ToIconString()}  {Gui.T( "整个特效¦The whole effect" )}" : $"{kind.Icon.ToIconString()}  {EffectSelection.NameOf( node )}", ImGuiComboFlags.HeightLarge ) ) {
            if( ImGui.IsWindowAppearing() ) { PartWords = ""; ImGui.SetKeyboardFocusHere(); }
            ImGui.SetNextItemWidth( -1 );
            Gui.InputTextWithHint( "##find", "搜索特效里的对象¦Search the parts of this effect", ref PartWords, 64 );
            var words = PartWords.Trim();
            if( words.Length == 0 && ImGui.Selectable( $"{FontAwesomeIcon.Magic.ToIconString()}  {Gui.T( "整个特效¦The whole effect" )}", node == null ) ) selection.Set( [] );
            foreach( var (name, icon, of) in Kinds ) {
                var shown = of( file.Main ).Where( n => words.Length == 0 || $"{EffectSelection.NameOf( n )} {n.GetText()} {( n as AvfxTexture )?.PathTrimmed}".Contains( words, StringComparison.OrdinalIgnoreCase ) ).ToList();
                if( shown.Count == 0 ) continue;
                Gui.SeparatorText( name );
                foreach( var n in shown ) {
                    if( ImGui.Selectable( $"{icon.ToIconString()}  {EffectSelection.NameOf( n )}{( n is AvfxParticle p ? "   " + EffectSelection.BlendOf( p ) : n is AvfxTexture t ? "   " + System.IO.Path.GetFileName( t.PathTrimmed ) : "" )}##{name}{n.GetIdx()}", n == node ) ) selection.Set( [n] );
                    if( ImGui.IsItemHovered() ) n.ShowTooltip();
                }
            }
            ImGui.EndCombo();
        }
        if( count.Length > 0 ) {
            ImGui.SameLine( 0, 8 * S );
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled( count );
        }
        if( node == null ) return;
        foreach( var (icon, step) in new[] { (FontAwesomeIcon.ChevronLeft, -1), (FontAwesomeIcon.ChevronRight, 1) } ) {
            ImGui.SameLine( 0, step < 0 ? 6 * S : 3 * S );
            ImGui.BeginDisabled( index + step < 0 || index + step >= peers.Count );
            if( ImGui.Button( $"{icon.ToIconString()}##step{step}" ) ) selection.Set( [peers[index + step]] );
            ImGui.EndDisabled();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( step < 0 ? "上一个同类¦The one before of this kind" : "下一个同类¦The one after of this kind" );
        }
    }

    private void Jump( AvfxNode to ) { Back = selection.Active; selection.Set( [to] ); }

    private void DrawTexture( AvfxFile file, AvfxTexture texture ) {
        if( ImGui.BeginChild( "texture" ) ) {
            Thumb( texture, MathF.Min( 220 * S, ImGui.GetContentRegionAvail().X ) );
            ImGui.Spacing();
            Upstream( texture.Path.Draw );
            Upstream( () => texture.GetTexture()?.Draw() );
            ImGui.Spacing();
            Gui.SeparatorText( "使用它的粒子¦Particles that use it" );
            var any = false;
            foreach( var p in file.Main.Particles.Where( p => Layers( p ).Any( l => l.IsAssigned() && TexturesOf( l ).Contains( texture ) ) ) ) {
                any = true;
                if( ImGui.Selectable( $"{EffectSelection.NameOf( p )}   {EffectSelection.BlendOf( p )}##{p.GetIdx()}" ) ) Jump( p );
            }
            if( !any ) Gui.TextDisabled( "没有粒子使用¦None" );
        }
        ImGui.EndChild();
    }

    private void DrawModel( AvfxFile file, AvfxModel model ) {
        var users = file.Main.Particles.Cast<AvfxNode>().Concat( file.Main.Emitters ).Where( n => n.ChildNodes.Contains( model ) ).ToList();
        Gui.TextDisabled( $"{model.Indexes.Indexes.Count} 面，{( users.Count == 0 ? "没有粒子或发射器使用" : "使用它的：" )}¦{model.Indexes.Indexes.Count} triangles, {( users.Count == 0 ? "not used" : "used by:" )}" );
        foreach( var user in users ) {
            var name = EffectSelection.NameOf( user );
            Modern.Flow( ImGui.CalcTextSize( name ).X + 16 * S );
            if( Modern.ChipButton( $"##{user.GetWorkspaceId()}", name, Modern.Grey ) ) Jump( user );
        }
        Upstream( model.Draw );
    }

    /// <summary>Original controls, their changes in this effect's undo.</summary>
    private void Upstream( Action draw ) {
        CommandManager.Push( selection.File.Command );
        try { draw(); }
        finally { CommandManager.Pop(); }
    }

    private void DrawParts( AvfxFile file, List<AvfxBase> parts ) {
        // The one chosen last leads; the others follow it
        var made = (file, file.Command.Changes, Gui.Language, Gui.Original);
        if( made != Made || !Parts.SequenceEqual( parts ) ) {
            (Made, Parts, Fields) = (made, parts, Of( parts ));
            Particles = [.. parts.OfType<AvfxParticle>()];
            EntryFields.Clear();
        }
        ImGui.PushID( parts[0].GetType().Name );
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##find", "搜索：中文、英文或原始字段名¦Search: a name, or the field's name in the file", ref Query, 64 );
        var changed = Fields.Count( Changed );
        foreach( var (show, words, tip) in new[] {
            (Show.Common, "常用¦Common", "制作特效时最常改的¦What is changed most when making effects"),
            (Show.All, $"全部 {Fields.Count}¦All {Fields.Count}", "文件里的每一项，不隐藏任何内容¦Everything in the file"),
            (Show.Changed, $"已修改 {changed}¦Changed {changed}", "和通常的默认值不同的项¦What differs from its usual value") } ) {
            if( show != Show.Common ) Modern.Flow( ImGui.CalcTextSize( Gui.T( words ) ).X + 16 * S );
            if( Modern.ChipButton( $"##{show}", words, Filter == show ? Modern.Blue : Modern.Grey ) ) Filter = show;
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( tip );
        }
        ImGui.Separator();

        if( ImGui.BeginChild( "fields" ) ) {
            if( Adjust != null && Query.Length == 0 && selection.Nodes.Count > 0 ) DrawAdjust( file );
            LabelWidth = Math.Clamp( ImGui.GetContentRegionAvail().X * 0.34f, 96 * S, 190 * S );
            var words = Query.Trim().ToLowerInvariant().Split( ' ', StringSplitOptions.RemoveEmptyEntries );
            var none = !DrawEntries( words );
            foreach( var (id, name, icon) in Groups ) {
                var all = Fields.Where( f => f.Group == id ).ToList();
                var shown = all.Where( f => words.Length > 0 ? words.All( f.Search.Contains ) : Wanted( f ) ).Where( f => !Off( f ) ).ToList();
                if( shown.Count == 0 ) continue;
                none = false;
                DrawGroup( id, name, icon, shown, words.Length > 0 );
            }
            if( words.Length == 0 && Filter == Show.Common ) {
                ImGui.Spacing();
                Modern.Hint( "其余不常改的项在“全部”里，也可以直接搜索¦The rest is under All, or search for it" );
            }
            if( none ) Empty( words.Length > 0 ? "没有找到。换个词，或用英文原名试试¦Nothing found. Try another word, or the original name" : "都是默认值¦Everything has its usual value" );
        }
        ImGui.EndChild();
        ImGui.PopID();
    }

    /// <summary>Open for several at once, where it is the quick way; for one, its own settings come first.</summary>
    private void DrawAdjust( AvfxFile file ) {
        var many = selection.Nodes.Count > 1;
        ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderHovered, Gui.AeInputBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderActive, Gui.AeInputBg );
        if( many != AdjustedMany ) ImGui.SetNextItemOpen( many );
        AdjustedMany = many;
        var open = ImGui.CollapsingHeader( $"{FontAwesomeIcon.Magic.ToIconString()}  {Gui.T( many ? $"一起调整 {selection.Nodes.Count} 个¦Adjust {selection.Nodes.Count} together" : "快速调整：整体颜色、时间、大小¦Quick changes: colour, time, size" )}###adjustGroup" );
        ImGui.PopStyleColor( 3 );
        if( !open ) return;
        Adjust( file );
        ImGui.Dummy( new Vector2( 0, 6 * S ) );
    }
    private bool AdjustedMany;

    /// <summary>Whether it is part of something switched off, where a change would not be written.</summary>
    private bool Off( Field field ) => field.Path.LastIndexOf( '/' ) is > 0 and var at && Fields.Find( f => f.Path == field.Path[..at] && f.Kind is Kind.Block or Kind.Texture ) is { } above && !above.Items[0].IsAssigned();

    private bool Wanted( Field field ) {
        if( Filter == Show.All ) return true;
        if( Filter == Show.Changed ) return Changed( field );
        if( field.Kind == Kind.Texture ) return true;
        // What belongs to something switched off waits until it is on
        if( field.Group == "tex" && LayerOf( field ) is { } layer ) return field.Common && Used( layer );
        if( field.Path.StartsWith( "Smpl/" ) && Particles[0].SimpleAnimEnable.Value != true ) return false;
        if( field.Kind == Kind.Block ) return true;
        // A shape's curve that is not there is rarely wanted; All and the search have it
        if( field.Path.StartsWith( "Data/" ) && field.Kind is Kind.Curve or Kind.Colour && !field.Items[0].IsAssigned() ) return false;
        return field.Common || field.Note.Unknown == false && field.Kind == Kind.Curve && field.Group != "more" && field.Items[0] is not AvfxCurveColor && Changed( field );
    }

    private AvfxParticleAttribute LayerOf( Field field ) => Particles.Count > 0 && field.Path.IndexOf( '/' ) is > 0 and var at ? Layers( Particles[0] ).FirstOrDefault( l => l.GetAvfxName() == field.Path[..at] ) : null;

    private void DrawGroup( string id, string name, FontAwesomeIcon icon, List<Field> shown, bool searching ) {
        if( searching || Filter == Show.Changed ) ImGui.SetNextItemOpen( true );
        else ImGui.SetNextItemOpen( id is not ("more" or "simple" or "clip") || id == "simple" && Particles[0].SimpleAnimEnable.Value == true, ImGuiCond.Once );
        var title = id == "shape" && Particles.Count == 0 ? Gui.T( Parts[0] switch { AvfxEmitter => "发射形状¦Emitting shape", AvfxBinder => "绑定参数¦Binding settings", _ => "效果参数¦Effect settings" } ) : id == "shape" ? $"{Gui.T( name )} · {EffectSelection.NameOf( Particles[0] ).Split( ' ' )[^1].Trim( '(', ')' )}" : Gui.T( name );
        ImGui.PushID( id );
        ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderHovered, Gui.AeInputBg );
        ImGui.PushStyleColor( ImGuiCol.HeaderActive, Gui.AeInputBg );
        var open = ImGui.CollapsingHeader( $"{icon.ToIconString()}  {title}###group" );
        ImGui.PopStyleColor( 3 );
        if( open ) {
            ImGui.Dummy( new Vector2( 0, 2 * S ) );
            var sub = "";
            var idle = new List<Field>();
            foreach( var field in shown ) {
                if( field.Kind == Kind.Texture && Filter == Show.Common && !searching && !Used( ( AvfxParticleAttribute )field.Items[0] ) ) { idle.Add( field ); continue; }
                if( field.Sub != sub ) {
                    if( idle.Count > 0 && LayerOf( field ) == null && field.Kind != Kind.Texture ) DrawIdle( idle );
                    sub = field.Sub;
                    if( field.Kind != Kind.Texture && sub.Length > 0 ) {
                        ImGui.Dummy( new Vector2( 0, 3 * S ) );
                        Gui.TextDisabled( sub );
                        if( field.Path.StartsWith( "UvSt" ) ) UvButtons( field );
                    }
                }
                DrawField( field );
            }
            DrawIdle( idle );
            if( id == "tex" && !searching && Particles.Count == 1 && Particles[0].UvSets.Count < 4 && Gui.SmallButton( "＋ UV 组¦+ UV set" ) ) {
                var p = Particles[0];
                Edit( () => CommandManager.Add( new AvfxItemSplitViewAddCommand<AvfxParticleUvSet>( p.UvView, p.UvSets ) ) );
            }
            ImGui.Dummy( new Vector2( 0, 6 * S ) );
        }
        ImGui.PopID();
    }

    private void UvButtons( Field field ) {
        if( Particles.Count != 1 || Particles[0].UvSets.Count < 2 ) return;
        var p = Particles[0];
        var index = int.Parse( field.Path[4..field.Path.IndexOf( '/' )] );
        if( index != p.UvSets.Count - 1 ) return; // the last only, so the others keep their numbers
        ImGui.SameLine();
        if( ImGui.SmallButton( $"{FontAwesomeIcon.TrashAlt.ToIconString()}##uv" ) ) Edit( () => CommandManager.Add( new AvfxItemSplitViewRemoveCommand<AvfxParticleUvSet>( p.UvView, p.UvSets, p.UvSets[index] ) ) );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "删除这一组 UV¦Removes this UV set" );
    }

    /// <summary>The texture layers not in use, as small buttons that switch them on.</summary>
    private void DrawIdle( List<Field> idle ) {
        if( idle.Count == 0 ) return;
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        var first = true;
        foreach( var field in idle ) {
            var words = $"＋ {field.Sub}";
            if( !first ) Modern.Flow( ImGui.CalcTextSize( words ).X + 16 * S );
            first = false;
            if( Modern.ChipButton( $"##idle{field.Path}", words, Modern.Grey ) ) Edit( () => { foreach( var same in field.Same ) Use( ( AvfxParticleAttribute )same.Items[0], true ); } );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "启用这一层，再选贴图¦Switches the layer on, then choose a picture" );
        }
        idle.Clear();
    }

    private static void Use( AvfxParticleAttribute layer, bool on ) {
        if( !layer.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( layer, true, recurse: true ) );
        On( layer ).Hold( on );
    }

    // ===== One setting =====

    private void DrawField( Field field ) {
        ImGui.PushID( field.Path );
        if( field.Kind == Kind.Texture ) { DrawLayer( field ); ImGui.PopID(); return; }
        Label( field );
        var side = IconWidth;
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        ImGui.SameLine( LabelWidth );
        var width = ImGui.GetContentRegionAvail().X - side - gap;
        var end = ImGui.GetCursorPosX() + width + gap;
        var line = ImGui.GetCursorPosY();
        switch( field.Kind ) {
            case Kind.Numbers: Numbers( field, width ); break;
            case Kind.Choice: Choice( field, width ); break;
            case Kind.Switch: Switch( field ); break;
            case Kind.Curve: Curve( field, width ); break;
            case Kind.Colour: Colour( field, width ); break;
            case Kind.Models: Models( field, width ); break;
            case Kind.SimpleColour: SimpleColour( field, width ); break;
            case Kind.Block: Block( field ); break;
            case Kind.Link: LinkTo( field, width ); break;
            case Kind.Clip: Clip( field, width ); break;
            case Kind.Named: Named( field, width ); break;
            case Kind.Rgb: Rgb( field, width ); break;
            default: Other( field, width ); break;
        }
        var under = ImGui.GetCursorPosY();
        if( field.Kind is Kind.Curve or Kind.Colour ) {
            if( field.Same.Any( f => CurvesOf( f ).Any( Keyed ) ) ) { ImGui.SetCursorPos( new Vector2( end, line ) ); KeyButton( field ); }
        }
        else if( field.Kind is Kind.Numbers or Kind.Choice or Kind.Switch && field.Same.Any( Changed ) ) {
            ImGui.SetCursorPos( new Vector2( end, line ) );
            if( Modern.Icon( FontAwesomeIcon.Undo, "恢复通常的默认值¦Back to its usual value", "reset", Modern.Grey ) ) Reset( field );
        }
        ImGui.SetCursorPosY( under );
        ImGui.Dummy( Vector2.Zero );
        ImGui.SetCursorPosY( under );
        if( field.Kind == Kind.Curve ) RandomRow( field );
        ImGui.PopID();
    }

    private void Label( Field field ) {
        var at = ImGui.GetCursorScreenPos();
        var size = new Vector2( LabelWidth - 6 * S, ImGui.GetFrameHeight() );
        ImGui.InvisibleButton( "label", size );
        if( ImGui.IsItemHovered() ) {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos( 320 * S );
            ImGui.TextUnformatted( field.Name );
            if( Gui.Chinese && field.English != field.Name ) ImGui.TextDisabled( field.English.Replace( "%", "%%" ) );
            if( field.Note.Help.Length > 0 ) Gui.TextUnformatted( field.Note.Help );
            if( field.Note.Unknown ) Gui.TextColored( Modern.Amber, "作用还没有确认，改动后请到游戏里检查¦What this does is not confirmed; check changes in the game" );
            ImGui.TextDisabled( $"{Gui.T( "字段¦Field" )} {field.Path}  ·  {Gui.T( "右键有更多操作¦right-click for more" )}" );
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        if( ImGui.BeginPopupContextItem( "more" ) ) { Menu( field ); ImGui.EndPopup(); }
        var draw = ImGui.GetWindowDrawList();
        var changed = field.Same.Any( Changed );
        if( changed ) draw.AddCircleFilled( at + new Vector2( 4 * S, size.Y / 2 ), 2.5f * S, ImGui.GetColorU32( Modern.Blue ) );
        var text = Fit( field.Name + ( field.Note.Unknown ? " ?" : "" ), size.X - 12 * S );
        draw.AddText( at + new Vector2( 12 * S, ( size.Y - ImGui.GetFontSize() ) / 2 ), ImGui.GetColorU32( field.Note.Unknown ? Modern.Grey : new Vector4( 0.82f, 0.83f, 0.85f, 1 ) ), text );
    }

    private static string Fit( string text, float width ) {
        if( ImGui.CalcTextSize( text ).X <= width ) return text;
        while( text.Length > 1 && ImGui.CalcTextSize( text + "…" ).X > width ) text = text[..^1];
        return text + "…";
    }

    private void Menu( Field field ) {
        var curves = CurvesOf( field ).Where( Keyed ).ToList();
        if( field.Kind is Kind.Curve or Kind.Colour ) {
            if( Gui.MenuItem( "在时间轴里看关键帧¦See the keys in the timeline", "", false, curves.Count > 0 ) ) ToTimeline( field );
            if( curves.Count > 0 && Gui.BeginMenu( "循环和随机方式¦Looping and random type" ) ) {
                CommandManager.Push( selection.File.Command );
                try {
                    Stopwatches.Options( field.Items[0] is AvfxCurveColor && field.Items.Length > 1 ? ( AvfxCurveBase )field.Items[1] : ( AvfxCurveBase )field.Items[0] );
                    if( field.Items[0] is AvfxCurve3Axis three ) { ImGui.SeparatorText( Gui.T( "轴联动¦Joined axes" ) ); three.AxisConnectType.Draw(); three.AxisConnectRandomType.Draw(); }
                    if( field.Items[0] is AvfxCurve2Axis two ) { ImGui.SeparatorText( Gui.T( "轴联动¦Joined axes" ) ); two.AxisConnectType.Draw(); two.AxisConnectRandomType.Draw(); }
                }
                finally { CommandManager.Pop(); }
                ImGui.EndMenu();
            }
            if( Gui.MenuItem( "删除曲线，回到默认¦Remove the curve", "", false, curves.Count > 0 ) ) Reset( field );
        }
        else {
            if( Gui.MenuItem( "恢复通常的默认值¦Back to its usual value", "", false, field.Kind is Kind.Numbers or Kind.Choice or Kind.Switch && field.Same.Any( Changed ) ) ) Reset( field );
            if( Gui.MenuItem( "从文件里去掉这一项¦Take it out of the file", "", false, field.Kind is Kind.Numbers or Kind.Choice or Kind.Switch && field.Path != "PrVT" && field.Items.All( i => i.IsAssigned() ) ) )
                Edit( () => { foreach( var item in field.Same.SelectMany( f => f.Items ) ) if( item.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( item, false ) ); } );
        }
        ImGui.Separator();
        if( Gui.MenuItem( "复制字段名¦Copy the field's name" ) ) ImGui.SetClipboardText( $"{field.English} ({field.Path})" );
    }

    private void Reset( Field field ) => Edit( () => {
        foreach( var same in field.Same ) {
            if( field.Kind is Kind.Curve or Kind.Colour ) {
                foreach( var curve in CurvesOf( same ) ) if( curve.IsAssigned() ) {
                    // The page's own curves stay in the file without keys being lost to it: one key that changes nothing
                    if( RestKnown( field ) && !curve.IsColor ) Keys( curve, [(KeyType.Linear, 0, new Vector3( 1, 1, IsRandom( same, curve ) ? 0 : RestOf( field, curve ) ))] );
                    else if( curve.IsColor ) Keys( curve, [(KeyType.Linear, 0, Vector3.One)] );
                    else CommandManager.Add( new AvfxAssignCommand( curve, false ) );
                }
            }
            else for( var i = 0; i < same.Items.Length; i++ ) Set( same.Items[i], Usual( same, i ) );
        }
    } );

    private static bool IsRandom( Field field, AvfxCurveData curve ) => ReferenceEquals( curve, field.Random ) || RandomAxes( field.Items[0] ).Contains( curve );

    private static void Set( AvfxBase item, double value ) {
        var type = item.HeldType;
        object next = type.IsEnum ? Enum.ToObject( type, ( int )value ) : type == typeof( bool? ) ? value != 0 : type == typeof( int ) ? ( int )Math.Round( value ) : ( float )value;
        if( !Equals( item.Held, next ) || !item.IsAssigned() ) item.Hold( next );
    }

    private static bool Mixed( Field field, int part ) => field.Same.Count > 1 && field.Same.Any( f => part < f.Items.Length && !Equals( f.Items[part].Held, field.Items[part].Held ) );

    private static void MixedTip() { if( ImGui.IsItemHovered() && !ImGui.IsItemActive() ) Gui.SetTooltip( "选中的粒子在这里的值不同，改了就会统一¦The selected particles differ here; a change makes them the same" ); }

    private static string Many => Gui.T( "多个值¦Mixed" );

    // ===== Plain values =====

    private void Numbers( Field field, float width ) {
        var unit = Gui.T( field.Note.Unit );
        var room = unit.Length > 0 ? ImGui.CalcTextSize( unit ).X + 6 * S : 0;
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        var count = field.Items.Length;
        var each = ( width - room - gap * ( count - 1 ) ) / count;
        if( count == 1 ) each = MathF.Min( each, 180 * S );
        for( var i = 0; i < count; i++ ) {
            if( i > 0 ) ImGui.SameLine( 0, gap );
            var item = field.Items[i];
            var mixed = Mixed( field, i );
            var part = i;
            ImGui.PushID( i );
            ImGui.SetNextItemWidth( each );
            var absent = !item.IsAssigned(); // before a change writes it
            if( absent ) ImGui.PushStyleVar( ImGuiStyleVar.Alpha, 0.55f );
            if( item.Held is int whole ) {
                if( ImGui.DragInt( "##v", ref whole, 0.15f, 0, 0, mixed ? Many : "%d" ) ) Edit( () => { foreach( var f in field.Same ) Set( f.Items[part], whole ); } );
            }
            else {
                var value = ( float )item.Held;
                if( Scrub.Float( "##v", ref value, mixed ? Many : "%.3f" ) ) Edit( () => { foreach( var f in field.Same ) { Set( f.Items[part], value ); foreach( var other in f.Together ) Set( other, value ); } } );
            }
            if( absent ) ImGui.PopStyleVar();
            if( mixed ) MixedTip();
            else if( absent && ImGui.IsItemHovered() ) Gui.SetTooltip( "文件里没有写这一项，改了就会写入¦Not in the file; changing it writes it" );
            ImGui.PopID();
        }
        if( unit.Length > 0 ) {
            ImGui.SameLine( 0, 6 * S );
            ImGui.AlignTextToFramePadding();
            Gui.TextDisabled( unit );
            if( field.Items[0].Held is int or float && field.Note.Unit.StartsWith( "帧" ) && ImGui.IsItemHovered() ) ImGui.SetTooltip( $"{Number( field.Items[0].Held ) / 30:0.00} {Gui.T( "秒¦s" )}" );
        }
    }

    private void Choice( Field field, float width ) {
        var item = field.Items[0];
        var type = item.HeldType;
        var mixed = Mixed( field, 0 );
        string Name( object value ) => Enum.IsDefined( type, value ) ? Gui.Choice( value ) ?? value.ToString().Replace( '_', ' ' ) : $"{Gui.T( "未知¦Unknown" )} {Convert.ToInt32( value )}";
        ImGui.SetNextItemWidth( MathF.Min( width, 260 * S ) );
        var absent = !item.IsAssigned();
        if( absent ) ImGui.PushStyleVar( ImGuiStyleVar.Alpha, 0.55f );
        if( ImGui.BeginCombo( "##v", mixed ? Many : Name( item.Held ) ) ) {
            foreach( var value in Enum.GetValues( type ) ) {
                var chosen = !mixed && Equals( value, item.Held );
                if( ImGui.Selectable( $"{Name( value )}##{Convert.ToInt32( value )}", chosen ) && !chosen ) Edit( () => { foreach( var f in field.Same ) if( !Equals( f.Items[0].Held, value ) || !f.Items[0].IsAssigned() ) f.Items[0].Hold( value ); } );
                if( chosen ) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        if( absent ) ImGui.PopStyleVar();
        if( mixed ) MixedTip();
    }

    private void Switch( Field field ) {
        var on = field.Items[0].Held is true;
        var mixed = Mixed( field, 0 );
        if( mixed ) ImGui.PushItemFlag( ( ImGuiItemFlags )( 1 << 12 ), true ); // shown as neither on nor off
        if( ImGui.Checkbox( "##v", ref on ) ) Edit( () => {
            foreach( var f in field.Same ) {
                f.Items[0].Hold( on );
                // The switch and the settings it needs go together
                if( field.Path == "bSCt" && on ) foreach( var p in Particles ) if( !p.Simple.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( p.Simple, true ) );
            }
        } );
        if( mixed ) { ImGui.PopItemFlag(); MixedTip(); }
    }

    private void Block( Field field ) {
        var on = field.Items[0].IsAssigned();
        if( ImGui.Checkbox( "##v", ref on ) ) Edit( () => { foreach( var f in field.Same ) if( f.Items[0].IsAssigned() != on ) CommandManager.Add( new AvfxAssignCommand( f.Items[0], on ) ); } );
    }

    /// <summary>The few settings without a control of their own here keep the original one.</summary>
    private void Other( Field field, float width ) {
        if( field.Same.Count > 1 ) { ImGui.AlignTextToFramePadding(); Gui.TextDisabled( "这一项请单独选中一个粒子修改¦Choose one particle to change this" ); return; }
        ImGui.BeginGroup();
        ImGui.PushItemWidth( width * 0.6f );
        using( Pages.Mute( field.Items[0].DisplayName ) ) Upstream( ( ( VfxEditor.Ui.Interfaces.IUiItem )field.Items[0] ).Draw );
        ImGui.PopItemWidth();
        ImGui.EndGroup();
    }

    /// <summary>Another part of the effect to choose, and a button that goes there.</summary>
    private void LinkTo( Field field, float width ) {
        var now = field.Link.Choice;
        var mixed = field.Same.Any( f => f.Link.Choice != now );
        ImGui.SetNextItemWidth( MathF.Min( width, 260 * S ) );
        if( ImGui.BeginCombo( "##v", mixed ? Many : now == null ? Gui.T( "无¦None" ) : EffectSelection.NameOf( now ), ImGuiComboFlags.HeightLarge ) ) {
            void Pick( AvfxNode next ) => Edit( () => { foreach( var f in field.Same ) { Assign( f.Items[0] ); f.Link.Choose( next ); } } );
            if( ImGui.Selectable( Gui.T( "无¦None" ), now == null && !mixed ) && ( now != null || mixed ) ) Pick( null );
            foreach( var node in field.Link.Choices.ToList() ) {
                // One that leads back here would make itself without end
                var circle = field.Same.Any( f => f.Link.Node.IsChildOf( node ) );
                ImGui.BeginDisabled( circle );
                if( ImGui.Selectable( $"{EffectSelection.NameOf( node )}##{node.GetIdx()}", node == now && !mixed ) && ( node != now || mixed ) && !circle ) Pick( node );
                ImGui.EndDisabled();
            }
            ImGui.EndCombo();
        }
        if( mixed ) MixedTip();
        if( now == null || mixed ) return;
        ImGui.SameLine( 0, 4 * S );
        if( Modern.Icon( FontAwesomeIcon.Share, "转到它¦Go to it", "go", Modern.Blue ) ) Jump( now );
    }

    /// <summary>The clip a timeline entry plays; none leaves it out of the file.</summary>
    private void Clip( Field field, float width ) {
        var item = ( AvfxInt )field.Items[0];
        var clips = ( ( AvfxTimeline )Parts[0] ).Clips;
        string Name( int index ) => index >= 0 && index < clips.Count ? $"{Gui.T( "片段¦Clip" )} {index} · {ClipName( clips[index] )}" : $"{Gui.T( "片段¦Clip" )} {index}";
        ImGui.SetNextItemWidth( MathF.Min( width, 260 * S ) );
        if( !ImGui.BeginCombo( "##v", item.IsAssigned() && item.Value >= 0 ? Name( item.Value ) : Gui.T( "无¦None" ) ) ) return;
        if( ImGui.Selectable( Gui.T( "无¦None" ), !item.IsAssigned() ) && item.IsAssigned() ) Edit( () => CommandManager.Add( new AvfxAssignCommand( item, false ) ) );
        for( var i = 0; i < clips.Count; i++ ) if( ImGui.Selectable( Name( i ), item.IsAssigned() && item.Value == i ) ) { var to = i; Edit( () => Set( item, to ) ); }
        ImGui.EndCombo();
    }

    private static string ClipName( AvfxTimelineClip clip ) => Gui.Choice( clip.Type.Value ) ?? $"{clip.Type.Value}";

    /// <summary>A number whose meanings are known: the number, and the names to choose from.</summary>
    private void Named( Field field, float width ) {
        var value = ( int )field.Items[0].Held;
        var mixed = Mixed( field, 0 );
        void Change( int to ) => Edit( () => { foreach( var f in field.Same ) Set( f.Items[0], to ); } );
        ImGui.SetNextItemWidth( 56 * S );
        if( ImGui.DragInt( "##v", ref value, 0.1f, 0, 0, mixed ? Many : "%d" ) ) Change( value );
        ImGui.SameLine( 0, 4 * S );
        ImGui.SetNextItemWidth( MathF.Min( width - 60 * S, 260 * S ) );
        if( !ImGui.BeginCombo( "##names", AvfxBinderProperties.BinderIds.TryGetValue( value, out var name ) ? UiText.Text( name ) : Gui.T( "没有记录的编号¦Not a known number" ), ImGuiComboFlags.HeightLarge ) ) return;
        foreach( var (id, text) in AvfxBinderProperties.BinderIds ) if( ImGui.Selectable( $"{id}   {UiText.Text( text )}##{id}", id == value && !mixed ) ) Change( id );
        ImGui.EndCombo();
    }

    private void Rgb( Field field, float width ) {
        float Part( int i ) => ( float )field.Items[i].Held;
        var colour = new Vector3( Part( 0 ), Part( 1 ), Part( 2 ) );
        ImGui.SetNextItemWidth( width );
        if( ImGui.ColorEdit3( "##v", ref colour, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr ) ) Edit( () => { foreach( var f in field.Same ) for( var i = 0; i < 3; i++ ) Set( f.Items[i], colour[i] ); } );
    }

    // ===== Lists: what an emitter makes, what a timeline plays, what a scheduler starts =====

    private readonly Dictionary<object, List<Field>> EntryFields = new( ReferenceEqualityComparer.Instance );

    /// <summary>The lists of what is selected, a card for each entry. False when there is nothing to show.</summary>
    private bool DrawEntries( string[] words ) {
        if( Parts.Count > 1 ) {
            if( Parts[0] is AvfxEmitter or AvfxTimeline or AvfxScheduler && words.Length == 0 ) Modern.Hint( "只选一个时，才显示它放出或播放的内容¦Select only one to see what it makes or plays" );
            return false;
        }
        static string To( AvfxNode node, string none ) => node == null ? Gui.T( none ) : EffectSelection.NameOf( node );
        switch( Parts[0] ) {
            case AvfxEmitter e: {
                string About( AvfxEmitterItem i ) => $"× {i.CreateCount.Value}" + ( i.CreateProbability.Value == 100 ? "" : $"  {i.CreateProbability.Value}%" ) + ( i.Enabled.Value == true ? "" : Gui.T( "  未启用¦  off" ) );
                return Entries( "放出的粒子¦Particles it makes", FontAwesomeIcon.Splotch, e.Particles, words, i => To( i.ParticleSelect.Selected, "没有选粒子¦No particle chosen" ), About, i => i.ParticleSelect.Selected,
                        () => CommandManager.Add( new AvfxItemSplitViewAddCommand<AvfxEmitterItem>( e.ParticleSplit, e.Particles ) ), i => CommandManager.Add( new AvfxItemSplitViewRemoveCommand<AvfxEmitterItem>( e.ParticleSplit, e.Particles, i ) ) )
                    | Entries( "放出的发射器¦Emitters it makes", FontAwesomeIcon.Bullseye, e.Emitters, words, i => To( i.EmitterSelect.Selected, "没有选发射器¦No emitter chosen" ), About, i => i.EmitterSelect.Selected,
                        () => CommandManager.Add( new AvfxItemSplitViewAddCommand<AvfxEmitterItem>( e.EmitterSplit, e.Emitters ) ), i => CommandManager.Add( new AvfxItemSplitViewRemoveCommand<AvfxEmitterItem>( e.EmitterSplit, e.Emitters, i ) ) );
            }
            case AvfxTimeline t: {
                string Title( AvfxTimelineItem i ) => i.EmitterSelect.Selected is { } emitter ? EffectSelection.NameOf( emitter ) : i.EffectorSelect.Selected is { } effector ? EffectSelection.NameOf( effector )
                    : i.ClipIdx.IsAssigned() && i.ClipIdx.Value >= 0 && i.ClipIdx.Value < t.Clips.Count ? $"{Gui.T( "片段¦Clip" )} · {ClipName( t.Clips[i.ClipIdx.Value] )}" : Gui.T( "没有选内容¦Nothing chosen" );
                return Entries( "播放的内容¦What it plays", FontAwesomeIcon.Stream, t.Items, words, Title, i => $"{i.StartTime.Value} – {( i.EndTime.Value < 0 ? "∞" : i.EndTime.Value )}" + ( i.Enabled.Value == true ? "" : Gui.T( "  未启用¦  off" ) ),
                        i => ( AvfxNode )i.EmitterSelect.Selected ?? i.EffectorSelect.Selected, t.ItemSplit.OnNew, t.ItemSplit.OnDelete )
                    | Entries( "片段¦Clips", FontAwesomeIcon.Film, t.Clips, words, i => $"{Gui.T( "片段¦Clip" )} {t.Clips.IndexOf( i )} · {ClipName( i )}", _ => "", _ => null,
                        () => CommandManager.Add( new AvfxItemSplitViewAddCommand<AvfxTimelineClip>( t.ClipSplit, t.Clips ) ), i => CommandManager.Add( new AvfxItemSplitViewRemoveCommand<AvfxTimelineClip>( t.ClipSplit, t.Clips, i ) ) );
            }
            case AvfxScheduler s: {
                static void Changed( AvfxSchedulerItem i, bool there ) { if( there ) i.TimelineSelect.Enable(); else i.TimelineSelect.Disable(); }
                string About( AvfxSchedulerItem i ) => i.TimelineSelect.Selected == null ? "" : Gui.T( $"第 {i.StartTime.Value} 帧起¦from frame {i.StartTime.Value}" ) + ( i.Enabled.Value == true ? "" : Gui.T( "  未启用¦  off" ) );
                return Entries( "自动开始的时间轴¦Timelines it starts", FontAwesomeIcon.Play, s.Items, words, i => To( i.TimelineSelect.Selected, "没有选时间轴¦No timeline chosen" ), About, i => i.TimelineSelect.Selected,
                        () => CommandManager.Add( new ListAddCommand<AvfxSchedulerItem>( s.Items, new( s, "Item", true ), Changed ) ), i => CommandManager.Add( new ListRemoveCommand<AvfxSchedulerItem>( s.Items, i, Changed ) ) )
                    | Entries( "触发时开始的时间轴¦Timelines started by a trigger", FontAwesomeIcon.Bolt, s.Triggers, words, i => $"{Gui.T( "触发¦Trigger" )} {s.Triggers.IndexOf( i )} · {To( i.TimelineSelect.Selected, "无¦none" )}", About, i => i.TimelineSelect.Selected, null, null );
            }
            default: return false;
        }
    }

    private bool Entries<T>( string name, FontAwesomeIcon icon, List<T> entries, string[] words, Func<T, string> title, Func<T, string> about, Func<T, AvfxNode> target, Action add, Action<T> remove ) where T : class {
        List<Field> FieldsOf( T entry ) => entry is AvfxTimelineClip ? [] : EntryFields.TryGetValue( entry, out var known ) ? known : EntryFields[entry] = OfEntry( Node( 0 ), entry, name );
        var searching = words.Length > 0;
        List<Field> Shown( T entry ) => [.. FieldsOf( entry ).Where( f => searching ? words.All( f.Search.Contains ) : Filter == Show.All || ( Filter == Show.Changed ? Changed( f ) : f.Common || f.Kind == Kind.Clip ) )];
        var list = entries.Where( e => !searching || Shown( e ).Count > 0 || words.All( title( e ).ToLowerInvariant().Contains ) ).ToList();
        if( searching && list.Count == 0 ) return false;
        ImGui.PushID( name );
        ImGui.SetNextItemOpen( searching || remove != null, searching ? ImGuiCond.Always : ImGuiCond.Once );
        var end = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
        var open = ImGui.CollapsingHeader( $"{icon.ToIconString()}  {Gui.T( name )}   {entries.Count}###list", ImGuiTreeNodeFlags.AllowOverlap );
        ImGui.PopStyleColor();
        if( add != null ) {
            ImGui.SameLine();
            ImGui.SetCursorPosX( end - IconWidth - 2 * S );
            if( Modern.Icon( FontAwesomeIcon.Plus, "添加一项¦Add one", "add", Modern.Blue ) ) Edit( add );
        }
        if( open ) {
            ImGui.Dummy( new Vector2( 0, 1 * S ) );
            for( var i = 0; i < list.Count; i++ ) if( Entry( list[i], entries.Count ) ) break;
            if( list.Count == 0 ) Gui.TextDisabled( "还没有，点右边的加号添加¦Nothing yet; add one with the plus on the right" );
            ImGui.Dummy( new Vector2( 0, 6 * S ) );
        }
        ImGui.PopID();
        return true;

        bool Entry( T entry, int count ) {
            ImGui.PushID( entries.IndexOf( entry ) );
            var goes = target( entry );
            ImGui.Indent( 8 * S );
            ImGui.PushStyleColor( ImGuiCol.Header, new Vector4( 0.145f, 0.145f, 0.145f, 1 ) );
            ImGui.SetNextItemOpen( searching || count == 1 && remove != null, searching ? ImGuiCond.Always : ImGuiCond.Once );
            var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            var words = about( entry );
            var buttons = IconWidth * ( ( goes != null ? 1 : 0 ) + ( remove != null ? 1 : 0 ) );
            var room = right - ImGui.GetCursorPosX() - buttons - ImGui.CalcTextSize( words ).X - 44 * S;
            var shown = ImGui.CollapsingHeader( $"{Fit( title( entry ), room )}###entry", ImGuiTreeNodeFlags.AllowOverlap );
            ImGui.PopStyleColor();
            ImGui.SameLine();
            ImGui.SetCursorPosX( right - buttons - ImGui.CalcTextSize( words ).X - 8 * S );
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled( words.Replace( "%", "%%" ) );
            if( goes != null ) {
                ImGui.SameLine();
                ImGui.SetCursorPosX( right - buttons );
                if( Modern.Icon( FontAwesomeIcon.Share, $"转到 {EffectSelection.NameOf( goes )}¦Go to {EffectSelection.NameOf( goes )}", "go", Modern.Blue ) ) Jump( goes );
            }
            var gone = false;
            if( remove != null ) {
                ImGui.SameLine();
                ImGui.SetCursorPosX( right - IconWidth );
                gone = Modern.Icon( FontAwesomeIcon.TrashAlt, "删除这一项¦Removes this entry", "remove", Modern.Grey );
            }
            if( shown && !gone ) {
                var label = LabelWidth;
                if( entry is AvfxTimelineClip clip ) Upstream( clip.DrawSettings );
                else foreach( var field in Shown( entry ) ) DrawField( field );
                LabelWidth = label;
                ImGui.Dummy( new Vector2( 0, 4 * S ) );
            }
            ImGui.Unindent( 8 * S );
            ImGui.PopID();
            if( gone ) Edit( () => remove( entry ) );
            return gone;
        }
    }

    private void SimpleColour( Field field, float width ) {
        static (Parsing.ParsedIntColor Colour, Parsing.ParsedInt Frame) Of( Field f ) => ( ( AvfxSimpleColors )f.Items[0], ( AvfxSimpleFrames )f.Items[1] ) is var (c, t) ? f.Index switch {
            0 => (c.Color1, t.Frame1), 1 => (c.Color2, t.Frame2), 2 => (c.Color3, t.Frame3), _ => (c.Color4, t.Frame4) } : default;
        void Change( Action<(Parsing.ParsedIntColor Colour, Parsing.ParsedInt Frame)> change ) => Edit( () => {
            foreach( var f in field.Same ) {
                foreach( var item in f.Items ) if( !item.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( item, true ) );
                change( Of( f ) );
            }
        } );
        var (colour, frame) = Of( field );
        var value = colour.Value;
        ImGui.SetNextItemWidth( width * 0.62f );
        if( ImGui.ColorEdit4( "##c", ref value, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.DisplayHex ) ) Change( x => x.Colour.Update( value ) );
        ImGui.SameLine();
        var at = frame.Value;
        ImGui.SetNextItemWidth( 70 * S );
        if( ImGui.DragInt( "##t", ref at, 0.2f, 0, short.MaxValue, Gui.Chinese ? "%d 帧" : "frame %d" ) ) Change( x => x.Frame.Update( at ) );
    }

    // ===== Curves =====

    /// <summary>The curves of a setting: its values, then how much they differ from particle to particle.</summary>
    private static AvfxCurveData[] CurvesOf( Field field ) => field.Kind == Kind.Colour ? [( ( AvfxCurveColor )field.Items[0] ).RGB]
        : [.. ValuesOf( field ), .. RandomsOf( field )];
    private static AvfxCurveData[] ValuesOf( Field field ) => field.Items.Length > 1 ? [( AvfxCurveData )field.Items[1]] : Axes( field.Items[0] );
    private static AvfxCurveData[] RandomsOf( Field field ) => field.Random is AvfxCurveData random ? [random] : RandomAxes( field.Items[0] );

    /// <summary>A curve's value now: at the frame shown when it moves, else its only one.</summary>
    private static float Now( AvfxNode node, AvfxCurveData curve, float rest ) => !Keyed( curve ) ? rest : curve.Keys.Count == 1 || Playback.LocalFrame( node ) is not { } frame ? curve.Keys[0].Data.Value.Z : CurveEval.Eval( curve, frame, rest );

    private void Curve( Field field, float width ) {
        var values = ValuesOf( field );
        if( !RestKnown( field ) && !values.Any( Keyed ) ) {
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + ImGui.GetStyle().FramePadding.Y );
            if( Gui.SmallButton( "＋ 添加¦+ Add" ) ) AddFirst( field );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "现在没有设置，点一下加上再调¦Not set; click to add it, then change it" );
            return;
        }
        var random = field.Random as AvfxCurveData;
        var single = values.Length == 1;
        var link = !single && ( field.English == "Scale" || Enumerable.Range( 0, values.Length ).Any( i => DriverOf( field.Items[0], i ) != i ) );
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        if( link ) {
            LinkButton( field );
            ImGui.SameLine( 0, gap );
            width -= ImGui.GetItemRectSize().X + gap;
        }
        if( single ) {
            var half = MathF.Min( ( width - ImGui.CalcTextSize( "±" ).X - gap * 2 ) / 2, 130 * S );
            Value( field, 0, half, false );
            if( random == null ) return;
            ImGui.SameLine( 0, gap );
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled( "±" );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "随机：每个粒子在这个范围内不同¦Random: how much particles differ" );
            ImGui.SameLine( 0, gap );
            Value( field, 0, half, true );
            return;
        }
        var each = ( width - gap * ( values.Length - 1 ) ) / values.Length;
        for( var i = 0; i < values.Length; i++ ) { if( i > 0 ) ImGui.SameLine( 0, gap ); Value( field, i, each, false ); }
    }

    private void AddFirst( Field field ) => Edit( () => {
        foreach( var f in field.Same ) {
            Assign( f.Items[0] );
            foreach( var curve in ValuesOf( f ) ) if( !Keyed( curve ) ) Keys( curve, [(KeyType.Linear, 0, new Vector3( 1, 1, RestOf( f, curve ) ))] );
        }
    } );

    private void RandomRow( Field field ) {
        var randoms = RandomAxes( field.Items[0] );
        if( field.Items.Length > 1 || randoms.Length == 0 || Filter != Show.All && !randoms.Any( r => Keyed( r ) && r.Keys.Any( k => k.Data.Value.Z != 0 ) ) ) return;
        ImGui.AlignTextToFramePadding();
        ImGui.SetCursorPosX( ImGui.GetCursorPosX() + 24 * S );
        Gui.TextDisabled( "± 随机¦± Random" );
        ImGui.SameLine( LabelWidth );
        var gap = ImGui.GetStyle().ItemInnerSpacing.X;
        var each = ( ImGui.GetContentRegionAvail().X - IconWidth - gap * randoms.Length ) / randoms.Length;
        for( var i = 0; i < randoms.Length; i++ ) { if( i > 0 ) ImGui.SameLine( 0, gap ); Value( field, i, each, true ); }
    }

    /// <summary>One number of a curve. Changing it moves the whole curve, or with auto key on sets a key at the frame shown.</summary>
    private void Value( Field field, int axis, float width, bool random ) {
        AvfxCurveData Of( Field f ) => ( random ? RandomsOf( f ) : ValuesOf( f ) )[random ? axis : DriverOf( f.Items[0], axis )];
        var curve = Of( field );
        var rest = random ? 0 : RestOf( field, curve );
        var turn = curve.Type == CurveType.Angle ? 180 / MathF.PI : 1;
        var now = Now( Node( 0 ), curve, rest );
        var mixed = false;
        for( var i = 1; i < field.Same.Count && !mixed; i++ ) mixed = MathF.Abs( Now( Node( i ), Of( field.Same[i] ), rest ) - now ) > 1e-5f;
        var shown = now * turn;
        var driven = !random && DriverOf( field.Items[0], axis ) != axis;
        ImGui.PushID( random ? axis + 10 : axis );
        ImGui.SetNextItemWidth( width );
        var dim = driven || !Keyed( curve );
        if( dim ) ImGui.PushStyleVar( ImGuiStyleVar.Alpha, 0.6f );
        var at = ImGui.GetCursorScreenPos();
        if( Scrub.Float( "##v", ref shown, mixed ? Many : turn != 1 ? "%.1f°" : "%.3f" ) && shown / turn - now is var by && by != 0 )
            Edit( () => new EffectBatch( selection.File, [] ).AddToCurves( field.Same.Select( ( f, i ) => (Node( i ), f.Items[0] is AvfxCurveData ? ( AvfxBase )Of( f ) : f.Items[0], Of( f ), rest) ).ToList(), by ), batch: true );
        if( dim ) ImGui.PopStyleVar();
        if( ( random ? RandomsOf( field ) : ValuesOf( field ) ).Length > 1 ) ImGui.GetWindowDrawList().AddRectFilled( at + new Vector2( 0, 3 * S ), at + new Vector2( 2.5f * S, ImGui.GetFrameHeight() - 3 * S ), AxisColours[axis], 1 );
        if( ImGui.IsItemHovered() && !ImGui.IsItemActive() ) {
            if( mixed ) Gui.SetTooltip( "选中的粒子在这里的值不同，拖动会一起增减¦The selected particles differ here; dragging moves them all by the same amount" );
            else if( curve.Keys.Count > 1 && curve.IsAssigned() ) Gui.SetTooltip( Playback.AutoKey ? "自动关键帧已打开：改的是当前帧¦Auto key is on: this changes the frame shown" : $"当前帧的值。有 {curve.Keys.Count} 个关键帧，改它会整体移动曲线¦The value at the frame shown. It has {curve.Keys.Count} keys; a change moves the whole curve" );
        }
        ImGui.PopID();
    }

    private void LinkButton( Field field ) {
        var joined = Enumerable.Range( 0, ValuesOf( field ).Length ).Any( i => DriverOf( field.Items[0], i ) != i );
        if( !Modern.Icon( joined ? FontAwesomeIcon.Link : FontAwesomeIcon.Unlink, joined ? "各轴一起变，点一下分开¦The axes change together; click to part them" : "各轴分开，点一下让它们一起变（都用 X 的值）¦The axes are apart; click to join them (all take X's value)", "link", joined ? Modern.Blue : Modern.Grey ) ) return;
        Edit( () => {
            foreach( var f in field.Same ) {
                Assign( f.Items[0] );
                var axes = ValuesOf( f );
                var connect = ConnectOf( f.Items[0] );
                if( joined ) for( var i = 0; i < axes.Length; i++ ) if( DriverOf( f.Items[0], i ) is var driver && driver != i && Keyed( axes[driver] ) ) Keys( axes[i], KeysOf( axes[driver] ) ); // each keeps the value it had
                connect.Hold( Enum.Parse( connect.HeldType, joined ? "None" : axes.Length == 3 ? "X_YZ" : "X_Y" ) );
            }
        } );
    }

    private void KeyButton( Field field ) {
        var count = CurvesOf( field ).Where( Keyed ).Select( c => c.Keys.Count ).DefaultIfEmpty( 0 ).Max();
        var moving = count > 1;
        var tip = moving ? $"{count} 个关键帧。点一下在当前帧再加一个，右键名称可在时间轴里看¦{count} keys. Click to add one at the frame shown; right-click the name to see them in the timeline"
            : "现在固定不变。点一下在当前帧加关键帧，让它动起来¦It stays the same. Click to add a key at the frame shown and make it move";
        if( !Modern.Icon( FontAwesomeIcon.Stopwatch, tip, "key", moving ? Modern.Amber : Modern.Grey ) ) return;
        if( Playback.LocalFrame( Node( 0 ) ) is not { } frame ) { selection.Say( "把时间移到粒子出现的时候再加关键帧¦Move the time to when the particle is there first" ); return; }
        var added = false;
        Edit( () => added = new EffectBatch( selection.File, [] ).AddKeys( field.Same.SelectMany( f => ( f.Kind == Kind.Colour ? CurvesOf( f ) : ValuesOf( f ) ).Where( Keyed ).Select( c => (Node( 0 ), f.Items[0] is AvfxCurveData ? c : f.Items[0], c, RestOf( f, c )) ) ).ToList(), frame ), batch: true );
        selection.Say( $"“{field.Name}”在第 {frame} 帧有关键帧了，在时间轴里可以拖动¦{field.English} has a key at frame {frame}; drag it in the timeline" );
        ToTimeline( field );
    }

    private void ToTimeline( Field field ) {
        Playback.ShowTimeline( true );
        Playback.FollowInTimeline( Node( 0 ), field.Items[0] );
    }

    private static void Assign( AvfxBase item ) { if( !item.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( item, true ) ); }

    private static List<(KeyType Type, int Time, Vector3 Data)> KeysOf( AvfxCurveData curve ) => [.. curve.Keys.Select( k => (k.Type.Value, ( int )k.Time.Value, k.Data.Value) )];

    private static void Keys( AvfxCurveData curve, IEnumerable<(KeyType Type, int Time, Vector3 Data)> keys ) {
        if( !curve.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( curve, true, recurse: true ) );
        CommandManager.Add( new ListSetCommand<AvfxCurveKey>( curve.Keys, [.. keys.Select( k => new AvfxCurveKey( curve, k.Type, k.Time, k.Data.X, k.Data.Y, k.Data.Z ) )], curve.Cleanup ) );
    }

    // ===== Colour =====

    private void Colour( Field field, float width ) {
        var colour = ( AvfxCurveColor )field.Items[0];
        var keys = Keyed( colour.RGB ) ? KeysOf( colour.RGB ) : [(KeyType.Linear, 0, Vector3.One)];
        void Change( int index, Vector3 next ) => Edit( () => {
            foreach( var f in field.Same ) {
                var c = ( AvfxCurveColor )f.Items[0];
                Assign( c );
                var there = Keyed( c.RGB ) ? KeysOf( c.RGB ) : [(KeyType.Linear, 0, Vector3.One)];
                if( index >= there.Count ) continue;
                there[index] = there[index] with { Data = next };
                Keys( c.RGB, there );
            }
        } );
        var flags = ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr;
        if( keys.Count == 1 ) {
            var one = keys[0].Item3;
            ImGui.SetNextItemWidth( width );
            if( ImGui.ColorEdit3( "##one", ref one, flags ) ) Change( 0, one );
            if( field.Same.Any( f => ( ( AvfxCurveColor )f.Items[0] ).RGB is var rgb && ( Keyed( rgb ) ? rgb.Keys[0].Data.Value : Vector3.One ) != keys[0].Item3 ) ) MixedTip();
            return;
        }
        // The colours over its life, and a box for each key
        var at = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        ImGui.Dummy( new Vector2( width, height ) );
        var draw = ImGui.GetWindowDrawList();
        float first = keys[0].Item2, last = MathF.Max( first + 1, keys[^1].Item2 );
        const int Steps = 48;
        uint Paint( float t ) => ImGui.GetColorU32( new Vector4( Vector3.Clamp( CurveEval.EvalColor( colour.RGB, t, Vector3.One ), Vector3.Zero, Vector3.One ), 1 ) );
        for( var i = 0; i < Steps; i++ ) {
            uint a = Paint( first + ( last - first ) * i / Steps ), b = Paint( first + ( last - first ) * ( i + 1 ) / Steps );
            draw.AddRectFilledMultiColor( at + new Vector2( width * i / Steps, 0 ), at + new Vector2( width * ( i + 1 ) / Steps, height ), a, b, b, a );
        }
        draw.AddRect( at, at + new Vector2( width, height ), 0xFF3B3B3B );
        var box = ImGui.GetFrameHeight() * 0.9f;
        for( var i = 0; i < keys.Count; i++ ) {
            if( i > 0 ) Modern.Flow( box );
            if( i == 0 || ImGui.GetCursorPosX() < LabelWidth ) ImGui.SetCursorPosX( LabelWidth );
            var one = keys[i].Item3;
            ImGui.PushID( i );
            ImGui.SetNextItemWidth( box );
            if( ImGui.ColorEdit3( "##key", ref one, flags | ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoLabel ) ) Change( i, one );
            if( ImGui.IsItemHovered() ) ImGui.SetTooltip( $"{Gui.T( "第¦Frame" )} {keys[i].Item2} {Gui.T( "帧¦" )}\n{one.X:0.00}, {one.Y:0.00}, {one.Z:0.00}" );
            ImGui.PopID();
        }
    }

    // ===== Textures and models =====

    /// <summary>A picture fitted in a square. False while there is none.</summary>
    private static void Thumb( AvfxTexture texture, float side ) {
        var at = ImGui.GetCursorScreenPos();
        ImGui.Dummy( new Vector2( side ) );
        ThumbAt( texture, at, side );
    }

    private static void ThumbAt( AvfxTexture texture, Vector2 at, float side ) {
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( at, at + new Vector2( side ), 0xFF1A1A1A, 4 * S );
        var picture = texture?.GetTexture()?.Picture;
        if( picture?.Wrap is { } wrap && picture.Width > 0 && picture.Height > 0 ) {
            var size = new Vector2( picture.Width, picture.Height ) * ( side / Math.Max( picture.Width, picture.Height ) );
            var from = at + ( new Vector2( side ) - size ) / 2;
            draw.AddImage( new ImTextureRef( null, new ImTextureID( ( nint )wrap.Handle.Handle ) ), from, from + size );
        }
        else {
            var icon = ( texture == null ? FontAwesomeIcon.Plus : FontAwesomeIcon.Question ).ToIconString();
            draw.AddText( at + ( new Vector2( side ) - ImGui.CalcTextSize( icon ) ) / 2, 0xFF808080, icon );
        }
        draw.AddRect( at, at + new Vector2( side ), 0xFF484848, 4 * S );
    }

    private static string FileName( AvfxTexture texture ) => texture == null ? Gui.T( "没有选贴图¦No picture" ) : System.IO.Path.GetFileName( texture.PathTrimmed ) is { Length: > 0 } name ? name : EffectSelection.NameOf( texture );

    private void DrawLayer( Field field ) {
        var layer = ( AvfxParticleAttribute )field.Items[0];
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        var on = layer.IsAssigned() && On( layer )?.Held is true;
        if( ImGui.Checkbox( "##on", ref on ) ) Edit( () => { foreach( var f in field.Same ) Use( ( AvfxParticleAttribute )f.Items[0], on ); } );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "启用这一层¦Use this layer" );
        ImGui.SameLine();
        ImGui.TextUnformatted( field.Sub );
        if( field.Same.Any( f => ( ( AvfxParticleAttribute )f.Items[0] ).IsAssigned() != layer.IsAssigned() ) ) { ImGui.SameLine(); Gui.TextDisabled( "（部分粒子有）¦(some particles)" ); }
        if( !layer.IsAssigned() ) return;
        foreach( var select in layer.NodeSelects ) {
            if( select is AvfxNodeSelect<AvfxTexture> one ) TextureRow( 0, one.Selected, next => Edit( () => {
                foreach( var f in field.Same ) foreach( var s in ( ( AvfxParticleAttribute )f.Items[0] ).NodeSelects.OfType<AvfxNodeSelect<AvfxTexture>>() ) {
                    if( !s.Literal.IsAssigned() ) CommandManager.Add( new AvfxAssignCommand( s.Literal, true ) );
                    CommandManager.Add( new AvfxNodeSelectCommand<AvfxTexture>( s, next ) );
                }
                if( next != null && !on ) foreach( var f in field.Same ) Use( ( AvfxParticleAttribute )f.Items[0], true );
            } ) );
            else if( select is AvfxNodeSelectList<AvfxTexture> many ) {
                for( var i = 0; i < Math.Max( 1, many.Selected.Count ); i++ ) {
                    var index = i;
                    TextureRow( i, i < many.Selected.Count ? many.Selected[i] : null, next => Edit( () => {
                        foreach( var f in field.Same ) foreach( var s in ( ( AvfxParticleAttribute )f.Items[0] ).NodeSelects.OfType<AvfxNodeSelectList<AvfxTexture>>() ) {
                            Assign( s.Literal );
                            if( s.Selected.Count == 0 && index == 0 ) CommandManager.Add( new AvfxNodeSelectListAddCommand<AvfxTexture>( s ) );
                            if( index < s.Selected.Count ) CommandManager.Add( new AvfxNodeSelectListCommand<AvfxTexture>( s, next, index ) );
                        }
                        if( next != null && !on ) foreach( var f in field.Same ) Use( ( AvfxParticleAttribute )f.Items[0], true );
                    } ), many.Selected.Count > 1 && field.Same.Count == 1 ? () => Edit( () => CommandManager.Add( new AvfxNodeSelectListRemoveCommand<AvfxTexture>( many, index ) ) ) : null );
                }
                if( Filter == Show.All && field.Same.Count == 1 && many.Selected.Count > 0 && Gui.SmallButton( "＋ 再加一张¦+ Another picture" ) ) Edit( () => CommandManager.Add( new AvfxNodeSelectListAddCommand<AvfxTexture>( many ) ) );
            }
        }
        var differ = field.Same.Any( f => !TexturesOf( ( AvfxParticleAttribute )f.Items[0] ).SequenceEqual( TexturesOf( layer ) ) );
        if( differ ) Gui.TextDisabled( "选中的粒子用的贴图不同，重新选择会统一¦The selected particles use different pictures; choosing one makes them the same" );
    }

    private void TextureRow( int index, AvfxTexture texture, Action<AvfxTexture> choose, Action remove = null ) {
        ImGui.PushID( index );
        var side = 44 * S;
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var buttons = IconWidth * ( ( texture != null ? 1 : 0 ) + ( remove != null ? 1 : 0 ) );
        // The whole row opens the picker
        if( ImGui.InvisibleButton( "pick", new Vector2( MathF.Max( side, width - buttons - 6 * S ), side ) ) ) ImGui.OpenPopup( "pictures" );
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( at, at + new Vector2( width, side ), ImGui.GetColorU32( new Vector4( 1, 1, 1, hovered ? 0.09f : 0.04f ) ), 4 * S );
        ThumbAt( texture, at, side );
        var words = width - side - buttons - 22 * S;
        draw.AddText( at + new Vector2( side + 8 * S, 5 * S ), ImGui.GetColorU32( ImGuiCol.Text ), Fit( FileName( texture ), words ) );
        draw.AddText( at + new Vector2( side + 8 * S, 5 * S + ImGui.GetTextLineHeight() + 2 * S ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), Fit( Gui.T( texture == null ? "点一下选择¦Click to choose" : "点一下更换¦Click to change" ), words ) );
        if( hovered && texture != null ) { ImGui.BeginTooltip(); ImGui.TextUnformatted( texture.PathTrimmed ); Thumb( texture, 256 * S ); ImGui.EndTooltip(); }
        if( texture != null ) {
            ImGui.SameLine();
            ImGui.SetCursorScreenPos( new Vector2( at.X + width - buttons, at.Y + ( side - ImGui.GetFrameHeight() ) / 2 ) );
            if( Modern.Icon( FontAwesomeIcon.Share, "转到这张贴图¦Go to this picture", "go", Modern.Blue ) ) Jump( texture );
        }
        if( remove != null ) {
            ImGui.SetCursorScreenPos( new Vector2( at.X + width - IconWidth, at.Y + ( side - ImGui.GetFrameHeight() ) / 2 ) );
            if( Modern.Icon( FontAwesomeIcon.Times, "去掉这一张¦Remove this one", "gone", Modern.Grey ) ) remove();
        }
        ImGui.SetCursorScreenPos( at + new Vector2( 0, side + ImGui.GetStyle().ItemSpacing.Y ) );
        ImGui.Dummy( Vector2.Zero );
        ImGui.SetCursorScreenPos( at + new Vector2( 0, side + ImGui.GetStyle().ItemSpacing.Y ) );
        Pictures( texture, choose );
        ImGui.PopID();
    }

    /// <summary>The effect's textures to choose from, as pictures.</summary>
    private void Pictures( AvfxTexture now, Action<AvfxTexture> choose ) {
        ImGui.SetNextWindowSizeConstraints( new Vector2( 380, 0 ) * S, new Vector2( 380, 620 ) * S );
        if( !ImGui.BeginPopup( "pictures" ) ) return;
        Gui.TextDisabled( "这个特效里的贴图¦Textures in this effect" );
        var side = 64 * S;
        var column = 0;
        AvfxTexture[] all = [null, .. selection.File.Main.Textures];
        foreach( var texture in all ) {
            if( column++ % 5 != 0 ) ImGui.SameLine();
            ImGui.PushID( column );
            var at = ImGui.GetCursorScreenPos();
            if( ImGui.InvisibleButton( "one", new Vector2( side ) ) ) { choose( texture ); ImGui.CloseCurrentPopup(); }
            var hovered = ImGui.IsItemHovered();
            if( texture != null ) ThumbAt( texture, at, side );
            else {
                var draw = ImGui.GetWindowDrawList();
                draw.AddRectFilled( at, at + new Vector2( side ), 0xFF242424, 4 * S );
                var none = Gui.T( "不用¦None" );
                draw.AddText( at + ( new Vector2( side ) - ImGui.CalcTextSize( none ) ) / 2, 0xFFB0B0B0, none );
            }
            if( texture == now || hovered ) ImGui.GetWindowDrawList().AddRect( at, at + new Vector2( side ), ImGui.GetColorU32( texture == now ? Modern.Blue : new Vector4( 1, 1, 1, 0.6f ) ), 4 * S, 0, 2 * S );
            if( hovered && texture != null ) ImGui.SetTooltip( $"{EffectSelection.NameOf( texture )}\n{texture.PathTrimmed}" );
            ImGui.PopID();
        }
        // The picture itself, without leaving for the texture's own page
        if( MakeTexture != null && Modern.Secondary( FontAwesomeIcon.Magic, "从素材库做一张¦Make one from the library" ) ) { MakeTexture(); ImGui.CloseCurrentPopup(); }
        if( now != null ) {
            ImGui.Spacing();
            Gui.SeparatorText( "换掉或调整现在这张¦Replace or edit this picture" );
            Gui.TextDisabled( "“替换”从电脑里选图片，改动只进你的模组¦Replace picks a picture from the computer; only your mod changes" );
            Upstream( () => now.GetTexture()?.Draw() );
        }
        ImGui.EndPopup();
    }

    private void Models( Field field, float width ) {
        static AvfxNodeSelect Select( AvfxParticle p ) => p.GetData() switch { AvfxParticleDataModel m => m.ModelSelect, AvfxParticleDataLightModel m => m.ModelSelect, _ => null };
        var groups = selection.File.Main.Models;
        bool Combo( string id, AvfxModel now, out AvfxModel next ) {
            next = now;
            var hit = false;
            ImGui.SetNextItemWidth( MathF.Min( width - ImGui.GetFrameHeight() - 6 * S, 260 * S ) );
            if( !ImGui.BeginCombo( id, now == null ? Gui.T( "没有选模型¦No model" ) : EffectSelection.NameOf( now ) ) ) return false;
            if( ImGui.Selectable( Gui.T( "不用¦None" ), now == null ) ) { next = null; hit = now != null; }
            foreach( var model in groups ) if( ImGui.Selectable( $"{EffectSelection.NameOf( model )}   {model.Indexes.Indexes.Count} {Gui.T( "面¦tris" )}##{model.GetIdx()}", model == now ) && model != now ) { next = model; hit = true; }
            ImGui.EndCombo();
            return hit;
        }
        var select = Select( Particles[0] );
        if( select is AvfxNodeSelect<AvfxModel> one ) {
            if( Combo( "##m", one.Selected, out var next ) ) Edit( () => { foreach( var p in Particles ) if( Select( p ) is AvfxNodeSelect<AvfxModel> s ) { Assign( s.Literal ); CommandManager.Add( new AvfxNodeSelectCommand<AvfxModel>( s, next ) ); } } );
        }
        else if( select is AvfxNodeSelectList<AvfxModel> many ) {
            ImGui.BeginGroup();
            for( var i = 0; i < many.Selected.Count; i++ ) {
                var index = i;
                if( Combo( $"##m{i}", many.Selected[i], out var next ) ) Edit( () => { foreach( var p in Particles ) if( Select( p ) is AvfxNodeSelectList<AvfxModel> s && index < s.Selected.Count ) CommandManager.Add( new AvfxNodeSelectListCommand<AvfxModel>( s, next, index ) ); } );
                if( many.Selected.Count > 1 && Particles.Count == 1 ) {
                    ImGui.SameLine( 0, 4 * S );
                    if( Modern.Icon( FontAwesomeIcon.Times, "去掉这一个¦Remove this one", $"gone{i}", Modern.Grey ) ) { Edit( () => CommandManager.Add( new AvfxNodeSelectListRemoveCommand<AvfxModel>( many, index ) ) ); break; }
                }
            }
            if( Particles.Count == 1 && many.Selected.Count < 8 && ( Filter == Show.All || many.Selected.Count == 0 ) && Gui.SmallButton( "＋ 再加一个模型¦+ Another model" ) )
                Edit( () => { Assign( many.Literal ); CommandManager.Add( new AvfxNodeSelectListAddCommand<AvfxModel>( many ) ); } );
            ImGui.EndGroup();
        }
    }
}
