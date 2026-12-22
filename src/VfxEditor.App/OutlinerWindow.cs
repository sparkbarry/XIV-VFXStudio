using VfxEditor.Standalone;
using Dalamud.Interface;
using System.Numerics;
using Hexa.NET.ImGui;
using VfxEditor.AvfxFormat;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;
using static VfxEditor.AvfxFormat.Enums;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>Every node of the effect in one list: select many, then change them together.</summary>
internal sealed unsafe class OutlinerWindow( EffectSelection selection ) {
    private readonly VfxEditor.Standalone.Core.Orbit Circle = new();
    private bool Spread = true;
    public const string Title = "大纲¦Outliner###Outliner";
    public bool IsOpen;
    /// <summary>Something else to list, when that is what the preview shows.</summary>
    public Func<bool>? Instead;
    public Action? OpenGame, NewEffect;
    private string Query = "", NewName = "";
    private AvfxNode? Renaming;
    private bool FocusRename;

    private float Hue, Saturation = 1, Brightness = 1, Alpha = 1, Size = 1, Speed = 1;
    private int Delay, Stagger, OffsetWhat, EndFrame = 60;
    private Vector3 OffsetBy;
    private float Life = 60;
    private Vector3 Tint = Vector3.One;
    /// <summary>
    /// The end frame, life and colour boxes show the chosen node's own values and follow them when they change elsewhere
    /// (the timeline, the settings, undo); once typed into, a box keeps what was typed until it is applied or another node is chosen.
    /// </summary>
    private AvfxNode? Followed;
    private bool EndTyped, LifeTyped, TintTyped;

    private void Follow() {
        var node = selection.Active;
        if( node != Followed ) (Followed, EndTyped, LifeTyped, TintTyped) = (node, false, false, false);
        if( node == null || selection.File is not { } file ) return;
        if( !EndTyped && EndOf( file, node ) is { } end ) EndFrame = end;
        if( !LifeTyped && ( node switch { AvfxParticle p => p.Life, AvfxEmitter e => e.Life, _ => null } ) is { } life ) Life = life.IsAssigned() ? life.Value.Value : -1;
        if( !TintTyped && VfxEditor.Standalone.Core.EffectBatch.ColorOf( node ) is { } colour && colour.IsAssigned() && colour.RGB.Keys.Count > 0 ) Tint = colour.RGB.Keys[0].Data.Value;
    }

    /// <summary>The end frame of the timeline entry that plays a node (the emitter itself, or the one that makes the particle).</summary>
    private static int? EndOf( AvfxFile file, AvfxNode node ) {
        foreach( var timeline in file.Main.Timelines ) foreach( var item in timeline.Items ) {
            if( item.EmitterSelect.Selected is not { } emitter ) continue;
            if( emitter == node || node is AvfxParticle && emitter.Particles.Any( i => i.ParticleSelect.Selected == node ) ) return item.EndTime.Value;
        }
        return null;
    }

    public void Draw() {
        if( !IsOpen ) return;
        ImGui.SetNextWindowSize( new Vector2( 420, 720 ) * ImGuiHelpers.GlobalScale, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            if( Instead?.Invoke() == true ) { }
            else if( selection.File is { } file ) DrawBody( file );
            else {
                ImGui.Spacing();
                Modern.Hint( FontAwesomeIcon.Sitemap, "尚未加载 .avfx 特效。打开游戏里的特效或新建空白特效后，这里会显示完整节点层级与快捷显隐开关。¦No .avfx loaded yet. Open a game effect or create a blank one to inspect its node hierarchy here.", Modern.Blue );
                ImGui.Spacing();
                if( OpenGame != null && Modern.Primary( FontAwesomeIcon.FolderOpen, "读取游戏特效 (Ctrl+G)¦Open game VFX (Ctrl+G)", Modern.Blue ) ) OpenGame();
                if( NewEffect != null && Modern.Secondary( FontAwesomeIcon.Plus, "新建空白特效¦New blank VFX" ) ) NewEffect();
            }
        }
        ImGui.End();
    }

    private static string Detail( AvfxNode node ) => node switch {
        AvfxParticle p => Gui.Modern ? EffectSelection.BlendOf( p ) : $"{AvfxRuntime.KindOf( p )} · {p.DrawModeType.Value}",
        AvfxTexture t => System.IO.Path.GetFileName( t.Path.Value?.TrimEnd( ( char )0 ) ?? "" ),
        AvfxModel m => $"{m.Indexes.Indexes.Count} 面¦{m.Indexes.Indexes.Count} tris",
        _ => "",
    };

    private readonly SelectionMenu Menu = new( selection );

    // ===== The tree =====

    /// <param name="Cut">Takes it away from the node above.</param>
    private sealed record Row( AvfxNode Node, int Depth, bool Open, bool Any, string Key, AvfxNode? Up, Action? Cut );

    private readonly Dictionary<string, bool> Open = []; // what was opened or closed by hand
    private AvfxNode? Seen; // the last active node, to show one chosen elsewhere
    private bool Reveal;
    private AvfxFile? CachedFile;
    private int CachedChanges = -1, CachedSelVersion = -1, CachedNodeCount = -1;
    private string CachedQuery = "";
    private bool CachedChinese, OutlinerDirty = true;
    private List<Row> CachedRows = [];
    private List<AvfxNode> CachedRowNodes = [];

    private List<Row> GetRows( AvfxFile file, Func<AvfxNode, bool> shown ) {
        var changes = file.Command.Changes;
        var count = file.Main.Schedulers.Count + file.Main.Timelines.Count + file.Main.Emitters.Count
            + file.Main.Particles.Count + file.Main.Effectors.Count + file.Main.Binders.Count
            + file.Main.Textures.Count + file.Main.Models.Count;
        if( !OutlinerDirty && ReferenceEquals( CachedFile, file ) && CachedChanges == changes
            && CachedSelVersion == selection.Version && CachedNodeCount == count
            && CachedQuery == Query && CachedChinese == Gui.Chinese ) {
            return CachedRows;
        }
        CachedFile = file;
        CachedChanges = changes;
        CachedSelVersion = selection.Version;
        CachedNodeCount = count;
        CachedQuery = Query;
        CachedChinese = Gui.Chinese;
        OutlinerDirty = false;
        var all = EffectBatch.All( file ).ToList();
        CachedRows = Rows( file, all, shown );
        CachedRowNodes = CachedRows.ConvertAll( r => r.Node );
        return CachedRows;
    }

    private static string KeyOf( string above, AvfxNode node ) => $"{above}/{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( node )}";

    /// <summary>Who uses whom, as the file has it: scheduler, timelines, emitters, particles, and what those use. A shared node shows under each of its users.</summary>
    private List<Row> Rows( AvfxFile file, List<AvfxNode> all, Func<AvfxNode, bool> shown ) {
        var links = new EffectLinks( file );
        var below = all.ToDictionary( n => n, n => links.Slots( n ).SelectMany( s => s.Links ).GroupBy( l => l.To ).Select( g => g.First() ).ToList() );
        var rows = new List<Row>();
        var used = new HashSet<AvfxNode>();

        bool Holds( AvfxNode node, HashSet<AvfxNode> path ) => shown( node ) || path.Add( node ) && below[node].Any( l => below.ContainsKey( l.To ) && Holds( l.To, path ) );
        void Add( AvfxNode node, int depth, string above, AvfxNode? up, Action? cut, HashSet<AvfxNode> path ) {
            used.Add( node );
            if( Query.Length > 0 && !Holds( node, [] ) || !path.Add( node ) ) return;
            var key = KeyOf( above, node );
            var open = Query.Length > 0 || Open.GetValueOrDefault( key, node is not AvfxParticle );
            rows.Add( new( node, depth, open, below[node].Count > 0, key, up, cut ) );
            if( open ) foreach( var (to, next) in below[node] ) { if( below.ContainsKey( to ) ) Add( to, depth + 1, key, node, next, path ); }
            else Use( node );
            path.Remove( node );
        }
        void Use( AvfxNode node ) { foreach( var (to, _) in below[node] ) if( below.ContainsKey( to ) && used.Add( to ) ) Use( to ); }

        foreach( var root in all.Where( n => n is AvfxScheduler ) ) Add( root, 0, "", null, null, [] );
        Unused = rows.Count;
        // What nothing plays, with everything it holds.
        foreach( var node in all.Where( n => !used.Contains( n ) && !all.Any( o => o != n && !used.Contains( o ) && below[o].Any( l => l.To == n ) ) ).ToList() ) if( !used.Contains( node ) ) Add( node, 0, "", null, null, [] );
        foreach( var node in all ) if( !used.Contains( node ) ) Add( node, 0, "", null, null, [] );
        return rows;
    }

    private int Unused;

    /// <summary>Opens everything above a node, along the first way to it.</summary>
    private void Show( AvfxFile file, AvfxNode wanted ) {
        var links = new EffectLinks( file );
        var tried = new HashSet<AvfxNode>();
        bool Find( AvfxNode node, string above ) {
            if( node == wanted ) return true;
            if( !tried.Add( node ) ) return false;
            var key = KeyOf( above, node );
            foreach( var (to, _) in links.Slots( node ).SelectMany( s => s.Links ).ToList() ) if( Find( to, key ) ) { Open[key] = true; return true; }
            return false;
        }
        foreach( var root in EffectBatch.All( file ).OrderBy( n => n is not AvfxScheduler ).ToList() ) if( Find( root, "" ) ) return;
    }

    // ===== Making and moving nodes =====

    private static readonly List<byte[]> Copied = [];

    /// <summary>A node of each kind made from the editor's default, the same as its "+" in the editor.</summary>
    private static void New( AvfxFile file, string kind ) {
        file.Import( kind switch {
            "emitter" => file.EmitterView.GetDefaultPath(),
            "particle" => file.ParticleView.GetDefaultPath(),
            "binder" => file.BinderView.GetDefaultPath(),
            "effector" => file.EffectorView.GetDefaultPath(),
            "timeline" => file.TimelineView.GetDefaultPath(),
            _ => file.TextureView.GetDefaultPath(),
        } );
    }

    private void CopyNodes() {
        Copied.Clear();
        foreach( var node in selection.Nodes ) {
            using var stream = new System.IO.MemoryStream();
            node.Write( new System.IO.BinaryWriter( stream ) );
            Copied.Add( stream.ToArray() );
        }
        selection.Say( $"已复制 {Copied.Count} 个，可粘贴到这个或别的特效¦Copied {Copied.Count}; paste here or into another effect" );
    }

    private void PasteNodes( AvfxFile file ) {
        foreach( var data in Copied ) {
            using var reader = new System.IO.BinaryReader( new System.IO.MemoryStream( data ) );
            file.Import( reader, data.Length, false, null );
        }
        selection.Touch();
    }

    private static readonly (string Kind, FontAwesomeIcon Icon, string Label)[] Kinds = [
        ("timeline", FontAwesomeIcon.Clock, "新建时间轴¦New timeline"),
        ("binder", FontAwesomeIcon.Link, "新建绑定点¦New binder"),
        ("emitter", FontAwesomeIcon.Bullseye, "新建发射器¦New emitter"),
        ("effector", FontAwesomeIcon.Lightbulb, "新建效果器（灯光等）¦New effector (light…)"),
        ("particle", FontAwesomeIcon.Star, "新建粒子¦New particle"),
    ];

    /// <summary>The row of buttons over the tree.</summary>
    private void Toolbar( AvfxFile file ) {
        foreach( var (kind, icon, label) in Kinds ) {
            if( Gui.Tool( icon, label ) ) New( file, kind );
            ImGui.SameLine();
        }
        ImGui.TextDisabled( "|" );
        ImGui.SameLine();
        void Do( FontAwesomeIcon icon, string label, bool can, Action action ) {
            ImGui.BeginDisabled( !can );
            if( Gui.Tool( icon, label ) ) action();
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        var any = selection.Nodes.Count > 0;
        Do( FontAwesomeIcon.Copy, "复制（Ctrl+C）¦Copy (Ctrl+C)", any, CopyNodes );
        Do( FontAwesomeIcon.Paste, "粘贴（Ctrl+V）¦Paste (Ctrl+V)", Copied.Count > 0, () => PasteNodes( file ) );
        Do( FontAwesomeIcon.Clone, "复制一份（Shift+D）¦Duplicate (Shift+D)", any, () => selection.Duplicate() );
        Do( FontAwesomeIcon.Trash, "删除（X）¦Delete (X)", any, selection.Delete );
        ImGui.NewLine();
    }

    /// <summary>Making something new, beside the filter; copying, deleting and the rest are in the right click menu and on the keys.</summary>
    private static void NewButton( AvfxFile file ) {
        if( ImGui.Button( $"{FontAwesomeIcon.Plus.ToIconString()} {Gui.T( "新建¦New" )}###new" ) ) ImGui.OpenPopup( "##newKinds" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "新建时间轴、发射器、粒子等（Shift+A）；复制、粘贴、删除在右键菜单里¦A new timeline, emitter, particle… (Shift+A); copy, paste and delete are in the right click menu" );
        if( ImGui.BeginPopup( "##newKinds" ) ) {
            foreach( var (kind, icon, label) in Kinds ) if( ImGui.MenuItem( $"{icon.ToIconString()}  {Gui.T( label )}" ) ) New( file, kind );
            ImGui.EndPopup();
        }
        ImGui.SameLine();
    }

    /// <summary>The menu's own part here: making nodes, copying and pasting.</summary>
    private void MenuItems( AvfxFile file ) {
        ImGui.Separator();
        if( Gui.BeginMenu( "新建¦New" ) ) {
            foreach( var (kind, _, label) in Kinds ) if( Gui.MenuItem( label ) ) New( file, kind );
            ImGui.EndMenu();
        }
        if( Gui.MenuItem( "复制到剪贴板¦Copy", "Ctrl+C", false, selection.Nodes.Count > 0 ) ) CopyNodes();
        if( Gui.MenuItem( "粘贴¦Paste", "Ctrl+V", false, Copied.Count > 0 ) ) PasteNodes( file );
    }

    private void DrawBody( AvfxFile file ) {
        if( Gui.Modern ) NewButton( file );
        else Toolbar( file );
        ImGui.SetNextItemWidth( -1 );
        Gui.InputTextWithHint( "##query", "筛选¦Filter", ref Query, 64 );
        bool Shown( AvfxNode n ) => Query.Length == 0 || $"{n.GetText()} {EffectSelection.NameOf( n )} {Detail( n )}".Contains( Query, StringComparison.OrdinalIgnoreCase );
        var building = FrameProfile.Now;
        var rows = GetRows( file, Shown );
        FrameProfile.Add( "  outliner: rows", building );
        if( selection.Active != Seen ) {
            Seen = selection.Active;
            if( Seen != null && !Clicked ) {
                if( !rows.Any( r => r.Node == Seen ) ) { Show( file, Seen ); OutlinerDirty = true; rows = GetRows( file, Shown ); }
                Reveal = true;
            }
        }
        Clicked = false;

        var panel = Gui.Modern ? ImGui.GetTextLineHeightWithSpacing() * ( selection.Note.Length > 0 ? 2 : 1 ) + ImGui.GetStyle().ItemSpacing.Y : selection.Nodes.Count > 0 ? ImGui.GetFrameHeightWithSpacing() * 8.15f + ( selection.Note.Length > 0 ? ImGui.GetTextLineHeightWithSpacing() * 2 : 0 ) : ImGui.GetTextLineHeightWithSpacing() * 3;
        ImGui.BeginChild( "##nodes", new Vector2( 0, -panel ), ImGuiChildFlags.Borders, ImGuiWindowFlags.HorizontalScrollbar );
        var nodes = CachedRowNodes;
        var flags = ImGuiMultiSelectFlags.ClearOnEscape | ImGuiMultiSelectFlags.BoxSelect1D | ImGuiMultiSelectFlags.ClearOnClickVoid;
        var multi = ImGui.BeginMultiSelect( flags, selection.Nodes.Count, rows.Count );
        Apply( multi, nodes );
        var keep = multi.RangeSrcItem; // where a Shift click's range starts from has to be drawn
        var drawing = FrameProfile.Now;
        // Rows out of sight only take their room; a long effect has a hundred or more
        var line = ImGui.GetFrameHeight();
        for( var i = 0; i < rows.Count; i++ ) {
            if( i == Unused ) Gui.SeparatorText( "没有用到¦Not used" );
            var hidden = !ImGui.IsRectVisible( new Vector2( 1, line ) ) && i != keep && rows[i].Node != Renaming && !( Reveal && rows[i].Node == selection.Active );
            if( hidden ) ImGui.Dummy( new Vector2( 1, line ) );
            else DrawRow( file, rows[i], i );
        }
        FrameProfile.Add( "  outliner: draw rows", drawing );
        Apply( ImGui.EndMultiSelect(), nodes );
        // A right click on the empty part: the same menu, to make something new
        if( ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseReleased( ImGuiMouseButton.Right ) ) Menu.Open( [] );
        ImGui.EndChild();
        Menu.Draw( () => nodes.Distinct(), () => MenuItems( file ) );
        if( Dropped is { } drop ) {
            Dropped = null;
            Move( file, rows, drop.To, drop.Share );
        }

        if( ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) && Renaming == null ) {
            if( !ImGui.GetIO().WantTextInput && EffectSelection.Key( ImGuiKey.A, shift: true ) ) ImGui.OpenPopup( "##ShiftANew" );
            selection.HandleKeys( () => nodes.Distinct(), out _ );
            if( !ImGui.GetIO().WantTextInput && EffectSelection.Key( ImGuiKey.C, ctrl: true ) && selection.Nodes.Count > 0 ) CopyNodes();
            if( !ImGui.GetIO().WantTextInput && EffectSelection.Key( ImGuiKey.V, ctrl: true ) && Copied.Count > 0 ) PasteNodes( file );
            if( EffectSelection.Key( ImGuiKey.F2 ) && selection.Active is { } active && !ImGui.GetIO().WantTextInput ) {
                (Renaming, NewName, FocusRename) = (active, active.GetRenamed() ?? "", true);
            }
        }
        if( ImGui.BeginPopup( "##ShiftANew" ) ) {
            foreach( var (kind, _, label) in Kinds ) if( Gui.MenuItem( label ) ) New( file, kind );
            ImGui.EndPopup();
        }
        // Changing what is selected is for the settings on the right (DrawAdjust); here is only what just happened, or a hint
        if( !Gui.Modern ) FrameProfile.Time( "  outliner: panel", () => DrawPanel( file ) );
        else if( selection.Note.Length > 0 ) DrawHint();
        else Gui.TextDisabled( "Ctrl / Shift 多选，拖动换上级¦Ctrl / Shift: several; drag: move" );
    }

    private void Apply( ImGuiMultiSelectIOPtr io, List<AvfxNode> rows ) {
        for( var i = 0; i < io.Requests.Size; i++ ) {
            var request = io.Requests.Data[i];
            if( request.Type == ImGuiSelectionRequestType.SetAll ) {
                if( request.Selected != 0 ) selection.Set( rows );
                else selection.Nodes.RemoveAll( rows.Contains );
            }
            else if( request.Type == ImGuiSelectionRequestType.SetRange ) {
                for( var row = Math.Min( request.RangeFirstItem, request.RangeLastItem ); row <= Math.Max( request.RangeFirstItem, request.RangeLastItem ) && row < rows.Count; row++ ) {
                    selection.Nodes.Remove( rows[( int )row] );
                    if( request.Selected != 0 ) selection.Nodes.Add( rows[( int )row] );
                    Clicked = true;
                }
            }
        }
    }

    private bool Clicked; // chosen here, so there is no need to scroll to it
    private (AvfxNode To, bool Share)? Dropped;

    /// <summary>Gives what is selected another parent. Textures, models and binders are shared: they stay where they are too.</summary>
    private void Move( AvfxFile file, List<Row> rows, AvfxNode to, bool share ) {
        var moved = 0;
        try {
            file.Command.ExecuteAutomation( () => {
                foreach( var node in selection.Nodes.Where( n => n != to ).ToList() ) {
                    var slots = new EffectLinks( file ).Slots( to ).Where( s => s.Accepts( node ) ).ToList();
                    if( slots.Count == 0 || slots.Any( s => s.Links.Any( l => l.To == node ) ) ) continue;
                    if( !share && node is AvfxParticle or AvfxEmitter or AvfxEffector or AvfxTimeline ) rows.FirstOrDefault( r => r.Node == node && r.Cut != null )?.Cut!();
                    ( slots.FirstOrDefault( s => s.Links.Count == 0 ) ?? slots[0] ).Connect( node );
                    moved++;
                }
            } );
        }
        catch( Exception e ) { selection.Say( e.Message ); return; }
        if( moved > 0 ) { Open[rows.First( r => r.Node == to ).Key] = true; OutlinerDirty = true; }
        selection.Say( moved > 0 ? $"已移到 {EffectSelection.NameOf( to )} 下面¦Moved under {EffectSelection.NameOf( to )}" : "不能放在它下面¦It does not go under that" );
        selection.Touch();
    }

    private void DrawRow( AvfxFile file, Row row, int index ) {
        var node = row.Node;
        ImGui.PushID( index );
        var visible = EffectBatch.Visible( file, node );
        var box = visible == true;
        if( visible == null ) ImGui.Dummy( new Vector2( ImGui.GetFrameHeight() ) );
        else if( Gui.Checkbox( "##visible", ref box ) ) { new EffectBatch( file, selection.Has( node ) ? selection.Nodes : [node] ).Show( box ); selection.Touch(); }
        if( visible != null && ImGui.IsItemHovered() ) Gui.SetTooltip( "显示 / 隐藏（H）¦Show or hide" );
        ImGui.SameLine( 0, 2 );
        if( !Gui.Modern ) Switches( node, true );
        ImGui.SameLine( 0, 4 + row.Depth * 14 * ImGuiHelpers.GlobalScale );
        var side = ImGui.GetFrameHeight();
        var at = ImGui.GetCursorScreenPos();
        var line = at.Y;
        if( ImGui.InvisibleButton( "##open", new Vector2( side * 0.8f, side ) ) && row.Any ) { Open[row.Key] = !row.Open; OutlinerDirty = true; }
        var draw = ImGui.GetWindowDrawList();
        var middle = at + new Vector2( side * 0.4f, side * 0.5f );
        var r = side * 0.2f;
        var ink = ImGui.IsItemHovered() ? 0xFFFFFFFF : 0xFFA0A0A0;
        if( row.Any && row.Open ) draw.AddTriangleFilled( middle + new Vector2( -r, -r * 0.6f ), middle + new Vector2( r, -r * 0.6f ), middle + new Vector2( 0, r ), ink );
        else if( row.Any ) draw.AddTriangleFilled( middle + new Vector2( -r * 0.6f, -r ), middle + new Vector2( r, 0 ), middle + new Vector2( -r * 0.6f, r ), ink );
        ImGui.SameLine( 0, 0 );
        at = ImGui.GetCursorScreenPos();
        draw.AddRectFilled( at + new Vector2( 0, side * 0.32f ), at + new Vector2( side * 0.36f, side * 0.68f ), node.GraphColor | 0xFF000000, 2 );
        ImGui.Dummy( new Vector2( side * 0.5f, side ) );
        ImGui.SameLine( 0, 0 );
        if( Renaming == node ) {
            ImGui.SetNextItemWidth( -1 );
            if( FocusRename ) ImGui.SetKeyboardFocusHere();
            var done = ImGui.InputText( "##rename", ref NewName, 64, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll );
            if( done ) node.SetRenamed( NewName.Trim() );
            if( done || !FocusRename && !ImGui.IsItemActive() ) Renaming = null;
            FocusRename = false;
        }
        else {
            ImGui.SetNextItemSelectionUserData( index );
            ImGui.Selectable( $"{EffectSelection.NameOf( node )}###node", selection.Has( node ), ImGuiSelectableFlags.AllowDoubleClick | ( Gui.Modern ? ImGuiSelectableFlags.AllowOverlap : 0 ) );
            if( Reveal && node == selection.Active ) { ImGui.SetScrollHereY( 0.5f ); Reveal = false; }
            if( selection.Has( node ) && ImGui.BeginDragDropSource() ) {
                ImGui.SetDragDropPayload( "EffectNodes", null, 0 );
                Gui.TextUnformatted( selection.Nodes.Count > 1 ? $"{selection.Nodes.Count} 个节点¦{selection.Nodes.Count} nodes" : EffectSelection.NameOf( node ) );
                Gui.TextDisabled( "放到新的上级；按住 Ctrl 两边都保留¦Drop on its new parent; Ctrl keeps the old one too" );
                ImGui.EndDragDropSource();
            }
            if( ImGui.BeginDragDropTarget() ) {
                if( ImGui.AcceptDragDropPayload( "EffectNodes" ).Handle != null ) Dropped = (node, ImGui.GetIO().KeyCtrl);
                // A preset dropped on a node goes on it, or on everything selected when it is one of those
                EffectDrops.Accept( selection, () => selection.Has( node ) ? [.. selection.Nodes] : [node] );
                ImGui.EndDragDropTarget();
            }
            if( ImGui.IsItemHovered() && ImGui.IsMouseReleased( ImGuiMouseButton.Right ) ) Menu.Open( [node] );
            // One click opens it in the editor (with Ctrl or Shift it only joins the selection)
            if( ImGui.IsItemClicked( ImGuiMouseButton.Left ) && !ImGui.GetIO().KeyCtrl && !ImGui.GetIO().KeyShift ) { file.SelectItem( node ); selection.Clicks++; }
            if( Detail( node ) is { Length: > 0 } detail ) {
                ImGui.SameLine();
                Gui.TextDisabled( detail );
            }
            if( Gui.Modern ) HoverSwitches( node, line );
        }
        ImGui.PopID();
    }

    /// <summary>Solo, lock and label at the right end of a row: all three while the mouse is on it, otherwise only what is set.</summary>
    private void HoverSwitches( AvfxNode node, float top ) {
        var side = ImGui.GetFrameHeight();
        var window = ImGui.GetWindowPos();
        var right = window.X + ImGui.GetWindowSize().X - ImGui.GetStyle().WindowPadding.X - ( ImGui.GetScrollMaxY() > 0 ? ImGui.GetStyle().ScrollbarSize : 0 );
        var from = new Vector2( right - side * 2.2f, top );
        var over = ImGui.IsWindowHovered( ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) && ImGui.IsMouseHoveringRect( new Vector2( window.X, top ), new Vector2( right, top + side ) ) || ImGui.IsPopupOpen( "##labels" );
        if( !over && !selection.Soloed.Contains( node ) && !selection.Locked.Contains( node ) && selection.LabelOf( node ) == 0 ) return;
        // A long name goes under them
        ImGui.GetWindowDrawList().AddRectFilled( from, from + new Vector2( side * 2.2f, side ), ImGui.GetColorU32( selection.Has( node ) ? ImGui.GetStyle().Colors[( int )ImGuiCol.Header] with { W = 1 } : ImGui.GetStyle().Colors[( int )ImGuiCol.WindowBg] with { W = 1 } ), 3 );
        ImGui.SameLine();
        ImGui.SetCursorScreenPos( from );
        Switches( node, over );
    }

    /// <summary>Solo, lock and the label colour, as After Effects has them beside each layer.</summary>
    /// <param name="all">Also draws the ones that are not set.</param>
    private void Switches( AvfxNode node, bool all ) {
        var side = ImGui.GetFrameHeight();
        var draw = ImGui.GetWindowDrawList();
        var soloable = node is AvfxTimeline or AvfxEmitter or AvfxParticle;
        var at = ImGui.GetCursorScreenPos();
        if( ImGui.InvisibleButton( "##solo", new Vector2( side * 0.8f, side ) ) && soloable ) {
            foreach( var n in selection.Has( node ) ? selection.Nodes.ToList() : [node] ) selection.ToggleSolo( n );
        }
        var hovered = ImGui.IsItemHovered();
        if( soloable && ( all || selection.Soloed.Contains( node ) ) ) {
            var on = selection.Soloed.Contains( node );
            var centre = at + new Vector2( side * 0.4f, side * 0.5f );
            draw.AddCircle( centre, side * 0.22f, on ? 0xFF40C0FF : hovered ? 0xC0FFFFFF : 0x50FFFFFF, 0, 1.5f );
            if( on ) draw.AddCircleFilled( centre, side * 0.12f, 0xFF40C0FF );
            if( hovered ) Gui.SetTooltip( on ? "取消独奏¦Unsolo" : "独奏：预览里只播放它（和生成它的发射器）¦Solo: the preview plays only this (and the emitters that make it)" );
        }
        ImGui.SameLine( 0, 0 );
        // The lock: not picked in the preview, not changed by batch edits or dragged in the timeline
        at = ImGui.GetCursorScreenPos();
        if( ImGui.InvisibleButton( "##lock", new Vector2( side * 0.7f, side ) ) ) {
            var turnOn = !selection.Locked.Contains( node );
            foreach( var n in selection.Has( node ) ? selection.Nodes.ToList() : [node] ) if( selection.Locked.Contains( n ) != turnOn ) selection.ToggleLock( n );
        }
        if( all || selection.Locked.Contains( node ) ) {
            var locked = selection.Locked.Contains( node );
            var over = ImGui.IsItemHovered();
            {
                using var font = global::Dalamud.Interface.Utility.Raii.ImRaii.PushFont( global::Dalamud.Interface.UiBuilder.IconFont );
                var icon = FontAwesomeIcon.Lock.ToIconString();
                var size = ImGui.CalcTextSize( icon ) * 0.8f;
                draw.AddText( ImGui.GetFont(), ImGui.GetFontSize() * 0.8f, at + new Vector2( ( side * 0.7f - size.X ) / 2, ( side - size.Y ) / 2 ), locked ? 0xFFE0E0E0 : over ? 0x90FFFFFF : 0x28FFFFFF, icon );
            }
            if( over ) Gui.SetTooltip( locked ? "解锁¦Unlock" : "锁定：预览里点不到，批量调整和时间轴拖动都跳过它¦Lock: not picked in the preview, left out of batch changes and timeline drags" );
        }
        ImGui.SameLine( 0, 0 );
        // The label: a swatch that opens the colours
        at = ImGui.GetCursorScreenPos();
        if( ImGui.InvisibleButton( "##label", new Vector2( side * 0.7f, side ) ) ) ImGui.OpenPopup( "##labels" );
        var colour = selection.LabelOf( node );
        var a = at + new Vector2( side * 0.12f, side * 0.25f );
        var b = at + new Vector2( side * 0.58f, side * 0.75f );
        if( colour != 0 ) draw.AddRectFilled( a, b, colour, 2 );
        else if( all ) draw.AddRect( a, b, ImGui.IsItemHovered() ? 0xC0FFFFFF : 0x40FFFFFF, 2 );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "颜色标签（只在编辑器里，用来分组好认）¦Label colour (in the editor only, to tell groups apart)" );
        if( ImGui.BeginPopup( "##labels" ) ) {
            for( var i = 0; i < EffectSelection.Palette.Length; i++ ) {
                var (name, c) = EffectSelection.Palette[i];
                var p = ImGui.GetCursorScreenPos();
                if( ImGui.Selectable( $"      {Gui.T( name )}##c{i}" ) ) selection.SetLabel( selection.Has( node ) ? selection.Nodes : [node], i );
                if( c != 0 ) ImGui.GetWindowDrawList().AddRectFilled( p + new Vector2( 2, 3 ), p + new Vector2( 2 + ImGui.GetTextLineHeight(), ImGui.GetTextLineHeight() - 1 ), c, 2 );
            }
            ImGui.EndPopup();
        }
    }

    private void DrawHint() => Gui.TextWrapped( selection.Note.Length > 0 ? selection.Note : "Ctrl / Shift 点选，A 全选；选中后拖到别的节点上，就换到它下面¦Ctrl / Shift click to select, A for all; drag what is selected onto another node to put it there" );

    private void DrawPanel( AvfxFile file ) {
        if( selection.Nodes.Count == 0 ) { DrawHint(); return; }
        ImGui.AlignTextToFramePadding();
        Gui.TextUnformatted( selection.Nodes.Count == 1 ? "调整选中的节点¦Adjust the selected node" : $"一起调整 {selection.Nodes.Count} 个节点¦Adjust {selection.Nodes.Count} nodes together" );
        var icon = ImGui.CalcTextSize( FontAwesomeIcon.Clone.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2;
        ImGui.SameLine( ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - icon * 2 );
        if( Modern.Icon( FontAwesomeIcon.Clone, "复制选中的节点¦Duplicate the selection", "copynodes" ) ) selection.Duplicate();
        ImGui.SameLine( 0, 0 );
        if( Modern.Icon( FontAwesomeIcon.TrashAlt, "删除选中的节点¦Delete the selection", "deletenodes" ) ) { selection.Delete(); return; }
        AdjustPages();
        if( selection.Note.Length > 0 ) Modern.Hint( selection.Note );
    }

    /// <summary>Changes to all that is selected at once: at the top of the settings in the docked interface.</summary>
    public void DrawAdjust( AvfxFile file ) {
        if( selection.File != file || selection.Nodes.Count == 0 ) return;
        ImGui.PushID( "adjust" );
        AdjustPages();
        ImGui.PopID();
    }

    private void AdjustPages() {
        // Three short pages instead of one block of everything
        string[] pages = ["外观¦Look", "时间¦Time", "位置和大小¦Place and size"];
        var gap = 2 * ImGuiHelpers.GlobalScale;
        var each = ( ImGui.GetContentRegionAvail().X - gap * 2 ) / 3;
        for( var i = 0; i < pages.Length; i++ ) {
            if( i > 0 ) ImGui.SameLine( 0, gap );
            ImGui.PushStyleColor( ImGuiCol.Button, Page == i ? Gui.Accent : new Vector4( 1, 1, 1, 0.05f ) );
            if( ImGui.Button( $"{Gui.T( pages[i] )}###page{i}", new Vector2( each, 0 ) ) ) Page = i;
            ImGui.PopStyleColor();
        }
        Follow();
        if( Page == 0 ) LookPage();
        else if( Page == 1 ) TimePage();
        else PlacePage();
    }
    private int Page;

    // ===== Rows: what it is at the left, the value, then what to do with it =====

    private static float NameWidth => MathF.Max( ImGui.CalcTextSize( Gui.T( "每个错开¦Stagger by" ) ).X, ImGui.CalcTextSize( Gui.T( "整体颜色¦One colour" ) ).X ) + 10 * ImGuiHelpers.GlobalScale;

    /// <summary>The name of a row; the next item takes the rest of the line, less <paramref name="button"/>.</summary>
    private static void Field( string name, string help, string button = "" ) {
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( name );
        if( help.Length > 0 && ImGui.IsItemHovered() ) Gui.SetTooltip( help );
        ImGui.SameLine( ImGui.GetStyle().WindowPadding.X + NameWidth );
        ImGui.SetNextItemWidth( button.Length > 0 ? ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize( Gui.T( button ) ).X - ImGui.GetStyle().FramePadding.X * 2 - ImGui.GetStyle().ItemSpacing.X : -1 );
    }

    /// <summary>A slider that counts from "no change": the number stands beside it, not under the grip, and it goes back once applied.</summary>
    private static void Change( string name, string id, ref float value, float none, float min, float max, string format, bool log, Action apply ) {
        var room = ImGui.CalcTextSize( "+180°" ).X + 8 * ImGuiHelpers.GlobalScale;
        Field( name, "拖动后松手，就用到选中的节点上；按住 Ctrl 点击可以输入数字¦Applies to the selection when let go; Ctrl+click to type a number" );
        var width = ImGui.GetContentRegionAvail().X - room;
        ImGui.SetNextItemWidth( width );
        // Typing needs the number in the box; dragging does not
        ImGui.SliderFloat( id, ref value, min, max, ImGui.GetIO().KeyCtrl || ImGui.GetIO().WantTextInput ? "%.2f" : " ", log ? ImGuiSliderFlags.Logarithmic : 0 );
        var done = ImGui.IsItemDeactivatedAfterEdit();
        var changed = value != none;
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var text = value.ToString( format, System.Globalization.CultureInfo.InvariantCulture );
        ImGui.SetCursorPosX( ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize( text ).X );
        ImGui.TextColored( changed ? Gui.AeCyan : Modern.Grey, text );
        if( !done ) return;
        if( changed ) apply();
        value = none;
    }

    private bool Press( string text, string help ) {
        ImGui.SameLine();
        var hit = Gui.Button( text );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( help );
        return hit;
    }

    private void LookPage() {
        Change( "色相¦Hue", "##hue", ref Hue, 0, -180, 180, "+0°;-0°;0°", false, () => selection.Batch.Recolor( Hue, 1, 1, 1 ) );
        Change( "饱和度¦Saturation", "##sat", ref Saturation, 1, 0, 2, "×0.00", false, () => selection.Batch.Recolor( 0, Saturation, 1, 1 ) );
        Change( "亮度¦Brightness", "##bri", ref Brightness, 1, 0, 4, "×0.00", false, () => selection.Batch.Recolor( 0, 1, Brightness, 1 ) );
        Change( "不透明度¦Opacity", "##alpha", ref Alpha, 1, 0, 2, "×0.00", false, () => selection.Batch.Recolor( 0, 1, 1, Alpha ) );
        const string all = "全部改成这个颜色¦Use this colour";
        Field( "整体颜色¦One colour", "选中的节点都改成同一个颜色，明暗变化保留¦One colour for the selection; its light and dark stay" );
        if( Gui.ColorEdit3( "##tint", ref Tint, ImGuiColorEditFlags.NoInputs ) ) TintTyped = true;
        if( Press( all, "先点左边的色块选颜色¦Pick the colour with the swatch at the left" ) ) { selection.Batch.Tint( Tint ); TintTyped = false; }
        Field( "混合方式¦Blending", "只对粒子有效¦Particles only" );
        var now = selection.Active is AvfxParticle bp && bp.DrawModeType.IsAssigned() ? Gui.Choice( bp.DrawModeType.Value ) ?? bp.DrawModeType.Value.ToString() : "选择…¦Choose…";
        if( Gui.BeginCombo( "##blend", now ) ) {
            foreach( var mode in Enum.GetValues<DrawMode>() ) if( Gui.Selectable( Gui.Choice( mode ) ?? mode.ToString() ) ) selection.Batch.Blend( mode );
            ImGui.EndCombo();
        }
    }

    private void TimePage() {
        Change( "播放速度¦Speed", "##speed", ref Speed, 1, 0.1f, 5, "×0.00", true, () => selection.Batch.Speed( Speed ) );
        const string delay = "推迟¦Delay", stagger = "错开¦Stagger";
        Field( "推迟帧数¦Delay by", "选中的节点晚这么多帧才出现，负数提前¦The selection starts this many frames later; negative is earlier", delay );
        Gui.InputInt( "##delay", ref Delay );
        if( Press( delay, "全部一起推迟¦All of them, by the same amount" ) ) { if( Delay != 0 ) selection.Batch.Delay( Delay ); Delay = 0; }
        Field( "每个错开¦Stagger by", "循环的关键帧整体偏移；选中多个时，每个比前一个多偏这么多帧¦Moves looping keys round; each node by this much more than the one before", stagger );
        Gui.InputInt( "##stagger", ref Stagger );
        if( Press( stagger, "只对循环的关键帧有效¦Looping keys only" ) ) { if( !selection.Batch.Offset( Stagger ) ) selection.Say( "没有循环的曲线，或帧数是 0¦No looping curves, or 0 frames" ); else Stagger = 0; }
        // These two are what the node has: a new number counts as soon as it is entered
        Field( "结束帧¦End frame", "时间轴里播放选中项的条目，都在这一帧结束。填好就生效¦The timeline entries that play the selection end at this frame. Counts once entered" );
        if( Gui.InputInt( "##endframe", ref EndFrame ) ) EndTyped = true;
        if( ImGui.IsItemDeactivatedAfterEdit() ) {
            if( !selection.Batch.End( EndFrame, -1 ) ) selection.Say( "没有播放它们的时间轴条目¦No timeline entry plays them" );
            EndTyped = false;
        }
        Field( "寿命（帧）¦Life (frames)", "粒子和发射器存在多少帧，-1 = 一直存在。填好就生效¦How long particles and emitters last; -1 for ever. Counts once entered" );
        if( VfxEditor.Standalone.Editor.Scrub.Float( "##life", ref Life, "%.0f" ) ) LifeTyped = true;
        if( LifeTyped && !ImGui.IsAnyItemActive() ) { selection.Batch.End( -1, Life ); LifeTyped = false; }
    }

    private void PlacePage() {
        Change( "大小¦Size", "##size", ref Size, 1, 0.1f, 5, "×0.00", true, () => selection.Movable.Scale( new Vector3( Size ) ) );
        // Every key of the curve moves by the same amount
        Field( "整体偏移¦Shift", "所有关键帧都加上同样的 xyz，动画形状不变¦Adds the same xyz to every key; the motion keeps its shape" );
        string[] whats = ["位置（米）¦Position (m)", "旋转（度）¦Rotation (°)", "缩放¦Scale"];
        if( Gui.BeginCombo( "##offsetwhat", whats[OffsetWhat] ) ) {
            for( var i = 0; i < whats.Length; i++ ) if( Gui.Selectable( whats[i], i == OffsetWhat ) ) OffsetWhat = i;
            ImGui.EndCombo();
        }
        const string add = "加上¦Add";
        Field( "X / Y / Z", "", add );
        VfxEditor.Standalone.Editor.Scrub.Float3( "##offsetby", ref OffsetBy );
        if( Press( add, "所有关键帧都加上这个 xyz¦Adds this xyz to every key" ) ) {
            if( !selection.Batch.AddToKeys( OffsetWhat, OffsetBy ) ) selection.Say( "选粒子、发射器或灯光¦Select particles, emitters or lights" );
            OffsetBy = Vector3.Zero;
        }
        Field( "自动动画¦Motion", "" );
        if( Gui.Button( "绕圈运动…¦Go round…" ) ) Gui.OpenPopup( "##circle" );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "自动写关键帧：按半径和速度转圈¦Writes the keys to go round, by radius and speed" );
        if( ImGui.BeginPopup( "##circle" ) ) {
            if( ShapePanel.DrawOrbit( Circle, null ) && !selection.Batch.Circle( Circle, Spread ) ) selection.Say( "选粒子、发射器或灯光¦Select particles, emitters or lights" );
            if( selection.Nodes.Count > 1 ) Gui.Checkbox( "沿圆周均匀分布¦Spread evenly round the circle", ref Spread );
            ImGui.EndPopup();
        }
    }
}
