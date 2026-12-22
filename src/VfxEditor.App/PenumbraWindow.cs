using System.Diagnostics;
using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// The mods in Penumbra's folder, and each one opened up: its options and the files they replace, the files edited here
/// written into an option of choice (a new one if wanted), files replaced by dropping others on them, problems found and
/// cleaned, and every change backed up so it can be put back.
/// </summary>
internal sealed class PenumbraWindow( nint owner, Action<string> openMod, Func<List<(string Target, byte[] Data)>> changed, Action<string, string> openFile ) {
    public const string Title = "Penumbra 模组库¦Penumbra mods###PenumbraMods";
    public bool IsOpen;
    private List<PenumbraLibrary.Mod> Mods = [];
    private PenumbraLibrary.Mod? Chosen;
    private ModFolder.Layout? Layout;
    private SlotFxMod? Slot;
    private List<ModChecks.Issue>? Issues;
    private List<ModFolder.Backup> Backups = [];
    private string Query = "", Status = "", FileQuery = "";
    private bool StatusBad;
    private string NewName = "", NewAuthor = "", NewDescription = "";
    private bool Creating, Loaded;
    private int Tab;

    // Where the edited files go
    private List<(string Target, byte[] Data, bool On)> Edited = [];
    private int TargetKind; // 0 always on, 1 an option it has, 2 a new option
    private ModFolder.Option? TargetOption;
    private string NewGroup = "", NewOption = "";
    private bool NewMulti;
    /// <summary>The option each file was opened from here, so writing it back goes there by itself.</summary>
    private readonly Dictionary<string, ModFolder.Option> OpenedFrom = [];

    // Dropping a file on a row replaces it
    private ModFolder.Entry? Hovered;
    private int HoveredFrame;

    private static float S => ImGuiHelpers.GlobalScale;

    /// <summary>How many files are edited, asked at most once a second (it compares every open file).</summary>
    private int Edits;
    private double EditsAt;

    public void Open() {
        IsOpen = true;
        Reload();
        Gui.ToFront( Title );
    }

    private void Say( string text, bool bad = false ) => (Status, StatusBad) = (Gui.T( text ), bad);

    private void Reload() {
        try { Mods = PenumbraLibrary.List(); }
        catch( Exception e ) { Say( e.Message, true ); }
        Loaded = true;
        if( Chosen != null ) Choose( Mods.FirstOrDefault( m => m.Folder == Chosen.Folder ) );
    }

    private void Choose( PenumbraLibrary.Mod? mod ) {
        Chosen = mod;
        Issues = null;
        Layout = null;
        Slot = null;
        Backups = [];
        if( mod == null ) return;
        try {
            Slot = SlotFxMod.Of( mod.Folder );
            Layout = ModFolder.Read( mod.Folder );
            Backups = ModFolder.Backups( mod.Folder );
        }
        catch( Exception e ) { Say( e.Message, true ); }
        if( TargetOption != null && Layout?.Options.Contains( TargetOption ) != true ) (TargetKind, TargetOption) = (0, null);
    }

    private void Refresh() => Choose( Chosen );

    /// <summary>A file dropped on the window: onto a file row, it takes that file's place in its option.</summary>
    public bool TakeDrop( string path ) {
        if( !IsOpen || Chosen == null || Hovered is not { } entry || ImGui.GetFrameCount() - HoveredFrame > 3 || !File.Exists( path ) ) return false;
        Run( () => {
            ModFolder.Replace( Chosen.Folder, entry, File.ReadAllBytes( path ) );
            return $"已用 {Path.GetFileName( path )} 替换 {Path.GetFileName( entry.GamePath )}（已备份）¦Replaced {Path.GetFileName( entry.GamePath )} with {Path.GetFileName( path )} (backed up)";
        } );
        return true;
    }

    private void Run( Func<string> action ) {
        try {
            var done = Gui.T( action() );
            Refresh();
            EditsAt = 0;
            (Status, StatusBad) = (done + ( Penumbra() ? "" : Gui.T( "。Penumbra 没有响应：到 Penumbra 里“重新加载模组”后生效¦. Penumbra did not answer: reload the mod there to see it" ) ), false);
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private bool Penumbra() => Chosen != null && PenumbraLibrary.TellPenumbra( Chosen.Folder );

    public void Draw() {
        if( !IsOpen ) return;
        if( !Loaded ) Reload();
        ImGui.SetNextWindowSize( new Vector2( 1080, 700 ) * S, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) Body();
        ImGui.End();
    }

    private void Body() {
        var side = 320 * S;
        ImGui.BeginChild( "##side", new Vector2( side, 0 ), ImGuiChildFlags.ResizeX );
        DrawSide();
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild( "##main", Vector2.Zero );
        if( Status.Length > 0 ) {
            Modern.Card( "##status", () => {
                ImGui.TextColored( StatusBad ? Modern.Red : Modern.Green, ( StatusBad ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.CheckCircle ).ToIconString() );
                ImGui.SameLine();
                ImGui.PushTextWrapPos( ImGui.GetContentRegionAvail().X - 30 * S );
                ImGui.TextUnformatted( Status );
                ImGui.PopTextWrapPos();
                ImGui.SameLine( ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 24 * S );
                if( Modern.Icon( FontAwesomeIcon.Times, "关闭¦Close", "status" ) ) Status = "";
            }, 0, StatusBad ? Modern.Red : Modern.Green );
            ImGui.Spacing();
        }
        if( Creating ) DrawCreate();
        else if( Chosen == null ) DrawWelcome();
        else DrawMod();
        ImGui.EndChild();
    }

    // ===== The list =====

    private void DrawSide() {
        var root = PenumbraLibrary.Root;
        Modern.Title( "模组库¦Mods" );
        if( Modern.Primary( FontAwesomeIcon.Plus, "新建模组¦New mod", Modern.Blue, true, ImGui.GetContentRegionAvail().X * 0.5f - 4 * S ) ) Creating = true;
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.Download, "安装 .pmp¦Install .pmp", Modern.Grey, true, -1 ) && NativeDialogs.OpenFile( owner, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is { Length: > 0 } pmp ) {
            try {
                var folder = PenumbraLibrary.Install( pmp );
                Reload();
                Choose( Mods.FirstOrDefault( m => m.Folder == folder ) );
                Say( PenumbraLibrary.TellPenumbra( folder ) ? "已安装，Penumbra 已经载入它¦Installed, and Penumbra has loaded it" : "已安装。到 Penumbra 里点“重新加载模组”后就能用¦Installed. Press Reload mods in Penumbra to use it" );
            }
            catch( Exception e ) { Say( e.Message, true ); }
        }
        ImGui.Spacing();
        ImGui.SetNextItemWidth( -30 * S );
        Gui.InputTextWithHint( "##q", $"{FontAwesomeIcon.Search.ToIconString()}  {Gui.T( "搜索模组名、作者或分类¦Search name, author or folder" )}", ref Query, 128 );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Sync, "刷新列表¦Reload the list", "reload" ) ) Reload();
        if( root.Length == 0 || !Directory.Exists( root ) ) {
            Modern.Hint( FontAwesomeIcon.ExclamationTriangle, "没有找到 Penumbra 的模组目录，请在下面填写¦Penumbra's mod folder was not found: type it below", Modern.Amber );
            var typed = root;
            ImGui.SetNextItemWidth( -1 );
            if( ImGui.InputText( "##root", ref typed, 400 ) ) { PenumbraLibrary.Override = typed; Loaded = false; }
        }
        else Gui.TextDisabled( $"{Mods.Count} 个模组¦{Mods.Count} mods" );
        ImGui.BeginChild( "##list" );
        var shown = Mods.Where( m => Query.Length == 0 || m.Sort.Contains( Query, StringComparison.OrdinalIgnoreCase ) || m.Author.Contains( Query, StringComparison.OrdinalIgnoreCase ) ).ToList();
        if( Query.Length > 0 ) foreach( var mod in shown ) Row( mod, mod.Sort );
        else Branch( shown, "" );
        ImGui.EndChild();
    }

    private void Branch( List<PenumbraLibrary.Mod> mods, string prefix ) {
        foreach( var folder in mods.Where( m => m.Sort.IndexOf( '/', prefix.Length ) > 0 ).Select( m => m.Sort[prefix.Length..m.Sort.IndexOf( '/', prefix.Length )] ).Distinct() ) {
            if( !ImGui.TreeNodeEx( $"{FontAwesomeIcon.Folder.ToIconString()}  {folder}##{prefix}{folder}", ImGuiTreeNodeFlags.SpanAvailWidth ) ) continue;
            Branch( [.. mods.Where( m => m.Sort.StartsWith( prefix + folder + "/" ) )], prefix + folder + "/" );
            ImGui.TreePop();
        }
        foreach( var mod in mods.Where( m => m.Sort.Length > prefix.Length && m.Sort.IndexOf( '/', prefix.Length ) < 0 ) ) Row( mod, mod.Sort[prefix.Length..] );
    }

    /// <summary>A mod as a two-line card: its name, and its author beneath in quieter words.</summary>
    private void Row( PenumbraLibrary.Mod mod, string label ) {
        var height = ImGui.GetTextLineHeight() * 2 + 8 * S;
        var at = ImGui.GetCursorScreenPos();
        var chosen = mod == Chosen;
        if( ImGui.Selectable( $"##{mod.Folder}", chosen, ImGuiSelectableFlags.None, new Vector2( 0, height ) ) ) { Creating = false; Choose( mod ); }
        if( ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) ) openMod( mod.Folder );
        var draw = ImGui.GetWindowDrawList();
        if( chosen ) draw.AddRectFilled( at, at + new Vector2( 3 * S, height ), ImGui.GetColorU32( Modern.Blue ), 2 );
        draw.AddText( at + new Vector2( 10, 3 ) * S, ImGui.GetColorU32( ImGuiCol.Text ), label );
        var under = mod.Author.Length > 0 ? $"{mod.Author}{( mod.Version.Length > 0 ? "  ·  v" + mod.Version : "" )}" : mod.Version;
        draw.AddText( at + new Vector2( 10 * S, 3 * S + ImGui.GetTextLineHeight() ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), under );
    }

    // ===== Empty states =====

    private void DrawWelcome() {
        Modern.Card( "##welcome", () => {
            Modern.Title( "选一个模组开始¦Pick a mod to begin", 1.25f );
            ImGui.Spacing();
            Modern.Hint( FontAwesomeIcon.FolderOpen, "左边点一个模组：看它有哪些选项、每个选项替换了哪些文件¦Click a mod on the left: its options and the files each one replaces" );
            Modern.Hint( FontAwesomeIcon.Edit, "点文件就在编辑器里打开；改好后在“写入改动”里放回它的选项¦Click a file to edit it; then put it back into its option under Write changes" );
            Modern.Hint( FontAwesomeIcon.ExchangeAlt, "从资源管理器把文件拖到某一行上，直接替换它¦Drag a file from Explorer onto a row to replace it" );
            Modern.Hint( FontAwesomeIcon.History, "每次改动前都会自动备份，在“备份”里随时还原¦Every change is backed up first; put any back under Backups" );
        } );
    }

    private void DrawCreate() {
        Modern.Card( "##create", () => {
            Modern.Title( "新建模组¦New mod", 1.25f );
            ImGui.Spacing();
            ImGui.SetNextItemWidth( -1 );
            Gui.InputTextWithHint( "##name", "模组名¦Mod name", ref NewName, 128 );
            ImGui.SetNextItemWidth( -1 );
            Gui.InputTextWithHint( "##author", "作者¦Author", ref NewAuthor, 64 );
            ImGui.SetNextItemWidth( -1 );
            Gui.InputTextWithHint( "##desc", "说明（可不填）¦Description (optional)", ref NewDescription, 512 );
            ImGui.Spacing();
            if( Modern.Primary( FontAwesomeIcon.Check, "创建¦Create", Modern.Green, NewName.Trim().Length > 0 ) ) {
                try {
                    var folder = PenumbraLibrary.Create( NewName, NewAuthor, NewDescription );
                    Reload();
                    Choose( Mods.FirstOrDefault( m => m.Folder == folder ) );
                    (Creating, NewName, NewDescription, Tab) = (false, "", "", 1);
                    Say( PenumbraLibrary.TellPenumbra( folder ) ? "已创建，Penumbra 已经载入它。现在可以把改过的文件写进去¦Made, and Penumbra has loaded it. Now write the edited files in" : "已创建。把改过的文件写进去后，到 Penumbra 里“重新加载模组”¦Made. Write the edited files in, then reload mods in Penumbra" );
                }
                catch( Exception e ) { Say( e.Message, true ); }
            }
            ImGui.SameLine();
            if( Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) ) Creating = false;
        } );
    }

    // ===== One mod =====

    private void DrawMod() {
        var mod = Chosen!;
        var layout = Layout;
        Modern.Card( "##head", () => {
            Modern.Title( mod.Name, 1.4f );
            if( mod.Author.Length > 0 || mod.Version.Length > 0 ) Gui.TextDisabled( $"{mod.Author}{( mod.Version.Length > 0 ? "   v" + mod.Version : "" )}" );
            if( layout != null ) {
                Modern.Chip( $"{layout.Options.Count( o => !o.IsDefault )} 个选项¦{layout.Options.Count( o => !o.IsDefault )} options", Modern.Blue, FontAwesomeIcon.LayerGroup );
                ImGui.SameLine();
                Modern.Chip( $"{layout.Entries.Count} 个文件¦{layout.Entries.Count} files", Modern.Grey, FontAwesomeIcon.File );
                if( layout.Missing.Count > 0 ) { ImGui.SameLine(); Modern.Chip( $"缺 {layout.Missing.Count} 个文件¦{layout.Missing.Count} missing", Modern.Red, FontAwesomeIcon.TimesCircle ); }
                if( layout.Unused.Count > 0 && Slot == null ) { ImGui.SameLine(); Modern.Chip( $"{layout.Unused.Count} 个没用到¦{layout.Unused.Count} unused", Modern.Amber, FontAwesomeIcon.Broom ); }
                if( Backups.Count > 0 ) { ImGui.SameLine(); Modern.Chip( $"{Backups.Count} 个备份¦{Backups.Count} backups", Modern.Green, FontAwesomeIcon.History ); }
            }
            ImGui.Spacing();
            if( ImGui.GetTime() - EditsAt > 1 ) {
                EditsAt = ImGui.GetTime();
                try { Edits = changed().Count; } catch( Exception ) { Edits = 0; }
            }
            var edits = Edits;
            if( Modern.Primary( FontAwesomeIcon.FileImport, edits > 0 ? $"写入改动（{edits}）¦Write changes ({edits})" : "写入改动¦Write changes", Modern.Green, edits > 0 ) ) Tab = 1;
            if( edits == 0 && ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( "编辑器里还没有改过的文件¦Nothing has been edited yet" );
            ImGui.SameLine();
            if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "在资源管理器中显示¦Show in Explorer" ) ) Process.Start( new ProcessStartInfo( "explorer.exe", $"\"{mod.Folder}\"" ) { UseShellExecute = true } );
            ImGui.SameLine();
            if( Modern.Secondary( FontAwesomeIcon.Magic, "按类型浏览¦Browse by type" ) ) openMod( mod.Folder );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "按特效、动作、贴图等分类浏览，并能直接播放里面的技能¦By kind (effects, animations, textures…), with its skills to play" );
        } );
        ImGui.Spacing();
        if( layout == null ) return;
        SlotFxMarks.Card( Slot );

        ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 14, 7 ) * S );
        if( ImGui.BeginTabBar( "##tabs" ) ) {
            var names = new[] { $"{FontAwesomeIcon.LayerGroup.ToIconString()}  {Gui.T( "文件¦Files" )}", $"{FontAwesomeIcon.FileImport.ToIconString()}  {Gui.T( "写入改动¦Write changes" )}",
                $"{FontAwesomeIcon.Stethoscope.ToIconString()}  {Gui.T( "检查¦Check" )}", $"{FontAwesomeIcon.History.ToIconString()}  {Gui.T( "备份¦Backups" )}" };
            for( var i = 0; i < names.Length; i++ ) {
                var flags = Tab == i ? ImGuiTabItemFlags.SetSelected : 0;
                if( ImGui.BeginTabItem( $"{names[i]}###tab{i}", flags ) ) {
                    if( Tab == i ) Tab = -1; // asked for once
                    ImGui.PopStyleVar();
                    ImGui.Spacing();
                    switch( i ) {
                        case 0: DrawFiles( layout ); break;
                        case 1: DrawWrite( layout ); break;
                        case 2: DrawCheck( layout ); break;
                        case 3: DrawBackups(); break;
                    }
                    ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 14, 7 ) * S );
                    ImGui.EndTabItem();
                }
            }
            ImGui.EndTabBar();
        }
        ImGui.PopStyleVar();
    }

    // ===== Files =====

    private void DrawFiles( ModFolder.Layout layout ) {
        Modern.Hint( FontAwesomeIcon.InfoCircle, "点文件名在编辑器里打开；从资源管理器把文件拖到一行上直接替换它¦Click a file to edit it; drag a file from Explorer onto a row to replace it" );
        ImGui.SetNextItemWidth( 300 * S );
        Gui.InputTextWithHint( "##fq", $"{FontAwesomeIcon.Search.ToIconString()}  {Gui.T( "搜索文件¦Search files" )}", ref FileQuery, 128 );
        ImGui.BeginChild( "##files" );
        foreach( var option in layout.Options ) {
            var entries = layout.In( option ).Where( e => FileQuery.Length == 0 || e.GamePath.Contains( FileQuery, StringComparison.OrdinalIgnoreCase ) ).ToList();
            if( entries.Count == 0 && ( FileQuery.Length > 0 || option.IsDefault ) ) continue;
            var kind = option.IsDefault ? "" : "   · " + Gui.T( option.Type == "Multi" ? "多选¦Multi" : option.Type == "Single" ? "单选¦Single" : option.Type );
            var head = $"{( option.IsDefault ? FontAwesomeIcon.Star : FontAwesomeIcon.LayerGroup ).ToIconString()}  {option.Label}{kind}";
            ImGui.PushStyleColor( ImGuiCol.Header, new Vector4( 1, 1, 1, 0.05f ) );
            var open = ImGui.CollapsingHeader( $"{head}   ({entries.Count})###{option.Json}{option.Index}", option.IsDefault || layout.Options.Count < 6 || FileQuery.Length > 0 ? ImGuiTreeNodeFlags.DefaultOpen : 0 );
            ImGui.PopStyleColor();
            if( !open ) continue;
            foreach( var entry in entries ) FileRow( layout, entry );
            ImGui.Spacing();
        }
        ImGui.EndChild();
    }

    private void FileRow( ModFolder.Layout layout, ModFolder.Entry entry ) {
        var (icon, colour) = Modern.Kind( entry.GamePath );
        var missing = layout.Missing.Contains( entry );
        var locked = Slot?.Editable( entry.Relative ) == false;
        if( Slot != null ) (icon, colour) = SlotFxMarks.Mark( !locked );
        var at = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        ImGui.PushID( $"{entry.Option.Json}{entry.Option.Index}{entry.GamePath}" );
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.InvisibleButton( "##row", new Vector2( width - 130 * S, height ) );
        var hovered = ImGui.IsItemHovered();
        if( hovered ) (Hovered, HoveredFrame) = (entry, ImGui.GetFrameCount());
        if( ImGui.IsItemClicked() && !missing ) Edit( entry );
        var tip = $"{entry.GamePath}\n{entry.Relative}\n\n{Gui.T( missing ? "文件不在模组里¦The file is not in the mod" : locked ? Slot!.Why( entry.Relative ) : "点击编辑；拖一个文件到这里替换它¦Click to edit; drop a file here to replace it" )}";
        if( hovered && !missing && TexThumbs.IsTexture( entry.GamePath ) ) TexThumbs.Tooltip( Path.Combine( Chosen!.Folder, entry.Relative ), tip );
        else if( hovered ) Gui.SetTooltip( tip );
        var draw = ImGui.GetWindowDrawList();
        if( hovered ) draw.AddRectFilled( at, at + new Vector2( width, height ), ImGui.GetColorU32( new Vector4( 1, 1, 1, 0.06f ) ), 4 * S );
        var y = at.Y + ( height - ImGui.GetTextLineHeight() ) / 2;
        draw.AddText( new Vector2( at.X + 6 * S, y ), ImGui.GetColorU32( missing ? Modern.Red : colour ), icon.ToIconString() );
        var name = Path.GetFileName( entry.GamePath );
        draw.AddText( new Vector2( at.X + 30 * S, y ), ImGui.GetColorU32( missing ? Modern.Red : locked ? Modern.Grey : new Vector4( 0.92f, 0.93f, 0.95f, 1 ) ), name );
        var folder = Path.GetDirectoryName( entry.GamePath )?.Replace( '\\', '/' ) ?? "";
        draw.AddText( new Vector2( at.X + 40 * S + ImGui.CalcTextSize( name ).X, y ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), folder );
        ImGui.SameLine();
        if( entry.GamePath.EndsWith( ".mdl", StringComparison.OrdinalIgnoreCase ) ) {
            if( Modern.Icon( FontAwesomeIcon.Cube, "放进预览画面（场景模型）¦Put it in the preview (scene model)", "prop", Modern.Green ) && !missing ) PutInPreview( entry );
        }
        else ImGui.Dummy( new Vector2( ImGui.GetFrameHeight() ) );
        ImGui.SameLine();
        if( Modern.Icon( FontAwesomeIcon.Edit, "在编辑器里打开¦Open in its editor", "edit" ) && !missing ) Edit( entry );
        ImGui.SameLine();
        ImGui.BeginDisabled( locked );
        if( Modern.Icon( FontAwesomeIcon.ExchangeAlt, "用别的文件替换…¦Replace with another file…", "swap" ) && NativeDialogs.OpenFile( owner, "替换用的文件¦A file to put in its place", "*" + Path.GetExtension( entry.GamePath ) + ";*.*" ) is { Length: > 0 } file )
            Run( () => {
                ModFolder.Replace( Chosen!.Folder, entry, File.ReadAllBytes( file ) );
                return $"已替换 {name}（已备份）¦Replaced {name} (backed up)";
            } );
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled( Slot != null );
        if( Modern.Icon( FontAwesomeIcon.Trash, "从这个选项里移除…¦Take it out of this option…", "remove", Modern.Red ) ) ImGui.OpenPopup( "##sure" );
        ImGui.EndDisabled();
        if( ImGui.BeginPopup( "##sure" ) ) {
            ImGui.TextUnformatted( Gui.T( $"从 {entry.Option.Label} 里移除 {name}？会先备份。¦Take {name} out of {entry.Option.Label}? It is backed up first." ) );
            if( Modern.Primary( FontAwesomeIcon.Trash, "移除¦Remove", Modern.Red ) ) {
                Run( () => { ModFolder.Remove( Chosen!.Folder, entry ); return $"已移除 {name}（已备份）¦Removed {name} (backed up)"; } );
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if( Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) ) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    /// <summary>A copy of the mod's file opens in its editor; writing it back goes to the option it came from.</summary>
    private void Edit( ModFolder.Entry entry ) {
        try {
            var copy = Path.Combine( VfxEditor.Standalone.Core.StudioPaths.ModsTempDir, Safe( Path.GetFileName( Chosen!.Folder ) ), Safe( entry.Option.Label ), entry.GamePath.Replace( '/', Path.DirectorySeparatorChar ) );
            Directory.CreateDirectory( Path.GetDirectoryName( copy )! );
            File.Copy( Path.Combine( Chosen.Folder, entry.Relative ), copy, true );
            OpenedFrom[entry.GamePath] = entry.Option;
            (TargetKind, TargetOption) = entry.Option.IsDefault ? (0, null) : (1, entry.Option);
            openFile( copy, entry.GamePath );
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private void PutInPreview( ModFolder.Entry entry ) {
        try {
            // A copy where the game path is, so its materials are found beside it
            var copy = Path.Combine( VfxEditor.Standalone.Core.StudioPaths.ModsTempDir, Safe( Path.GetFileName( Chosen!.Folder ) ), Safe( entry.Option.Label ), entry.GamePath.Replace( '/', Path.DirectorySeparatorChar ) );
            Directory.CreateDirectory( Path.GetDirectoryName( copy )! );
            File.Copy( Path.Combine( Chosen.Folder, entry.Relative ), copy, true );
            var prop = VfxEditor.Standalone.Preview.SceneProps.Add( copy );
            prop.Name = $"{Path.GetFileName( entry.GamePath )} ({Path.GetFileName( Chosen.Folder )})";
            Say( Gui.T( $"已放进预览：{prop.Name}，在预览的“环境”里调整位置¦In the preview: {prop.Name}; place it under Surroundings" ) );
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    private static string Safe( string name ) => string.Concat( name.Select( c => Path.GetInvalidFileNameChars().Contains( c ) ? '_' : c ) );

    // ===== Writing =====

    private void DrawWrite( ModFolder.Layout layout ) {
        if( ImGui.GetTime() - CollectedAt > ( Edited.Count == 0 ? 1 : 5 ) ) Collect();
        Modern.Card( "##what", () => {
            Gui.TextUnformatted( "1. 要写入的文件¦1. The files to write" );
            ImGui.SameLine( ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 26 * S );
            if( Modern.Icon( FontAwesomeIcon.Sync, "重新读取改过的文件¦Look for edited files again", "collect" ) ) Collect();
            if( Edited.Count == 0 ) Modern.Hint( FontAwesomeIcon.InfoCircle, "编辑器里还没有改过的文件。在“文件”页点一个文件打开、修改，再回到这里¦Nothing has been edited. Open a file from the Files tab, change it, and come back", Modern.Amber );
            for( var i = 0; i < Edited.Count; i++ ) {
                var (target, data, on) = Edited[i];
                if( ImGui.Checkbox( $"##on{i}", ref on ) ) Edited[i] = (target, data, on);
                ImGui.SameLine();
                var (icon, colour) = Modern.Kind( target );
                ImGui.TextColored( colour, icon.ToIconString() );
                ImGui.SameLine();
                ImGui.TextUnformatted( target );
                var known = layout.Entries.Any( e => e.GamePath == target );
                ImGui.SameLine();
                if( Slot != null && layout.Entries.Where( e => e.GamePath == target ).All( e => !Slot.Editable( e.Relative ) ) ) Modern.Chip( "只读，写不进去¦Read-only: cannot be written", Modern.Red, FontAwesomeIcon.Lock );
                else Modern.Chip( known ? "替换¦Replaces" : "新文件¦New", known ? Modern.Blue : Modern.Green );
            }
        } );
        ImGui.Spacing();
        Modern.Card( "##where", () => {
            Gui.TextUnformatted( "2. 放到哪里¦2. Where it goes" );
            ImGui.Spacing();
            if( Gui.RadioButton( "默认（总是生效）¦Default (always on)", TargetKind == 0 ) ) TargetKind = 0;
            var writable = layout.Options.Where( o => !o.IsDefault && o.Writable ).ToList();
            if( writable.Count > 0 ) {
                if( Gui.RadioButton( "已有的选项¦An option it has", TargetKind == 1 ) ) (TargetKind, TargetOption) = (1, TargetOption ?? writable[0]);
                if( TargetKind == 1 ) {
                    ImGui.Indent();
                    ImGui.SetNextItemWidth( 360 * S );
                    if( ImGui.BeginCombo( "##option", TargetOption?.Label ?? "" ) ) {
                        foreach( var option in writable ) if( ImGui.Selectable( $"{option.Label}##{option.Json}{option.Index}", option == TargetOption ) ) TargetOption = option;
                        ImGui.EndCombo();
                    }
                    ImGui.Unindent();
                }
            }
            if( Slot != null ) {
                if( TargetKind == 2 ) TargetKind = 0;
                Modern.Hint( FontAwesomeIcon.Lock, "SlotFX 模组只能替换可改的特效，不能加文件或选项¦In a SlotFX mod only editable effects can be replaced; no files or options can be added", Modern.Orchid );
            }
            else if( Gui.RadioButton( "新选项¦A new option", TargetKind == 2 ) ) TargetKind = 2;
            if( TargetKind == 2 ) {
                ImGui.Indent();
                var groups = layout.Options.Where( o => !o.IsDefault && o.Writable ).Select( o => o.Group ).Distinct().ToList();
                ImGui.SetNextItemWidth( 220 * S );
                Gui.InputTextWithHint( "##group", "分组名（已有或新的）¦Group (one it has, or new)", ref NewGroup, 64 );
                if( groups.Count > 0 ) {
                    ImGui.SameLine();
                    if( ImGui.BeginCombo( "##groups", "", ImGuiComboFlags.NoPreview ) ) {
                        foreach( var group in groups ) if( ImGui.Selectable( group ) ) NewGroup = group;
                        ImGui.EndCombo();
                    }
                }
                ImGui.SetNextItemWidth( 220 * S );
                Gui.InputTextWithHint( "##optionname", "选项名¦Option name", ref NewOption, 64 );
                if( !groups.Contains( NewGroup.Trim(), StringComparer.OrdinalIgnoreCase ) ) {
                    Gui.Checkbox( "新分组可以同时开多个选项¦The new group allows several options at once", ref NewMulti );
                }
                ImGui.Unindent();
            }
        } );
        ImGui.Spacing();
        var files = Edited.Where( e => e.On ).Select( e => (e.Target, e.Data) ).ToList();
        var ready = files.Count > 0 && ( TargetKind == 0 || TargetKind == 1 && TargetOption != null || TargetKind == 2 && NewGroup.Trim().Length > 0 && NewOption.Trim().Length > 0 );
        if( Modern.Primary( FontAwesomeIcon.Save, $"写入模组（{files.Count} 个文件，会先自动备份）¦Write into the mod ({files.Count} files, backed up first)", Modern.Green, ready, -1 ) ) {
            var (group, option) = TargetKind switch { 1 => (TargetOption!.Group, TargetOption.Name), 2 => (NewGroup.Trim(), NewOption.Trim()), _ => ("", "") };
            Run( () => {
                ModFolder.Write( Chosen!.Folder, group, option, files, NewMulti ? "Multi" : "Single" );
                return $"已写入 {files.Count} 个文件到 {( group.Length == 0 ? Gui.T( "默认¦Default" ) : $"{group} / {option}" )}¦{files.Count} files written into {( group.Length == 0 ? "Default" : $"{group} / {option}" )}";
            } );
            Tab = 0;
        }
    }

    private double CollectedAt = -10;

    private void Collect() {
        CollectedAt = ImGui.GetTime();
        var was = Edited.ToDictionary( e => e.Target, e => e.On );
        try { Edited = [.. changed().Select( c => (c.Target, c.Data, was.GetValueOrDefault( c.Target, true )) )]; }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    // ===== Checks =====

    private void DrawCheck( ModFolder.Layout layout ) {
        if( Modern.Primary( FontAwesomeIcon.Stethoscope, Issues == null ? "检查这个模组¦Check this mod" : "重新检查¦Check again", Modern.Blue ) ) {
            try { Issues = ModFolder.Check( layout ); }
            catch( Exception e ) { Say( e.Message, true ); }
        }
        ImGui.SameLine();
        if( Modern.Primary( FontAwesomeIcon.Broom, $"清理 {layout.Unused.Count} 个没用到的文件¦Clean {layout.Unused.Count} unused files", Modern.Amber, layout.Unused.Count > 0 && Slot == null ) )
            Run( () => $"已清理 {ModFolder.CleanUp( Chosen!.Folder )} 个文件（已备份）¦Cleaned {layout.Unused.Count} files (backed up)" );
        ImGui.Spacing();
        if( Issues == null ) {
            Modern.Hint( FontAwesomeIcon.InfoCircle, "检查列出的文件是否都在、有没有没用到的文件，以及每个文件引用的贴图、模型等是否存在¦Checks that the listed files are there, finds unused ones, and that what each file refers to exists" );
            return;
        }
        if( Issues.Count == 0 ) {
            Modern.Card( "##ok", () => Modern.Hint( FontAwesomeIcon.CheckCircle, "没有发现问题¦No problems found", Modern.Green ), 0, Modern.Green );
            return;
        }
        Modern.Chip( $"{Issues.Count( i => i.Error )} 个错误¦{Issues.Count( i => i.Error )} errors", Modern.Red, FontAwesomeIcon.TimesCircle );
        ImGui.SameLine();
        Modern.Chip( $"{Issues.Count( i => !i.Error )} 个提醒¦{Issues.Count( i => !i.Error )} warnings", Modern.Amber, FontAwesomeIcon.ExclamationTriangle );
        ImGui.BeginChild( "##issues" );
        foreach( var issue in Issues.OrderByDescending( i => i.Error ) ) {
            ImGui.TextColored( issue.Error ? Modern.Red : Modern.Amber, ( issue.Error ? FontAwesomeIcon.TimesCircle : FontAwesomeIcon.ExclamationTriangle ).ToIconString() );
            ImGui.SameLine();
            ImGui.TextUnformatted( issue.Path );
            ImGui.Indent( 26 * S );
            ImGui.PushTextWrapPos( 0 );
            ImGui.TextDisabled( Gui.T( issue.Message ) );
            ImGui.PopTextWrapPos();
            ImGui.Unindent( 26 * S );
        }
        ImGui.EndChild();
    }

    // ===== Backups =====

    private void DrawBackups() {
        if( Backups.Count == 0 ) {
            Modern.Hint( FontAwesomeIcon.InfoCircle, "还没有备份。写入、替换、移除和清理前都会自动备份¦No backups yet. One is made before every write, replace, removal and clean-up" );
            return;
        }
        Modern.Hint( FontAwesomeIcon.InfoCircle, $"备份放在模组外面（{ModFolder.BackupRoot}），最多保留 40 个¦Backups are kept outside the mod ({ModFolder.BackupRoot}), the last 40" );
        ImGui.BeginChild( "##backups" );
        for( var i = 0; i < Backups.Count; i++ ) {
            var backup = Backups[i];
            Modern.Card( $"##b{i}", () => {
                ImGui.TextColored( Modern.Green, FontAwesomeIcon.History.ToIconString() );
                ImGui.SameLine();
                ImGui.TextUnformatted( $"{backup.Time:yyyy-MM-dd HH:mm:ss}" );
                ImGui.SameLine();
                ImGui.TextDisabled( Gui.T( backup.Reason ) );
                ImGui.SameLine( ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 150 * S );
                if( Modern.Secondary( FontAwesomeIcon.Undo, "还原到这之前¦Restore to before" ) ) ImGui.OpenPopup( "##restore" );
                if( ImGui.BeginPopup( "##restore" ) ) {
                    ImGui.TextUnformatted( Gui.T( $"把模组还原到 {backup.Time:HH:mm:ss} 这次改动之前？现在的样子也会先备份。¦Put the mod back as it was before {backup.Time:HH:mm:ss}? How it is now is backed up first." ) );
                    if( Modern.Primary( FontAwesomeIcon.Undo, "还原¦Restore", Modern.Amber ) ) {
                        Run( () => { ModFolder.Restore( backup ); return $"已还原到 {backup.Time:HH:mm:ss} 之前¦Restored to before {backup.Time:HH:mm:ss}"; } );
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.SameLine();
                    if( Modern.Secondary( FontAwesomeIcon.Times, "取消¦Cancel" ) ) ImGui.CloseCurrentPopup();
                    ImGui.EndPopup();
                }
            } );
        }
        ImGui.EndChild();
    }
}
