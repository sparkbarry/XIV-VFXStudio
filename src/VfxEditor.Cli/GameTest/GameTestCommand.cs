using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VfxEditor.Standalone.Core;
using VfxEditor.Standalone.Preview;

namespace VfxEditor.Cli.GameTest;

/// <summary>
/// vfx game-test: everything a round of testing in the game needs, in one folder: a mod, what to push, launchers and a page to
/// tick off. tools/game-test/make.ps1 runs it with settings and caches inside that folder.
/// </summary>
public sealed class GameTestCommand {
    public const string Usage = """
        vfx game-test make <new folder> --round 1|2 --app <XIV-VFXStudio.exe> [--race c0101] [--body|--legs|--feet|--head|--hands|--weapon|--minion|--mount <name>]
                           [--cube x.pmp] [--slotfx x.pmp]      (use tools/game-test/make.ps1)
        vfx game-test play <folder>       puts the ruler at the character's feet
        vfx game-test record <folder>     saves what the game says about itself
        vfx game-test collect <folder>    packs the copied answers, the screenshots and the records into one zip
        """;

    private static readonly Version NeededPlugin = new( 1, 2, 1, 0 ); // the first that shows an effect at the character's feet
    private const string GetPlugin = "国服用测试包里的 plugins\\VfxStudio.zip；国际服到 https://github.com/sparkbarry/XIV-VFXStudio/actions/runs/51131513839 页面最下面下载 VfxStudio-global（要先登录 GitHub）。装法见 make.ps1 旁边的 README.md。";
    private static readonly string[] Named = ["body", "legs", "feet", "head", "hands", "weapon", "minion", "mount"];
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <param name="option">Takes an option and its value off the command line.</param>
    public static int Run( Func<string, string> option, List<string> words ) {
        try {
            switch( words.ElementAtOrDefault( 1 ), words.ElementAtOrDefault( 2 ) ) {
                case ("make", { } to): return new GameTestCommand( option, to ).Make();
                case ("play", { } at): return Play( GameTestFolder.Open( at ) );
                case ("record", { } at): return Record( GameTestFolder.Open( at ), "手动" );
                case ("collect", { } at): return Collect( GameTestFolder.Open( at ) );
                default: Console.WriteLine( Usage ); return 1;
            }
        }
        catch( Exception e ) when( e is ArgumentException or IOException or InvalidOperationException ) {
            Console.Error.WriteLine( e.Message.Split( '¦' )[0] );
            return 2;
        }
    }

    // ===== In the game =====

    private static int Play( GameTestFolder folder ) {
        var files = Directory.GetFiles( folder.Ruler, "*", SearchOption.AllDirectories ).Select( f => new ModExport.Item( Path.GetRelativePath( folder.Ruler, f ).Replace( '\\', '/' ), File.ReadAllBytes( f ) ) ).ToList();
        GameBridge.Push( files, GameBridge.PlayRequest( "effect", GameTestMaker.RulerPath ) );
        Console.WriteLine( "标尺特效已经发给游戏，会显示约 20 秒。要再看一次，在游戏里输入 /vfxstudio，点“再播放一次”。" );
        Thread.Sleep( 2000 ); // long enough to be read; the plugin then knows whether the game took it
        return Record( folder, "标尺" );
    }

    /// <summary>What the plugin knows, for finding out later why something did not show.</summary>
    private static int Record( GameTestFolder folder, string name ) {
        var record = new JsonObject { ["time"] = DateTime.Now.ToString( "O" ) };
        foreach( var (key, ask) in new (string, Func<JsonObject>)[] { ("status", GameBridge.Status), ("recent", () => GameBridge.Send( new JsonObject { ["command"] = "recent" } )), ("character", GameBridge.Character) } )
            try { record[key] = ask(); }
            catch( Exception e ) { record[key] = e.Message; }
        var file = Path.Combine( folder.Records, $"{DateTime.Now:HHmmss}-{name}.json" );
        File.WriteAllText( file, GameTestResults.WithoutPrivate( record ).ToJsonString( Pretty ) );
        if( record["status"] is JsonObject status ) Console.WriteLine( $"插件 {status["plugin"]}，特效状态：{( status["effect"]?.ToString() is { Length: > 0 } e ? e : "没有在播放" )}" );
        else Console.WriteLine( record["status"] );
        Console.WriteLine( $"已存到 {file}" );
        return record["status"] is JsonObject ? 0 : 2;
    }

    private static int Collect( GameTestFolder folder ) {
        var zip = GameTestResults.Pack( folder, Clipboard.Text(), out var pictures );
        Console.WriteLine( pictures == 0 ? "注意：“截图”文件夹是空的。有截图的话，放进去再双击一次“打包结果”。" : $"放进了 {pictures} 个截图或录像。" );
        Console.WriteLine( $"打包好了，请把这个文件发给找你测试的人：\n{zip}" );
        return 0;
    }

    // ===== Making a round =====

    private readonly GameTestFolder Folder;
    private readonly int Round;
    private readonly string App, Cube, SlotFxMod;
    private readonly WornCharacter Worn;
    private readonly GameTestMaker Maker;
    private readonly ModPack Pack;
    private readonly List<TestStep> Steps = [];
    private readonly List<(string, string)> Facts = [];
    private string PluginNote = ""; // when the plugin in the game is too old for some tests, or did not answer
    private int Failed;

    private GameTestCommand( Func<string, string> option, string to ) {
        if( VfxEditor.Dalamud.DataManager == null ) throw new ArgumentException( "没有找到游戏。请加上 -Game <游戏安装目录>" );
        Round = option( "--round" ) switch { "1" or null => 1, "2" => 2, var other => throw new ArgumentException( $"--round 只能是 1 或 2：{other}" ) };
        App = option( "--app" ) ?? throw new ArgumentException( "--app <XIV-VFXStudio.exe>" );
        (Cube, SlotFxMod) = (option( "--cube" ), option( "--slotfx" ));
        foreach( var file in new[] { App, Cube, SlotFxMod } ) if( file != null && !File.Exists( file ) ) throw new ArgumentException( $"没有这个文件：{file}" );
        var named = Named.Select( kind => (Kind: kind, Name: option( "--" + kind )) ).Where( n => n.Name != null ).ToList();
        var race = option( "--race" );

        var game = VfxEditor.Dalamud.DataManager.GamePath;
        Folder = GameTestFolder.Create( to, [Plugin.PenumbraIpc?.GetModDirectory(), game, Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "VfxEditorStandalone" )], Environment.GetEnvironmentVariable( "VFX_CONFIG_DIR" ), StudioPaths.LocalRoot );
        GameLocator.Remember( Folder.Config, game ); // the editor started from here uses the same game

        Facts.Add( ("工具版本", typeof( Plugin ).Assembly.GetName().Version?.ToString( 3 ) ?? "?") );
        Facts.Add( ("游戏版本", GameLocator.GameVersion( game ) ?? "?") );
        Worn = AskGame();
        Worn.Race = race ?? ( Worn.Race.Length > 0 ? Worn.Race : throw new ArgumentException( "不知道角色是什么种族：没有连上游戏时，请加上 -Race，例如 -Race c0201（人族女）" ) );
        Facts.Add( ("种族代码", Worn.Race) );
        foreach( var (kind, name) in named ) Worn.Use( kind, name, Worn.Race );
        CharacterSetup.Set( new CharacterSetup { Race = Worn.Race } );
        Maker = new( Folder, Worn.Race );
        Pack = new() { Name = $"VFX实测-第{( Round == 1 ? "一" : "二" )}轮", Author = "XIV-VFXStudio", Description = "实测用，测完请删除。" };
    }

    private WornCharacter AskGame() {
        try {
            var plugin = GameBridge.Status()["plugin"]?.ToString() ?? "?";
            Facts.Add( ("游戏端插件", plugin) );
            Console.WriteLine( $"已连上游戏，插件 {plugin}" );
            if( Version.TryParse( plugin, out var version ) && version < NeededPlugin ) Note( $"游戏端插件是 {plugin}，要 {NeededPlugin} 才能测“在脚下播放”。先换成新插件再测：{GetPlugin}" );
            return WornCharacter.Read( GameBridge.Character() );
        }
        catch( Exception e ) when( e is ArgumentException or IOException or OperationCanceledException ) {
            Facts.Add( ("游戏端插件", "生成时没有连上") );
            Console.WriteLine( $"没有读到角色：{e.Message}\n只用命令里给的名称。" );
            Note( $"生成时没有连上游戏端插件。“在游戏里试”和“脚下播放”要用插件 {NeededPlugin}，没装的话{GetPlugin}" );
            return new();
        }
        void Note( string text ) => Console.WriteLine( PluginNote = text );
    }

    private int Make() {
        if( Round == 1 ) First(); else Second();
        var mod = $"第{( Round == 1 ? "一" : "二" )}轮.pmp";
        if( !Pack.Empty ) {
            Finish();
            Pack.Write( Folder.At( mod ) );
        }
        else mod = "";
        Launchers( mod );
        foreach( var piece in Worn.Pieces.Where( p => p.Modded ) ) Facts.Add( ("已被别的模组改过", piece.Thing.Name) );
        var name = Pack.Name;
        string[] always = ["每项选“通过”“有问题”或“没测”。答案会自动保存，可以随时停下，下次接着填。", "测试模组装进 Penumbra 后，把它的优先级调到最高（例如 99），免得被你平时的模组盖住。", "截图前按 Scroll Lock 隐藏游戏界面，就不会拍到角色名和聊天。"];
        string[] before = Round == 1
            ? ["关掉 HDR 和 ReShade / GShade 一类的滤镜，否则截图的颜色不能用。", "登录一次就能测完。先在室内做第 1～8 项，最后去室外截图。", .. always]
            : ["先在 Penumbra 里停用或删除“VFX实测-第一轮”。", "测不完也没关系，没测的留空就行。", .. always];
        string[] after = ["在游戏里输入 /vfxstudio，点“撤回改动”。", $"在 Penumbra 里删掉“{name}”。你自己的模组没有被改过。", "不想留着插件的话，在 /xlplugins 里停用 VFX Studio，再到 /xlsettings 的“开发版插件位置”里删掉那一行。", "退出编辑器，删掉这个测试文件夹和解压出来的 XIV-VFXStudio 文件夹。"];
        if( PluginNote.Length > 0 ) before = [PluginNote, .. before];
        File.WriteAllText( Folder.At( "勾选表.html" ), GameTestSheet.Html( Path.GetFileName( Folder.Root ), $"游戏实测 第{( Round == 1 ? "一" : "二" )}轮", before, after, Facts, Steps ) );
        Console.WriteLine( Failed == 0 ? $"\n全部做好了：{Folder.Root}" : $"\n做好了，但有 {Failed} 项没能生成，原因写在勾选表里：{Folder.Root}" );
        return Failed == 0 ? 0 : 3;
    }

    private void Launchers( string mod ) {
        // In a release the launcher above app\ knows where the bundled runtime is; the one in it does not
        var above = Path.GetFullPath( Path.Combine( AppContext.BaseDirectory, "..", "vfx.exe" ) );
        var cli = $"\"{( File.Exists( above ) ? above : Path.Combine( AppContext.BaseDirectory, "vfx.exe" ) )}\"";
        const string settings = "--config \"%~dp0程序数据\\设置\"";
        // The pack is remembered once it has been opened; opening the mod again would put everything in twice
        var open = $"start \"\" \"{Path.GetFullPath( App )}\" {settings}";
        if( mod.Length > 0 ) Folder.Launcher( "打开编辑器-打包", $"if exist \"%~dp0程序数据\\缓存\\pack\\pack.json\" ( {open} --workspace 4 ) else ( {open} --pack \"%~dp0{mod}\" )" );
        if( Round == 1 ) {
            Folder.Launcher( "脚下播放标尺", $"{cli} game-test play \"%~dp0.\"", "pause" );
            Folder.Launcher( "可选-统计材质", $"{cli} material collect --out \"%~dp0记录\\vfx-materials.json.gz\"", "pause" );
        }
        else Folder.Launcher( "打开编辑器-摆姿势", $"{open} --skill chara/action/emote/bow.tmb --pose" );
        Folder.Launcher( "打包结果", $"{cli} game-test collect \"%~dp0.\"", "if not errorlevel 1 start \"\" \"%~dp0.\"", "pause" );
    }

    /// <summary>The checks the pack window runs before it installs; errors here would stop the tester there.</summary>
    private void Finish() {
        var problems = Pack.Check().Concat( Pack.CheckFiles().SelectMany( c => c.Found ) ).Where( p => p.Error ).ToList();
        if( problems.Count > 0 ) throw new InvalidOperationException( "测试模组没有通过检查：\n" + string.Join( "\n", problems.Select( p => $"  {p.Path} {p.Message.Split( '¦' )[0]}" ) ) );
    }

    /// <summary>Makes one test; what cannot be made is listed with the reason and does not stop the others.</summary>
    private void Test( string id, string title, Func<TestStep> make ) {
        Console.WriteLine( $"{id} {title}…" );
        try { Steps.Add( make() with { Id = id, Title = title } ); }
        catch( Exception e ) {
            Failed++;
            SkillReplace.Clear();
            Console.WriteLine( $"  没能生成：{e.Message.Split( '¦' )[0]}" );
            Steps.Add( new( id, title, [], "", "", e.Message.Split( '¦' )[0] ) );
        }
    }

    private static TestStep Step( string[] todo, string expect, string wrong, string picture = "" ) => new( "", "", todo, expect, wrong, "", picture );

    /// <summary>Puts files in an option, unless they would not pass the checks.</summary>
    private static ModPack.Option Put( ModPack pack, ModPack.Group group, string name, GameTestMaker.Made made ) {
        var alone = new ModPack { Name = "test" };
        Fill( ModPack.AddOption( alone.AddGroup( "test", true ), "test" ) );
        if( alone.Check().Concat( alone.CheckFiles().SelectMany( c => c.Found ) ).FirstOrDefault( p => p.Error ) is { } bad ) throw new InvalidOperationException( $"没有通过检查：{bad.Path} {bad.Message}" );
        var option = ModPack.AddOption( group, name );
        option.Description = made.About;
        Fill( option );
        return option;
        void Fill( ModPack.Option to ) {
            foreach( var (path, data) in made.Files ) ModPack.SetFile( to, path, data );
            foreach( var setting in made.Settings ) ModPack.Set( to.Settings, setting );
        }
    }

    private WornCharacter.Piece Need( string what, params string[] kinds ) => Worn.Of( kinds ) ?? throw new InvalidOperationException( $"生成时角色身上没有{what}。准备好后重新生成，或者跳过这一项" );

    private ModPack Add( string mod ) {
        List<string> notes = [];
        var opened = ModPack.Open( mod, notes );
        Pack.Add( opened );
        foreach( var note in notes ) Console.WriteLine( "  " + note.Split( '¦' )[0] );
        return opened;
    }

    /// <summary>
    /// A mod made by "vfx model test-mod", run as a program of its own because versions before 0.6 do not have it.
    /// Returns the gear to put on, which the mod's description names.
    /// </summary>
    private string AddModelTest( string name, params string[] more ) {
        var file = Path.Combine( Folder.Materials, name + ".pmp" );
        var start = new ProcessStartInfo( Environment.ProcessPath ) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach( var word in (string[])["model", "test-mod", file, .. more] ) start.ArgumentList.Add( word );
        using var made = Process.Start( start );
        var errors = made.StandardError.ReadToEndAsync();
        var output = made.StandardOutput.ReadToEnd() + errors.Result;
        made.WaitForExit();
        File.WriteAllText( Path.Combine( Folder.Records, name + ".txt" ), GameTestResults.WithoutPaths( output ) );
        if( made.ExitCode != 0 || !File.Exists( file ) ) throw new InvalidOperationException( $"没有做出来。要用包含 PR 4（0.6 的新装备模型）的 XIV-VFXStudio 生成第二轮；如果已经是了，把“记录”里的“{name}.txt”发回来" );
        return Gear( Add( file ) );
    }

    private static string Gear( ModPack mod ) => Regex.Match( mod.Description, "穿上：(.+?)（" ) is { Success: true } m ? $"“{m.Groups[1].Value}”" : "模组说明里写的装备";

    private const string NotShown = "写下：完全没变、变成别的样子，还是报错（原话）。";

    // ===== The first round =====

    private void First() {
        // One slot for each test, so that all can be seen at once; slots no other mod has touched first
        var free = new[] { "body", "legs", "feet", "head", "hands" }.Select( k => Worn.Of( k ) ).Where( p => p != null ).OrderBy( p => p.Modded ).ToList();
        WornCharacter.Piece Next( Func<WornCharacter.Piece, bool> fits, string why ) {
            var piece = free.Find( p => fits( p ) ) ?? throw new InvalidOperationException( why );
            free.Remove( piece );
            return piece;
        }

        Test( "1", "装进 Penumbra", () => Step( ["双击“打开编辑器-打包”，等右边列出测试模组。", "点上方蓝色的“装进 Penumbra”。", "进游戏打开 Penumbra，启用“VFX实测-第一轮”，优先级调到 99。"],
            "编辑器提示“已装进 Penumbra”，Penumbra 列表里不用手动刷新就出现这个模组，能启用。",
            "写下编辑器底部的提示，以及要不要手动重新扫描才出现。装不上时，把“第一轮.pmp”拖进 Penumbra 导入，后面的项目照样能测。" ) );

        var stripes = "";
        Test( "2", "换本地文件：PNG 贴图", () => {
            var piece = Next( p => GameTestMaker.TextureOf( p.Thing ) != null, "身上的上衣、裤子、鞋、头盔、手套都没有能画条纹的贴图，请换一件再生成" );
            var part = GameTestMaker.TextureOf( piece.Thing );
            var dark = part.Role == "mask";
            var group = Pack.AddGroup( "贴图条纹", false );
            foreach( var (name, colour, where) in new (string, (byte, byte, byte), Func<int, int, bool>)[] {
                ("红色竖条", (255, 0, 0), ( x, _ ) => x % 2 == 0), ("蓝色横条", (0, 0, 255), ( _, y ) => y % 2 == 0), ("绿色格子", (0, 255, 0), ( x, y ) => ( x + y ) % 2 == 0),
            } ) Put( Pack, group, dark ? name.Replace( "红色", "深色" ).Replace( "蓝色", "深色" ).Replace( "绿色", "深色" ) : name, Maker.Striped( piece.Thing, part, name, colour, where ) );
            stripes = piece.Thing.Name;
            return Step( [$"看身上的“{stripes}”。"], dark ? "上面有一条条深色的条纹。" : "上面有红色条纹；布料本身的颜色会让红色偏一点，没关系。", "截图，并写下：没有条纹、整件变黑或变白，还是花掉了。" );
        } );

        Test( "3", "换本地文件：自己的 .mdl", () => {
            var piece = Next( _ => true, "身上能换的装备不够。请分开穿上衣、裤子和鞋（不要连体的），再生成" );
            Put( Pack, Checks(), "自己的模型", Maker.OwnModel( piece, out var from ) );
            return Step( [$"看身上的“{piece.Thing.Name}”。", "走几步，再坐下。"], $"变成了“{from}”的样子，有正常的贴图，跟着身体动。", "截图，并写下：没变、消失、贴图是灰白的，还是动起来会拉扯变形。" );
        } );

        Test( "4", "模型替换：装备", () => {
            var piece = Next( _ => true, "身上能换的装备不够。请分开穿上衣、裤子和鞋（不要连体的），再生成" );
            Put( Pack, Checks(), "替换装备", GameTestMaker.Swapped( piece, out var from ) );
            return Step( [$"看身上的“{piece.Thing.Name}”。"], $"变成了“{from}”，颜色和贴图正常。", "截图，并写下：没变、消失，还是有一部分不对。" );
        } );

        Test( "5", "模型替换：武器", () => {
            var piece = Need( "武器", "weapon" );
            Put( Pack, Checks(), "替换武器", GameTestMaker.Swapped( piece, out var from ) );
            return Step( ["拔出武器，再收回去。"], $"“{piece.Thing.Name}”变成了“{from}”，拿在手里和背在身上的位置都合理。", "截图，并写下是拔出时不对，还是收起时不对。" );
        } );

        Test( "6", "模型替换：宠物", () => {
            var piece = Need( "召唤出来的宠物", "minion" );
            Put( Pack, Checks(), "替换宠物", GameTestMaker.Swapped( piece, out var from ) );
            return Step( [$"把“{piece.Thing.Name}”收回去再叫出来。", "走几步，让它跟着跑。"], $"变成了“{from}”，站着和跑动时动作都正常。", "录一小段或截图，并写下：没变、不动，还是身体扭曲。" );
        } );

        Test( "7", "自动重新载入", () => stripes.Length == 0 ? throw new InvalidOperationException( "要用第 2 项的条纹，它没有做出来" ) : Step(
            ["回到编辑器，在左边“贴图条纹”里选中第一个“竖条”，按 Delete 删掉。", "点上方的“更新到 Penumbra”。", $"不碰 Penumbra，回游戏看“{stripes}”。没变的话，输入 /penumbra redraw 再看。"],
            "条纹从竖条变成横条（红色的会变成蓝色）。", "写下：输入 /penumbra redraw 后变没变，要不要在 Penumbra 里手动点重新载入。" ) );

        Test( "8", "在游戏里试", () => stripes.Length == 0 ? throw new InvalidOperationException( "要用第 2 项的条纹，它没有做出来" ) : Step(
            ["在编辑器左边选中“格子”那个选项，点绿色的“在游戏里试”。", "看完后，点编辑器提示旁边的“撤回”。"],
            $"“{stripes}”马上变成格子花纹，撤回后变回横条。", "写下编辑器的提示，以及是没变过去还是没变回来。" ) );

        Test( "9", "着色器光环", () => {
            var sample = Path.Combine( Folder.Materials, "着色器光环.pmp" );
            foreach( var line in ShaderEffect.Write( sample ) ) if( line.StartsWith( "ERROR" ) ) throw new InvalidOperationException( line );
            Add( sample );
            var necklace = ModelSwap.All().Find( t => t is { Kind: "neck", Model: 53 } )?.Name ?? "皇帝的新项链";
            return Step( [$"戴上“{necklace}”（用 Glamourer 换上也行；两样都没有就选“没测”），确认没有隐藏饰品，转到背后看。", "在 Penumbra 里把这个模组的“步骤”依次选成 1、2、3，每次选完输入 /penumbra redraw。", "选到 3 时，做一次 /joy。"],
                "步骤 1：背后有一块约 1.2 米的半透明蓝色方块。步骤 2：一圈一直在流动的火焰光环。步骤 3：平时很暗，做 /joy 时从正上方开始顺时针亮起，动作结束时亮满。拉拉菲尔的光环会扁一些，算正常。",
                "写下角色种族，三步分别是“有 / 没有”，附截图。步骤 2 写明是不动还是没有花纹；步骤 3 写明是一直全亮、全暗还是乱闪。前一步没有，后面的就不用测了。游戏崩溃的话，先在 Penumbra 里关掉这个模组。" );
        } );

        var picture = "";
        Test( "10", "在脚下播放特效", () => {
            picture = Maker.Ruler();
            return Step( ["站在平地上，双击“脚下播放标尺”。", "走几步，看它跟不跟着。"], "角色左手边出现一根两米高的浅灰色刻度尺和 20 个色块，约 20 秒后消失；走动时跟着角色。", "把黑色窗口里“特效状态”那一行抄下来。", picture );
        } );

        const string shot = "站着不动，把镜头转到角色正面，让 20 个色块正对镜头、都在画面里、不被挡住，周围没有别的特效和强光。";
        TestStep Shot( string where ) => Steps.Exists( s => s.Id == "10" && s.Missing.Length == 0 )
            ? Step( [where, "双击“脚下播放标尺”，" + shot, "用游戏自带的截图键截图，存成 PNG；发的时候传原文件，不要经过会压缩图片的聊天软件。"], "截图里能看清全部色块。不用判断颜色对不对，这张图是拿来量的。", "写下哪些色块看不清。", picture )
            : throw new InvalidOperationException( "标尺没有做出来" );
        Test( "11", "标尺截图：室内", () => Shot( "在旅馆房间或自己的房子里，灯光正常的地方。" ) );
        Test( "12", "标尺截图：白天室外", () => Shot( "到室外没有遮挡的地方，天气是晴朗或碧空，艾欧泽亚时间在 9 点到 16 点之间（勾选表顶部有当前时间）。" ) );

        Test( "13", "可选：统计材质", () => Step( ["可以关掉游戏。双击“可选-统计材质”，等黑色窗口显示“wrote”。要多久还不清楚，不想等就关掉窗口，选“没测”。"],
            "窗口最后一行以 wrote 开头。结果会自动放进“记录”，打包时一起带上。它只读游戏文件，记下材质的设置数字，用来做以后的材质预设。", "抄下窗口最后几行。" ) );
    }

    private ModPack.Group Checks() => Pack.Groups.Find( g => g.Name == "测试项" ) ?? Pack.AddGroup( "测试项", true );

    // ===== The second round =====

    private void Second() {
        Test( "1", "第一轮的问题复测", () => Step( ["对照第一轮里标了“有问题”的项目，重新看一遍。"], "之前的问题都没有了。", "写下第几项、现在是什么样。" ) );

        Test( "2", "0.6 的小方块", () => {
            var gear = Cube == null ? AddModelTest( "小方块" ) : Gear( Add( Cube ) );
            return Step( [$"头上戴{gear}，不要隐藏头部装备。", "做 /yes 和 /no。"],
                "头顶上方浮着一个 20 厘米的方块，正面有一个小凸起，角色左手一侧有一个更小的凸起；方块像粘在头上一样跟着动。表面的花纹来自原装备，不用管。",
                "正面截一张，低头或摇头时再截一张，并写下是哪一种：没有方块、在脚下、不跟着头动、凸起在背后或右手一侧、能看穿正面，还是全黑。" );
        } );

        Test( "3", "坐骑替换和骑乘姿势", () => {
            if( Worn.Of( "mount" ) == null ) Worn.Use( "mount", "1", Worn.Race ); // everyone has the first one
            var piece = Need( "坐骑", "mount" );
            Put( Pack, Checks(), "替换坐骑", GameTestMaker.Swapped( piece, out var from ) );
            return Step( [$"骑上“{piece.Thing.Name}”，站着看、跑一圈，能飞的话飞起来。"], $"坐骑变成了“{from}”，人坐在合适的位置，手脚不穿进坐骑里。", "从侧面截图，并写下是人的位置不对、姿势不对，还是坐骑的动作不对。" );
        } );

        Test( "4", "飞行拖尾", () => {
            Put( Pack, Checks(), "飞行拖尾", Maker.Trail( out var skills ) );
            return Step( ["选中一个木人，站到 10 米以外。", $"放你当前职业的这个技能：{string.Join( "、", skills.Select( s => $"{s.Job}“{s.Skill}”" ) )}。"], "一团绿色光弹拖着尾巴从自己手上飞向木人，到达时爆开。", "录一小段，并写下职业和技能，以及光弹是没出现、留在原地，还是飞错了方向。" );
        } );

        Test( "5", "写回 pap 按钮", () => Step(
            ["双击“打开编辑器-摆姿势”，在动作窗口里选中头，转大约 30°。", "展开“写入游戏动作 (pap)”，点“写入动作”。", "点预览工具栏上的“发送到游戏”，在游戏里鞠躬（/bow）。"],
            "游戏里鞠躬时头是歪的，身体其他部分和平时一样。", "写下是哪一步没反应，以及编辑器的提示。" ) );

        List<GameTestMaker.Emote> emotes = null;
        void Movement( string id, string title, GameTestMaker.Physics what, string expect ) => Test( id, title, () => {
            emotes ??= Maker.Emotes();
            // The next emote is tried when one has no bones that this can move
            Exception last = new InvalidOperationException( "没有能用的情感动作" );
            foreach( var emote in emotes.Take( 6 ).ToList() ) {
                try {
                    Put( Pack, Checks(), title, Maker.Baked( emote, what ) );
                    emotes.Remove( emote );
                    return Step( [$"换一件有裙摆的衣服，做“{emote.Name}”（{emote.Command}）。"], expect, "录一小段，并写下：没有区别、抖动、穿模，还是整个人变形。" );
                }
                catch( Exception e ) { last = e; }
            }
            throw last;
        } );
        Movement( "6", "烘焙物理摆动", GameTestMaker.Physics.Sway, "头发和裙摆自然地摆动，不抖。" );
        Movement( "7", "烘焙风力", GameTestMaker.Physics.Wind, "头发和裙摆一直被风吹向角色的左边。" );
        Movement( "8", "烘焙刚体", GameTestMaker.Physics.LimpArm, "左臂像没力气一样垂着晃，身体其他部分动作正常。" );

        Test( "9", "Brio 实时姿势同步", () => Step(
            ["装好 Brio，输入 /gpose 进集体动作，选中自己的角色。", "在“打开编辑器-摆姿势”打开的动作窗口里点“同步”，转动手臂。", "再点一次“同步”关掉。"],
            "游戏里的手臂马上跟着动，关掉后恢复原样。", "写下动作窗口的提示，以及是不动、动得不对，还是关掉后没恢复。" ) );

        Test( "10", "SlotFX 成品放进选项组", () => {
            if( SlotFxMod == null ) throw new InvalidOperationException( "要用 SlotFX Studio 导出的成品。有的话加上 -SlotFx <文件.pmp> 重新生成" );
            var group = Pack.AddGroup( "SlotFX 成品", false );
            ModPack.AddOption( group, "关" );
            var option = Pack.AddAsOption( ModPack.Open( SlotFxMod, [] ), group, "开", out _ );
            var triggers = option.Files.Select( f => SlotFx.Trigger( f.GamePath ) ).OfType<string>().Distinct().ToList();
            return Step( [$"戴上触发它的装备{( triggers.Count > 0 ? $"（{string.Join( "、", triggers )}）" : "" )}。", "在 Penumbra 里把“SlotFX 成品”选成“开”，再选回“关”，每次输入 /penumbra redraw。"], "选“开”时特效正常显示，选“关”时消失。", NotShown );
        } );

        Test( "11", "0.6 重新生成的衣服", () => {
            var gear = AddModelTest( "重新生成的衣服", "--garment" );
            return Step( [$"身上穿{gear}，看它变成了另一件衣服。", "做 /dance 和 /sit。"], "和游戏里真正的衣服一样，肩、肘、腰弯得自然。", "截图，并写下是哪一种：没变、消失、有尖刺或部件拉到远处、明暗反了，还是全黑或花掉。" );
        } );
    }
}
