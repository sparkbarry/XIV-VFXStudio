using System.Diagnostics;
using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Effects that play while a piece of gear is worn, with SlotFX: the gear, the layers (effects from the editors or from disk),
/// a model of its own if wanted, written as the project SlotFX's Studio makes the .pmp from. The finished .pmp comes back
/// into the pack as an option.
/// </summary>
internal sealed class SlotFxWindow( nint owner, Func<List<(string Name, string Source, byte[] Data)>> effects, Func<string, byte[]?> find, Action<string, string> openFile, Func<List<(string Place, string Target, byte[] Data)>> edited, Action<string> addProduct ) {
    public const string Title = "SlotFX 装备特效¦SlotFX gear effects###SlotFx";
    public bool IsOpen;
    /// <summary>Drawn as a page of the pack (see <see cref="Page"/>) instead of in a window of its own.</summary>
    public bool Inside;

    private static string Draft => Path.Combine( ModPack.Folder, "slotfx.zip" );
    private SlotFx.Project? Loaded;
    private SlotFx.Project Project { get => Loaded ??= LoadDraft(); set => Loaded = value; }
    private readonly List<SlotFx.Project> Undo = [], Redo = [];
    private SlotFx.Project? Before; // as it was after the last change
    private string Now = "";
    private bool Dirty;
    private List<ModPack.Problem> Problems = [];

    private string Query = "", Status = "", Written = "", LastQuery = "\0", LastSlot = "";
    private bool StatusBad;
    private List<SlotFx.Gear> Found = [];
    private Task<List<SlotFx.Gear>>? Reading;
    private readonly HashSet<SlotFx.Layer> Unfolded = [];
    private readonly Dictionary<string, string> Opened = new( StringComparer.OrdinalIgnoreCase ); // local copy → the project's file
    private List<(string Place, string Target, byte[] Data)> Edits = [];
    private double EditsAt;
    private int HoveredFrame;

    private static float S => ImGuiHelpers.GlobalScale;

    private void Say( string text, bool bad = false ) => (Status, StatusBad, Written) = (PackWindow.Plain( text ), bad, "");

    private static SlotFx.Project LoadDraft() {
        try { if( File.Exists( Draft ) ) return SlotFx.Open( Draft ); }
        catch( Exception e ) { Dalamud.Error( e, "SlotFX draft" ); }
        return Fresh();
    }

    /// <summary>A new project; the identifier only has to differ from every other work, so nobody needs to think of one.</summary>
    private static SlotFx.Project Fresh() => new() { Id = $"fx.{Guid.NewGuid().ToString( "N" )[..8]}" };

    // ===== Changes =====

    private static string Words( SlotFx.Project project ) => project.ToJson().ToString() + string.Join( ",", project.Files.Values.Select( f => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode( f ) ) );

    private void Settle() {
        if( Before == null ) (Before, Now, Problems) = (Project.Clone(), Words( Project ), Project.Check());
        if( !Dirty ) return;
        Dirty = false;
        if( Words( Project ) is var after && after == Now ) return;
        Undo.Add( Before );
        if( Undo.Count > 60 ) Undo.RemoveAt( 0 );
        Redo.Clear();
        Changed( after );
    }

    private void Changed( string words ) {
        (Before, Now, Problems) = (Project.Clone(), words, Project.Check());
        try { Project.Write( Draft ); }
        catch( Exception e ) { Dalamud.Error( e, "SlotFX draft" ); }
    }

    private bool Change( Action action ) {
        Settle();
        var before = Project.Clone();
        try { action(); }
        catch( Exception e ) {
            Project = before; // half a change is none
            Say( e.Message, true );
            return false;
        }
        Dirty = true;
        Settle();
        return true;
    }

    private void Step( List<SlotFx.Project> from, List<SlotFx.Project> to ) {
        Settle();
        if( from.Count == 0 ) return;
        to.Add( Before! );
        Project = from[^1].Clone();
        from.RemoveAt( from.Count - 1 );
        Changed( Words( Project ) );
    }

    // ===== Files =====

    private byte[]? Find( string path ) => Project.Textures.TryGetValue( path, out var own ) && Project.Files.TryGetValue( own, out var data ) ? data : find( path );

    public void OpenProject( string path ) => Change( () => {
        Project = SlotFx.Open( path );
        Say( $"已打开工程 {Project.Name}¦Opened {Project.Name}" );
    } );

    private void AddLayer( string name, byte[] data ) {
        if( !Change( () => Unfolded.Add( Project.Add( name, data, Find ) ) ) ) return;
        if( Project.Name.Length == 0 ) { Project.Name = Path.GetFileNameWithoutExtension( name ); Dirty = true; Settle(); }
        Say( $"已加入 {Path.GetFileName( name )}¦Added {Path.GetFileName( name )}" );
    }

    public bool TakeDrop( string path ) {
        if( !IsOpen || !Gui.Modern || ImGui.GetFrameCount() - HoveredFrame > 3 || Directory.Exists( path ) ) return false;
        switch( Path.GetExtension( path ).ToLowerInvariant() ) {
            case ".avfx": AddLayer( path, File.ReadAllBytes( path ) ); return true;
            case ".glb": TakeModel( path ); return true;
            case ".zip": OpenProject( path ); return true;
            case ".json" when Path.GetFileName( path ) == "effect.json": OpenProject( path ); return true;
            case ".pmp": addProduct( path ); return true;
            default: return false;
        }
    }

    private void TakeModel( string path ) => Change( () => {
        var data = File.ReadAllBytes( path );
        var glb = SlotFx.ReadGlb( data ) ?? throw new InvalidDataException( Gui.T( "不是能读的 GLB 文件¦Not a GLB that can be read" ) );
        Project.Files["model.glb"] = data;
        Project.Glb = "model.glb";
        TakeMotion( glb.Animations.FirstOrDefault() );
    } );

    private void TakeMotion( (string Name, double Seconds) motion ) {
        Project.Animation = motion.Name ?? "";
        if( motion.Seconds > 0 ) Project.LoopFrames = Math.Max( 1, ( int )Math.Ceiling( motion.Seconds * Project.Fps - 1e-3 ) );
    }

    private void OpenLayer( SlotFx.Layer layer ) {
        if( layer.FromGame ) { openFile( "", layer.File[5..] ); return; }
        if( Project.DataOf( layer ) is not { } data ) return;
        var local = "";
        try {
            foreach( var (path, own) in Project.Textures ) if( Project.Files.TryGetValue( own, out var texture ) ) GameOverlay.AddMade( path, ModPack.PathOf( ModPack.Keep( texture, path ) ) );
            local = Path.Combine( StudioPathsOpen(), string.Concat( layer.Name.Trim().Select( c => Path.GetInvalidFileNameChars().Contains( c ) ? '_' : c ) ) + ".avfx" );
            File.WriteAllBytes( local, data );
        }
        catch( Exception e ) { Say( e.Message, true ); return; }
        Opened[local] = layer.File;
        openFile( local, "" );
    }

    private static string StudioPathsOpen() => Directory.CreateDirectory( Path.Combine( ModPack.Folder, "open", $"slotfx-{Environment.TickCount64:x}" ) ).FullName;

    // ===== Drawing =====

    public void Draw() {
        if( !IsOpen || Inside ) return;
        ImGui.SetNextWindowSize( new Vector2( 620, 760 ) * S, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) Page();
        ImGui.End();
    }

    /// <summary>The four steps, in whatever window is being drawn.</summary>
    public void Page() {
        if( !ImGui.IsAnyItemActive() ) Settle();
        {
            if( ImGui.IsWindowHovered( ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) ) HoveredFrame = ImGui.GetFrameCount();
            if( ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) && ImGui.GetIO().KeyCtrl && !ImGui.IsAnyItemActive() && Playback.LastUndoFrame != ImGui.GetFrameCount() ) {
                if( ImGui.IsKeyPressed( ImGuiKey.Z ) ) { Playback.LastUndoFrame = ImGui.GetFrameCount(); Step( Undo, Redo ); }
                if( ImGui.IsKeyPressed( ImGuiKey.Y ) ) { Playback.LastUndoFrame = ImGui.GetFrameCount(); Step( Redo, Undo ); }
            }
            Toolbar();
            Notes();
            if( ImGui.BeginChild( "##body" ) ) {
                var wrong = Problems.Where( p => p.Error ).ToList();
                var named = Project.Name.Trim().Length is > 0 and <= 64;
                Section( "1", $"放什么光效  {Project.Layers.Count} / {SlotFx.MostLayers}¦Effects  {Project.Layers.Count} / {SlotFx.MostLayers}", !Project.Empty && !wrong.Any( p => p.Where.Length > 0 ), Layers );
                Section( "2", "穿上什么时出现¦The gear that starts it", Project.Model > 0 && ( !Project.Weapon || Project.Body > 0 ), Gear );
                Section( "3", "起个名字¦Give it a name", named, About );
                Section( "4", "做成模组¦Make the mod", false, Finish );
            }
            ImGui.EndChild();
        }
    }

    /// <summary>One step; its number turns into a green tick once it is done.</summary>
    private static void Section( string number, string name, bool done, Action body ) {
        Modern.Card( $"##section{number}", () => {
            var at = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            var r = ImGui.GetTextLineHeight() * 0.62f;
            var middle = at + new Vector2( r, ImGui.GetTextLineHeight() / 2 );
            var mark = done ? FontAwesomeIcon.Check.ToIconString() : number;
            draw.AddCircleFilled( middle, r, ImGui.GetColorU32( done ? Modern.Green with { W = 0.75f } : Modern.Blue ) );
            draw.AddText( middle - ImGui.CalcTextSize( mark ) / 2, 0xFFFFFFFF, mark );
            ImGui.SetCursorPosX( ImGui.GetCursorPosX() + r * 2 + 8 * S );
            Gui.TextUnformatted( name );
            ImGui.Spacing();
            body();
        } );
        ImGui.Spacing();
    }

    private void Toolbar() {
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "打开工程…¦Open a project…" ) && NativeDialogs.OpenFile( owner, "SlotFX 工程¦SlotFX project", "*.zip;effect.json" ) is { } path ) OpenProject( path );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "SlotFX 编辑器导出的工程 ZIP，或文件夹里的 effect.json¦A project ZIP from SlotFX's editor, or a folder's effect.json" );
        Modern.Flow( "新建¦New", true );
        if( Modern.Secondary( FontAwesomeIcon.FileAlt, "新建¦New", !Project.Empty || Project.Name.Length > 0 ) ) { Change( () => Project = Fresh() ); Say( "已新建，点撤销可找回之前的¦A new one; Undo brings the last one back" ); }
        foreach( var (icon, from, to, tip) in new[] { (FontAwesomeIcon.Undo, Undo, Redo, "撤销¦Undo"), (FontAwesomeIcon.Redo, Redo, Undo, "重做¦Redo") } ) {
            Modern.Flow( 30 * S );
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 3 * S );
            ImGui.BeginDisabled( from.Count == 0 );
            if( Modern.Icon( icon, tip, tip ) ) Step( from, to );
            ImGui.EndDisabled();
        }
        ImGui.Spacing();
    }

    private void Notes() {
        if( Status.Length > 0 ) {
            Modern.Card( "##status", () => {
                var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                ImGui.TextColored( StatusBad ? Modern.Red : Modern.Green, ( StatusBad ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.CheckCircle ).ToIconString() );
                ImGui.SameLine();
                ImGui.PushTextWrapPos( right - 30 * S );
                ImGui.TextUnformatted( Status );
                ImGui.PopTextWrapPos();
                ImGui.SameLine( right - 24 * S );
                if( Modern.Icon( FontAwesomeIcon.Times, "关闭¦Close", "status" ) ) Status = "";
                if( Written.Length > 0 && File.Exists( Written ) && Gui.SmallButton( "打开所在文件夹¦Open folder" ) ) Process.Start( new ProcessStartInfo( "explorer.exe", $"/select,\"{Written}\"" ) { UseShellExecute = true } );
            }, 0, StatusBad ? Modern.Red : null );
            ImGui.Spacing();
        }
        if( Opened.Count > 0 && ImGui.GetTime() >= EditsAt && !ImGui.IsAnyItemActive() ) {
            try { Edits = edited(); }
            catch( Exception e ) { Dalamud.Error( e, "Edited files" ); Edits = []; }
            EditsAt = ImGui.GetTime() + 1.5;
        }
        var back = Edits.Where( e => Opened.TryGetValue( e.Place, out var file ) && Project.Files.TryGetValue( file, out var data ) && !data.AsSpan().SequenceEqual( e.Data ) && Project.Layers.Any( l => l.File == file ) ).ToList();
        if( back.Count == 0 ) return;
        Modern.Card( "##back", () => {
            Modern.Hint( FontAwesomeIcon.PencilAlt, $"{string.Join( "、", back.Select( b => Project.Layers.Find( l => l.File == Opened[b.Place] )!.Name ) )} 已在编辑器里改过¦{string.Join( ", ", back.Select( b => Project.Layers.Find( l => l.File == Opened[b.Place] )!.Name ) )} edited since" );
            if( Modern.Secondary( FontAwesomeIcon.Sync, "更新到工程¦Update the project" ) ) Change( () => {
                foreach( var e in back ) {
                    var file = Opened[e.Place];
                    var layers = Project.Layers.Where( l => l.File == file ).ToList();
                    Project.Put( layers[0], e.Data, Find );
                    foreach( var other in layers.Skip( 1 ) ) other.File = layers[0].File; // layers that shared the file still do
                    Opened[e.Place] = layers[0].File;
                }
                EditsAt = 0;
                Say( "已更新¦Updated" );
            } );
        }, 0, Modern.Blue );
        ImGui.Spacing();
    }

    private static void Label( string text, string help = "" ) {
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( text );
        if( help.Length > 0 && ImGui.IsItemHovered() ) Gui.SetTooltip( help );
        ImGui.SameLine( 96 * S );
        ImGui.SetNextItemWidth( MathF.Min( 340 * S, ImGui.GetContentRegionAvail().X ) );
    }

    private void About() {
        Label( "名称¦Name" );
        if( Gui.InputTextWithHint( "##name", "例如 星潮鳐¦e.g. Star ray", ref Project.Name, 64 ) ) Dirty = true;
        if( !Gui.CollapsingHeader( "标识和版本（一般不用改）¦Identifier and version (usually fine as they are)", Problems.Any( p => p.Error && ( p.Message.StartsWith( Gui.T( "标识¦The identifier" ) ) || p.Message.StartsWith( Gui.T( "版本号¦The version" ) ) ) ) ? ImGuiTreeNodeFlags.DefaultOpen : 0 ) ) return;
        Label( "标识¦Identifier", "区分不同作品，用自己的前缀，例如 myname.ray。小写字母开头¦Tells works apart; use a prefix of your own, like myname.ray. Starts with a small letter" );
        if( Gui.InputTextWithHint( "##id", "myname.effect", ref Project.Id, 40 ) ) { Project.Id = Project.Id.ToLowerInvariant().Replace( ' ', '_' ); Dirty = true; }
        Label( "版本¦Version" );
        ImGui.SetNextItemWidth( 120 * S );
        if( Gui.InputTextWithHint( "##version", "1.0.0", ref Project.Version, 24 ) ) Dirty = true;
    }

    private void Gear() {
        if( Reading == null ) Reading = Task.Run( SlotFx.AllGear );
        var all = Reading.IsCompletedSuccessfully ? Reading.Result : [];
        if( Project.Model > 0 ) {
            var name = all.Find( g => g.Slot == Project.Slot && g.Model == Project.Model && g.Body == Project.Body && ( Project.Variant == null || g.Variant == Project.Variant ) )?.Name;
            Modern.Chip( $"{SlotFx.SlotName( Project.Slot )} · {( name != null ? name + " · " : "" )}{Project.Model}{( Project.Weapon ? $"/{Project.Body}" : "" )}{( Project.Variant is { } v ? $"/{v}" : Gui.T( " · 全部配色¦ · every variant" ) )}", Modern.Orchid, FontAwesomeIcon.Star );
            ImGui.Spacing();
        }
        Label( "部位¦Slot" );
        ImGui.SetNextItemWidth( 150 * S );
        if( ImGui.BeginCombo( "##slot", SlotFx.SlotName( Project.Slot ) ) ) {
            foreach( var (id, name) in SlotFx.Slots.Where( s => s.Id != "standing" ) ) if( Gui.Selectable( name, id == Project.Slot ) && id != Project.Slot ) Change( () => Project.Trigger( id, Project.Model, Project.Body, Project.Variant ) );
            ImGui.EndCombo();
        }
        if( Project.Slot != "facewear" ) {
            Label( "搜装备¦Find gear" );
            Gui.InputTextWithHint( "##gear", Reading.IsCompleted ? "装备名或物品 ID¦Name or item ID" : "正在读取装备表…¦Reading the gear list…", ref Query, 64 );
            if( (Query, Project.Slot + all.Count) != (LastQuery, LastSlot) ) {
                (LastQuery, LastSlot) = (Query, Project.Slot + all.Count);
                var words = Query.Trim();
                Found = words.Length == 0 ? [] : [.. all.Where( g => g.Slot == Project.Slot && ( g.Name.Contains( words, StringComparison.OrdinalIgnoreCase ) || g.Id.ToString() == words ) ).Take( 60 )];
            }
            if( Query.Trim().Length > 0 && all.Count > 0 ) {
                if( Found.Count == 0 ) Gui.TextDisabled( "这个部位没有这样的装备¦No such gear for this slot" );
                else if( ImGui.BeginListBox( "##found", new Vector2( -1, ImGui.GetTextLineHeightWithSpacing() * MathF.Min( 6.3f, Found.Count + 0.5f ) ) ) ) {
                    foreach( var gear in Found ) {
                        var on = gear.Model == Project.Model && gear.Body == Project.Body && ( Project.Variant ?? gear.Variant ) == gear.Variant;
                        if( ImGui.Selectable( $"{gear.Name}##{gear.Id}", on ) ) { Change( () => Project.Trigger( gear.Slot, gear.Model, gear.Body, gear.Variant ) ); Query = ""; }
                        var number = $"{gear.Model}{( Project.Weapon ? $"/{gear.Body}" : "" )}/{gear.Variant}";
                        ImGui.SameLine( ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - ImGui.CalcTextSize( number ).X );
                        ImGui.TextDisabled( number );
                    }
                    ImGui.EndListBox();
                }
            }
        }
        else Modern.Hint( "面部配饰要手填编号：在游戏里戴上它，打开 /slotfx → 更多 → 当前外观 查看。¦Facewear is entered by number: wear it in the game and look at /slotfx, More, Current appearance." );
        if( Project.Slot != "facewear" && !Gui.CollapsingHeader( "按编号填、只限某个配色¦By number, or one variant only" ) ) return;
        Label( "编号¦Numbers", "模型号 / 部件号（武器）/ 变体¦Model / body (weapons) / variant" );
        ImGui.SetNextItemWidth( 72 * S );
        var model = Project.Model;
        if( ImGui.InputInt( "##model", ref model, 0 ) ) { Project.Trigger( Project.Slot, Math.Clamp( model, 0, 9999 ), Project.Body, Project.Variant ); Dirty = true; }
        if( Project.Weapon ) {
            ImGui.SameLine( 0, 4 * S );
            ImGui.SetNextItemWidth( 60 * S );
            if( ImGui.InputInt( "##body", ref Project.Body, 0 ) ) Dirty = true;
        }
        ImGui.SameLine( 0, 4 * S );
        var every = Project.Variant == null;
        var variant = Project.Variant ?? 0;
        ImGui.BeginDisabled( every );
        ImGui.SetNextItemWidth( 52 * S );
        if( ImGui.InputInt( "##variant", ref variant, 0 ) ) { Project.Variant = Math.Clamp( variant, 0, 255 ); Dirty = true; }
        ImGui.EndDisabled();
        ImGui.SameLine( 0, 10 * S );
        if( Gui.Checkbox( "全部配色¦Every variant", ref every ) ) Change( () => Project.Variant = every ? null : 1 );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "同一个模型的其他配色也会触发¦Other gear with the same model starts it too" );
    }

    private void Layers() {
        if( Modern.Primary( FontAwesomeIcon.Plus, "加入正在编辑的特效¦Add an open effect", Modern.Blue, Project.Layers.Count < SlotFx.MostLayers ) ) {
            var open = effects();
            if( open.Count == 0 ) Say( "编辑器里没有打开特效。先打开或新建一个 .avfx，或用“添加文件”¦No effect is open. Open or make an .avfx first, or use \"Add files\"", true );
            else if( open.Count == 1 ) AddLayer( open[0].Name, open[0].Data );
            else { OpenEffects = open; ImGui.OpenPopup( "###effects" ); }
        }
        if( ImGui.BeginPopup( "###effects" ) ) {
            foreach( var (name, source, data) in OpenEffects ) if( ImGui.Selectable( $"{name}   {source}##{source}" ) ) AddLayer( name, data );
            ImGui.EndPopup();
        }
        Modern.Flow( "添加文件…¦Add files…", true );
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "添加文件…¦Add files…", Project.Layers.Count < SlotFx.MostLayers ) ) foreach( var file in NativeDialogs.OpenFiles( owner, "特效¦Effects", "*.avfx" ) ) AddLayer( file, File.ReadAllBytes( file ) );
        Modern.Hint( "特效自己的贴图会一起带上，路径自动改成 SlotFX 要求的样子。¦The effect's own textures come along, under the paths SlotFX asks for." );
        ImGui.Spacing();
        var nodes = SlotFx.ReadGlb( Project.Files.GetValueOrDefault( Project.Glb ) )?.Nodes ?? [];
        foreach( var (layer, i) in Project.Layers.Select( ( l, i ) => (l, i) ).ToList() ) {
            ImGui.PushID( i );
            var problems = Problems.Where( p => p.Where == layer.Name ).ToList();
            var icon = ImGui.CalcTextSize( FontAwesomeIcon.TrashAlt.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2;
            var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
            ImGui.SetNextItemOpen( Unfolded.Contains( layer ) );
            ImGui.PushStyleColor( ImGuiCol.Header, Gui.AeCardBg );
            if( problems.Count > 0 ) ImGui.PushStyleColor( ImGuiCol.Text, problems.Any( p => p.Error ) ? Modern.Red : Modern.Amber );
            var shown = ImGui.CollapsingHeader( $"{i + 1}  {layer.Name}###layer", ImGuiTreeNodeFlags.AllowOverlap );
            if( problems.Count > 0 ) ImGui.PopStyleColor();
            ImGui.PopStyleColor();
            if( ImGui.IsItemToggledOpen() ) { if( !Unfolded.Remove( layer ) ) Unfolded.Add( layer ); }
            ImGui.SameLine();
            ImGui.SetCursorPosX( right - icon * 3 );
            if( Modern.Icon( FontAwesomeIcon.PencilAlt, "在特效编辑器里打开，改完可以更新回来¦Open in the effect editor; the changes can come back", "open", Modern.Blue ) ) OpenLayer( layer );
            ImGui.SameLine( 0, 0 );
            ImGui.BeginDisabled( i == 0 );
            if( Modern.Icon( FontAwesomeIcon.ArrowUp, "上移¦Move up", "up" ) ) Change( () => Project.Layers.Reverse( i - 1, 2 ) );
            ImGui.EndDisabled();
            ImGui.SameLine( 0, 0 );
            var gone = Modern.Icon( FontAwesomeIcon.TrashAlt, "移除这一层¦Remove the layer", "remove" );
            if( shown && !gone ) LayerFields( layer, nodes, problems );
            ImGui.PopID();
            if( !gone ) continue;
            Change( () => Project.Layers.RemoveAt( i ) );
            break;
        }
        Model();
    }
    private List<(string Name, string Source, byte[] Data)> OpenEffects = [];

    private void LayerFields( SlotFx.Layer layer, List<string> nodes, List<ModPack.Problem> problems ) {
        ImGui.Indent( 8 * S );
        foreach( var p in problems ) Modern.Hint( p.Error ? FontAwesomeIcon.TimesCircle : FontAwesomeIcon.ExclamationTriangle, PackWindow.Plain( p.Message ), p.Error ? Modern.Red : Modern.Amber );
        if( Project.DataOf( layer ) is { } data ) {
            var facts = SlotFx.Look( data );
            var own = facts.Textures.Count( Project.Textures.ContainsKey );
            Gui.TextDisabled( $"{facts.Particles} 个粒子 · {facts.Emitters} 个发射器 · {facts.Textures.Count} 张贴图（自带 {own}）¦{facts.Particles} particles · {facts.Emitters} emitters · {facts.Textures.Count} textures ({own} its own)" );
        }
        Label( "名称¦Name" );
        if( ImGui.InputText( "##layername", ref layer.Name, 48 ) ) Dirty = true;
        if( layer.Attachment is { } id ) Modern.Hint( FontAwesomeIcon.Link, $"沿用原挂点 {id}，跟着 {layer.Target}。请在 SlotFX 的编辑器里调整。¦Tied to the bind point {id} at {layer.Target}; change it in SlotFX's editor." );
        else {
            Label( "跟随¦Follows" );
            var words = layer.Target.StartsWith( "model/" ) ? $"{Gui.T( "模型的¦The model's " )} {layer.Target[6..]}" : Gui.T( layer.Follow == "actor" ? "角色（转身时一起转）¦The character, turning too" : "角色脚下的位置¦The character's place only" );
            if( ImGui.BeginCombo( "##follow", words, ImGuiComboFlags.HeightLarge ) ) {
                void Pick( string text, string follow, string target ) { if( Gui.Selectable( text, layer.Follow == follow && layer.Target == target ) ) Change( () => { (layer.Follow, layer.Target) = (follow, target); if( target != "n_root" ) layer.Start = Math.Max( 0, layer.Start ); } ); }
                Pick( "角色（转身时一起转）¦The character, turning too", "actor", "n_root" );
                Pick( "角色脚下的位置¦The character's place only", "point", "n_root" );
                if( nodes.Count > 0 ) Gui.SeparatorText( "模型的骨骼¦The model's bones" );
                foreach( var node in nodes ) Pick( node, "point", $"model/{node}" );
                ImGui.EndCombo();
            }
            Label( "开始帧¦Starts at", "相对模型动画第 0 帧；负数表示提前开始¦From the model's frame 0; negative starts earlier" );
            ImGui.SetNextItemWidth( 110 * S );
            if( ImGui.InputInt( "##start", ref layer.Start ) ) Dirty = true;
            Label( "重复¦Repeats", "0 = 由特效自己循环。填帧数 = 每隔这么久重新播一次¦0 lets the effect loop by itself; a number plays it again every so many frames" );
            ImGui.SetNextItemWidth( 110 * S );
            if( ImGui.InputInt( "##repeat", ref layer.Repeat ) ) { layer.Repeat = Math.Max( 0, layer.Repeat ); Dirty = true; }
            ImGui.SameLine();
            Gui.TextDisabled( layer.Repeat == 0 ? "特效自己循环¦loops by itself" : $"每 {layer.Repeat / ( float )Math.Max( 1, Project.Fps ):0.##} 秒¦every {layer.Repeat / ( float )Math.Max( 1, Project.Fps ):0.##} s" );
            Label( "播完后¦At the end" );
            if( Gui.Checkbox( "下一轮再播¦Plays again next round", ref layer.Restart ) ) { Dirty = true; }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "只想在穿上时播一次就取消勾选¦Untick for an effect that plays only once" );
        }
        ImGui.Unindent( 8 * S );
        ImGui.Dummy( new Vector2( 0, 4 * S ) );
    }

    private void Model() {
        ImGui.Spacing();
        if( !Gui.CollapsingHeader( "加一个会动的道具模型（可选）¦A moving model as well (optional)", Project.Glb.Length > 0 ? ImGuiTreeNodeFlags.DefaultOpen : 0 ) ) return;
        if( Project.Glb.Length == 0 ) {
            if( Modern.Secondary( FontAwesomeIcon.Cube, "选择 GLB…¦Choose a GLB…" ) && NativeDialogs.OpenFile( owner, "模型¦Model", "*.glb" ) is { } path ) TakeModel( path );
            Modern.Hint( "带骨骼和动画的道具，例如绕着人游的鱼。在 Blender 里导出 glTF 2.0 的 GLB，贴图一起打进去。只做光效就跳过这一步。¦A prop with bones and animation, like a fish that swims around. Export a glTF 2.0 GLB from Blender with its textures inside. Skip this for effects alone." );
        }
        else {
            var glb = SlotFx.ReadGlb( Project.Files.GetValueOrDefault( Project.Glb ) );
            Modern.Chip( $"{Path.GetFileName( Project.Glb )} · {( Project.Files.GetValueOrDefault( Project.Glb )?.Length ?? 0 ) / 1048576.0:0.##} MB · {glb?.Nodes.Count ?? 0} 个节点¦{Path.GetFileName( Project.Glb )} · {( Project.Files.GetValueOrDefault( Project.Glb )?.Length ?? 0 ) / 1048576.0:0.##} MB · {glb?.Nodes.Count ?? 0} nodes", Modern.Amber, FontAwesomeIcon.Cube );
            Modern.Flow( 80 * S );
            if( Gui.SmallButton( "更换…¦Change…" ) && NativeDialogs.OpenFile( owner, "模型¦Model", "*.glb" ) is { } path ) TakeModel( path );
            ImGui.SameLine();
            if( Gui.SmallButton( "去掉¦Remove" ) ) Change( () => { (Project.Glb, Project.Animation) = ("", ""); foreach( var l in Project.Layers.Where( l => l.Target.StartsWith( "model/" ) ) ) l.Target = "n_root"; } );
            if( glb?.Animations.Count > 0 ) {
                Label( "动画¦Animation" );
                if( ImGui.BeginCombo( "##motion", Project.Animation.Length > 0 ? Project.Animation : glb.Animations[0].Name ) ) {
                    foreach( var motion in glb.Animations ) if( ImGui.Selectable( $"{motion.Name}   {motion.Seconds:0.##} s", motion.Name == Project.Animation ) ) Change( () => TakeMotion( motion ) );
                    ImGui.EndCombo();
                }
            }
        }
        if( Project.Glb.Length == 0 && Project.Layers.All( l => l.Repeat == 0 && l.Start == 0 ) ) return;
        Label( "一轮长度¦One round", "模型动画和重复播放按它循环¦The model's animation and the repeats go round in this" );
        ImGui.SetNextItemWidth( 110 * S );
        if( ImGui.InputInt( "##loop", ref Project.LoopFrames ) ) { Project.LoopFrames = Math.Max( 1, Project.LoopFrames ); Dirty = true; }
        ImGui.SameLine();
        Gui.TextDisabled( $"帧，每秒¦frames at" );
        ImGui.SameLine();
        ImGui.SetNextItemWidth( 60 * S );
        if( ImGui.InputInt( "##fps", ref Project.Fps, 0 ) ) { Project.Fps = Math.Clamp( Project.Fps, 1, 120 ); Dirty = true; }
        ImGui.SameLine();
        Gui.TextDisabled( $"帧，共 {Project.LoopFrames / ( float )Project.Fps:0.##} 秒¦a second: {Project.LoopFrames / ( float )Project.Fps:0.##} s" );
    }

    private void Finish() {
        foreach( var p in Problems.Where( p => p.Where.Length == 0 || p.Error ).Take( 12 ).Reverse() ) Modern.Hint( Project.Empty ? FontAwesomeIcon.ArrowRight : p.Error ? FontAwesomeIcon.TimesCircle : FontAwesomeIcon.ExclamationTriangle, $"{( p.Where.Length > 0 ? p.Where + "：" : "" )}{PackWindow.Plain( p.Message )}", Project.Empty ? Modern.Grey : p.Error ? Modern.Red : Modern.Amber );
        ImGui.Spacing();
        var ready = !Dirty && Problems.All( p => !p.Error );
        if( !ready && Project.Empty ) return;
        if( Modern.Primary( FontAwesomeIcon.FileExport, "导出工程 ZIP…¦Export the project ZIP…", Modern.Blue, ready ) && NativeDialogs.SaveFile( owner, "SlotFX 工程¦SlotFX project", "zip", Project.Name ) is { } path ) Export( path );
        Modern.Hint( "把 ZIP 拖进 SlotFX Studio（制作 Penumbra 模组.cmd），填作者名，点“导出 PMP”。¦Drop the ZIP on SlotFX Studio, enter the author and export the PMP." );
        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.FileImport, "把成品 PMP 加为选项…¦Add the finished PMP as an option…" ) && NativeDialogs.OpenFile( owner, "SlotFX 成品¦Finished SlotFX mod", "*.pmp" ) is { } pmp ) addProduct( pmp );
        Modern.Hint( "几个款式就加几次，它们会放进同一个单选组，玩家在 Penumbra 里切换。¦Add one for each style: they go into one single choice to switch in Penumbra." );
        ImGui.Spacing();
        Modern.Hint( FontAwesomeIcon.InfoCircle, "玩家也要装 SlotFX 插件才能看到。PMP 由 SlotFX 自己的工具生成，这里不改动它的内部文件。¦Players need the SlotFX plugin. Its own tool makes the PMP; nothing inside it is changed here." );
        if( Gui.SmallButton( "下载 SlotFX 制作工具（网页）¦Get SlotFX Studio (web page)" ) ) Process.Start( new ProcessStartInfo( SlotFx.Page ) { UseShellExecute = true } );
    }

    /// <summary>Writes the project (also the self-test).</summary>
    public void Export( string path ) {
        try {
            Project.Write( path );
            Say( $"已导出 {Path.GetFileName( path )}。下一步：拖进 SlotFX Studio 导出 PMP¦Written: {Path.GetFileName( path )}. Next: drop it on SlotFX Studio and export the PMP" );
            Written = path;
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }
}
