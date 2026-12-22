using System.Numerics;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using VfxEditor.Standalone.Core;

namespace VfxEditor.App;

// In the new layout the pack is in three panels: the mod as a tree on the left, the files of the chosen option under the
// preview, which shows that option, and everything about what is chosen on the right
internal sealed partial class PackWindow {
    public const string TreeTitle = "模组¦The mod###PackTree", FilesTitle = "选项里的文件¦Files of the option###PackFiles", PageTitle = "属性¦Properties###PackPage";
    private const string SlotLine = "slot";

    /// <summary>Three panels instead of one window.</summary>
    public bool Split;
    private ModPack.PackFile? Picked; // the file whose details are on the right
    private string PageFor = "";

    // ===== What the top bar does =====

    public bool Free => Working == null && Checking == null;
    private bool Installed => PenumbraLibrary.FolderOf( Pack.Id ).Length > 0;
    public string InstallWords => Installed ? "更新到 Penumbra¦Update in Penumbra" : "装进 Penumbra¦Install in Penumbra";
    public string InstallHelp => Installed ? "先检查，再更新上次装的那一份，不会多出一个¦Checks it, then brings the installed one up to date; no second copy" : "先检查，再直接装好，不用自己导入¦Checks it, then installs it without an import";

    public void InstallNow() {
        if( !Directory.Exists( PenumbraLibrary.Root ) ) Say( "没有找到 Penumbra 的模组目录。可以先导出 .pmp，再到游戏里导入¦Penumbra's mod folder was not found. Export a .pmp and import it in the game", true );
        else Check( InPenumbra );
    }

    public void Export() {
        if( NativeDialogs.SaveFile( owner, "Penumbra 模组¦Penumbra mod", "pmp", Pack.Name.Length > 0 ? Pack.Name : "mod" ) is { } output ) Check( output );
    }

    private void CheckNow() => Check( null );

    /// <summary>The option the top bar's "try in game" sends: the one chosen, or the mod as when first installed.</summary>
    private ModPack.Option? Trying => Pack.Empty || Chosen == SlotLine ? null : Subject ?? Pack.Always;
    public string ToTry => Trying is { } option ? Pack.Label( option ) : "";
    public void TryInGame() { if( Trying is { } option && Free ) TryInGame( option ); }

    // ===== The panels =====

    /// <summary>Brings the panels forward, when the workspace opens.</summary>
    public void Raise() => PageFor = "";

    private void DrawSplit() {
        Hovered = null;
        LookAtEdits();
        if( Chosen != PageFor || FocusName ) { PageFor = Chosen; Gui.ToFront( PageTitle ); }
        if( Pack.Find( Chosen )?.Files.Contains( Picked! ) != true ) Picked = null;
        Panel( TreeTitle, () => {
            Toolbar();
            if( ImGui.BeginChild( "##tree" ) ) Tree();
            ImGui.EndChild();
        } );
        Panel( FilesTitle, () => {
            StatusLine();
            if( Subject is not { } option ) {
                Modern.Hint( FontAwesomeIcon.InfoCircle, Pack.Empty ? "还没有文件。把 .pmp、游戏文件或整个文件夹拖到这里，或在右边选一种开始的方式¦No files yet. Drop a .pmp, game files or a whole folder here, or choose a way to start on the right" : "在左边点一个选项，预览里就是它的样子，这里是它替换的文件¦Choose an option on the left: the preview shows it, and the files it replaces are here" );
                return;
            }
            LookBar( option );
            Fill( option );
            Files( option );
        } );
        Panel( PageTitle, () => {
            if( ImGui.BeginChild( "##page" ) ) {
                if( Chosen != SlotLine ) ChangesCard();
                Page();
            }
            ImGui.EndChild();
        } );
        Follow();
    }

    private void Panel( string title, Action body ) {
        if( Gui.Begin( title ) ) {
            if( ImGui.IsWindowHovered( ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) ) HoveredFrame = ImGui.GetFrameCount();
            Keys();
            body();
            UndoKeys();
        }
        ImGui.End();
    }

    /// <summary>What is looked at: the chosen option, or the one of the chosen group that is on at first.</summary>
    private ModPack.Option? Subject => Pack.Find( Chosen ) ?? ( Pack.FindGroup( Chosen ) is { Kept: null } group ? ModPack.Chosen( group ) : null );

    /// <summary>Everything about the file picked in the list.</summary>
    private void PickedFile( ModPack.Option option ) {
        if( option.Files.Count == 0 ) return;
        Gui.SeparatorText( "选中的文件¦The chosen file" );
        if( Picked is not { } file ) { Modern.Hint( "在预览下面的列表里点一个文件¦Click a file in the list under the preview" ); ImGui.Spacing(); return; }
        var (icon, colour) = file.Whole ? (FontAwesomeIcon.Star, Modern.Orchid) : Modern.Kind( file.GamePath.Length > 0 ? file.GamePath : file.Stored );
        ImGui.TextColored( colour, icon.ToIconString() );
        ImGui.SameLine();
        ImGui.PushTextWrapPos( 0 );
        ImGui.TextUnformatted( Path.GetFileName( file.GamePath.Length > 0 ? file.GamePath : CalledOf( file ) ) );
        Gui.TextDisabled( "替换的游戏路径¦Replaces" );
        ImGui.TextUnformatted( file.GamePath.Length > 0 ? file.GamePath : Gui.T( "还没有填，在列表里填¦Not said yet: fill it in in the list" ) );
        if( file.From.Length > 0 ) {
            Gui.TextDisabled( "来自¦Made from" );
            ImGui.TextUnformatted( file.From );
        }
        ImGui.PopTextWrapPos();
        Gui.TextDisabled( $"大小 {Bytes( ModPack.Size( file.Stored ) )}¦Size {Bytes( ModPack.Size( file.Stored ) )}" );
        if( file.Whole ) Modern.Hint( FontAwesomeIcon.InfoCircle, "SlotFX 成品的文件要整套保留，不能单独改¦Files of a finished SlotFX effect stay together and are not changed one by one", Modern.Orchid );
        ImGui.Spacing();
    }

    // ===== The option in the preview =====

    private string LookedAt = "", LookedWords = "";
    private bool Before;
    private bool OnFile; // the preview has a file opened from here, not the option
    private Task<(string Main, ModelSwap.Thing? Thing)>? Finding;

    /// <summary>With and without the option, what the preview shows, and what adds files.</summary>
    private void LookBar( ModPack.Option option ) {
        Before = LocalFiles.Pills( "compare", ["换后¦After", "换前¦Before"], Before ? 1 : 0 ) == 1;
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "预览里比较：换上这个选项，或游戏原来的样子¦Compare in the preview: with this option, or the game as it is" );
        Modern.Flow( "添加文件…¦Add files…", true );
        AddButtons( option );
        if( OnFile ) {
            Modern.Hint( FontAwesomeIcon.PencilAlt, "预览里是正在编辑的文件¦The preview shows the file being edited" );
            Modern.Flow( "看这个选项¦See the option", true );
            if( Modern.Secondary( FontAwesomeIcon.Eye, "看这个选项¦See the option" ) ) LookedAt = "";
        }
        else if( Finding != null ) Modern.Hint( FontAwesomeIcon.HourglassHalf, "正在找它用在哪里…¦Looking up where it is used…" );
        else if( option.Files.Count + Siblings( option ).Count() == 0 ) { }
        else if( LookedWords.Length > 0 ) Modern.Hint( FontAwesomeIcon.Eye, $"预览里是 {LookedWords}，{( Before ? "没有换的样子" : $"换上 {Pack.Label( option )} 的样子" )}¦The preview shows {LookedWords} {( Before ? "as the game has it" : $"with {Pack.Label( option )}" )}" );
        else if( LookedAt.Length > 0 ) Modern.Hint( FontAwesomeIcon.InfoCircle, Before ? "换前没有可看的：游戏里没有这个文件，或没有配置游戏目录¦Nothing to see before it: the game has no such file, or no game folder is set" : "这些文件在预览里看不到效果，点“编辑”可以打开看¦These files have nothing to show in the preview; Edit opens them" );
        ImGui.Spacing();
    }

    private IEnumerable<ModPack.PackFile> Siblings( ModPack.Option option ) => Pack.GroupOf( option )?.Options.Where( o => o != option ).SelectMany( o => o.Files ) ?? [];

    /// <summary>Shows the chosen option when it is another one or its files have changed.</summary>
    private void Follow() {
        if( Subject is not { } option ) { if( Chosen == SlotLine ) StopLooking(); return; }
        if( Finding is { IsCompleted: true } found ) {
            Finding = null;
            var (main, thing) = found.IsCompletedSuccessfully ? found.Result : ("", null);
            var files = Before ? [] : With( option ).ToDictionary( f => f.Key, f => ModPack.PathOf( f.Value ), StringComparer.OrdinalIgnoreCase );
            LookedWords = main.Length > 0 ? preview.ShowOption( files, main, thing ) : "";
            if( main.Length == 0 ) preview.EndOption();
        }
        if( Finding != null || ImGui.IsAnyItemActive() ) return;
        var key = $"{option.Id}|{Before}|{string.Join( "|", With( option ).Select( f => f.Key + f.Value ) )}";
        if( key == LookedAt ) return;
        (LookedAt, OnFile) = (key, false);
        List<string> own = [.. option.Files.Select( f => f.GamePath ).Where( p => p.Length > 0 )], others = [.. Siblings( option ).Select( f => f.GamePath ).Where( p => p.Length > 0 )];
        // An option that replaces nothing ("original") is seen on what the others of its group change
        Finding = Task.Run( () => Seen( own ) is { Main.Length: > 0 } seen ? seen : Seen( others ) );

        static (string Main, ModelSwap.Thing? Thing) Seen( List<string> paths ) {
            var effects = paths.Where( p => p.EndsWith( ".avfx" ) ).ToList();
            if( effects.Find( e => SkillIndex.ForEffect( e ) is { Count: > 0 } ) is { } owned ) return (owned, null);
            foreach( var path in paths.Where( p => p.StartsWith( "chara/" ) ) ) if( ModelSwap.Guess( path ) is { } thing ) return (path, thing);
            return (effects.FirstOrDefault() ?? paths.Find( p => p.EndsWith( ".tmb" ) || p.EndsWith( ".pap" ) ) ?? "", null);
        }
    }

    /// <summary>A file of the option is opened: the preview is the editor's until another option is chosen.</summary>
    private void LookAtFile() {
        if( !Split ) return;
        (OnFile, Finding, LookedWords) = (true, null, "");
        preview.EndOption();
    }

    private void StopLooking() {
        if( LookedAt.Length == 0 ) return;
        (LookedAt, LookedWords, OnFile, Finding) = ("", "", false, null);
        preview.EndOption();
    }

    // ===== A mod that is open, brought up to date =====

    /// <summary>All of the open mod, with the changes made to its files where those files were.</summary>
    private void UpdateOpenMod( ModPackage open ) {
        // Which of its files each change began as: by contents, since the pack keeps files under their own names
        var began = Edits.Select( e => (Edit: e, Was: File.Exists( e.Place ) && EffectMod.EntryOf( e.Place ) != null ? ModPack.Hash( File.ReadAllBytes( e.Place ) ) : "") ).ToList();
        Import( open.Source, How.Whole, then: () => {
            var put = 0;
            foreach( var (edit, was) in began ) {
                var homes = Pack.Options.Select( o => o.Option ).Where( o => o.Files.Any( f => !f.Whole && f.GamePath == edit.Target && ( was.Length == 0 || ModPack.Holds( f.Stored, was ) ) ) ).ToList();
                foreach( var home in homes ) Put( home, edit );
                if( homes.Count > 0 ) put++;
            }
            Say( put == began.Count ? $"已读入 {Path.GetFileName( open.Source )}，{put} 处改动放回了原来的位置。在顶栏“导出”写成新的一份¦{Path.GetFileName( open.Source )} is read in, with {put} changes where they came from. Export in the top bar writes a new copy"
                : $"已读入 {Path.GetFileName( open.Source )}，{put} 处改动放回了原来的位置，还有 {began.Count - put} 处要选放进哪个选项¦{Path.GetFileName( open.Source )} is read in, with {put} changes where they came from; choose an option for the other {began.Count - put}" );
        } );
    }
}
