using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Interface;
using Hexa.NET.ImGui;
using Newtonsoft.Json.Linq;
using VfxEditor.Standalone.Core;
using ImGuiHelpers = global::Dalamud.Interface.Utility.ImGuiHelpers;

namespace VfxEditor.App;

/// <summary>
/// Puts a Penumbra mod together: what is always on, and groups of options, on the left; what the chosen one holds on the
/// right. Files come from the editors, from disk or from other mods. The pack keeps itself between runs, every change can be
/// undone, and it is written as a new .pmp after a check.
/// </summary>
internal sealed partial class PackWindow( nint owner, Func<List<(string Place, string Target, byte[] Data)>> edited, Action<string, string> openFile, Action goEdit, Action goSlot, PreviewWindow preview, Action slotPage ) {
    public const string Title = "模组打包¦Mod pack###ModPack";
    public bool IsOpen;

    private readonly ModPack Loaded = ModPack.LoadDraft();
    private ModPack? Current;
    public ModPack Pack => Current ??= Loaded;

    // What is chosen on the left: "info", "always", a group or an option
    private string Chosen = "info";
    private readonly List<string> Undo = [], Redo = [];
    private string Now = ""; // the pack as it was after the last change
    private bool Dirty;
    private List<ModPack.Problem> Problems = [];
    private readonly HashSet<string> Folded = [];

    private string Status = "";
    /// <summary>What can be done next, as buttons beside the message.</summary>
    private readonly List<(string Text, string Tip, Action Do)> Offers = [];
    private const string TakeBack = "撤销¦Undo", InPenumbra = "\0penumbra";
    private bool FocusName; // the name box of what is chosen takes the keyboard
    private string MoreOf = ""; // the line whose "…" was clicked
    private bool StatusBad;
    private Task? Working;
    private float Progress;
    private Action? Then;
    private IEnumerator<(float Done, List<ModPack.Problem> Found)>? Checking;
    private List<ModPack.Problem>? FileProblems;
    private string? ExportTo;

    // Where the files in the editors belong: opened from here, or put in before. Their next version can go there again
    private readonly Dictionary<string, (string Option, string GamePath, string Stored)> Opened = new( StringComparer.OrdinalIgnoreCase );
    /// <summary>A file changed in the editors. Key tells it from the others, Hash its contents.</summary>
    private sealed record Edit( string Key, string Place, string Target, byte[] Data, string Hash );
    private List<Edit> Edits = [];
    private double EditsAt;

    private ModPack.PackFile? Hovered;
    private int HoveredFrame;
    private object? Dragged;

    private static float S => ImGuiHelpers.GlobalScale;
    private static float IconWidth => ImGui.CalcTextSize( FontAwesomeIcon.TrashAlt.ToIconString() ).X + ImGui.GetStyle().FramePadding.X * 2;

    private static float EditWidth => ImGui.CalcTextSize( $"{FontAwesomeIcon.PencilAlt.ToIconString()} {Gui.T( "编辑¦Edit" )}" ).X + ImGui.GetStyle().FramePadding.X * 2;

    private static readonly (string English, string Chinese)[] System = [
        (@"Unable to read beyond the end of the stream\.?", "文件不完整，读到一半就结束了"),
        (@"The process cannot access the file '([^']*)' because it is being used by another process\.?", "$1 正被别的程序占用"),
        (@"Access to the path '([^']*)' is denied\.?", "没有权限写入 $1"),
        (@"Could not find (?:file|a part of the path) '([^']*)'\.?", "找不到 $1"),
        (@"There is not enough space on the disk[^\n]*", "磁盘空间不够"),
        (@"(?:End of Central Directory record could not be found|Central Directory corrupt|A local file header is corrupt|Number of entries expected in End Of Central Directory[^\n]*)\.?", "压缩包损坏，或者不是压缩包"),
        (@"(?:Unexpected character encountered|Unexpected end|Error reading|Invalid character)[^\n]*", "文件里的 JSON 内容有错"),
        (@" does not read back: ", "："),
    ];

    /// <summary>A message in the chosen language only: many from the core have both in one line, and the system's are in English.</summary>
    internal static string Plain( string text ) {
        text = Gui.T( text );
        if( !Gui.Chinese ) return text;
        foreach( var (english, chinese) in System ) text = Regex.Replace( text, english, chinese );
        text = Regex.Replace( text, @"^[ -~]+ / (?=[\u4e00-\u9fff])", "" );
        text = Regex.Replace( text, @"(?<=[\u3000-\u9fff\uff00-\uffef]) ?/ [A-Za-z][ -~]*", "" );
        text = Regex.Replace( text, @"(?<=[\u4e00-\u9fff]) [a-z][a-z' ]+(?= —|: )", "" );
        return Regex.IsMatch( text, @"[\u4e00-\u9fff]" ) ? text : $"出错了：{text}";
    }

    public void Say( string text, bool bad = false ) { (Status, StatusBad) = (Plain( text ), bad); Offers.Clear(); }

    private void Offer( string text, Action action, string tip = "" ) => Offers.Add( (text, tip, action) );

    /// <summary>A change that takes something away, with its undo right beside the message.</summary>
    private void Remove( string what, Action action ) {
        var steps = Undo.Count;
        Change( action );
        if( Undo.Count == steps ) return;
        Say( $"已删除 {what}¦Deleted {what}" );
        Offer( TakeBack, () => { Step( Undo, Redo ); Status = ""; } );
    }

    // ===== Changes =====

    /// <summary>Changes the pack in one step that can be undone.</summary>
    public void Change( Action action ) {
        Settle();
        try { action(); }
        catch( Exception e ) { Say( e.Message, true ); }
        Dirty = true;
        Settle();
    }

    /// <summary>Takes what was typed since the last change as a step, keeps the pack on disk and looks it over.</summary>
    private void Settle() {
        if( Now.Length == 0 ) (Now, Problems) = (Pack.ToJson().ToString(), Pack.Check());
        if( !Dirty ) return;
        Dirty = false;
        var after = Pack.ToJson().ToString();
        if( after == Now ) return;
        Undo.Add( Now );
        if( Undo.Count > 100 ) Undo.RemoveAt( 0 );
        Redo.Clear();
        Now = after;
        Offers.RemoveAll( o => o.Text == TakeBack );
        Changed();
    }

    private void Changed() {
        Problems = Pack.Check();
        FileProblems = null;
        Checking = null;
        try { Pack.SaveDraft(); }
        catch( IOException e ) { Say( e.Message, true ); }
    }

    private void Step( List<string> from, List<string> to ) {
        Settle();
        if( from.Count == 0 ) return;
        to.Add( Now );
        Now = from[^1];
        from.RemoveAt( from.Count - 1 );
        Current = ModPack.FromJson( JObject.Parse( Now ) );
        Changed();
    }

    private void Run( string words, Action work, Action done ) {
        if( Working != null ) return;
        Say( words );
        Progress = 0;
        Then = done;
        Working = Task.Run( work );
    }

    /// <summary>Self-test: mods brought in one after another ("=x.pmp" as an option), then written.</summary>
    public void Test( IEnumerable<string> mods, string? output ) {
        foreach( var mod in mods ) Waiting.Enqueue( () => { if( mod.EndsWith( ".pmp" ) ) Import( mod.TrimStart( '=' ), mod.StartsWith( '=' ) ? How.Option : How.Whole ); else AddFiles( Pack.Always, [mod] ); } );
        if( output != null ) Waiting.Enqueue( () => Check( output ) );
    }
    private readonly Queue<Action> Waiting = new();

    // Files dropped together come one by one; they go in as one step
    private readonly HashSet<string> Loose = [];
    private string LooseFor = "";

    private void Work() {
        if( Working == null && Checking == null && Loose.Count > 0 ) {
            List<string> files = [.. Loose];
            Loose.Clear();
            if( Pack.Find( LooseFor ) is { } to ) AddFiles( to, files );
        }
        if( Working == null && Checking == null && Waiting.TryDequeue( out var next ) ) next();
        if( Working is { IsCompleted: true } task ) {
            var then = Then;
            (Working, Then) = (null, null);
            Status = "";
            if( task.Exception?.InnerException is { } error ) { Dalamud.Error( error, "Mod pack" ); Say( error.Message, true ); }
            else then?.Invoke();
        }
        if( Checking == null ) return;
        // A few files each frame, so the window goes on
        var clock = Stopwatch.StartNew();
        while( clock.ElapsedMilliseconds < 12 ) {
            if( Checking.MoveNext() ) { Progress = Checking.Current.Done; FileProblems!.AddRange( Checking.Current.Found ); continue; }
            Checking = null;
            Dirty = true; // settings gear effects need may have been added
            var found = FileProblems;
            Settle();
            FileProblems = found;
            var bad = Problems.Concat( FileProblems! ).Count( p => p.Error );
            var to = ExportTo;
            ExportTo = null;
            if( to == null || bad > 0 ) {
                Say( bad > 0 ? $"检查完：{bad} 个错误¦Checked: {bad} errors" : "检查通过¦Everything checks out", bad > 0 );
                if( to != null && Problems.All( p => !p.Error ) ) Offer( "仍然继续¦Go ahead anyway", () => Deliver( to ), "用到有错误的文件时，游戏可能崩溃或不显示¦The game may crash or show nothing where files with errors are used" );
            }
            else Deliver( to );
            break;
        }
    }

    private void Check( string? output ) {
        Settle();
        if( Checking != null || Working != null ) return;
        ExportTo = output;
        FileProblems = [];
        if( output != null && Problems.Find( p => p.Error ) is { } first ) {
            ExportTo = null;
            Chosen = first.Where.Length > 0 ? first.Where : "info";
            Say( "先改好下面标出的问题¦Put right what is marked below first", true );
            return;
        }
        Checking = Pack.CheckFiles().GetEnumerator();
        Progress = 0;
        Say( "正在检查每个文件…¦Checking every file…" );
    }

    /// <summary>How often the mod was installed or written since the start.</summary>
    public int Delivered { get; private set; }

    private void Deliver( string to ) { if( to == InPenumbra ) Install(); else Write( to ); }

    /// <summary>Into Penumbra's folder, or up to date there if it was installed before.</summary>
    private void Install() {
        var pack = Pack.Clone();
        var temp = Path.Combine( ModPack.Folder, $"install-{Environment.TickCount64:x}.pmp" );
        (string Folder, bool Updated) result = default;
        var told = false;
        Run( "正在装进 Penumbra…¦Installing in Penumbra…", () => {
            try {
                pack.Write( temp, p => Progress = p );
                result = PenumbraLibrary.InstallPack( pack.Id, temp );
                told = PenumbraLibrary.TellPenumbra( result.Folder );
            }
            finally { File.Delete( temp ); }
        }, () => {
            Delivered++;
            var name = Path.GetFileName( result.Folder );
            Say( ( result.Updated ? $"已更新 Penumbra 里的 {name}¦{name} is up to date in Penumbra" : $"已装进 Penumbra：{name}¦Installed in Penumbra: {name}" ) );
            Status += Gui.T( told ? ( result.Updated ? "" : "。在 Penumbra 里启用它就能看到¦. Switch it on in Penumbra to see it" ) : "。游戏没开或没有回应：进游戏后在 Penumbra 里重新扫描模组¦. The game did not answer: rediscover the mods in Penumbra" );
            Offer( "打开文件夹¦Open folder", () => Process.Start( new ProcessStartInfo( "explorer.exe", $"\"{result.Folder}\"" ) { UseShellExecute = true } ) );
        } );
    }

    /// <summary>The mod as it looks with this option chosen, in the running game until it is taken back.</summary>
    private void TryInGame( ModPack.Option option ) {
        var files = With( option );
        var label = Pack.Label( option );
        Run( "正在送进游戏…¦Sending it to the game…", () => {
            if( files.Count > 0 ) GameBridge.Push( files.Select( f => new ModExport.Item( f.Key, ModPack.Read( f.Value ) ) ) );
            else GameBridge.Send( new() { ["command"] = "clear" } );
        }, () => {
            Say( $"游戏里现在是 {label}（临时，不用安装）¦The game now shows {label} (for now, without installing)" );
            Offer( "撤回¦Take back", () => Run( "正在撤回…¦Taking it back…", () => GameBridge.Send( new() { ["command"] = "clear" } ), () => Say( "已从游戏里撤回¦Taken back from the game" ) ) );
        } );
    }

    /// <summary>Every file that counts with this option chosen and the rest as when first installed: the store's name by game path.</summary>
    private Dictionary<string, string> With( ModPack.Option option ) {
        var mine = Pack.GroupOf( option );
        Dictionary<string, string> files = [];
        void Put( ModPack.Option from ) { foreach( var f in from.Files.Where( f => f.GamePath.Length > 0 ) ) files[f.GamePath] = f.Stored; }
        Put( Pack.Always );
        foreach( var group in Pack.Groups.Where( g => g.Kept == null && g != mine ).OrderBy( g => g.Priority ) )
            foreach( var on in group.Multi ? group.Options.Where( o => o.On ).OrderBy( o => o.Priority ) : group.Options.Where( o => o == ModPack.Chosen( group ) ) ) Put( on );
        Put( option );
        return files;
    }

    private void Write( string output ) {
        var pack = Pack.Clone();
        Run( "正在写出…¦Writing…", () => pack.Write( output, p => Progress = p ), () => {
            Delivered++;
            Say( $"已导出 {Path.GetFileName( output )}，在 Penumbra 里导入即可¦Written: {Path.GetFileName( output )}. Import it in Penumbra" );
            Offer( "打开所在文件夹¦Open folder", () => Process.Start( new ProcessStartInfo( "explorer.exe", $"/select,\"{output}\"" ) { UseShellExecute = true } ) );
            ModWatch.Record( output, [.. pack.Options.SelectMany( o => o.Option.Files.Select( f => f.GamePath ) ).Distinct()] );
        } );
    }

    // ===== Bringing in =====

    private enum How { Whole, Option }

    /// <summary>A .pmp or mod folder: all of it beside what is here, or as one option.</summary>
    private void Import( string path, How how, string groupId = "", Action? then = null ) {
        List<string> notes = [];
        ModPack? read = null;
        Run( $"正在读取 {Path.GetFileName( path )}…¦Reading {Path.GetFileName( path )}…", () => read = ModPack.Open( path, notes ), () => Change( () => {
            var name = read!.Name.Length > 0 ? read.Name : Path.GetFileNameWithoutExtension( path );
            if( how == How.Whole ) {
                var fresh = Pack.Empty && Pack.Name.Length == 0;
                var replaced = Pack.Add( read );
                if( fresh ) (Pack.Always.Description, Chosen) = ("", "info");
                if( replaced > 0 ) notes.Add( Gui.T( $"“总是启用”里有 {replaced} 个文件被它替换¦It replaced {replaced} files that are always on" ) );
                Say( $"已加入 {name}：{read.Groups.Count} 个组，{read.Options.Sum( o => o.Option.Files.Count )} 个文件¦Added {name}: {read.Groups.Count} groups, {read.Options.Sum( o => o.Option.Files.Count )} files" );
            }
            else {
                var shown = Pack.FindGroup( Chosen ) ?? ( Pack.Find( Chosen ) is { } at ? Pack.GroupOf( at ) : null );
                var group = Pack.FindGroup( groupId ) ?? Pack.Groups.Find( g => g.Kept == null && !g.Multi && g.Options.Any( SlotFx.In ) ) ?? ( shown is { Kept: null, Multi: false } ? shown : null ) ?? Pack.AddGroup( Gui.T( "特效¦Effect" ), false );
                var option = Pack.AddAsOption( read, group, name, out var left );
                Chosen = option.Id;
                if( Pack.Name.Trim().Length == 0 ) Pack.Name = name;
                if( left.Count > 0 ) notes.Add( Gui.T( $"特殊分组 {string.Join( "、", left )} 不能变成选项，没有带进来¦The special groups {string.Join( ", ", left )} cannot become an option and were left out" ) );
                Say( $"已加为选项：{group.Name} / {option.Name}¦Added as an option: {group.Name} / {option.Name}" );
            }
            if( notes.Count > 0 ) Status += "\n" + string.Join( "\n", notes );
            then?.Invoke();
        } ) );
    }

    /// <summary>Fills the empty pack with a mod that has one single choice.</summary>
    public void Example( string name, string choice, IEnumerable<(string Name, List<(string Path, byte[] Data)> Files)> options ) {
        Change( () => {
            Pack.Name = name;
            var group = Pack.AddGroup( choice, false );
            foreach( var (called, files) in options ) {
                var option = ModPack.AddOption( group, called );
                foreach( var (path, data) in files ) ModPack.SetFile( option, path, data );
            }
            SetOn( group, group.Options[0], true );
            Chosen = group.Options[0].Id;
        } );
        Say( $"已放进例子：{name}。看完点“新建”，再做自己的模组¦The example is in: {name}. Click “New” afterwards to make your own mod" );
    }

    /// <summary>A finished mod as one option of a single choice (made if there is none).</summary>
    public void AddProduct( string path ) => Import( path, How.Option );

    private static string GuessPath( string file, string? root = null ) {
        var path = ModPack.Game( root == null ? file : Path.GetRelativePath( root, file ) );
        // From the first folder that is one of the game's: …/vfx/common/eff/x.avfx
        foreach( var top in new[] { "chara/", "vfx/", "bgcommon/", "bg/", "ui/", "sound/", "music/", "shader/" } ) if( ( "/" + path ).IndexOf( "/" + top, StringComparison.Ordinal ) is >= 0 and var at ) return path[at..];
        return "";
    }

    /// <summary>The game path by the folders a file is in, or by its name; a picture stands for the texture.</summary>
    private static string Named( string file, string? root ) {
        var path = GuessPath( file, root );
        if( path.Length == 0 ) return ModelSwap.PathOf( file );
        return TexImport.Is( file ) && !TexImport.IsGame( file ) ? Path.ChangeExtension( path, path.StartsWith( "vfx/" ) || path.Contains( "/vfx/" ) ? ".atex" : ".tex" ) : path;
    }

    private void AddFiles( ModPack.Option option, IEnumerable<string> files, string? root = null ) {
        var known = Edits.Where( e => e.Place.Length > 0 && e.Target.Length > 0 ).ToLookup( e => e.Place, e => e.Target, StringComparer.OrdinalIgnoreCase );
        var id = option.Id;
        var list = files.Select( f => (File: f, Path: known[f].FirstOrDefault() ?? SkillReplace.GamePathOf( f ) ?? Named( f, root )) ).ToList();
        List<(string Path, string Stored, string File)> read = [];
        List<string> failed = [];
        Run( "正在加入文件…¦Adding files…", () => {
            foreach( var (file, path) in list ) {
                try { read.Add( (path, Stored( file, path ), file) ); }
                catch( Exception e ) { failed.Add( e is ArgumentException ? Plain( e.Message ) : $"{Path.GetFileName( file )}: {e.Message}" ); }
                Progress = ( read.Count + failed.Count ) / ( float )list.Count;
            }
        }, () => Change( () => {
            if( Pack.Find( id ) is not { } to ) return;
            foreach( var (path, stored, file) in read ) {
                if( to.Files.Any( f => f.Whole && f.GamePath == path ) ) { failed.Add( Plain( $"{path}：SlotFX 成品的文件不能单独换¦{path}: a file of a finished SlotFX effect is not replaced by itself" ) ); continue; }
                if( path.Length > 0 && to.Files.Find( f => f.GamePath == path ) is { } old ) (old.Stored, old.FromMod, old.From) = (stored, false, file);
                else to.Files.Add( new() { GamePath = path, Stored = stored, From = file } );
            }
            var blank = read.Count( r => r.Path.Length == 0 );
            Say( $"已加入 {read.Count} 个文件{( blank > 0 ? $"，其中 {blank} 个要填游戏路径" : "" )}¦Added {read.Count} files{( blank > 0 ? $"; {blank} still need a game path" : "" )}", false );
            if( failed.Count > 0 ) Say( string.Join( "\n", failed ), true );
        } ) );
    }

    private void Swap( ModPack.PackFile row, string file ) {
        if( row.Whole ) { Say( "SlotFX 成品的文件不能单独换，请把整个成品重新加进来¦A file of a finished SlotFX effect is not replaced by itself; add the whole mod again", true ); return; }
        try {
            var stored = Stored( file, row.GamePath );
            Change( () => (row.Stored, row.FromMod, row.From) = (stored, false, file) );
            Say( $"已换成 {Path.GetFileName( file )}¦Now {Path.GetFileName( file )}" );
        }
        catch( Exception e ) { Say( e.Message, true ); }
    }

    /// <summary>A file dropped on the window: a mod is brought in, any other goes into the option that is shown.</summary>
    public bool TakeDrop( string path ) {
        if( !IsOpen || !Gui.Modern || ImGui.GetFrameCount() - HoveredFrame > 3 ) return false;
        if( path.EndsWith( ".pmp", StringComparison.OrdinalIgnoreCase ) ) { Import( path, Pack.FindGroup( Chosen ) != null || Pack.Find( Chosen ) is { } o && o != Pack.Always ? How.Option : How.Whole, ( Pack.FindGroup( Chosen ) ?? ( Pack.Find( Chosen ) is { } at ? Pack.GroupOf( at ) : null ) )?.Id ?? "" ); return true; }
        if( Path.GetExtension( path ).ToLowerInvariant() is ".vfxproj" or ".json" or ".zip" ) return false;
        if( Hovered is { } row && !Directory.Exists( path ) && ( Path.GetExtension( path ).Equals( Path.GetExtension( row.GamePath ), StringComparison.OrdinalIgnoreCase ) || TexImport.IsGame( row.GamePath ) && TexImport.Is( path ) ) ) {
            Swap( row, path );
            return true;
        }
        var option = Pack.Find( Chosen ) ?? ( Pack.Groups.Count == 0 ? Pack.Always : null );
        if( option == null ) { Say( "先在左边选一个选项，再把文件拖进来¦Choose an option on the left first, then drop the file", true ); return true; }
        Chosen = option.Id;
        if( Directory.Exists( path ) ) Waiting.Enqueue( () => { if( Pack.Find( option.Id ) is { } to ) AddFiles( to, Directory.EnumerateFiles( path, "*", SearchOption.AllDirectories ).Where( f => GuessPath( f, path ).Length > 0 || Useful( f ) ), path ); } );
        else (LooseFor, _) = (option.Id, Loose.Add( path ));
        return true;
    }

    /// <summary>The files changed in the editors, looked up at most every second and a half: it compares every open file.</summary>
    private void LookAtEdits() {
        if( ImGui.GetTime() < EditsAt || ImGui.IsAnyItemActive() ) return;
        ReadEdits();
    }

    private void ReadEdits() {
        try {
            Edits = [.. edited().Select( e => {
                var key = e.Place.Length > 0 ? e.Place : e.Target;
                var target = Opened.TryGetValue( key, out var from ) && Home( from ) is { } file ? file.GamePath : e.Target;
                return new Edit( key, e.Place, ModPack.Game( target ), e.Data, ModPack.Hash( e.Data ) );
            } )];
        }
        catch( Exception e ) { Dalamud.Error( e, "Edited files" ); Edits = []; }
        EditsAt = ImGui.GetTime() + 1.5;
    }

    /// <summary>The file in the pack an editor's file came from or went into; its path may have been changed since.</summary>
    private ModPack.PackFile? Home( (string Option, string GamePath, string Stored) from ) => Pack.Find( from.Option ) is { } option ? option.Files.Find( f => f.Stored == from.Stored ) ?? option.Files.Find( f => f.GamePath == from.GamePath && f.GamePath.Length > 0 ) : null;

    private static bool Has( ModPack.Option option, Edit edit ) => option.Files.Any( f => ( f.GamePath == edit.Target || edit.Target.Length == 0 ) && ModPack.Holds( f.Stored, edit.Hash ) );

    /// <summary>The changes no option has yet.</summary>
    private List<Edit> Waits() => [.. Edits.Where( e => !Pack.Options.Any( o => Has( o.Option, e ) ) )];

    /// <summary>The model swap a changed file is part of: its dozens of files count as one thing.</summary>
    private static ModelSwap.Swap? SwapOf( Edit edit ) => edit.Place.Length == 0 && ModelSwap.Of( edit.Target ) is { } swap && ReferenceEquals( swap.Files[edit.Target], edit.Data ) ? swap : null;

    private static string NameOf( Edit edit ) => SwapOf( edit ) is { } swap ? $"{swap.Target.Name} → {swap.SourceName}" : Path.GetFileName( edit.Target.Length > 0 ? edit.Target : edit.Key );

    /// <summary>A mod gets the name of what was changed, not of a texture that came with it ("0.atex").</summary>
    private static string Named( IReadOnlyList<Edit> files ) => Path.GetFileNameWithoutExtension( NameOf( files.FirstOrDefault( f => !HostUi.IsTexture( f.Target ) ) ?? files[0] ) );

    private void Put( ModPack.Option option, Edit edit ) {
        // A finished SlotFX effect stays as it was made
        if( SlotFx.Is( edit.Target ) || option.Files.Any( f => f.Whole && f.GamePath == edit.Target ) ) { Say( $"SlotFX 的容器文件只读，没有放进去：{edit.Target}¦SlotFX's own files are read-only; not put in: {edit.Target}", true ); return; }
        var old = Opened.TryGetValue( edit.Key, out var from ) && from.Option == option.Id ? Home( from ) : null;
        old ??= edit.Target.Length > 0 ? option.Files.Find( f => f.GamePath == edit.Target ) : null;
        var stored = ModPack.Keep( edit.Data, edit.Target.Length > 0 ? edit.Target : edit.Key );
        if( old == null ) option.Files.Add( old = new() { GamePath = edit.Target } );
        (old.Stored, old.FromMod) = (stored, false);
        Opened[edit.Key] = (option.Id, old.GamePath, stored);
    }

    /// <summary>What model swaps change in the game's tables goes into the option with their files.</summary>
    private static void Tables( ModPack.Option option, IEnumerable<Edit> files ) {
        foreach( var swap in files.Select( SwapOf ).Where( s => s != null ).Distinct().ToList() ) {
            foreach( var old in option.Settings.Where( s => ModelSwap.About( swap!, s ) ).ToList() ) old.Remove();
            foreach( var setting in swap!.Settings ) option.Settings.Add( setting.DeepClone() );
        }
    }

    private void TakeEdits( ModPack.Option option, IEnumerable<Edit> files ) => Change( () => {
        var list = files.ToList();
        foreach( var edit in list ) Put( option, edit );
        Tables( option, list );
        if( Pack.Name.Trim().Length == 0 && list.Count > 0 ) Pack.Name = Named( list );
        var blank = list.Count( e => e.Target.Length == 0 );
        Say( $"已放进 {Pack.Label( option )}：{list.Count} 个文件{( blank > 0 ? "。还要填它替换游戏里的哪个文件" : "" )}¦{list.Count} files put into {Pack.Label( option )}{( blank > 0 ? ". Say which of the game's files it replaces" : "" )}" );
    } );

    private ModPack.Group? Shown => Pack.FindGroup( Chosen ) ?? ( Pack.Find( Chosen ) is { } at ? Pack.GroupOf( at ) : null );

    /// <summary>The single choice new variants go to: the one shown, else the first, else a new one that starts with "original".</summary>
    private ModPack.Group Variants() {
        if( Shown is { Kept: null } shown ) return shown;
        if( Pack.Groups.Find( g => g.Kept == null && !g.Multi ) is { } first ) return first;
        var group = Pack.AddGroup( Gui.T( "款式¦Style" ), false );
        ModPack.AddOption( group, Gui.T( "原版¦Original" ) );
        return group;
    }

    private void SaveAsOption( IReadOnlyList<Edit> files, ModPack.Group? to = null, string name = "" ) {
        ModPack.Option? made = null;
        Change( () => {
            var group = to ?? Variants();
            made = ModPack.AddOption( group, name.Trim().Length > 0 ? name.Trim() : Gui.T( $"款式 {group.Options.Count}¦Style {group.Options.Count}" ) );
            foreach( var edit in files ) Put( made, edit );
            Tables( made, files );
            // Someone who installs it should see something: the first real variant is on, not "original"
            if( !group.Multi && group.Options.Count( o => o.Files.Count > 0 ) == 1 ) SetOn( group, made, true );
            if( Pack.Name.Trim().Length == 0 && files.Count > 0 ) Pack.Name = Named( files );
        } );
        if( made == null ) return;
        (Chosen, FocusName) = (made.Id, name.Length == 0);
        Say( $"已存成选项 {Pack.Label( made )}¦Saved as the option {Pack.Label( made )}" );
    }

    /// <summary>Changes that wait in the editors, with the places they most likely go.</summary>
    private void ChangesCard() {
        var waits = Waits();
        if( waits.Count == 0 || Pack.Empty ) return;
        var homes = waits.Where( e => Opened.TryGetValue( e.Key, out var from ) && Home( from ) != null ).ToList();
        var home = homes.Select( e => Opened[e.Key].Option ).Distinct().ToList() is { Count: 1 } one ? Pack.Find( one[0] ) : null;
        Modern.Card( "##waits", () => {
            var names = string.Join( Gui.Chinese ? "、" : ", ", waits.Select( NameOf ).Distinct().Take( 3 ) ) + ( waits.Select( NameOf ).Distinct().Count() > 3 ? "…" : "" );
            Modern.Hint( FontAwesomeIcon.PencilAlt, $"编辑器里有新改动：{names}¦New changes in the editors: {names}" );
            var first = true;
            void Next( string words ) { if( first ) first = false; else Modern.Flow( words, true ); }
            if( homes.Count > 0 ) {
                var words = home != null ? $"更新 {Pack.Label( home )}¦Update {Pack.Label( home )}" : "更新原来的选项¦Update where they came from";
                Next( words );
                if( Modern.Secondary( FontAwesomeIcon.Sync, words ) ) Change( () => { foreach( var e in homes ) Put( Pack.Find( Opened[e.Key].Option ), e ); foreach( var to in homes.GroupBy( e => Opened[e.Key].Option ).ToList() ) if( Pack.Find( to.Key ) is { } into ) Tables( into, to ); Say( $"已更新 {homes.Count} 个文件¦{homes.Count} files updated" ); } );
            }
            else if( Pack.Find( Chosen ) is { } shown && !SlotFx.In( shown ) ) {
                var words = $"放进 {Pack.Label( shown )}¦Put into {Pack.Label( shown )}";
                Next( words );
                if( Modern.Secondary( FontAwesomeIcon.ArrowDown, words ) ) TakeEdits( shown, waits );
            }
            Next( "存成新选项¦Save as a new option" );
            if( Modern.Secondary( FontAwesomeIcon.Plus, "存成新选项¦Save as a new option" ) ) SaveAsOption( waits, home != null ? Pack.GroupOf( home ) : null );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "做几种颜色时：改好一种存一个，再接着改下一种¦For colour variants: save one, then go on to the next" );
        }, 0, Modern.Blue );
        ImGui.Spacing();
    }

    // ===== Saving from the editors' bar =====

    private string SaveName = "", SaveTo = "";
    private readonly HashSet<string> Skipped = [];

    /// <summary>The popup of the top bar's "save as option": without leaving the editor, name the variant and go on.</summary>
    public void SavePopup( string id, Action look ) {
        ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 14, 12 ) * S );
        ImGui.SetNextWindowSizeConstraints( new Vector2( 380 * S, 0 ), new Vector2( 380 * S, 640 * S ) );
        var open = ImGui.BeginPopup( id );
        ImGui.PopStyleVar();
        if( !open ) return;
        if( ImGui.IsWindowAppearing() ) {
            ReadEdits();
            Skipped.Clear();
            SaveName = "";
            if( SaveTo.Length == 0 || SaveTo is not ("always" or "new") && Pack.FindGroup( SaveTo ) == null ) SaveTo = Pack.Groups.Find( g => g.Kept == null )?.Id ?? "new";
        }
        var files = Edits.Where( e => !Skipped.Contains( e.Key ) ).ToList();
        var name = Pack.Name.Trim().Length > 0 ? Pack.Name : Gui.T( "新模组¦new mod" );
        Gui.TextUnformatted( $"存进模组“{name}”¦Save into the mod \"{name}\"" );
        ImGui.Spacing();
        if( Edits.Count == 0 ) {
            Modern.Hint( FontAwesomeIcon.InfoCircle, "还没有改动过的文件。先改点什么，再来存。¦Nothing is changed yet. Edit something first." );
            ImGui.Spacing();
            if( Modern.Secondary( FontAwesomeIcon.BoxOpen, "打开模组打包¦Open the mod pack" ) ) { ImGui.CloseCurrentPopup(); look(); }
            ImGui.EndPopup();
            return;
        }
        var home = files.Where( e => Opened.TryGetValue( e.Key, out var from ) && Home( from ) != null && !Has( Pack.Find( from.Option ), e ) ).ToList();
        if( home.Count == files.Count && home.Select( e => Opened[e.Key].Option ).Distinct().ToList() is { Count: 1 } one && Pack.Find( one[0] ) is { } last ) {
            if( Modern.Primary( FontAwesomeIcon.Sync, $"更新 {Pack.Label( last )}¦Update {Pack.Label( last )}", Modern.Blue, true, -1 ) ) { TakeEdits( last, files ); Done( last ); }
            Gui.SeparatorText( "或者存成新的¦Or save as a new one" );
        }
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( "放到¦Goes to" );
        ImGui.SameLine( 64 * S );
        ImGui.SetNextItemWidth( -1 );
        var where = SaveTo == "always" ? Gui.T( "总是启用（不做选项）¦Always on (no option)" ) : SaveTo == "new" ? Gui.T( "新的单选组¦A new single choice" ) : Pack.FindGroup( SaveTo )!.Name;
        if( ImGui.BeginCombo( "##to", where ) ) {
            foreach( var group in Pack.Groups.Where( g => g.Kept == null ) ) if( ImGui.Selectable( $"{group.Name}##{group.Id}", SaveTo == group.Id ) ) SaveTo = group.Id;
            if( Gui.Selectable( "新的单选组¦A new single choice", SaveTo == "new" ) ) SaveTo = "new";
            if( Gui.Selectable( "总是启用（不做选项）¦Always on (no option)", SaveTo == "always" ) ) SaveTo = "always";
            ImGui.EndCombo();
        }
        var enter = false;
        if( SaveTo != "always" ) {
            ImGui.AlignTextToFramePadding();
            Gui.TextDisabled( "选项名¦Name" );
            ImGui.SameLine( 64 * S );
            ImGui.SetNextItemWidth( -1 );
            if( ImGui.IsWindowAppearing() ) ImGui.SetKeyboardFocusHere();
            enter = Gui.InputTextWithHint( "##name", "例如 蓝色¦e.g. Blue", ref SaveName, 128, ImGuiInputTextFlags.EnterReturnsTrue );
        }
        ImGui.Spacing();
        foreach( var swap in Edits.GroupBy( SwapOf ).Where( g => g.Key != null ) ) {
            var on = swap.Any( e => !Skipped.Contains( e.Key ) );
            var (called, count) = (NameOf( swap.First() ), swap.Count());
            if( Gui.Checkbox( count == 1 ? $"{called}##{swap.Key}" : $"{count} 个文件：{called}##{swap.Key}¦{count} files: {called}##{swap.Key}", ref on ) ) foreach( var e in swap ) if( on ) Skipped.Remove( e.Key ); else Skipped.Add( e.Key );
        }
        foreach( var edit in Edits.Where( e => SwapOf( e ) == null ).Take( 30 ) ) {
            var on = !Skipped.Contains( edit.Key );
            if( Gui.Checkbox( $"{NameOf( edit )}##{edit.Key}", ref on ) ) { if( on ) Skipped.Remove( edit.Key ); else Skipped.Add( edit.Key ); }
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( edit.Target.Length > 0 ? edit.Target : "还没有替换路径，存好后在打包里填¦No path yet: fill it in in the pack afterwards" );
        }
        ImGui.Spacing();
        var ready = files.Count > 0;
        if( ( SaveButton( ready ) || enter && ready ) && Save( files ) is { } made ) Done( made );
        ImGui.SameLine();
        if( Modern.Secondary( FontAwesomeIcon.BoxOpen, "存好去打包¦Save, then pack", ready ) && Save( files ) is { } also ) { Done( also ); look(); }
        ImGui.EndPopup();
    }

    private static bool SaveButton( bool ready ) {
        var hit = Modern.Primary( FontAwesomeIcon.Save, "存好，继续编辑¦Save and go on", Modern.Blue, ready );
        Spots.Mark( "option.save" );
        return hit;
    }

    private ModPack.Option? Save( IReadOnlyList<Edit> files ) {
        if( SaveTo == "always" ) { TakeEdits( Pack.Always, files ); return Pack.Always; }
        if( SaveTo == "new" ) Change( () => {
            var group = Pack.AddGroup( Gui.T( "款式¦Style" ), false );
            ModPack.AddOption( group, Gui.T( "原版¦Original" ) );
            SaveTo = group.Id;
        } );
        SaveAsOption( files, Pack.FindGroup( SaveTo ), SaveName );
        return Pack.Find( Chosen );
    }

    private void Done( ModPack.Option option ) {
        ImGui.CloseCurrentPopup();
        Toasts.Show( Gui.T( $"已存进 {Pack.Label( option )}¦Saved into {Pack.Label( option )}" ) );
    }

    private void Open( ModPack.Option option, ModPack.PackFile file ) {
        var path = ModPack.Copy( file );
        Opened[path] = (option.Id, file.GamePath, file.Stored);
        // Textures only this mod has, for the preview
        foreach( var other in Pack.Options.SelectMany( o => o.Option.Files ).Concat( option.Files ).Where( f => HostUi.IsTexture( f.GamePath ) && ModPack.Size( f.Stored ) > 0 && !Dalamud.GameFileExists( f.GamePath ) ) ) GameOverlay.AddMade( other.GamePath, ModPack.PathOf( other.Stored ) );
        LookAtFile();
        openFile( path, file.GamePath );
    }

    // ===== Drawing =====

    public void Draw() {
        if( !IsOpen ) { StopLooking(); return; }
        Work();
        if( !ImGui.IsAnyItemActive() ) Settle();
        if( Split ) { DrawSplit(); return; }
        StopLooking();
        ImGui.SetNextWindowSize( new Vector2( 1080, 700 ) * S, ImGuiCond.FirstUseEver );
        if( Gui.Begin( Title, ref IsOpen ) ) {
            if( ImGui.IsWindowHovered( ImGuiHoveredFlags.RootAndChildWindows | ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) ) HoveredFrame = ImGui.GetFrameCount();
            Hovered = null;
            LookAtEdits();
            Toolbar();
            StatusLine();
            ChangesCard();
            Keys();
            var side = MathF.Max( 230 * S, ImGui.GetContentRegionAvail().X * 0.3f );
            ImGui.PushStyleColor( ImGuiCol.ChildBg, new Vector4( 0, 0, 0, 0.14f ) );
            ImGui.PushStyleVar( ImGuiStyleVar.ChildRounding, 6 * S );
            ImGui.PushStyleVar( ImGuiStyleVar.WindowPadding, new Vector2( 6, 6 ) * S );
            ImGui.BeginChild( "##tree", new Vector2( side, 0 ), ImGuiChildFlags.AlwaysUseWindowPadding );
            ImGui.PopStyleVar( 2 );
            ImGui.PopStyleColor();
            Tree();
            ImGui.EndChild();
            ImGui.SameLine( 0, 10 * S );
            if( ImGui.BeginChild( "##page" ) ) Page();
            ImGui.EndChild();
            UndoKeys();
        }
        ImGui.End();
    }

    /// <summary>Ctrl+Z belongs to the pack while its window has the keyboard.</summary>
    private void UndoKeys() {
        if( !ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) || !ImGui.GetIO().KeyCtrl || ImGui.IsAnyItemActive() || Playback.LastUndoFrame == ImGui.GetFrameCount() ) return;
        if( ImGui.IsKeyPressed( ImGuiKey.Z ) ) { Playback.LastUndoFrame = ImGui.GetFrameCount(); Step( Undo, Redo ); }
        if( ImGui.IsKeyPressed( ImGuiKey.Y ) ) { Playback.LastUndoFrame = ImGui.GetFrameCount(); Step( Redo, Undo ); }
    }

    /// <summary>F2 names what is chosen, Delete removes it (with an undo), as in Explorer.</summary>
    private void Keys() {
        if( !ImGui.IsWindowFocused( ImGuiFocusedFlags.RootAndChildWindows ) || ImGui.IsAnyItemActive() ) return;
        var group = Pack.FindGroup( Chosen );
        var option = Pack.Find( Chosen ) is { } o && o != Pack.Always ? o : null;
        if( ImGui.IsKeyPressed( ImGuiKey.F2 ) && ( group is { Kept: null } || option != null ) ) FocusName = true;
        if( !ImGui.IsKeyPressed( ImGuiKey.Delete ) ) return;
        if( option != null ) Delete( Pack.GroupOf( option ), option );
        else if( group != null ) Delete( group );
    }

    private void Delete( ModPack.Group group ) => Remove( group.Name, () => { Pack.Groups.Remove( group ); Chosen = "info"; } );
    private void Delete( ModPack.Group group, ModPack.Option option ) => Remove( Pack.Label( option ), () => { group.Options.Remove( option ); if( Chosen == option.Id ) Chosen = group.Id; } );

    private void Toolbar() {
        var free = Free;
        if( !Split ) { // the new layout has these two in the top bar
            if( Modern.Primary( FontAwesomeIcon.Download, InstallWords, Modern.Blue, free && !Pack.Empty ) ) InstallNow();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( InstallHelp );
            Modern.Flow( "导出 .pmp…¦Export .pmp…", true );
            if( Modern.Secondary( FontAwesomeIcon.BoxOpen, "导出 .pmp…¦Export .pmp…", free && !Pack.Empty ) ) Export();
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "做成一个文件发给别人¦One file to give to others" );
            Modern.Flow( "加入模组…¦Add a mod…", true );
        }
        if( Modern.Secondary( FontAwesomeIcon.FileImport, "加入模组…¦Add a mod…", free ) && NativeDialogs.OpenFile( owner, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is { } mod ) Import( mod, How.Whole );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "读入一个 .pmp 的全部选项组，接着改或和现在的合并。原文件不会被改动¦Reads all the options of a .pmp, to go on with or to join with what is here. The file itself is not changed" );
        Modern.Flow( "新建¦New", true );
        if( Modern.Secondary( FontAwesomeIcon.FileAlt, "新建¦New", free && !( Pack.Empty && Pack.Name.Length == 0 ) ) ) {
            Change( () => Current = new() { Author = Pack.Author } );
            Chosen = "info";
            Say( "已新建空白模组，点撤销可找回之前的¦A new, empty mod. Undo brings the last one back" );
        }
        foreach( var (icon, from, to, tip) in new[] { (FontAwesomeIcon.Undo, Undo, Redo, "撤销¦Undo"), (FontAwesomeIcon.Redo, Redo, Undo, "重做¦Redo") } ) {
            Modern.Flow( IconWidth );
            ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 3 * S );
            ImGui.BeginDisabled( from.Count == 0 || !free );
            if( Modern.Icon( icon, tip, tip ) ) Step( from, to );
            ImGui.EndDisabled();
        }
        Modern.Flow( IconWidth );
        ImGui.SetCursorPosY( ImGui.GetCursorPosY() + 3 * S );
        ImGui.BeginDisabled( !free || Pack.Empty );
        if( Modern.Icon( FontAwesomeIcon.CheckDouble, "只检查，不导出¦Only check, write nothing", "check" ) ) CheckNow();
        ImGui.EndDisabled();
        ImGui.Spacing();
    }

    private void StatusLine() {
        if( Working != null || Checking != null ) ImGui.ProgressBar( Progress, new Vector2( -1, 4 * S ), "" );
        if( Status.Length > 0 ) {
            Modern.Card( "##status", () => {
                var busy = Working != null || Checking != null;
                if( Offers.Count > 0 ) ImGui.PushStyleVar( ImGuiStyleVar.FramePadding, new Vector2( 10, 6 ) * S ); // in line with the buttons
                if( Offers.Count > 0 ) ImGui.AlignTextToFramePadding();
                ImGui.TextColored( busy ? Modern.Blue : StatusBad ? Modern.Red : Modern.Green, ( busy ? FontAwesomeIcon.HourglassHalf : StatusBad ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.CheckCircle ).ToIconString() );
                ImGui.SameLine();
                var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
                var buttons = Offers.Sum( o => Modern.Width( o.Text, true ) + 6 * S );
                ImGui.PushTextWrapPos( right - 34 * S - buttons );
                ImGui.TextUnformatted( Status );
                ImGui.PopTextWrapPos();
                if( Offers.Count > 0 ) ImGui.PopStyleVar();
                var at = right - 28 * S - buttons;
                foreach( var (text, tip, act) in Offers.ToList() ) {
                    ImGui.SameLine( at );
                    at += Modern.Width( text, true ) + 6 * S;
                    if( Modern.Secondary( text == TakeBack ? FontAwesomeIcon.Undo : text.StartsWith( "打开" ) ? FontAwesomeIcon.FolderOpen : FontAwesomeIcon.ArrowRight, text ) ) act();
                    if( tip.Length > 0 && ImGui.IsItemHovered() ) Gui.SetTooltip( tip );
                }
                ImGui.SameLine( right - 24 * S );
                if( Modern.Icon( FontAwesomeIcon.Times, "关闭¦Close", "status" ) ) Status = "";
            }, 0, StatusBad ? Modern.Red : null );
        }
        ImGui.Spacing();
    }

    // ===== Left: the mod as a tree =====

    private IEnumerable<ModPack.Problem> All => Problems.Concat( FileProblems ?? [] );

    /// <summary>One line of the tree: an icon, a name, what it holds at the right. Returns the cursor to draw on.</summary>
    private bool Line( string id, float indent, FontAwesomeIcon icon, Vector4 colour, string name, string about, out bool iconHit, bool menu = false ) {
        var on = Chosen == id;
        var height = ImGui.GetFrameHeight() + 2 * S;
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.PushID( id );
        ImGui.SetNextItemAllowOverlap();
        var hit = ImGui.InvisibleButton( "line", new Vector2( width, height ) );
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        if( on || hovered ) draw.AddRectFilled( at, at + new Vector2( width, height ), ImGui.GetColorU32( on ? Gui.AeSelectedBg : new Vector4( 1, 1, 1, 0.05f ) ), 4 * S );
        if( on ) draw.AddRectFilled( at, at + new Vector2( 3 * S, height ), ImGui.GetColorU32( Gui.Accent ), 2 * S );
        var y = at.Y + ( height - ImGui.GetTextLineHeight() ) / 2;
        var x = at.X + 10 * S + indent;
        var glyph = icon.ToIconString();
        if( icon is FontAwesomeIcon.Circle or FontAwesomeIcon.Square ) { // empty ones: the font has them only filled
            var side = ImGui.GetTextLineHeight() * 0.72f;
            var from = new Vector2( x + S, at.Y + ( height - side ) / 2 );
            draw.AddRect( from, from + new Vector2( side ), ImGui.GetColorU32( colour ), icon == FontAwesomeIcon.Circle ? side / 2 : 2 * S, 0, 1.6f * S );
        }
        else draw.AddText( new Vector2( x, y ), ImGui.GetColorU32( colour ), glyph );
        var problems = All.Where( p => p.Where == id && id.Length > 0 || id == "info" && p.Where.Length == 0 && Pack.Name.Trim().Length == 0 && !Pack.Empty ).ToList();
        var right = at.X + width - 8 * S;
        var more = menu && ( hovered || on );
        if( more ) {
            var dots = FontAwesomeIcon.EllipsisH.ToIconString();
            right -= ImGui.CalcTextSize( dots ).X;
            var over = hovered && ImGui.GetIO().MousePos.X > right - 5 * S;
            draw.AddText( new Vector2( right, y ), ImGui.GetColorU32( over ? new Vector4( 1, 1, 1, 1 ) : Modern.Grey ), dots );
            if( over ) Gui.SetTooltip( "更多：重命名、复制、删除…¦More: rename, duplicate, delete…" );
            if( over && hit ) (MoreOf, hit) = (id, false);
            right -= 8 * S;
        }
        if( about.Length > 0 ) { right -= ImGui.CalcTextSize( about ).X; draw.AddText( new Vector2( right, y ), ImGui.GetColorU32( ImGuiCol.TextDisabled ), about ); right -= 6 * S; }
        if( problems.Count > 0 ) {
            var warn = FontAwesomeIcon.ExclamationTriangle.ToIconString();
            right -= ImGui.CalcTextSize( warn ).X;
            draw.AddText( new Vector2( right, y ), ImGui.GetColorU32( problems.Any( p => p.Error ) ? Modern.Red : Modern.Amber ), warn );
            right -= 6 * S;
        }
        var text = x + 24 * S;
        draw.PushClipRect( new Vector2( text, at.Y ), new Vector2( right, at.Y + height ), true );
        draw.AddText( new Vector2( text, y ), ImGui.GetColorU32( name.Trim().Length == 0 ? Modern.Red : new Vector4( 0.9f, 0.9f, 0.9f, 1 ) ), name.Trim().Length == 0 ? Gui.T( "（没有名称）¦(no name)" ) : name );
        draw.PopClipRect();
        if( hovered && ImGui.CalcTextSize( name ).X > right - text ) ImGui.SetTooltip( name );
        iconHit = hit && ImGui.GetIO().MousePos.X < text;
        ImGui.PopID();
        return hit;
    }

    private void Tree() {
        if( Line( "info", 0, FontAwesomeIcon.InfoCircle, Modern.Blue, Gui.T( "模组信息¦About the mod" ), "", out _ ) ) Chosen = "info";
        if( Line( "always", 0, FontAwesomeIcon.Lock, Modern.Green, Gui.T( "总是启用¦Always on" ), Pack.Always.Files.Count.ToString(), out _ ) ) Chosen = "always";
        DropFiles( Pack.Always );
        if( Split && Line( SlotLine, 0, FontAwesomeIcon.Star, Modern.Orchid, Gui.T( "穿上装备才出现的特效¦Effect that comes with gear" ), "SlotFX", out _ ) ) Chosen = SlotLine;
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        Gui.SeparatorText( "选项组¦Option groups" );
        foreach( var group in Pack.Groups.ToList() ) {
            var open = !Folded.Contains( group.Id );
            var words = group.Kept != null ? Gui.T( "特殊¦Special" ) : Gui.T( group.Multi ? "多选¦Any" : "单选¦One" );
            if( Line( group.Id, 0, open && group.Kept == null ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, Modern.Grey, group.Name, words, out var fold, true ) ) {
                if( fold || Chosen == group.Id ) { if( !Folded.Remove( group.Id ) ) Folded.Add( group.Id ); }
                Chosen = group.Id;
            }
            if( ImGui.BeginDragDropSource() ) { Drag( group ); ImGui.TextUnformatted( group.Name ); ImGui.EndDragDropSource(); }
            if( ImGui.BeginDragDropTarget() ) {
                if( Dropped() ) switch( Dragged ) {
                    case ModPack.Group from when from != group && Pack.Groups.Contains( from ): Change( () => { var to = Pack.Groups.IndexOf( group ); Pack.Groups.Remove( from ); Pack.Groups.Insert( to, from ); } ); break;
                    case ModPack.Option option when group.Kept == null: Move( option, group, group.Options.Count ); break;
                }
                ImGui.EndDragDropTarget();
            }
            Menu( group );
            if( !open || group.Kept != null ) continue;
            foreach( var option in group.Options.ToList() ) {
                var on = group.Multi ? option.On : ModPack.Chosen( group ) == option;
                var icon = group.Multi ? on ? FontAwesomeIcon.CheckSquare : FontAwesomeIcon.Square : on ? FontAwesomeIcon.DotCircle : FontAwesomeIcon.Circle;
                if( Line( option.Id, 18 * S, icon, on ? Modern.Blue : Modern.Grey, option.Name, option.Files.Count > 0 || option.Settings.Count + option.Swaps.Count == 0 ? option.Files.Count.ToString() : Gui.T( "设置¦settings" ), out var tick, true ) ) {
                    if( tick ) Change( () => SetOn( group, option, !on ) );
                    else Chosen = option.Id;
                }
                if( ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked( ImGuiMouseButton.Left ) && !tick ) FocusName = true;
                if( ImGui.IsItemHovered() && ImGui.GetIO().MousePos.X < ImGui.GetItemRectMin().X + 50 * S ) Gui.SetTooltip( "刚安装时是否选中¦Whether it is chosen when the mod is first installed" );
                if( ImGui.BeginDragDropSource() ) { Drag( option ); ImGui.TextUnformatted( option.Name ); ImGui.EndDragDropSource(); }
                if( ImGui.BeginDragDropTarget() ) {
                    if( Dropped() ) switch( Dragged ) {
                        case ModPack.Option from when from != option: Move( from, group, group.Options.IndexOf( option ) ); break;
                        case ModPack.PackFile file: MoveFile( file, option ); break;
                    }
                    ImGui.EndDragDropTarget();
                }
                Menu( group, option );
            }
            ImGui.Indent( 28 * S );
            ImGui.PushStyleColor( ImGuiCol.Text, Modern.Grey );
            if( ImGui.SmallButton( $"{FontAwesomeIcon.Plus.ToIconString()}  {Gui.T( "选项¦Option" )}##{group.Id}" ) ) { Change( () => Chosen = ModPack.AddOption( group, Gui.T( "新选项¦New option" ) ).Id ); FocusName = true; }
            ImGui.PopStyleColor();
            ImGui.Unindent( 28 * S );
            ImGui.Dummy( new Vector2( 0, 3 * S ) );
        }
        if( Pack.Groups.Count == 0 ) Modern.Hint( "还没有选项组。单选组适合颜色、款式这类只能选一个的；多选组里每个选项都能单独开关。¦No groups yet. A single choice suits colours and styles; in a multiple choice every option switches by itself." );
        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.DotCircle, "单选组¦Single choice" ) ) AddGroup( false );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "玩家只能选一个：颜色、大小、款式¦Players choose one: colours, sizes, styles" );
        Modern.Flow( "多选组¦Multiple choice", true );
        if( Modern.Secondary( FontAwesomeIcon.CheckSquare, "多选组¦Multiple choice" ) ) AddGroup( true );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "每个都能单独开关：附加光效、音效¦Each switches by itself: extra glow, sounds" );
    }

    private void AddGroup( bool multi ) => Change( () => {
        var group = Pack.AddGroup( Gui.T( multi ? "附加¦Extras" : "款式¦Style" ), multi );
        ModPack.AddOption( group, Gui.T( multi ? "选项 1¦Option 1" : "原版¦Original" ) );
        (Chosen, FocusName) = (group.Id, true);
    } );

    private static void SetOn( ModPack.Group group, ModPack.Option option, bool on ) {
        if( group.Multi ) option.On = on;
        else foreach( var o in group.Options ) o.On = o == option;
    }

    private unsafe void Drag( object what ) { Dragged = what; byte none = 0; ImGui.SetDragDropPayload( "PACK", &none, 1 ); }
    private static unsafe bool Dropped() => ImGui.AcceptDragDropPayload( "PACK" ).Handle != null;

    private void DropFiles( ModPack.Option option ) {
        if( !ImGui.BeginDragDropTarget() ) return;
        if( Dropped() && Dragged is ModPack.PackFile file ) MoveFile( file, option );
        ImGui.EndDragDropTarget();
    }

    private void MoveFile( ModPack.PackFile file, ModPack.Option to ) => Change( () => {
        var from = Pack.Options.Select( o => o.Option ).FirstOrDefault( o => o.Files.Contains( file ) );
        if( from == null || from == to ) return;
        from.Files.Remove( file );
        to.Files.RemoveAll( f => f.GamePath == file.GamePath && f.GamePath.Length > 0 );
        to.Files.Add( file );
        Say( $"已移到 {Pack.Label( to )}¦Moved to {Pack.Label( to )}" );
    } );

    private void Move( ModPack.Option option, ModPack.Group to, int at ) => Change( () => {
        if( Pack.GroupOf( option ) is not { } from ) return;
        from.Options.Remove( option );
        if( from != to ) (option.Name, option.On) = (ModPack.Free( option.Name, to.Options.Select( o => o.Name ) ), to.Multi || to.Options.Count == 0);
        to.Options.Insert( Math.Min( at, to.Options.Count ), option );
    } );

    private void Copy( ModPack.Group group, ModPack.Option option ) => Change( () => {
        var copy = Pack.Clone().Find( option.Id );
        (copy.Id, copy.Name, copy.On) = (Guid.NewGuid().ToString( "N" )[..12], ModPack.Free( option.Name, group.Options.Select( o => o.Name ) ), group.Multi && option.On);
        group.Options.Insert( group.Options.IndexOf( option ) + 1, copy );
        Chosen = copy.Id;
    } );

    private void Menu( ModPack.Group group ) {
        if( MoreOf == group.Id ) { MoreOf = ""; ImGui.OpenPopup( group.Id ); }
        if( !ImGui.BeginPopupContextItem( group.Id ) ) return;
        var at = Pack.Groups.IndexOf( group );
        if( Gui.MenuItem( "重命名¦Rename", "F2", false, group.Kept == null ) ) (Chosen, FocusName) = (group.Id, true);
        if( Gui.MenuItem( "上移¦Move up", "", false, at > 0 ) ) Change( () => Pack.Groups.Reverse( at - 1, 2 ) );
        if( Gui.MenuItem( "下移¦Move down", "", false, at + 1 < Pack.Groups.Count ) ) Change( () => Pack.Groups.Reverse( at, 2 ) );
        ImGui.Separator();
        if( Gui.MenuItem( "删除这个组¦Delete the group", "Delete" ) ) Delete( group );
        ImGui.EndPopup();
    }

    private void Menu( ModPack.Group group, ModPack.Option option ) {
        if( MoreOf == option.Id ) { MoreOf = ""; ImGui.OpenPopup( option.Id ); }
        if( !ImGui.BeginPopupContextItem( option.Id ) ) return;
        var at = group.Options.IndexOf( option );
        if( Gui.MenuItem( "重命名¦Rename", "F2" ) ) (Chosen, FocusName) = (option.Id, true);
        if( !Split && Gui.MenuItem( "在游戏里试¦Try it in the game", "", false, Working == null ) ) TryInGame( option );
        ImGui.Separator();
        if( Gui.MenuItem( "上移¦Move up", "", false, at > 0 ) ) Change( () => group.Options.Reverse( at - 1, 2 ) );
        if( Gui.MenuItem( "下移¦Move down", "", false, at + 1 < group.Options.Count ) ) Change( () => group.Options.Reverse( at, 2 ) );
        if( Gui.MenuItem( "复制一份¦Duplicate" ) ) Copy( group, option );
        ImGui.Separator();
        if( Gui.MenuItem( "删除¦Delete", "Delete" ) ) Delete( group, option );
        ImGui.EndPopup();
    }

    // ===== Right: what is chosen =====

    private void Page() {
        if( Pack.FindGroup( Chosen ) is { } group ) GroupPage( group );
        else if( Pack.Find( Chosen ) is { } option ) OptionPage( option );
        else if( Split && Chosen == SlotLine ) slotPage();
        else { Chosen = "info"; InfoPage(); }
    }

    private void Label( string text, string help = "" ) {
        ImGui.AlignTextToFramePadding();
        Gui.TextDisabled( text );
        if( help.Length > 0 && ImGui.IsItemHovered() ) Gui.SetTooltip( help );
        ImGui.SameLine( 96 * S );
        ImGui.SetNextItemWidth( MathF.Min( 420 * S, ImGui.GetContentRegionAvail().X ) );
    }

    private void Text( string label, string id, string hint, ref string value, int size = 128, string help = "" ) {
        Label( label, help );
        if( FocusName && id is ("group" or "option") ) { ImGui.SetKeyboardFocusHere(); FocusName = false; }
        if( Gui.InputTextWithHint( $"##{id}", hint, ref value, size ) ) Dirty = true;
    }

    private void Words( string id, ref string value, float lines ) {
        Label( "说明¦Description" );
        if( ImGui.InputTextMultiline( $"##{id}", ref value, 4096, new Vector2( MathF.Min( 560 * S, ImGui.GetContentRegionAvail().X ), ImGui.GetTextLineHeight() * lines + 10 * S ) ) ) Dirty = true;
    }

    private unsafe void Picture( string stored, Action<string> set ) {
        Label( "图片¦Picture", "在 Penumbra 里选到它时显示¦Shown in Penumbra when it is pointed at" );
        if( stored.Length > 0 ) {
            var shown = Dalamud.TextureProvider?.GetFromFile( ModPack.PathOf( stored ) )?.GetWrapOrDefault();
            if( shown is { Width: > 1 } && shown.Handle.Handle != 0 ) {
                ImGui.Image( new ImTextureRef( null, shown.Handle ), new Vector2( MathF.Min( 200 * S, 110 * S * shown.Width / shown.Height ), MathF.Min( 110 * S, 200 * S * shown.Height / shown.Width ) ) );
                ImGui.SameLine();
            }
        }
        if( Gui.Button( stored.Length > 0 ? "更换…¦Change…" : "选择…¦Choose…" ) && NativeDialogs.OpenFile( owner, "图片¦Picture", "*.png;*.jpg;*.jpeg;*.webp" ) is { } path ) Change( () => set( ModPack.Keep( File.ReadAllBytes( path ), path ) ) );
        if( stored.Length == 0 ) return;
        ImGui.SameLine();
        if( Gui.Button( "去掉¦Remove" ) ) Change( () => set( "" ) );
    }

    private void ShowProblems( IEnumerable<ModPack.Problem> problems, bool where = false ) {
        var list = problems.OrderByDescending( p => p.Error ).ToList();
        if( list.Count == 0 ) return;
        Modern.Card( "##problems", () => {
            foreach( var p in list.Take( 40 ) ) {
                var name = where ? Pack.FindGroup( p.Where )?.Name ?? ( Pack.Find( p.Where ) is { } o ? Pack.Label( o ) : "" ) : "";
                Modern.Hint( p.Error ? FontAwesomeIcon.TimesCircle : FontAwesomeIcon.ExclamationTriangle, $"{( name.Length > 0 ? name + "：" : "" )}{Plain( p.Message )}{( p.Path.Length > 0 ? $"\n{p.Path}" : "" )}", p.Error ? Modern.Red : Modern.Amber );
                if( name.Length > 0 && ImGui.IsItemClicked() ) Chosen = p.Where;
            }
            if( list.Count > 40 ) Gui.TextDisabled( $"… +{list.Count - 40}" );
        }, 0, list[0].Error ? Modern.Red : Modern.Amber );
        ImGui.Spacing();
    }

    private void InfoPage() {
        if( Pack.Empty ) { StartPage(); return; }
        var name = Pack.Name;
        Modern.Title( name.Trim().Length > 0 ? name : "新模组¦New mod" );
        var files = Pack.Options.SelectMany( o => o.Option.Files ).ToList();
        Modern.Chip( $"{Pack.Groups.Count} 个选项组¦{Pack.Groups.Count} groups", Modern.Blue );
        ImGui.SameLine();
        Modern.Chip( $"{Pack.Options.Count() - 1} 个选项¦{Pack.Options.Count() - 1} options", Modern.Blue );
        ImGui.SameLine();
        Modern.Chip( $"{files.Count} 个文件¦{files.Count} files", Modern.Grey );
        if( SlotFx.In( Pack ) ) { ImGui.SameLine(); Modern.Chip( "SlotFX", Modern.Orchid, FontAwesomeIcon.Star ); }
        ImGui.Spacing();
        ShowProblems( All, true );
        Text( "名称¦Name", "name", "在 Penumbra 里显示的名字¦Shown in Penumbra", ref Pack.Name );
        Text( "作者¦Author", "author", "", ref Pack.Author );
        Text( "版本¦Version", "version", "1.0.0", ref Pack.Version, 32 );
        Text( "网址¦Website", "website", "https://", ref Pack.Website, 256 );
        var tags = string.Join( ", ", Pack.Tags );
        Label( "标签¦Tags", "用逗号分开¦Separated by commas" );
        if( Gui.InputTextWithHint( "##tags", "用逗号分开，例如 特效, 武器¦separated by commas", ref tags, 256 ) ) TagWords = tags;
        if( ImGui.IsItemDeactivatedAfterEdit() && TagWords is { } typed ) { Change( () => Pack.Tags = [.. typed.Split( [',', '，', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries ).Distinct()] ); TagWords = null; }
        Words( "about", ref Pack.Description, 5 );
        Picture( Pack.Image, s => Pack.Image = s );
    }
    private string? TagWords;

    /// <summary>One big thing to choose: the whole card is the button.</summary>
    private static unsafe bool Choice( string id, FontAwesomeIcon icon, Vector4 colour, string name, string words ) {
        var width = MathF.Min( 620 * S, ImGui.GetContentRegionAvail().X );
        var wrap = width - 78 * S;
        name = Gui.T( name );
        words = Gui.T( words );
        var height = ImGui.GetTextLineHeight() + ImGui.CalcTextSize( words, wrapWidth: wrap ).Y + 30 * S;
        var at = ImGui.GetCursorScreenPos();
        var hit = ImGui.InvisibleButton( id, new Vector2( width, height ) );
        var over = ImGui.IsItemHovered();
        if( over ) ImGui.SetMouseCursor( ImGuiMouseCursor.Hand );
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled( at, at + new Vector2( width, height ), ImGui.GetColorU32( new Vector4( 1, 1, 1, ImGui.IsItemActive() ? 0.12f : over ? 0.085f : 0.04f ) ), 8 * S );
        draw.AddRect( at, at + new Vector2( width, height ), ImGui.GetColorU32( over ? colour : new Vector4( 1, 1, 1, 0.1f ) ), 8 * S );
        var middle = at + new Vector2( 32 * S, height / 2 );
        draw.AddCircleFilled( middle, 17 * S, ImGui.GetColorU32( colour with { W = 0.22f } ) );
        var glyph = icon.ToIconString();
        draw.AddText( middle - ImGui.CalcTextSize( glyph ) / 2, ImGui.GetColorU32( colour ), glyph );
        draw.AddText( at + new Vector2( 62, 11 ) * S, 0xFFFFFFFF, name );
        draw.AddText( ImGui.GetFont(), ImGui.GetFontSize(), at + new Vector2( 62 * S, 17 * S + ImGui.GetTextLineHeight() ), ImGui.GetColorU32( new Vector4( 0.68f, 0.7f, 0.74f, 1 ) ), words, wrap );
        ImGui.Dummy( new Vector2( 0, 2 * S ) );
        return hit;
    }

    private void StartPage() {
        Modern.Title( "想做什么？¦What would you like to make?" );
        ImGui.Spacing();
        ShowProblems( FileProblems ?? [] );
        var names = string.Join( Gui.Chinese ? "、" : ", ", Edits.Take( 3 ).Select( NameOf ) ) + ( Edits.Count > 3 ? "…" : "" );
        if( Edits.Count > 0 ) {
            if( Choice( "now", FontAwesomeIcon.Magic, Modern.Blue, "把现在的改动做成模组¦Make a mod of the current changes", $"{names}。装上就生效，没有选项。¦{names}. On as soon as it is installed, with no options." ) ) { TakeEdits( Pack.Always, Edits ); Chosen = "info"; }
            if( Choice( "variants", FontAwesomeIcon.Palette, Modern.Green, "做几种款式让玩家挑¦Make variants to choose from", "现在的改动存成第一种。接着改下一种，再存一个：颜色、大小都可以。¦The current changes become the first one. Change on, save the next: colours, sizes, anything." ) ) SaveAsOption( Edits );
        }
        else if( Choice( "edit", FontAwesomeIcon.PencilAlt, Modern.Blue, "先去改一个特效¦Edit an effect first", "改好后点顶栏的“存为选项”，或回到这里。¦Then press \"Save option\" in the top bar, or come back here." ) ) goEdit();
        if( Choice( "mod", FontAwesomeIcon.FileImport, Modern.Amber, "在现成的模组上改¦Start from a mod", "打开一个 .pmp，增删选项、换文件。原文件不会被改动。¦Open a .pmp, add or remove options, replace files. The file itself is not changed." ) && NativeDialogs.OpenFile( owner, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is { } mod ) Import( mod, How.Whole );
        if( Choice( "slot", FontAwesomeIcon.Star, Modern.Orchid, "穿上装备才出现的特效¦Effects that come with a piece of gear", Split ? "用 SlotFX 分四步做好，成品会变成一个选项。¦Four steps with SlotFX; the result becomes an option." : "用右边的 SlotFX 面板。¦With the SlotFX panel on the right." ) ) { if( Split ) Chosen = SlotLine; else goSlot(); }
        if( Edits.Count > 0 && EffectMod.Current is { } open && Choice( "back", FontAwesomeIcon.Sync, Modern.Cyan, $"更新打开的模组：{Path.GetFileName( open.Source )}¦Update the open mod: {Path.GetFileName( open.Source )}", "读入它的全部选项，把现在的改动放回原来的位置，再导出成新的一份。¦Reads all its options and puts the current changes back where they came from, to write a new copy." ) ) UpdateOpenMod( open );
        ImGui.Spacing();
        Modern.Hint( FontAwesomeIcon.Download, "也可以把 .pmp、游戏文件或整个文件夹直接拖到这里。¦Or drop a .pmp, game files or a whole folder here." );
    }

    private void GroupPage( ModPack.Group group ) {
        ShowProblems( All.Where( p => p.Where == group.Id || group.Options.Any( o => o.Id == p.Where ) ), true );
        if( group.Kept != null ) {
            Modern.Title( group.Name );
            Modern.Hint( FontAwesomeIcon.InfoCircle, $"这是 Penumbra 的特殊分组（{group.Type}），会原样保留，这里只能看和删除。要改它请用 Penumbra。¦This is a special Penumbra group ({group.Type}). It is kept as it is; change it in Penumbra." );
            ImGui.Spacing();
            foreach( var path in ModPack.PathsOf( group ).Take( 200 ) ) Gui.TextDisabled( path );
            return;
        }
        Text( "组名¦Group", "group", "例如 颜色¦e.g. Colour", ref group.Name );
        Label( "选择方式¦Choice" );
        foreach( var multi in new[] { false, true } ) {
            var words = multi ? "多选（每个都能开关）¦Any of them" : "单选（只能选一个）¦One of them";
            if( multi ) Modern.Flow( Gui.CalcTextSize( words ).X + ImGui.GetFrameHeight() + 8 * S );
            if( ImGui.GetCursorPosX() < 90 * S ) ImGui.SetCursorPosX( 96 * S );
            if( Gui.RadioButton( words, group.Multi == multi ) && group.Multi != multi ) Change( () => {
                var first = ModPack.Chosen( group );
                group.Type = multi ? "Multi" : "Single";
                if( !multi ) foreach( var o in group.Options ) o.On = o == first;
            } );
        }
        Words( "groupabout", ref group.Description, 3 );
        ImGui.Spacing();

        Gui.SeparatorText( $"选项 {group.Options.Count}¦Options {group.Options.Count}" );
        Modern.Hint( group.Multi ? "勾选 = 刚安装时就打开。拖动左边的条目可以调整顺序。¦Ticked = on when first installed. Drag entries on the left to reorder." : "圆点 = 刚安装时选中的那个。拖动左边的条目可以调整顺序。¦The dot = chosen when first installed. Drag entries on the left to reorder." );
        if( ImGui.BeginTable( "##options", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit ) ) {
            ImGui.TableSetupColumn( "on", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight() );
            ImGui.TableSetupColumn( "name", ImGuiTableColumnFlags.WidthStretch, 1 );
            ImGui.TableSetupColumn( "files", ImGuiTableColumnFlags.WidthFixed, ( Split ? 76 : 120 ) * S );
            ImGui.TableSetupColumn( "do", ImGuiTableColumnFlags.WidthFixed, IconWidth * 3 + ImGui.GetStyle().ItemSpacing.X * 2 );
            foreach( var option in group.Options.ToList() ) {
                ImGui.PushID( option.Id );
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var on = group.Multi ? option.On : ModPack.Chosen( group ) == option;
                if( group.Multi ? ImGui.Checkbox( "##on", ref on ) : ImGui.RadioButton( "##on", on ) ) Change( () => SetOn( group, option, !group.Multi || on ) );
                ImGui.TableNextColumn();
                ImGui.SetNextItemWidth( -1 );
                if( ImGui.InputText( "##name", ref option.Name, 128 ) ) Dirty = true;
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                Gui.TextDisabled( $"{option.Files.Count} 个文件¦{option.Files.Count} files" );
                ImGui.TableNextColumn();
                if( Modern.Icon( FontAwesomeIcon.ArrowRight, "查看里面的文件¦See its files", "open", Modern.Blue ) ) Chosen = option.Id;
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.Clone, "复制一份¦Duplicate", "copy" ) ) Copy( group, option );
                ImGui.SameLine();
                if( Modern.Icon( FontAwesomeIcon.TrashAlt, "删除¦Delete", "delete" ) ) Delete( group, option );
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        ImGui.Spacing();
        if( Modern.Secondary( FontAwesomeIcon.Plus, "空选项¦Empty option" ) ) Change( () => ModPack.AddOption( group, Gui.T( "新选项¦New option" ) ) );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "什么都不替换的选项，可以当“原版”用¦An option that replaces nothing works as \"the original\"" );
        Modern.Flow( "从模组加为选项…¦A mod as an option…", true );
        if( Modern.Secondary( FontAwesomeIcon.FileImport, "从模组加为选项…¦A mod as an option…", Working == null ) && NativeDialogs.OpenFile( owner, "Penumbra 模组¦Penumbra mod", "*.pmp" ) is { } mod ) Import( mod, How.Option, group.Id );
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "把另一个模组按默认设置的样子整个变成一个选项，SlotFX 成品也可以¦The whole of another mod, the way it looks when first installed, as one option; finished SlotFX mods too" );

        ImGui.Spacing();
        if( !Gui.CollapsingHeader( "高级¦More" ) ) return;
        Label( "优先级¦Priority", "几个组替换同一个文件时，数字大的生效¦Where groups replace the same file, the larger number counts" );
        ImGui.SetNextItemWidth( 120 * S );
        if( ImGui.InputInt( "##priority", ref group.Priority ) ) Dirty = true;
        Label( "页¦Page", "组很多时，Penumbra 会按页分开显示¦Penumbra shows the groups of each page apart" );
        ImGui.SetNextItemWidth( 120 * S );
        var page = group.Page + 1;
        if( ImGui.InputInt( "##page", ref page ) ) { group.Page = Math.Clamp( page - 1, 0, 99 ); Dirty = true; }
        Picture( group.Image, s => group.Image = s );
    }

    private void OptionPage( ModPack.Option option ) {
        var group = Pack.GroupOf( option );
        ShowProblems( All.Where( p => p.Where == option.Id ) );
        if( group == null ) {
            Modern.Title( "总是启用¦Always on" );
            Modern.Hint( "这里的文件不受选项影响，装上模组就生效。¦These files count as soon as the mod is on, whatever is chosen." );
        }
        else {
            Text( "选项名¦Option", "option", "例如 蓝色¦e.g. Blue", ref option.Name );
            Words( "optionabout", ref option.Description, 2 );
        }
        ImGui.Spacing();
        if( SlotFx.In( option ) ) {
            var triggers = option.Files.Select( f => SlotFx.Trigger( f.GamePath ) ).OfType<string>().Distinct().ToList();
            Modern.Card( "##slot", () => Modern.Hint( FontAwesomeIcon.Star, $"SlotFX 成品{( triggers.Count > 0 ? $"，触发：{string.Join( "、", triggers )}" : "" )}。它的文件彼此校验，请整个保留；要修改请回到 SlotFX 工程重新导出。¦A finished SlotFX effect{( triggers.Count > 0 ? $" for {string.Join( ", ", triggers )}" : "" )}. Its files check each other: keep them together, and change it in its SlotFX project.", Modern.Orchid ), 0, Modern.Orchid );
            ImGui.Spacing();
        }

        if( Split ) PickedFile( option ); // its files are in the middle
        else {
            if( Modern.Primary( FontAwesomeIcon.Play, "在游戏里试¦Try it in the game", Modern.Green, Working == null && Checking == null ) ) TryInGame( option );
            if( ImGui.IsItemHovered() ) Gui.SetTooltip( "临时换上这个选项看效果，不用安装。需要游戏开着并装好 VFX Studio 插件¦Shows this option in the game for now, without installing. Needs the game with the VFX Studio plugin" );
            Modern.Flow( "添加文件…¦Add files…", true );
            AddButtons( option );
            ImGui.Spacing();
            Fill( option );
            Files( option );
        }
        Rest( option );
        if( group == null ) return;
        ImGui.Spacing();
        if( !Gui.CollapsingHeader( "高级¦More" ) ) return;
        if( group.Multi ) {
            Label( "优先级¦Priority", "同组里同时打开的选项替换同一个文件时，数字大的生效¦Where options that are on together replace the same file, the larger number counts" );
            ImGui.SetNextItemWidth( 120 * S );
            if( ImGui.InputInt( "##priority", ref option.Priority ) ) Dirty = true;
        }
        Picture( option.Image, s => option.Image = s );
    }

    private void AddButtons( ModPack.Option option ) {
        if( Modern.Secondary( FontAwesomeIcon.Plus, "添加文件…¦Add files…", Working == null ) && NativeDialogs.OpenFiles( owner, "游戏文件¦Game files", "*.*" ) is { Count: > 0 } picked ) AddFiles( option, picked );
        Modern.Flow( "添加文件夹…¦Add a folder…", true );
        if( Modern.Secondary( FontAwesomeIcon.FolderOpen, "添加文件夹…¦Add a folder…", Working == null ) && NativeDialogs.OpenFolder( owner, "选择按游戏路径摆放的文件夹¦A folder laid out like the game's paths" ) is { } folder ) {
            var found = Directory.EnumerateFiles( folder, "*", SearchOption.AllDirectories ).Where( f => GuessPath( f, folder ).Length > 0 || Useful( f ) ).ToList();
            if( found.Count == 0 ) Say( "里面没有能用的文件：要么按游戏路径摆放（chara/…、vfx/…），要么是图片、.mdl、.mtrl¦Nothing in it can be used: files laid out like the game's paths (chara/…, vfx/…), or pictures, .mdl and .mtrl", true );
            else AddFiles( option, found, folder );
        }
        if( ImGui.IsItemHovered() ) Gui.SetTooltip( "按游戏路径摆放的会自动认出来，例如 文件夹/vfx/common/eff/xxx.avfx；其他图片和模型按文件名对应¦Paths such as folder/vfx/common/eff/xxx.avfx are found by themselves; other pictures and models go by their names" );
    }

    /// <summary>What an option has besides files.</summary>
    private void Rest( ModPack.Option option ) {
        if( option.Settings.Count > 0 || option.Swaps.Count > 0 ) {
            ImGui.Spacing();
            if( Gui.CollapsingHeader( $"另外带着 {option.Settings.Count} 条游戏表设置、{option.Swaps.Count} 个路径转接¦Also {option.Settings.Count} table settings and {option.Swaps.Count} file swaps###rest" ) ) {
                Modern.Hint( "来自原模组，或装备特效显示所需。会原样写进模组。¦From the mod it came from, or needed for gear effects to show. Written as they are." );
                foreach( var (setting, i) in option.Settings.OfType<JObject>().Select( ( s, i ) => (s, i) ).ToList().Take( 100 ) ) {
                    if( Modern.Icon( FontAwesomeIcon.Times, "去掉¦Remove", $"set{i}" ) ) { Change( () => option.Settings.RemoveAt( i ) ); break; }
                    ImGui.SameLine();
                    var about = GearSettings.Describe( setting );
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextDisabled( ( $"{setting["Type"]}  " + ( setting["Type"]?.ToString() == "Imc" && about.Length > 0 ? about : setting["Manipulation"]?.ToString( Newtonsoft.Json.Formatting.None ) ) ).Replace( "%", "%%" ) );
                }
                foreach( var swap in option.Swaps.Properties().Take( 100 ) ) Gui.TextDisabled( $"{swap.Name} → {swap.Value}" );
            }
        }
    }

    private static string Bytes( long size ) => size < 0 ? "?" : size < 1024 ? $"{size} B" : size < 1 << 20 ? $"{size / 1024.0:0.#} KB" : $"{size / 1048576.0:0.#} MB";

    private void Files( ModPack.Option option ) {
        if( option.Files.Count == 0 ) {
            Modern.Card( "##none", () => Modern.Hint( FontAwesomeIcon.Download, Pack.GroupOf( option ) == null ? "还没有文件。用上面的按钮加入，或把文件、文件夹直接拖进来。¦No files yet. Use the buttons above, or drop files and folders here." : "还没有文件。改好特效后这里会出现“放进”按钮，也可以把文件、文件夹直接拖进来；留空就是“原版”。¦No files yet. Use the buttons above, or drop files and folders here; empty means the original." ) );
            return;
        }
        if( !ImGui.BeginTable( "##files", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, new Vector2( 0, MathF.Min( ( ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2 ) * ( option.Files.Count + 1 ) + 8 * S, Split ? MathF.Max( 90 * S, ImGui.GetContentRegionAvail().Y ) : MathF.Max( 160 * S, ImGui.GetContentRegionAvail().Y - 70 * S ) ) ) ) ) return;
        ImGui.TableSetupScrollFreeze( 0, 1 );
        Gui.TableSetupColumn( $"替换的游戏路径（{option.Files.Count}）¦Replaces ({option.Files.Count})", ImGuiTableColumnFlags.WidthStretch, 1 );
        Gui.TableSetupColumn( "大小¦Size", ImGuiTableColumnFlags.WidthFixed, 74 * S );
        ImGui.TableSetupColumn( "##do", ImGuiTableColumnFlags.WidthFixed, IconWidth * 2 + EditWidth + ImGui.GetStyle().ItemSpacing.X * 2 );
        ImGui.TableHeadersRow();
        var bad = All.Where( p => p.Where == option.Id && p.Path.Length > 0 ).GroupBy( p => p.Path ).ToDictionary( g => g.Key, g => g.Any( p => p.Error ) );
        ModPack.PackFile? gone = null;
        foreach( var file in option.Files ) {
            ImGui.PushID( file.GetHashCode() );
            ImGui.TableNextRow();
            if( Split && file == Picked ) ImGui.TableSetBgColor( ImGuiTableBgTarget.RowBg0, ImGui.GetColorU32( Gui.AeSelectedBg ) );
            ImGui.TableNextColumn();
            var top = ImGui.GetCursorScreenPos();
            var (icon, colour) = Modern.Kind( file.GamePath.Length > 0 ? file.GamePath : file.Stored );
            var whole = file.Whole; // part of a finished SlotFX effect: all of it or nothing
            var slot = whole || SlotFx.Is( file.GamePath );
            if( slot ) (icon, colour) = (FontAwesomeIcon.Star, Modern.Orchid);
            var failed = file.GamePath.Length == 0 || bad.GetValueOrDefault( file.GamePath );
            if( failed ) (icon, colour) = (FontAwesomeIcon.ExclamationTriangle, Modern.Red);
            ImGui.PushStyleColor( ImGuiCol.Text, colour );
            ImGui.PushStyleColor( ImGuiCol.Button, Vector4.Zero );
            ImGui.Button( $"{icon.ToIconString()}##drag", new Vector2( 28 * S, 0 ) );
            ImGui.PopStyleColor( 2 );
            if( !whole && ImGui.IsItemHovered() ) Gui.SetTooltip( "拖到左边别的选项上，就移过去¦Drag it onto another option on the left to move it there" );
            if( !whole && ImGui.BeginDragDropSource() ) { Drag( file ); ImGui.TextUnformatted( Path.GetFileName( file.GamePath ) ); ImGui.EndDragDropSource(); }
            ImGui.SameLine( 0, 2 * S );
            ImGui.SetNextItemWidth( -1 );
            ImGui.BeginDisabled( whole );
            ImGui.PushStyleColor( ImGuiCol.FrameBg, file.GamePath.Length == 0 ? new Vector4( 0.5f, 0.15f, 0.15f, 0.5f ) : Vector4.Zero );
            if( Gui.InputTextWithHint( "##path", file.From.Length > 0 ? $"{Path.GetFileName( file.From )}：填要替换的游戏路径¦{Path.GetFileName( file.From )}: the game path to replace" : "填要替换的游戏路径，例如 vfx/common/eff/xxx.avfx¦The game path to replace", ref file.GamePath, 256, slot ? ImGuiInputTextFlags.ReadOnly : 0 ) ) Dirty = true;
            ImGui.PopStyleColor();
            ImGui.EndDisabled();
            if( ImGui.IsItemDeactivatedAfterEdit() ) {
                file.GamePath = ModPack.Game( file.GamePath );
                // A picture given a texture's path becomes that texture
                if( TexImport.IsGame( file.GamePath ) && TexImport.Is( file.Stored ) && !TexImport.IsGame( file.Stored ) )
                    try { file.Stored = Stored( ModPack.PathOf( file.Stored ), file.GamePath ); } catch( Exception e ) { Say( e.Message, true ); }
                Dirty = true;
            }
            if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) && ImGui.CalcTextSize( file.GamePath ).X > ImGui.GetItemRectSize().X - 8 * S ) ImGui.SetTooltip( file.GamePath );
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled( Bytes( ModPack.Size( file.Stored ) ) );
            ImGui.TableNextColumn();
            ImGui.BeginDisabled( slot || file.GamePath.Length == 0 || FormatRegistry.Get( file.GamePath ) == null && !HostUi.IsTexture( file.GamePath ) );
            if( ImGui.Button( $"{FontAwesomeIcon.PencilAlt.ToIconString()} {Gui.T( "编辑¦Edit" )}##open", new Vector2( EditWidth, 0 ) ) ) Open( option, file );
            if( ImGui.IsItemHovered( ImGuiHoveredFlags.AllowWhenDisabled ) ) Gui.SetTooltip( slot ? "SlotFX 成品不能直接改¦Finished SlotFX files are not edited" : "在编辑器里打开。改完回来，点“更新”就放回这里¦Open in its editor. Back here, \"Update\" puts the changes in" );
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled( whole );
            if( Modern.Icon( FontAwesomeIcon.ExchangeAlt, "换成别的文件…¦Use another file…", "swap" ) && NativeDialogs.OpenFile( owner, "替换成¦Replace with", TexImport.IsGame( file.GamePath ) ? TexImport.Patterns : $"*{Path.GetExtension( file.GamePath )}" ) is { } other ) Swap( file, other );
            ImGui.EndDisabled();
            ImGui.SameLine();
            if( Modern.Icon( FontAwesomeIcon.TrashAlt, whole ? "移除整个 SlotFX 成品：它的文件不能只留一部分¦Take out the whole SlotFX effect: its files only work together" : "从选项里移除¦Take out of the option", "remove" ) ) gone = file;
            var mouse = ImGui.GetIO().MousePos;
            if( mouse.Y >= top.Y && mouse.Y < top.Y + ImGui.GetFrameHeightWithSpacing() && ImGui.IsWindowHovered( ImGuiHoveredFlags.AllowWhenBlockedByActiveItem ) ) {
                Hovered = file;
                if( ImGui.IsMouseClicked( ImGuiMouseButton.Left ) ) Picked = file;
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
        if( gone != null ) Remove( Path.GetFileName( gone.GamePath ), () => option.Files.RemoveAll( f => f == gone || gone.Whole && f.Whole ) );
    }
}
